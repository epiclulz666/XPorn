using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;

namespace Reel;

public sealed class Item : INotifyPropertyChanged
{
    public required string Path { get; init; }
    public required string Name { get; init; }
    public bool IsFolder { get; init; }
    public long Size { get; init; }
    public DateTime Modified { get; init; }

    BitmapSource? _thumb;
    string _duration = "";

    public BitmapSource? Thumb
    {
        get => _thumb;
        set { _thumb = value; Raise(nameof(Thumb)); }
    }

    public string Duration
    {
        get => _duration;
        set { _duration = value; Raise(nameof(Duration)); }
    }

    double _progress;

    /// <summary>How far through the video was left off, 0 to 1.</summary>
    public double Progress
    {
        get => _progress;
        set { _progress = value; Raise(nameof(Progress)); }
    }

    /// <summary>When the library first saw this file.</summary>
    public DateTime Added { get; init; }

    bool _favourite;
    int _stars;

    public bool Favourite
    {
        get => _favourite;
        set { _favourite = value; Raise(nameof(Favourite)); Raise(nameof(Badge)); }
    }

    public int Stars
    {
        get => _stars;
        set { _stars = value; Raise(nameof(Stars)); Raise(nameof(Badge)); }
    }

    /// <summary>The heart and stars shown on a card.</summary>
    public string Badge => ((Favourite ? "♥ " : "") + new string('★', Stars)).Trim();

    BitmapSource? _preview;

    /// <summary>The frame showing while the mouse rests on the card.</summary>
    public BitmapSource? Preview
    {
        get => _preview;
        set { _preview = value; Raise(nameof(Preview)); }
    }
    double _resumeAt;

    /// <summary>Seconds in to where it was left off, or 0.</summary>
    public double ResumeAt
    {
        get => _resumeAt;
        set { _resumeAt = value; Raise(nameof(ResumeAt)); Raise(nameof(Detail)); }
    }

    static string Clock(double seconds) => TimeSpan.FromSeconds(seconds).ToString(seconds >= 3600 ? @"h\:mm\:ss" : @"m\:ss");
    public string Glyph => IsFolder ? "\uE8B7" : "\uE714";

    public string Detail => IsFolder ? "Folder" : ResumeAt > 0 ? $"{SizeText} · left off at {Clock(ResumeAt)}" : SizeText;

    public string SizeText => Size >= 1L << 30 ? $"{Size / (double)(1L << 30):0.0} GB" : $"{Size / (double)(1L << 20):0} MB";

    public event PropertyChangedEventHandler? PropertyChanged;
    void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public static class Library
{
    static readonly HashSet<string> VideoTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".avi", ".wmv", ".mov", ".m4v", ".mpg", ".mpeg", ".flv",
        ".webm", ".ts", ".m2ts", ".mts", ".vob", ".3gp", ".ogv", ".divx", ".asf", ".rm", ".rmvb"
    };

    // Synology's own housekeeping folders.
    static readonly HashSet<string> Ignored = new(StringComparer.OrdinalIgnoreCase) { "@eaDir", "#recycle", "#snapshot" };

    // Preview clips: "sample" as a word of its own in the name. The size limit keeps a full-length
    // video that happens to use the word from disappearing.
    const long SampleLimit = 300L << 20;
    static readonly Regex SampleName = new(@"(?<![a-z])sample(?![a-z])", RegexOptions.IgnoreCase);

    static bool IsSample(string name, long size) => size < SampleLimit && SampleName.IsMatch(name);

    static bool IsSampleFolder(string name) =>
        name.Equals("sample", StringComparison.OrdinalIgnoreCase) || name.Equals("samples", StringComparison.OrdinalIgnoreCase);

    static readonly EnumerationOptions Options = new()
    {
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.Hidden | FileAttributes.System
    };

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    static extern int StrCmpLogicalW(string a, string b);

    public static readonly Comparer<string> Natural = Comparer<string>.Create(StrCmpLogicalW);

    /// <summary>Folders and videos directly inside a folder. A bare \\server lists its shares.</summary>
    public static List<Item> List(string path)
    {
        if (Paths.IsRemote(path)) return ListRemote(path);
        if (Network.IsServerOnly(path))
            return Network.Shares(path)
                .Select(s => new Item { Path = System.IO.Path.Combine(path.TrimEnd('\\'), s), Name = s, IsFolder = true })
                .ToList();

        var dir = new DirectoryInfo(path);
        // Touch the folder first so access errors surface instead of being ignored.
        using (var probe = Directory.EnumerateFileSystemEntries(path).GetEnumerator()) probe.MoveNext();

        var items = new List<Item>();
        foreach (var info in dir.EnumerateFileSystemInfos("*", Options))
        {
            if (info is DirectoryInfo d)
            {
                if (!Ignored.Contains(d.Name) && !IsSampleFolder(d.Name))
                    items.Add(new Item { Path = d.FullName, Name = d.Name, IsFolder = true, Modified = d.LastWriteTimeUtc });
            }
            else if (info is FileInfo f && VideoTypes.Contains(f.Extension) && !IsSample(f.Name, f.Length))
            {
                items.Add(ToItem(f));
            }
        }
        return items;
    }

    static List<Item> ListRemote(string path) => Ftp.List(path)
        .Where(e => e.IsFolder
            ? !Ignored.Contains(e.Name) && !IsSampleFolder(e.Name)
            : VideoTypes.Contains(System.IO.Path.GetExtension(e.Name)) && !IsSample(e.Name, e.Size))
        .Select(e => new Item
        {
            Path = Paths.Combine(path, e.Name),
            Name = e.IsFolder ? e.Name : System.IO.Path.GetFileNameWithoutExtension(e.Name),
            IsFolder = e.IsFolder,
            Size = e.IsFolder ? 0 : e.Size,
            Modified = e.Modified
        })
        .ToList();

    static Item ToItem(FileInfo f) => new()
    {
        Path = f.FullName,
        Name = System.IO.Path.GetFileNameWithoutExtension(f.Name),
        Size = f.Length,
        Modified = f.LastWriteTimeUtc
    };

    /// <summary>Every video under a folder, walking subfolders.</summary>
    public static IEnumerable<Item> Walk(string root, CancellationToken token)
    {
        var pending = new Queue<string>();
        pending.Enqueue(root);
        while (pending.Count > 0)
        {
            token.ThrowIfCancellationRequested();
            List<Item> items;
            try { items = List(pending.Dequeue()); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }

            foreach (var item in items)
            {
                if (item.IsFolder) pending.Enqueue(item.Path);
                else yield return item;
            }
        }
    }

    /// <summary>The video whose frame represents a folder: its first one, or one from a subfolder.</summary>
    public static Item? Cover(string folder, int depth = 2)
    {
        try
        {
            var items = List(folder);
            var video = items.Where(i => !i.IsFolder).OrderBy(i => i.Name, Natural).FirstOrDefault();
            if (video != null || depth == 0) return video;

            return items.Where(i => i.IsFolder).OrderBy(i => i.Name, Natural).Take(5)
                .Select(sub => Cover(sub.Path, depth - 1)).FirstOrDefault(found => found != null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}

public sealed class Settings
{
    public string Root { get; set; } = "";
    public double CardWidth { get; set; } = 260;
    public int Sort { get; set; }
    public int Volume { get; set; } = 80;
    public bool Wallpaper { get; set; } = true;
    public bool Dark { get; set; }
    /// <summary>"Blue", "Dark" or "Classic"; empty in settings saved before there were three.</summary>
    public string Theme { get; set; } = "";
    /// <summary>The folder that search, the home screen and shuffle cover.</summary>
    public string Library { get; set; } = "";

    public string PinHash { get; set; } = "";
    public string PinSalt { get; set; } = "";
    public static readonly string Folder = FindFolder();

    // The app used to be called Reel: carry its thumbnails, settings and history over.
    static string FindFolder()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string folder = Path.Combine(local, "XPorn"), old = Path.Combine(local, "Reel");
        try
        {
            if (!Directory.Exists(folder) && Directory.Exists(old)) Directory.Move(old, folder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return old; }
        return folder;
    }

    static string FilePath => Path.Combine(Folder, "settings.json");

    public static Settings Load()
    {
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
