using System.IO;
using System.Text.Json;

namespace AR_DL.Models;

public sealed class BrowserBookmark
{
    public string Title { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
}

public static class BookmarkStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AR_DL",
        "bookmarks.json");

    public static List<BrowserBookmark> Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var loaded = JsonSerializer.Deserialize<List<BrowserBookmark>>(File.ReadAllText(FilePath), JsonOptions);
                if (loaded is { Count: > 0 })
                    return loaded;
            }
        }
        catch { }

        var defaults = new List<BrowserBookmark>
        {
            new() { Title = "Google", Url = "https://www.google.com" },
            new() { Title = "GitHub", Url = "https://github.com" },
            new() { Title = "Soft98", Url = "https://soft98.ir" },
            new() { Title = "Downloadha", Url = "https://www.downloadha.com" },
            new() { Title = "YasDL", Url = "https://www.yasdl.com" },
            new() { Title = "Internet Archive", Url = "https://archive.org" }
        };
        Save(defaults);
        return defaults;
    }

    public static void Save(IEnumerable<BrowserBookmark> bookmarks)
    {
        try
        {
            var dir = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrWhiteSpace(dir))
                Directory.CreateDirectory(dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(bookmarks.ToList(), JsonOptions));
        }
        catch { }
    }
}
