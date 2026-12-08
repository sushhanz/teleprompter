using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Teleprompt;

public partial class EditorWindow : Window
{
    sealed record LanguageItem(string? Tag, string Name);
    sealed record MicItem(string? Name, int Index, string Label)
    {
        public override string ToString() => Label;
    }

    readonly DispatcherTimer _statusTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly DispatcherTimer _meterTimer = new() { Interval = TimeSpan.FromMilliseconds(60) };
    NAudio.CoreAudioApi.MMDevice? _meterDevice;
    double _peak;
    bool _loading = true;
    string _appliedScript;

    static Settings S => App.Current.Settings;
    static OverlayWindow Overlay => App.Current.Overlay;

    public EditorWindow()
    {
        InitializeComponent();

        ScriptBox.Text = _appliedScript = S.Script;
        FontSlider.Value = S.FontSize;
        WidthSlider.Value = S.Width;
        HeightSlider.Value = S.Height;
        HideFromCaptureBox.IsChecked = S.HideFromCapture;

        var langs = new List<LanguageItem> { new(null, "System default") };
        langs.AddRange(SpeechListener.DictationLanguages().Select(l => new LanguageItem(l.Tag, l.Name)));
        LanguageBox.ItemsSource = langs;
        LanguageBox.SelectedItem = langs.FirstOrDefault(l => l.Tag == S.Language) ?? langs[0];

        LoadMicrophones();
        _meterTimer.Tick += OnMeterTick;
        _meterTimer.Start();

        _statusTimer.Tick += (_, _) => UpdateStatus();
        _statusTimer.Start();
        UpdateStatus();

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control) { ApplyScript(); e.Handled = true; }
        };
        _loading = false;
    }

    void UpdateStatus() =>
        StatusRun.Text = $"Speech: {Overlay.ListenerStatus}" +
            (Overlay.IsRomajiMode ? " · Romaji script: Japanese speech is converted to romaji to follow it." : "");

    void ApplyScript()
    {
        S.Script = _appliedScript = ScriptBox.Text;
        S.Save();
        Overlay.LoadScript(S.Script);
    }

    void OnApplyClick(object sender, RoutedEventArgs e) => ApplyScript();

    void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosed(EventArgs e)
    {
        _statusTimer.Stop();
        StopMeter();
        if (ScriptBox.Text != _appliedScript) ApplyScript();
        S.Save();
        base.OnClosed(e);
    }

    void OnOpenFile(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "Text files (*.txt;*.md)|*.txt;*.md|All files (*.*)|*.*" };
        if (dlg.ShowDialog(this) == true)
        {
            ScriptBox.Text = File.ReadAllText(dlg.FileName);
            ApplyScript();
        }
    }

    void OnLayoutSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading) return;
        S.FontSize = FontSlider.Value;
        S.Width = WidthSlider.Value;
        S.Height = HeightSlider.Value;
        Overlay.ApplyLayout();
    }

    void LoadMicrophones()
    {
        bool wasLoading = _loading;
        _loading = true;
        var items = new List<MicItem> { new(null, -1, "Windows default microphone") };
        try { items.AddRange(Microphones.List().Select(m => new MicItem(m.Name, m.Index, m.Name))); } catch { }
        if (S.Microphone is { } saved && items.All(i => i.Name != saved))
            items.Add(new MicItem(saved, -2, saved + " (not connected)"));
        MicBox.ItemsSource = items;
        MicBox.DisplayMemberPath = nameof(MicItem.Label);
        MicBox.SelectedItem = items.FirstOrDefault(i => i.Name == S.Microphone) ?? items[0];
        _loading = wasLoading;
        UpdateMicUi();
    }

    void OnMicDropDownOpened(object? sender, EventArgs e)
    {
        // Pick up mics plugged in since the editor opened (only rebuild the list if it changed).
        var current = (MicBox.ItemsSource as List<MicItem>)?.Where(i => i.Index >= 0).Select(i => i.Name) ?? [];
        List<string> fresh;
        try { fresh = Microphones.List().Select(m => m.Name).ToList(); } catch { return; }
        if (current.SequenceEqual(fresh)) return;
        var selected = (MicBox.SelectedItem as MicItem)?.Name;
        LoadMicrophones();
        _meterTimer.Tick += OnMeterTick;
        _meterTimer.Start();
        if (MicBox.ItemsSource is List<MicItem> items)
            MicBox.SelectedItem = items.FirstOrDefault(i => i.Name == selected) ?? items[0];
    }

    async void OnMicChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || MicBox.SelectedItem is not MicItem item || item.Name == S.Microphone) return;
        S.Microphone = item.Name;
        S.Save();
        UpdateMicUi();
        await Overlay.RestartListeningAsync();
    }

    void UpdateMicUi()
    {
        var item = MicBox.SelectedItem as MicItem;
        _meterDevice = item?.Index < -1 ? null : Microphones.Endpoint(item?.Name);
        MicLevel.Value = 0;
    }

    void OnMeterTick(object? sender, EventArgs e)
    {
        double level = Microphones.Level(_meterDevice);
        _peak = Math.Max(level, _peak * 0.8); // fast attack, smooth release
        MicLevel.Value = Math.Min(1, Math.Sqrt(_peak));
    }

    void StopMeter() => _meterTimer.Stop();

    async void OnLanguageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || LanguageBox.SelectedItem is not LanguageItem item) return;
        S.Language = item.Tag;
        S.Save();
        Overlay.LoadScript(S.Script, keepPosition: true, restartOffline: false); // romaji matching depends on the language
        await Overlay.RestartListeningAsync();
    }

    void OnHideFromCaptureChanged(object sender, RoutedEventArgs e)
    {
        S.HideFromCapture = HideFromCaptureBox.IsChecked == true;
        S.Save();
        if (!Overlay.ApplyCaptureExclusion())
            MessageBox.Show(this, "Windows refused to change the capture setting for the overlay.", "Teleprompt");
    }
}
