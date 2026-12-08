using System.IO;

namespace Teleprompt;

/// <summary>
/// What the recognizer heard and where the tracker went, for diagnosing tracking problems.
/// Starts fresh every launch: %APPDATA%\Teleprompt\speech-log.txt
/// </summary>
static class SpeechLog
{
    public static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Teleprompt", "speech-log.txt");

    static bool _started;
    static readonly object Lock = new();

    public static void Write(string line)
    {
        lock (Lock) try
        {
            if (!_started)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                File.WriteAllText(FilePath, "");
                _started = true;
            }
            if (new FileInfo(FilePath).Length > 1_000_000) return;
            File.AppendAllText(FilePath, $"{DateTime.Now:HH:mm:ss.f}  {line}{Environment.NewLine}");
        }
        catch { /* logging must never break the app */ }
    }
}
