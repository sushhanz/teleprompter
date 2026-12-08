using System.IO;
using System.IO.Compression;
using System.Net.Http;

namespace Teleprompt;

/// <summary>
/// Offline speech models (Vosk "small" models, ~30–80 MB each), downloaded once per language to
/// %LOCALAPPDATA%\Teleprompt\models.
/// </summary>
public static class VoskModels
{
    public sealed record Info(string Code, string Name, string Folder, int SizeMb);

    public static readonly IReadOnlyList<Info> All =
    [
        new("en", "English", "vosk-model-small-en-us-0.15", 40),
        new("ja", "Japanese", "vosk-model-small-ja-0.22", 48),
        new("zh", "Chinese", "vosk-model-small-cn-0.22", 42),
        new("ko", "Korean", "vosk-model-small-ko-0.22", 83),
        new("de", "German", "vosk-model-small-de-0.15", 44),
        new("fr", "French", "vosk-model-small-fr-0.22", 40),
        new("es", "Spanish", "vosk-model-small-es-0.42", 38),
        new("it", "Italian", "vosk-model-small-it-0.22", 47),
        new("nl", "Dutch", "vosk-model-small-nl-0.22", 39),
        new("pt", "Portuguese", "vosk-model-small-pt-0.3", 31),
    ];

    public static string Root => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Teleprompt", "models");

    /// <summary>Model for a saved language setting ("en-US", "ja", null = Windows display language).</summary>
    public static Info For(string? language)
    {
        string code = (string.IsNullOrEmpty(language) ? System.Globalization.CultureInfo.CurrentUICulture.Name : language)
            .Split('-')[0].ToLowerInvariant();
        return All.FirstOrDefault(m => m.Code == code) ?? All[0];
    }

    public static string PathOf(Info model) => Path.Combine(Root, model.Folder);

    public static bool IsDownloaded(Info model) => Directory.Exists(Path.Combine(PathOf(model), "am"));

    /// <summary>Downloads and unpacks a model. Reports progress 0..1.</summary>
    public static async Task DownloadAsync(Info model, IProgress<double> progress, CancellationToken ct = default)
    {
        Directory.CreateDirectory(Root);
        string zip = Path.Combine(Root, model.Folder + ".zip.part");
        using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) })
        using (var response = await http.GetAsync($"https://alphacephei.com/vosk/models/{model.Folder}.zip",
                   HttpCompletionOption.ResponseHeadersRead, ct))
        {
            response.EnsureSuccessStatusCode();
            long total = response.Content.Headers.ContentLength ?? model.SizeMb * 1024L * 1024;
            await using var input = await response.Content.ReadAsStreamAsync(ct);
            await using var output = File.Create(zip);
            var buffer = new byte[81920];
            long done = 0;
            int n;
            while ((n = await input.ReadAsync(buffer, ct)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, n), ct);
                done += n;
                progress.Report(Math.Min(1, (double)done / total));
            }
        }
        // The zip contains the model folder itself.
        string staging = Path.Combine(Root, model.Folder + ".unpacking");
        if (Directory.Exists(staging)) Directory.Delete(staging, true);
        await Task.Run(() => ZipFile.ExtractToDirectory(zip, staging), ct);
        string unpacked = Directory.Exists(Path.Combine(staging, model.Folder)) ? Path.Combine(staging, model.Folder) : staging;
        if (Directory.Exists(PathOf(model))) Directory.Delete(PathOf(model), true);
        Directory.Move(unpacked, PathOf(model));
        if (Directory.Exists(staging)) Directory.Delete(staging, true);
        File.Delete(zip);
    }
}
