using System.Text.Json;

namespace Reel;

/// <summary>Where each video was left off, so it can be resumed.</summary>
public static class History
{
    public sealed record Entry(double Seconds, double Length, DateTime When = default, long Size = 0, DateTime Modified = default);

    const string FileName = "history.json";
    static readonly Dictionary<string, Entry> Entries =
        new(Store.Load<Dictionary<string, Entry>>(FileName) ?? [], StringComparer.OrdinalIgnoreCase);

    public static double Position(string path) => Entries.TryGetValue(path, out var e) ? e.Seconds : 0;

    public static double Fraction(string path) =>
        Entries.TryGetValue(path, out var e) && e.Length > 0 ? e.Seconds / e.Length : 0;

    /// <summary>Part-watched videos, latest first.</summary>
    public static IEnumerable<KeyValuePair<string, Entry>> Recent() => Entries.OrderByDescending(e => e.Value.When);

    public static void Forget(string path)
    {
        if (Entries.Remove(path)) Save();
    }

    public static void Record(Item item, double seconds, double length)
    {
        if (length <= 0) return;
        var path = item.Path;
        // Barely started or all but finished: nothing worth resuming.
        if (seconds < 10 || seconds > length * 0.95) Entries.Remove(path);
        else Entries[path] = new Entry(seconds, length, DateTime.UtcNow, item.Size, item.Modified);
        Save();
    }

    /// <summary>Adds history from a backup; where both know a video, the later viewing wins.</summary>
    public static void Merge(string json)
    {
        foreach (var (path, theirs) in JsonSerializer.Deserialize<Dictionary<string, Entry>>(json) ?? [])
            if (!Entries.TryGetValue(path, out var mine) || theirs.When > mine.When) Entries[path] = theirs;
        Save();
    }

    public static void Clear()
    {
        Entries.Clear();
        Save();
    }

    static void Save() => Store.Save(FileName, Entries);
}
