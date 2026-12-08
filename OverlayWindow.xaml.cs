using System.Diagnostics;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Teleprompt;

public partial class OverlayWindow : Window
{
    static readonly Brush SpokenBrush = Frozen(Color.FromRgb(0x5E, 0x5E, 0x5E));
    static readonly Brush UpcomingBrush = Frozen(Color.FromRgb(0xE6, 0xE6, 0xE6));
    static readonly Brush CurrentBrush = Frozen(Colors.White);
    static readonly Brush CurrentBackground = Frozen(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF));

    enum Hotkey { ToggleListening = 1, LineUp, LineDown, Restart, Edit, HideShow, GlobalScroll }

    readonly SpeechListener _listener = new();
    readonly List<Run> _runs = [];
    ScriptTracker _tracker = new("");
    int _shownCursor = -1;
    double _scrollTarget = double.NaN;
    IntPtr _hwnd;
    bool _shuttingDown;
    string _status = "";
    readonly DispatcherTimer _levelTimer = new() { Interval = TimeSpan.FromMilliseconds(70) };
    NAudio.CoreAudioApi.MMDevice? _levelDevice;
    double _level;
    DateTime _lastHypothesisLog;

    static Settings S => App.Current.Settings;

    public OverlayWindow()
    {
        InitializeComponent();
        _listener.Heard += (text, final) => Dispatcher.BeginInvoke(() => OnHeard(text, final));
        _listener.StateChanged += (state, msg) => Dispatcher.BeginInvoke(() => OnListenerState(state, msg));
        _listener.Diagnostic += SpeechLog.Write;
        _levelTimer.Tick += (_, _) =>
        {
            // The status dot pulses with the mic level, so you can see that you're being heard.
            _level = Math.Max(Microphones.Level(_levelDevice), _level * 0.75);
            DotScale.ScaleX = DotScale.ScaleY = 1 + Math.Min(1, Math.Sqrt(_level)) * 0.9;
        };
        ApplyLayout();
        LoadScript(S.Script);
        Loaded += async (_, _) => await _listener.StartAsync(S.Language, S.Microphone);
    }

    public ListenerState ListenerState => _listener.State;
    public string ListenerStatus => _status;

    // ───────────────────────────── window plumbing ─────────────────────────────

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;

        // Never steal focus from the app you're presenting in.
        int ex = NativeMethods.GetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE);
        NativeMethods.SetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE, ex | NativeMethods.WS_EX_NOACTIVATE);

        ApplyCaptureExclusion();
        HwndSource.FromHwnd(_hwnd).AddHook(WndProc);
        RegisterHotkeys();
    }

    void RegisterHotkeys()
    {
        const uint mods = NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT | NativeMethods.MOD_NOREPEAT;
        (Hotkey id, uint vk, string name)[] keys =
        [
            (Hotkey.ToggleListening, 0x20, "Ctrl+Alt+Space"),
            (Hotkey.LineUp, 0x26, "Ctrl+Alt+Up"),
            (Hotkey.LineDown, 0x28, "Ctrl+Alt+Down"),
            (Hotkey.Restart, 0x24, "Ctrl+Alt+Home"),
            (Hotkey.Edit, 0x45, "Ctrl+Alt+E"),
            (Hotkey.HideShow, 0x48, "Ctrl+Alt+H"),
            (Hotkey.GlobalScroll, 0x53, "Ctrl+Alt+S"),
        ];
        var failed = keys.Where(k => !NativeMethods.RegisterHotKey(_hwnd, (int)k.id, mods, k.vk)).Select(k => k.name).ToList();
        if (failed.Count > 0) Debug.WriteLine($"Hotkeys already in use: {string.Join(", ", failed)}");
    }

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != NativeMethods.WM_HOTKEY) return IntPtr.Zero;
        handled = true;
        switch ((Hotkey)wParam.ToInt32())
        {
            case Hotkey.ToggleListening: ToggleListening(); break;
            case Hotkey.LineUp: MoveLine(-1); break;
            case Hotkey.LineDown: MoveLine(+1); break;
            case Hotkey.Restart: JumpTo(0); break;
            case Hotkey.Edit: App.Current.ShowEditor(); break;
            case Hotkey.GlobalScroll: SetGlobalScroll(!GlobalScroll); break;
            case Hotkey.HideShow:
                if (IsVisible) Hide(); else Show();
                break;
        }
        return IntPtr.Zero;
    }

    /// <summary>Hide the overlay from screen sharing / recording (Zoom, Teams, OBS…).</summary>
    public bool ApplyCaptureExclusion()
    {
        if (_hwnd == IntPtr.Zero) return true;
        return NativeMethods.SetWindowDisplayAffinity(_hwnd,
            S.HideFromCapture ? NativeMethods.WDA_EXCLUDEFROMCAPTURE : NativeMethods.WDA_NONE);
    }

    public void ApplyLayout()
    {
        Width = S.Width + 28; // + ears
        Height = S.Height;
        ScriptText.FontSize = S.FontSize;
        ScriptText.LineHeight = Math.Round(S.FontSize * 1.32);
        if (S.Left is double l && S.Top is double t && IsOnScreen(l, t))
        {
            Left = l;
            Top = t;
        }
        else
        {
            Left = (SystemParameters.PrimaryScreenWidth - Width) / 2; // camera is top-center
            Top = 0;
        }
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => ScrollToCursor(animate: false));
    }

    bool IsOnScreen(double l, double t) =>
        l + Width > SystemParameters.VirtualScreenLeft + 40 &&
        l < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 40 &&
        t >= SystemParameters.VirtualScreenTop - 1 &&
        t < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 40;

    public void Shutdown()
    {
        _shuttingDown = true;
        SetGlobalScroll(false);
        if (_hwnd != IntPtr.Zero)
            foreach (var id in Enum.GetValues<Hotkey>()) NativeMethods.UnregisterHotKey(_hwnd, (int)id);
        _listener.Dispose();
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        if (!_shuttingDown) App.Current.Quit(); // closed from the taskbar / Alt+F4
    }

    // ───────────────────────────── script rendering ─────────────────────────────

    /// <summary>True when a romaji script is matched against Japanese speech.</summary>
    public bool IsRomajiMode => _tracker.IsRomaji;

    public void LoadScript(string text, bool keepPosition = false, bool restartOffline = true)
    {
        int keep = _tracker.Cursor;
        _tracker = Romaji.IsRomajiScript(text, S.Language) ? ScriptTracker.ForRomaji(text) : new ScriptTracker(text);
        if (keepPosition) _tracker.JumpTo(keep);
        if (_tracker.IsRomaji)
            SpeechLog.Write(JapaneseReading.IsAvailable
                ? "romaji script: Japanese speech is converted to romaji for matching"
                : "romaji script, but the Japanese IME isn't available to read Japanese speech — install the Japanese keyboard");
        if (_listener.SetScript(text) && restartOffline && _listener.State == ListenerState.Listening)
            _ = RestartListeningAsync(); // the offline engine needs the new script's words
        ScriptText.Inlines.Clear();
        _runs.Clear();
        for (int i = 0; i < _tracker.Words.Count; i++)
        {
            var w = _tracker.Words[i];
            for (int b = 0; b < w.BreaksBefore; b++) ScriptText.Inlines.Add(new LineBreak());
            var run = new Run(w.Text) { Tag = i };
            ScriptText.Inlines.Add(run);
            _runs.Add(run);
            if (w.Trailing.Length > 0) ScriptText.Inlines.Add(new Run(w.Trailing));
        }
        _shownCursor = -1;
        _scrollTarget = double.NaN;
        UpdateCursor(animate: false);
    }

    void UpdateCursor(bool animate = true)
    {
        int c = _tracker.Cursor;
        if (_shownCursor < 0)
        {
            for (int i = 0; i < _runs.Count; i++) StyleRun(i, c);
        }
        else
        {
            int from = Math.Min(_shownCursor, c), to = Math.Min(Math.Max(_shownCursor, c), _runs.Count - 1);
            for (int i = from; i <= to; i++) StyleRun(i, c);
        }
        _shownCursor = c;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => ScrollToCursor(animate));
    }

    void StyleRun(int i, int cursor)
    {
        var run = _runs[i];
        run.Foreground = i < cursor ? SpokenBrush : i == cursor ? CurrentBrush : UpcomingBrush;
        run.Background = i == cursor ? CurrentBackground : null;
    }

    Rect WordRect(int i) => _runs[i].ContentStart.GetCharacterRect(LogicalDirection.Forward);

    void ScrollToCursor(bool animate)
    {
        if (_runs.Count == 0 || Viewport.ActualHeight <= 0) return;
        int c = Math.Min(_tracker.Cursor, _runs.Count - 1);
        var rect = WordRect(c);
        if (rect.IsEmpty) return;

        // Keep the line being read about a third of the way down, so the previous line stays visible.
        double anchor = Math.Max(0, Viewport.ActualHeight * 0.34 - ScriptText.LineHeight / 2);
        double target = Math.Round(anchor - rect.Top);
        if (_tracker.IsFinished) target -= ScriptText.LineHeight;
        if (target == _scrollTarget) return;
        _scrollTarget = target;

        if (!animate)
        {
            ScrollTransform.BeginAnimation(TranslateTransform.YProperty, null);
            ScrollTransform.Y = target;
            return;
        }
        ScrollTransform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(target, TimeSpan.FromMilliseconds(320))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        }, HandoffBehavior.SnapshotAndReplace);
    }

    void OnViewportSizeChanged(object sender, SizeChangedEventArgs e)
    {
        FadeMask.EndPoint = new Point(0, e.NewSize.Height);
        _scrollTarget = double.NaN;
        ScrollToCursor(animate: false);
    }

    // ───────────────────────────── navigation ─────────────────────────────

    void JumpTo(int wordIndex)
    {
        _tracker.JumpTo(Math.Clamp(wordIndex, 0, _runs.Count));
        UpdateCursor();
    }

    void MoveLine(int dir)
    {
        if (_runs.Count == 0) return;
        int c = Math.Min(_tracker.Cursor, _runs.Count - 1);
        double top = WordRect(c).Top;

        if (dir > 0)
        {
            int i = c;
            while (i < _runs.Count && WordRect(i).Top <= top + 1) i++;
            JumpTo(i);
        }
        else
        {
            int start = LineStart(c);
            JumpTo(start == 0 ? 0 : LineStart(start - 1));
        }
    }

    int LineStart(int i)
    {
        double top = WordRect(i).Top;
        while (i > 0 && WordRect(i - 1).Top >= top - 1) i--;
        return i;
    }

    void OnScriptClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is Run { Tag: int i }) JumpTo(i);
    }

    void OnViewportWheel(object sender, MouseWheelEventArgs e)
    {
        Wheel(e.Delta);
        e.Handled = true;
    }

    int _wheelAccumulator;

    /// <summary>One wheel notch (120) = one line; touchpads send smaller steps that add up.</summary>
    void Wheel(int delta)
    {
        _wheelAccumulator += delta;
        while (_wheelAccumulator >= 120) { _wheelAccumulator -= 120; MoveLine(-1); }
        while (_wheelAccumulator <= -120) { _wheelAccumulator += 120; MoveLine(+1); }
    }

    // ───────────────────────────── global scroll mode ─────────────────────────────

    NativeMethods.LowLevelMouseProc? _mouseProc; // kept in a field so the GC doesn't collect the callback
    IntPtr _mouseHook;

    public bool GlobalScroll => _mouseHook != IntPtr.Zero;

    /// <summary>
    /// While on, the mouse wheel scrolls the script wherever the pointer is. The wheel is not passed
    /// on to other apps, so your slides or browser don't scroll along.
    /// </summary>
    public void SetGlobalScroll(bool on)
    {
        if (on == GlobalScroll) return;
        if (on)
        {
            _mouseProc ??= MouseHook;
            _mouseHook = NativeMethods.SetWindowsHookEx(NativeMethods.WH_MOUSE_LL, _mouseProc, NativeMethods.GetModuleHandle(null), 0);
        }
        else
        {
            NativeMethods.UnhookWindowsHookEx(_mouseHook);
            _mouseHook = IntPtr.Zero;
        }
        _wheelAccumulator = 0;
        ScrollBadge.Visibility = GlobalScroll ? Visibility.Visible : Visibility.Collapsed;
        ScrollButton.ClearValue(ForegroundProperty);
        if (GlobalScroll) ScrollButton.Foreground = new SolidColorBrush(Color.FromRgb(0x8E, 0xC5, 0xFF));
    }

    IntPtr MouseHook(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && (int)wParam == NativeMethods.WM_MOUSEWHEEL)
        {
            var info = System.Runtime.InteropServices.Marshal.PtrToStructure<NativeMethods.MSLLHOOKSTRUCT>(lParam);
            int delta = (short)(info.MouseData >> 16);
            Dispatcher.BeginInvoke(() => Wheel(delta));
            return 1; // swallow: don't scroll the window under the pointer too
        }
        return NativeMethods.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    void OnScrollModeClick(object sender, RoutedEventArgs e) => SetGlobalScroll(!GlobalScroll);

    // ───────────────────────────── speech ─────────────────────────────

    void OnHeard(string text, bool isFinal)
    {
        bool moved = _tracker.OnSpeech(text, isFinal);
        if (moved) UpdateCursor();
        if (!isFinal && !string.IsNullOrWhiteSpace(text) && DateTime.Now - _lastHypothesisLog > TimeSpan.FromSeconds(1))
        {
            _lastHypothesisLog = DateTime.Now;
            SpeechLog.Write($"hearing “{text.Trim()}”");
        }
        if (isFinal && !string.IsNullOrWhiteSpace(text))
        {
            int c = _tracker.Cursor;
            SpeechLog.Write($"heard “{text.Trim()}” → next word #{c} “{(c < _tracker.Words.Count ? _tracker.Words[c].Text : "<end>")}”");
        }
        if (!string.IsNullOrWhiteSpace(text) && _listener.State == ListenerState.Listening)
        {
            var t = text.Trim();
            StatusText.Text = "“" + (t.Length > 60 ? "…" + t[^60..] : t) + "”";
        }
    }

    void OnListenerState(ListenerState state, string message)
    {
        SpeechLog.Write($"[{state}] {message} {_listener.FallbackReason}");
        _status = message;
        StatusText.Text = message;
        StatusText.ToolTip = message;
        StatusDot.Fill = state switch
        {
            ListenerState.Listening => new SolidColorBrush(Color.FromRgb(0x3D, 0xDC, 0x84)),
            ListenerState.Starting => new SolidColorBrush(Color.FromRgb(0xF5, 0xC5, 0x42)),
            ListenerState.Error => new SolidColorBrush(Color.FromRgb(0xFF, 0x5F, 0x57)),
            _ => new SolidColorBrush(Color.FromRgb(0x77, 0x77, 0x77)),
        };
        MicButton.Content = state is ListenerState.Listening or ListenerState.Starting ? "" : "";

        if (state == ListenerState.Error)
        {
            MessageText.Text = message + "\n(click to open speech & microphone settings)";
            MessagePanel.Visibility = Visibility.Visible;
        }
        else
        {
            MessagePanel.Visibility = Visibility.Collapsed;
        }
        if (state == ListenerState.Listening && _listener.FallbackReason is { } why)
        {
            _status = $"{message}. {why}";
            StatusText.ToolTip = _status;
        }

        _tracker.EndUtterance();

        if (state == ListenerState.Listening)
        {
            _levelDevice = Microphones.Endpoint(_listener.Device);
            _levelTimer.Start();
        }
        else
        {
            _levelTimer.Stop();
            DotScale.ScaleX = DotScale.ScaleY = 1;
        }
    }

    public async void ToggleListening()
    {
        if (_listener.State is ListenerState.Listening or ListenerState.Starting)
        {
            await _listener.StopAsync();
        }
        else
        {
            await _listener.StopAsync();
            await _listener.StartAsync(S.Language, S.Microphone);
        }
    }

    public async Task RestartListeningAsync()
    {
        bool wasOn = _listener.State is ListenerState.Listening or ListenerState.Starting or ListenerState.Error;
        await _listener.StopAsync();
        if (wasOn) await _listener.StartAsync(S.Language, S.Microphone);
    }

    void OnMessageClick(object sender, MouseButtonEventArgs e)
    {
        var page = MessageText.Text.Contains("microphone", StringComparison.OrdinalIgnoreCase) && !MessageText.Text.Contains("Online speech")
            ? "ms-settings:privacy-microphone"
            : "ms-settings:privacy-speech";
        try { Process.Start(new ProcessStartInfo(page) { UseShellExecute = true }); } catch { }
    }

    // ───────────────────────────── chrome ─────────────────────────────

    void OnMouseEnter(object sender, MouseEventArgs e) => FadeToolbar(1);
    void OnMouseLeave(object sender, MouseEventArgs e) => FadeToolbar(0);

    void FadeToolbar(double to) =>
        Toolbar.BeginAnimation(OpacityProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(150)));

    void OnStatusMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            S.Left = S.Top = null;
            ApplyLayout();
            S.Save();
            return;
        }
        DragMove();
        S.Left = Left;
        S.Top = Top;
        S.Save();
    }

    void OnMicClick(object sender, RoutedEventArgs e) => ToggleListening();
    void OnRestartClick(object sender, RoutedEventArgs e) => JumpTo(0);
    void OnEditClick(object sender, RoutedEventArgs e) => App.Current.ShowEditor();
    void OnCloseClick(object sender, RoutedEventArgs e) => App.Current.Quit();
    void OnFontSmaller(object sender, RoutedEventArgs e) => ChangeFont(-2);
    void OnFontLarger(object sender, RoutedEventArgs e) => ChangeFont(+2);

    void ChangeFont(double delta)
    {
        S.FontSize = Math.Clamp(S.FontSize + delta, 12, 60);
        ApplyLayout();
        S.Save();
    }

    static Brush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
