using System.Windows;

namespace Teleprompt;

public partial class App : Application
{
    public Settings Settings { get; private set; } = new();
    OverlayWindow? _overlay;
    EditorWindow? _editor;

    public static new App Current => (App)Application.Current;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Settings = Settings.Load();
        _overlay = new OverlayWindow();
        _overlay.Show();
    }

    public OverlayWindow Overlay => _overlay!;

    public void ShowEditor()
    {
        if (_editor is null)
        {
            _editor = new EditorWindow();
            _editor.Closed += (_, _) => _editor = null;
            _editor.Show();
        }
        if (_editor.WindowState == WindowState.Minimized) _editor.WindowState = WindowState.Normal;
        _editor.Activate();
    }

    public void Quit()
    {
        Settings.Save();
        _editor?.Close();
        _overlay?.Shutdown();
        Shutdown();
    }
}
