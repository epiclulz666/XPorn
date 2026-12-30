using System.IO;
using System.Text.Json;

namespace Reel;

/// <summary>Every video in the library, remembered between runs so search and the home screen are instant.</summary>
public sealed class LibraryIndex
{
    public sealed record Entry(string Path, long Size, DateTime Modified, DateTime Added);
    sealed record Saved(string? Root, List<Entry> Videos, List<string>? Roots = null);

    static string FilePath => System.IO.Path.Combine(Settings.Folder, "index.json");

    public List<string> Roots { get; private set; } = [];

    public bool Covers(string path) => Roots.Any(r => Paths.IsInside(path, r));

    /// <summary>Whether this folder has been scanned before.</summary>
    public bool Knows(string root) => Roots.Any(r => Paths.IsSame(r, root) || Paths.IsInside(root, r));

    /// <summary>The path below its library folder, which is what search looks through.</summary>
    public string? Below(string path) =>
        Roots.FirstOrDefault(r => Paths.IsInside(path, r)) is { } root ? path[root.TrimEnd('\\', '/').Length..] : null;
    public List<Item> Items { get; private set; } = [];

    // One Item per video for the life of the app, so thumbnails already loaded stay loaded.
    Dictionary<string, Item> _byPath = new(StringComparer.OrdinalIgnoreCase);

    public Item? Find(string path) => _byPath.GetValueOrDefault(path);

    public static LibraryIndex Load()
    {
        var index = new LibraryIndex();
        try
        {
            if (JsonSerializer.Deserialize<Saved>(File.ReadAllText(FilePath)) is { } saved)
                index.Use(saved.Roots ?? [saved.Root ?? ""], saved.Videos.Select(e => ToItem(e.Path, e.Size, e.Modified, e.Added)).ToList());
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
        return index;
    }

    public static Item ToItem(string path, long size, DateTime modified, DateTime added) => new()
    {
        Path = path,
        Name = System.IO.Path.GetFileNameWithoutExtension(path),
        Size = size,
        Modified = modified,
        Added = added
    };

    /// <summary>
    /// Walks the library again. A folder that can't be reached keeps what was known about it.
    /// Folders in <paramref name="skip"/> aren't read and keep what was known too.
    /// Returns the folders that couldn't be reached.
    /// </summary>
    public async Task<List<string>> Scan(IReadOnlyList<string> roots, IProgress<int> found, CancellationToken token,
        IReadOnlyCollection<string>? skip = null)
    {
        var failed = new List<string>();
        var scanned = await Task.Run(() =>
        {
            var results = new Dictionary<string, List<Item>>();
            int count = 0;
            foreach (var root in roots)
            {
                if (skip?.Contains(root) == true) continue;
                try
                {
                    Library.List(root); // throws if the folder is unreachable
                    var list = new List<Item>();
                    foreach (var video in Library.Walk(root, token))
                    {
                        list.Add(video);
                        if (++count % 25 == 0) found.Report(count);
                    }
                    Library.List(root); // dropping half way would otherwise look like deleted files
                    results[root] = list;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { failed.Add(root); }
            }
            return results;
        }, token);
        token.ThrowIfCancellationRequested();

        var items = new List<Item>();
        var covered = new List<string>();
        var now = DateTime.UtcNow;
        foreach (var root in roots)
        {
            bool known = Knows(root);
            if (!scanned.TryGetValue(root, out var videos))
            {
                if (!known) continue;
                items.AddRange(Items.Where(v => Paths.IsInside(v.Path, root)));
            }
            else
            {
                // The first scan of a folder has no idea when files arrived, so it goes by their dates.
                items.AddRange(videos.Select(v =>
                {
                    var old = Find(v.Path);
                    if (old != null && old.Size == v.Size && old.Modified == v.Modified) return old;
                    return ToItem(v.Path, v.Size, v.Modified, old?.Added ?? (known ? now : v.Modified));
                }));
            }
            covered.Add(root);
        }
        Use(covered, items);
        Save();
        return failed;
    }

    void Use(List<string> roots, List<Item> items)
    {
        Roots = roots.Where(r => r.Length > 0).ToList();
        Items = items;
        _byPath = new(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items) _byPath[item.Path] = item;
    }

    void Save()
    {
        try
        {
            Directory.CreateDirectory(Settings.Folder);
            var saved = new Saved(null, Items.Select(i => new Entry(i.Path, i.Size, i.Modified, i.Added)).ToList(), Roots);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(saved));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
