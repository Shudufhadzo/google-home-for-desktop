using System;
using System.IO;
using System.Text.Json;

namespace DesktopShared;

/// <summary>Per-user, per-product JSON files. Keep credentials in the OS vault.</summary>
public static class LocalStore
{
    public static string DirectoryPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Shudu", typeof(LocalStore).Assembly.GetName().Name!);

    private static string Location(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name != Path.GetFileName(name) ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            !name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Expected a JSON file name.", nameof(name));
        return Path.Combine(DirectoryPath, name);
    }

    public static T Load<T>(string name, T fallback)
    {
        var path = Location(name);
        try
        {
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read,
                                             FileShare.Read | FileShare.Delete);
            return JsonSerializer.Deserialize<T>(input) ?? throw new JsonException("Empty settings.");
        }
        catch (FileNotFoundException) { return fallback; }
        catch (DirectoryNotFoundException) { return fallback; }
    }

    public static void Save<T>(string name, T value)
    {
        var path = Location(name);
        Directory.CreateDirectory(DirectoryPath);
        var temporary = Path.Combine(DirectoryPath, Path.GetRandomFileName());
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(output, value);
                output.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }
}
