using System.IO;
using System.Text.Json;

namespace Reel;

/// <summary>Favourites and star ratings.</summary>
public static class Marks
{
    // Size and date are kept so a favourite can be listed without asking the NAS about it.
    public sealed record Mark(bool Favourite, int Stars, long Size, DateTime Modified);

    static string FilePath => Path.Combine(Settings.Folder, "favourites.json");
    static readonly Dictionary<string, Mark> Entries = Load();

    static Dictionary<string, Mark> Load()
    {
        try
        {
            var saved = JsonSerializer.Deserialize<Dictionary<string, Mark>>(File.ReadAllText(FilePath));
            if (saved != null) return new(saved, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
        return new(StringComparer.OrdinalIgnoreCase);
    }

    public static IEnumerable<KeyValuePair<string, Mark>> Favourites => Entries.Where(e => e.Value.Favourite);

    public static void Apply(Item item)
    {
        var mark = Entries.GetValueOrDefault(item.Path);
        item.Favourite = mark?.Favourite ?? false;
        item.Stars = mark?.Stars ?? 0;
    }

    public static void ToggleFavourite(Item item)
    {
        Apply(item);
        Set(item, !item.Favourite, item.Stars);
    }

    public static void Rate(Item item, int stars)
    {
        Apply(item);
        Set(item, item.Favourite, stars);
    }

    /// <summary>Adds favourites and ratings from a backup; a rating already given here stays.</summary>
    public static void Merge(string json)
    {
        foreach (var (path, theirs) in JsonSerializer.Deserialize<Dictionary<string, Mark>>(json) ?? [])
            Entries[path] = Entries.TryGetValue(path, out var mine)
                ? mine with { Favourite = mine.Favourite || theirs.Favourite, Stars = mine.Stars > 0 ? mine.Stars : theirs.Stars }
                : theirs;
        Save();
    }

    static void Set(Item item, bool favourite, int stars)
    {
        item.Favourite = favourite;
        item.Stars = stars;
        if (!favourite && stars == 0) Entries.Remove(item.Path);
        else Entries[item.Path] = new Mark(favourite, stars, item.Size, item.Modified);
        Save();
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
