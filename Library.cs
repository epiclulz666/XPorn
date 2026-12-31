using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Reel;

/// <summary>Reads folders of videos, on a disk, an SMB share or an FTPS server.</summary>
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
    static readonly Regex SampleName = new(@"(?<![a-z])sample(?![a-z])", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    static bool IsSample(string name, long size) => size < SampleLimit && SampleName.IsMatch(name);

    static bool IsSampleFolder(string name) =>
        name.Equals("sample", StringComparison.OrdinalIgnoreCase) || name.Equals("samples", StringComparison.OrdinalIgnoreCase);

    static bool WantedFolder(string name) => !Ignored.Contains(name) && !IsSampleFolder(name);

    static bool WantedFile(string name, long size) =>
        VideoTypes.Contains(Path.GetExtension(name)) && !IsSample(name, size);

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
                .Select(s => new Item { Path = Path.Combine(path.TrimEnd('\\'), s), Name = s, IsFolder = true })
                .ToList();

        var dir = new DirectoryInfo(path);
        // Touch the folder first so access errors surface instead of being ignored.
        using (var probe = Directory.EnumerateFileSystemEntries(path).GetEnumerator()) probe.MoveNext();

        var items = new List<Item>();
        foreach (var info in dir.EnumerateFileSystemInfos("*", Options))
        {
            if (info is DirectoryInfo d)
            {
                if (WantedFolder(d.Name))
                    items.Add(new Item { Path = d.FullName, Name = d.Name, IsFolder = true, Modified = d.LastWriteTimeUtc });
            }
            else if (info is FileInfo f && WantedFile(f.Name, f.Length))
            {
                items.Add(new Item
                {
                    Path = f.FullName,
                    Name = Path.GetFileNameWithoutExtension(f.Name),
                    Size = f.Length,
                    Modified = f.LastWriteTimeUtc
                });
            }
        }
        return items;
    }

    static List<Item> ListRemote(string path) => Ftp.List(path)
        .Where(e => e.IsFolder ? WantedFolder(e.Name) : WantedFile(e.Name, e.Size))
        .Select(e => new Item
        {
            Path = Paths.Combine(path, e.Name),
            Name = e.IsFolder ? e.Name : Path.GetFileNameWithoutExtension(e.Name),
            IsFolder = e.IsFolder,
            Size = e.IsFolder ? 0 : e.Size,
            Modified = e.Modified
        })
        .ToList();

    // How many folders are read at once. Over FTPS each takes a connection, and some are
    // left over for playing and browsing.
    const int ReadersRemote = 6, ReadersShare = 8;

    /// <summary>
    /// Every video under a folder, walking subfolders, in path order. Several folders are read at once,
    /// as most of the time goes on waiting for the NAS to answer. A folder that fails to answer is
    /// tried a second time, and if it still fails it goes in <paramref name="unread"/>.
    /// </summary>
    public static List<Item> Walk(string root, CancellationToken token, Action<int>? found = null, List<string>? unread = null)
    {
        var videos = new List<Item>();
        var level = new List<string> { root };
        var options = new ParallelOptions
        {
            MaxDegreeOfParallelism = Paths.IsRemote(root) ? ReadersRemote : ReadersShare,
            CancellationToken = token
        };

        // Every FTPS request is already tried twice, so only shares get a second go from here.
        int attempts = Paths.IsRemote(root) ? 1 : 2;
        for (int attempt = 0; attempt < attempts && level.Count > 0; attempt++)
        {
            var missed = new List<string>();
            while (level.Count > 0)
            {
                var below = new List<string>();
                Parallel.ForEach(Partitioner.Create(level, EnumerablePartitionerOptions.NoBuffering), options, folder =>
                {
                    List<Item> items;
                    try { items = List(folder); }
                    catch (Exception e) when (e is UnauthorizedAccessException or ArgumentException) { return; } // never readable
                    catch (IOException) { lock (videos) missed.Add(folder); return; }

                    lock (videos)
                    {
                        foreach (var item in items)
                        {
                            if (item.IsFolder) below.Add(item.Path);
                            else
                            {
                                videos.Add(item);
                                if (videos.Count % 25 == 0) found?.Invoke(videos.Count);
                            }
                        }
                    }
                });
                level = below;
            }
            level = missed;
            options.MaxDegreeOfParallelism = 1;
            // No use asking again, one folder at a time, if the NAS has gone altogether.
            if (attempt + 1 < attempts && level.Count > 0 && !Answers(root)) break;
        }

        unread?.AddRange(level);
        videos.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Path, b.Path));
        return videos;
    }

    static bool Answers(string folder)
    {
        try { List(folder); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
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
