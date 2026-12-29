using System.IO;
using System.Text.Json;

namespace Reel;

/// <summary>Spots marked inside videos, in seconds.</summary>
public static class Bookmarks
{
    static string FilePath => Path.Combine(Settings.Folder, "bookmarks.json");
    static readonly Dictionary<string, List<double>> Entries = Load();

    static Dictionary<string, List<double>> Load()
    {
        try
        {
            var saved = JsonSerializer.Deserialize<Dictionary<string, List<double>>>(File.ReadAllText(FilePath));
            if (saved != null) return new(saved, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
        return new(StringComparer.OrdinalIgnoreCase);
    }

    public static IEnumerable<KeyValuePair<string, List<double>>> All => Entries;

    public static IReadOnlyList<double> Get(string path) => Entries.TryGetValue(path, out var list) ? list : [];

    /// <summary>Name of the cached picture for a bookmark.</summary>
    public static string Picture(double seconds) => $"b{(long)(seconds * 10)}";

    /// <summary>False if there is already one within a couple of seconds.</summary>
    public static bool Add(string path, double seconds)
    {
        if (!Entries.TryGetValue(path, out var list)) Entries[path] = list = [];
        if (list.Any(s => Math.Abs(s - seconds) < 2)) return false;
        list.Add(seconds);
        list.Sort();
        Save();
        return true;
    }

    public static void Remove(string path, double seconds)
    {
        if (!Entries.TryGetValue(path, out var list)) return;
        list.Remove(seconds);
        if (list.Count == 0) Entries.Remove(path);
        Save();
    }

    public static void Merge(string json)
    {
        foreach (var (path, spots) in JsonSerializer.Deserialize<Dictionary<string, List<double>>>(json) ?? [])
            foreach (var spot in spots) Add(path, spot);
    }

    static void Save()
    {
        try
        {
            Directory.CreateDirectory(Settings.Folder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(Entries));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
