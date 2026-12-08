using System.IO;
using System.Text.Json;

namespace Teleprompt;

public sealed class Settings
{
    public string Script { get; set; } = DefaultScript;
    public double FontSize { get; set; } = 24;
    public double Width { get; set; } = 620;
    public double Height { get; set; } = 150;
    public bool HideFromCapture { get; set; } = true;
    public string? Language { get; set; }
    /// <summary>Microphone name; null = Windows default mic.</summary>
    public string? Microphone { get; set; }
    /// <summary>Null = centered at the top of the primary screen (under the webcam).</summary>
    public double? Left { get; set; }
    public double? Top { get; set; }

    static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Teleprompt");
    static string FilePath => Path.Combine(Dir, "settings.json");
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
        }
        catch { /* corrupt settings: start fresh */ }
        return new Settings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
        }
        catch { /* non-fatal */ }
    }

    public const string DefaultScript =
        """
        Welcome to Teleprompt. This little notch sits right below your camera, so your eyes stay close to the lens while you read.

        Just start talking. As you read these words out loud, the script follows your voice and scrolls by itself. If you skip a few words or ad-lib a little, it will catch up as soon as you get back on track.

        Click any word to jump there. Use Control Alt Space to pause listening, and Control Alt Up or Down to move by a line.

        Press the pencil button, or Control Alt E, to paste in your own script.
        """;
}
