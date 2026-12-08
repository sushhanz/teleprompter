using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Sapi = System.Speech.Recognition;

namespace Teleprompt;

public enum ListenerState { Stopped, Starting, Listening, Error }

/// <summary>
/// Continuous offline speech recognition with Vosk. The app records the microphone itself, so it keeps
/// working while other apps have focus (Windows' own online engine stops when its app isn't in the
/// foreground) and any mic can be used. If a model can't be downloaded, falls back to the older
/// Windows (SAPI) engine. Events are raised on background threads.
/// </summary>
public sealed class SpeechListener : IDisposable
{
    readonly object _lock = new();
    Vosk.Model? _model;
    VoskModels.Info? _modelInfo;
    Vosk.VoskRecognizer? _vosk;
    string _lastPartial = "";

    Sapi.SpeechRecognitionEngine? _sapi;
    AudioPipeStream? _pipe;
    NAudio.Wave.WaveInEvent? _capture;

    volatile bool _wanted;
    string _script = "";
    bool _useScriptGrammar;

    static readonly SemaphoreSlim LoadGate = new(1, 1); // one model download/load at a time

    static SpeechListener() => Vosk.Vosk.SetLogLevel(-1);

    /// <summary>(text, isFinal) — text is the whole current utterance so far.</summary>
    public event Action<string, bool>? Heard;
    public event Action<ListenerState, string>? StateChanged;
    /// <summary>Engine-level events for the speech log.</summary>
    public event Action<string>? Diagnostic;

    public ListenerState State { get; private set; } = ListenerState.Stopped;
    public string EngineName { get; private set; } = "";
    /// <summary>Name of the mic in use; null = Windows default mic.</summary>
    public string? Device { get; private set; }
    /// <summary>Anything worth knowing about how listening was set up (shown as a tooltip).</summary>
    public string? FallbackReason { get; private set; }

    /// <summary>
    /// The current script. Recognition is steered towards its sentences and words, which makes it
    /// far more accurate when you read the script. Returns true if listening must restart to use it.
    /// </summary>
    public bool SetScript(string script)
    {
        _script = script;
        lock (_lock)
        {
            if (_vosk is not null && _model is not null && _modelInfo is not null)
            {
                _vosk.Dispose();
                _vosk = CreateRecognizer(_model, _modelInfo);
                _lastPartial = "";
            }
        }
        return _sapi is not null;
    }

    /// <param name="microphone">Saved mic name, or null for the Windows default mic.</param>
    public async Task StartAsync(string? language, string? microphone)
    {
        if (_wanted) return;
        _wanted = true;
        SetState(ListenerState.Starting, "Starting…");

        int device = -1; // -1 = Windows default mic
        string? micNote = null;
        if (!string.IsNullOrEmpty(microphone))
        {
            if (Microphones.Find(microphone) is int index) device = index;
            else micNote = $"“{microphone}” isn't connected, so the default mic is used.";
        }
        Device = device >= 0 ? microphone : null;

        var info = VoskModels.For(language);
        string? voskError = null;
        try
        {
            await LoadModelAsync(info);
            if (!_wanted) return;
            lock (_lock)
            {
                _vosk = CreateRecognizer(_model!, info);
                _lastPartial = "";
            }
            _capture = Microphones.Capture(device, OnAudio);
            EngineName = $"Offline speech ({info.Name})";
            FallbackReason = micNote;
            string where = Device is null ? "" : $" on {Device}";
            SetState(ListenerState.Listening, $"Listening{where} · {info.Name}");
            Diagnostic?.Invoke($"vosk {info.Folder}, mic {(Device ?? "Windows default")}, script grammar: {_useScriptGrammar}");
            return;
        }
        catch (Exception ex)
        {
            voskError = ex.Message;
            Diagnostic?.Invoke($"vosk failed: {ex}");
            StopCapture();
            lock (_lock) { _vosk?.Dispose(); _vosk = null; }
        }
        if (!_wanted) return;

        try
        {
            StartSapi(language, device >= 0 ? device : null);
            EngineName = "Windows offline speech";
            FallbackReason = $"The {info.Name} speech model couldn't be loaded ({voskError}), so the older Windows engine is used. It is much less accurate.";
            SetState(ListenerState.Listening, "Listening (fallback engine)");
        }
        catch (Exception ex)
        {
            _wanted = false;
            DisposeSapi();
            SetState(ListenerState.Error, $"Speech unavailable. Model: {voskError} Windows engine: {ex.Message}");
        }
    }

    public Task StopAsync()
    {
        _wanted = false;
        StopCapture();
        lock (_lock) { _vosk?.Dispose(); _vosk = null; }
        DisposeSapi();
        SetState(ListenerState.Stopped, "Paused");
        return Task.CompletedTask;
    }

    async Task LoadModelAsync(VoskModels.Info info)
    {
        await LoadGate.WaitAsync();
        try { await LoadModelCoreAsync(info); }
        finally { LoadGate.Release(); }
    }

    async Task LoadModelCoreAsync(VoskModels.Info info)
    {
        if (_model is not null && _modelInfo == info) return;

        if (!VoskModels.IsDownloaded(info))
        {
            SetState(ListenerState.Starting, $"Downloading the {info.Name} speech model ({info.SizeMb} MB, one time)…");
            int lastPercent = -1;
            var progress = new Progress<double>(p =>
            {
                int percent = (int)(p * 100);
                if (percent == lastPercent || !_wanted) return;
                lastPercent = percent;
                SetState(ListenerState.Starting, $"Downloading the {info.Name} speech model… {percent}%");
            });
            await VoskModels.DownloadAsync(info, progress);
        }

        SetState(ListenerState.Starting, $"Loading the {info.Name} speech model…");
        var model = await Task.Run(() => new Vosk.Model(VoskModels.PathOf(info)));
        var old = _model;
        _model = model;
        _modelInfo = info;
        old?.Dispose();
    }

    /// <summary>
    /// For alphabetic scripts, the recognizer is given the script's sentences and words as a phrase list.
    /// It then strongly prefers what you're supposed to say; ad-libs mostly come out as nothing.
    /// (Not for Japanese/Chinese, whose recognizers split words differently from the script.)
    /// </summary>
    Vosk.VoskRecognizer CreateRecognizer(Vosk.Model model, VoskModels.Info info)
    {
        _useScriptGrammar = info.Code is not ("ja" or "zh" or "ko") && Regex.IsMatch(_script, @"\p{L}");
        if (!_useScriptGrammar) return new Vosk.VoskRecognizer(model, Microphones.SpeechFormat.SampleRate);

        static string Clean(string s) =>
            Regex.Replace(Regex.Replace(s.ToLowerInvariant(), @"[^\p{L}\p{N}' ]+", " "), @"\s+", " ").Trim();
        var sentences = Regex.Split(_script, @"[.!?;:,\n\r]+").Select(Clean).Where(s => s.Length > 0);
        var words = Clean(_script).Split(' ', StringSplitOptions.RemoveEmptyEntries).Distinct();
        var phrases = sentences.Concat(words).Distinct().Take(20000).Append("[unk]");
        return new Vosk.VoskRecognizer(model, Microphones.SpeechFormat.SampleRate, JsonSerializer.Serialize(phrases));
    }

    void OnAudio(byte[] buffer, int count)
    {
        string? text = null;
        bool final = false;
        lock (_lock)
        {
            if (_vosk is null) return;
            if (_vosk.AcceptWaveform(buffer, count))
            {
                text = Field(_vosk.Result(), "text");
                final = true;
                _lastPartial = "";
            }
            else
            {
                var partial = Field(_vosk.PartialResult(), "partial");
                if (partial == _lastPartial) return;
                _lastPartial = partial;
                text = partial;
            }
        }
        Heard?.Invoke(text.Replace("[unk]", " ").Trim(), final);
    }

    static string Field(string json, string name)
    {
        try { return JsonDocument.Parse(json).RootElement.GetProperty(name).GetString() ?? ""; }
        catch { return ""; }
    }

    void StopCapture()
    {
        var c = _capture; _capture = null;
        try { c?.StopRecording(); c?.Dispose(); } catch { }
    }

    // ───────────────────────────── fallback: Windows (SAPI) offline engine ─────────────────────────────

    void StartSapi(string? language, int? device)
    {
        var installed = Sapi.SpeechRecognitionEngine.InstalledRecognizers();
        if (installed.Count == 0) throw new InvalidOperationException("No speech recognizers are installed.");

        var culture = string.IsNullOrEmpty(language) ? CultureInfo.CurrentUICulture : new CultureInfo(language);
        var info = installed.FirstOrDefault(r => r.Culture.Name.Equals(culture.Name, StringComparison.OrdinalIgnoreCase))
                   ?? installed.FirstOrDefault(r => r.Culture.TwoLetterISOLanguageName == culture.TwoLetterISOLanguageName)
                   ?? installed[0];

        var engine = new Sapi.SpeechRecognitionEngine(info);
        _sapi = engine;
        engine.LoadGrammar(new Sapi.DictationGrammar());
        var scriptWords = Regex.Matches(_script, @"[\p{L}']+")
            .Select(m => m.Value.Trim('\'').ToLowerInvariant())
            .Where(w => w.Length > 0 && w.All(c => c < '⺀'))
            .Distinct().Take(5000).ToArray();
        if (scriptWords.Length > 0)
        {
            try
            {
                var words = new Sapi.GrammarBuilder { Culture = info.Culture };
                words.Append(new Sapi.GrammarBuilder(new Sapi.Choices(scriptWords)), 1, 40);
                engine.LoadGrammar(new Sapi.Grammar(words) { Name = "script" });
            }
            catch { /* unusual words can make the grammar fail to compile; dictation alone still works */ }
        }
        if (device is int index)
        {
            var pipe = _pipe = new AudioPipeStream();
            _capture = Microphones.Capture(index, pipe.Append);
            engine.SetInputToAudioStream(pipe, new System.Speech.AudioFormat.SpeechAudioFormatInfo(
                16000, System.Speech.AudioFormat.AudioBitsPerSample.Sixteen, System.Speech.AudioFormat.AudioChannel.Mono));
        }
        else
        {
            engine.SetInputToDefaultAudioDevice();
        }
        engine.SpeechHypothesized += (_, e) => Heard?.Invoke(e.Result.Text, false);
        engine.SpeechRecognized += (_, e) => Heard?.Invoke(e.Result.Text, true);
        engine.SpeechRecognitionRejected += (_, _) => Heard?.Invoke("", true);
        engine.RecognizeAsync(Sapi.RecognizeMode.Multiple);
    }

    void DisposeSapi()
    {
        var s = _sapi; _sapi = null;
        // End the audio stream first: cancelling waits for the engine's pending Read to return.
        _pipe?.Complete();
        _pipe = null;
        try { s?.RecognizeAsyncCancel(); } catch { }
        StopCapture();
        try { s?.Dispose(); } catch { }
    }

    void SetState(ListenerState state, string message)
    {
        State = state;
        StateChanged?.Invoke(state, message);
    }

    /// <summary>Languages offered in the editor.</summary>
    public static IReadOnlyList<(string Tag, string Name)> DictationLanguages() =>
        VoskModels.All.Select(m => (m.Code == "en" ? "en-US" : m.Code, m.Name)).ToList();

    public void Dispose()
    {
        _wanted = false;
        StopCapture();
        lock (_lock)
        {
            _vosk?.Dispose(); _vosk = null;
            _model?.Dispose(); _model = null;
        }
        DisposeSapi();
    }
}
