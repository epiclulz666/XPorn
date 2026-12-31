using System.IO;

namespace Reel;

/// <summary>Every video in the library, remembered between runs so search and the home screen are instant.</summary>
public sealed class LibraryIndex
{
    public sealed record Entry(string Path, long Size, DateTime Modified, DateTime Added);
    sealed record Saved(string? Root, List<Entry> Videos, List<string>? Roots = null, Dictionary<string, DateTime>? Scanned = null);

    const string FileName = "index.json";

    Dictionary<string, DateTime> _scanned = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether it is a day or more since this folder was read in full.</summary>
    public bool Due(string root) => !_scanned.TryGetValue(root, out var when) || DateTime.UtcNow - when > TimeSpan.FromDays(1);

    public List<string> Roots { get; private set; } = [];

    public bool Covers(string path) => Roots.Any(r => Paths.IsInside(path, r));

    /// <summary>Whether this folder has been scanned before.</summary>
    public bool Knows(string root) => Roots.Any(r => Paths.IsSame(r, root) || Paths.IsInside(root, r));

    /// <summary>The path below its library folder, which is what search looks through. Empty outside the library.</summary>
    public ReadOnlySpan<char> Below(string path)
    {
        foreach (var root in Roots)
            if (Paths.IsInside(path, root)) return path.AsSpan(root.TrimEnd('\\', '/').Length);
        return default;
    }

    public List<Item> Items { get; private set; } = [];

    List<Item>? _byName;

    /// <summary>The videos in name order, sorted once, so a search needn't sort the whole library again.</summary>
    public IReadOnlyList<Item> ByName => _byName ??= Items.OrderBy(i => i.Name, Library.Natural).ToList();

    // One Item per video for the life of the app, so what is loaded for it stays with it.
    Dictionary<string, Item> _byPath = new(StringComparer.OrdinalIgnoreCase);

    public Item? Find(string path) => _byPath.GetValueOrDefault(path);

    public static LibraryIndex Load()
    {
        var index = new LibraryIndex();
        if (Store.Load<Saved>(FileName) is not { Videos: { } videos } saved) return index;

        index.Use(saved.Roots ?? [saved.Root ?? ""], videos.Select(e => ToItem(e.Path, e.Size, e.Modified, e.Added)).ToList());
        // An index from an older version goes by when it was written.
        var written = File.GetLastWriteTimeUtc(Store.PathOf(FileName));
        foreach (var root in index.Roots) index._scanned[root] = saved.Scanned?.GetValueOrDefault(root, written) ?? written;
        return index;
    }

    public static Item ToItem(string path, long size, DateTime modified, DateTime added) => new()
    {
        Path = path,
        Name = Path.GetFileNameWithoutExtension(path),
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
            var results = new Dictionary<string, (List<Item> Videos, List<string> Unread)>();
            int before = 0;
            foreach (var root in roots)
            {
                if (skip?.Contains(root) == true) continue;
                try
                {
                    Library.List(root); // throws if the folder is unreachable
                    var unread = new List<string>();
                    int start = before;
                    var videos = Library.Walk(root, token, count => found.Report(start + count), unread);
                    Library.List(root); // dropping half way would otherwise look like deleted files
                    results[root] = (videos, unread);
                    before += videos.Count;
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
            if (!scanned.TryGetValue(root, out var result))
            {
                if (!known) continue;
                items.AddRange(Items.Where(v => Paths.IsInside(v.Path, root)));
            }
            else
            {
                // The first scan of a folder has no idea when files arrived, so it goes by their dates.
                items.AddRange(result.Videos.Select(v =>
                {
                    var old = Find(v.Path);
                    if (old != null && old.Size == v.Size && old.Modified == v.Modified) return old;
                    return ToItem(v.Path, v.Size, v.Modified, old?.Added ?? (known ? now : v.Modified));
                }));
                // A subfolder that wouldn't answer hasn't been emptied: keep what was known to be there.
                if (result.Unread.Count > 0)
                    items.AddRange(Items.Where(v => result.Unread.Any(folder => Paths.IsInside(v.Path, folder))));
            }
            covered.Add(root);
        }
        foreach (var root in scanned.Keys) _scanned[root] = now;
        Use(covered, items);
        Save();
        return failed;
    }

    /// <summary>
    /// Takes in a folder that has just been listed: new videos are added, and those from files or
    /// folders that have gone are dropped. Returns the new ones.
    /// </summary>
    public List<Item> Update(string folder, IReadOnlyList<Item> listing)
    {
        if (!Knows(folder)) return [];
        var subfolders = listing.Where(i => i.IsFolder).Select(i => i.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int length = folder.TrimEnd('\\', '/').Length;

        var items = Items.Where(v =>
        {
            if (!Paths.IsInside(v.Path, folder)) return true;
            var rest = v.Path[length..].TrimStart('\\', '/');
            int cut = rest.IndexOfAny(['\\', '/']);
            return cut >= 0 && subfolders.Contains(rest[..cut]); // videos directly here come from the listing
        }).ToList();

        var added = new List<Item>();
        bool changed = false;
        foreach (var video in listing.Where(i => !i.IsFolder))
        {
            var old = Find(video.Path);
            if (old != null && old.Size == video.Size && old.Modified == video.Modified) { items.Add(old); continue; }
            var item = ToItem(video.Path, video.Size, video.Modified, old?.Added ?? DateTime.UtcNow);
            items.Add(item);
            added.Add(item);
            changed = true;
        }
        if (!changed && items.Count == Items.Count) return [];

        Use(Roots, items);
        Save();
        return added;
    }

    void Use(List<string> roots, List<Item> items)
    {
        Roots = roots.Where(r => r.Length > 0).ToList();
        Items = items;
        _byName = null;
        _byPath = new(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items) _byPath[item.Path] = item;
    }

    Task _writing = Task.CompletedTask;

    // A big library takes a moment to write, so that happens off the screen's thread. What is to
    // be written is copied first, and writes happen in the order they were asked for.
    void Save()
    {
        var saved = new Saved(null, Items.Select(i => new Entry(i.Path, i.Size, i.Modified, i.Added)).ToList(),
            [.. Roots], new(_scanned, StringComparer.OrdinalIgnoreCase));
        _writing = _writing.ContinueWith(_ => Store.Save(FileName, saved), TaskScheduler.Default);
    }

    /// <summary>Waits for anything still being written. Call before the app closes.</summary>
    public void Flush() => _writing.Wait();
}
