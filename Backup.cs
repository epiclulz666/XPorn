using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Reel;

/// <summary>
/// Everything worth taking to another PC, in one zip: thumbnails, favourites, ratings, tags,
/// bookmarks, watch history and saved places. Never passwords or the PIN.
/// </summary>
public static partial class Backup
{
    const string Manifest = "xporn-backup.json";
    static readonly string[] Lists = ["favourites.json", "bookmarks.json", "tags.json", "history.json", "places.json"];

    sealed record About(int Version, string Library);

    // Only names the app itself makes are ever unpacked, so a backup can't write anywhere else.
    [GeneratedRegex(@"^thumbs/([0-9A-F]{32}(_[a-z0-9]+)?\.(jpg|txt))$")]
    private static partial Regex Picture();

    /// <summary>Writes the backup. Returns how many thumbnails went into it.</summary>
    public static int Save(string file, string library, IProgress<string> progress)
    {
        var temp = file + ".tmp";
        int count = 0;
        try
        {
            using (var zip = new ZipArchive(File.Create(temp), ZipArchiveMode.Create))
            {
                Add(zip, Manifest, JsonSerializer.SerializeToUtf8Bytes(new About(1, library)));
                foreach (var name in Lists)
                {
                    var path = Path.Combine(Settings.Folder, name);
                    if (File.Exists(path)) Add(zip, name, File.ReadAllBytes(path));
                }

                var pictures = Directory.Exists(Thumbnailer.CacheFolder)
                    ? Directory.GetFiles(Thumbnailer.CacheFolder) : [];
                for (int i = 0; i < pictures.Length; i++)
                {
                    if (i % 250 == 0) progress.Report($"Backing up: {i} of {pictures.Length}");
                    var name = "thumbs/" + Path.GetFileName(pictures[i]);
                    if (!Picture().IsMatch(name)) continue; // half-written files
                    byte[] bytes;
                    try { bytes = File.ReadAllBytes(pictures[i]); }
                    catch (FileNotFoundException) { continue; } // renamed or cleared meanwhile
                    Add(zip, name, bytes);
                    if (name.EndsWith(".jpg")) count++;
                }
            }
            File.Move(temp, file, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
        return count;
    }

    static void Add(ZipArchive zip, string name, byte[] bytes)
    {
        // Pictures are compressed already.
        var level = name.EndsWith(".jpg") ? CompressionLevel.NoCompression : CompressionLevel.Fastest;
        using var stream = zip.CreateEntry(name, level).Open();
        stream.Write(bytes);
    }

    public sealed record Contents(string Library, Dictionary<string, string> Lists, int Pictures);

    /// <summary>
    /// Unpacks the thumbnails this PC doesn't have and reads the lists, which the caller then
    /// merges with <see cref="Merge"/> on the screen's own thread.
    /// </summary>
    public static Contents Open(string file, IProgress<string> progress)
    {
        using var zip = ZipFile.OpenRead(file);
        var manifest = zip.GetEntry(Manifest) ?? throw new InvalidDataException("That isn't an XPorn backup.");
        var about = JsonSerializer.Deserialize<About>(Text(manifest)) ?? throw new InvalidDataException("That isn't an XPorn backup.");

        Directory.CreateDirectory(Thumbnailer.CacheFolder);
        int added = 0, done = 0;
        foreach (var entry in zip.Entries)
        {
            if (done++ % 250 == 0) progress.Report($"Restoring: {done} of {zip.Entries.Count}");
            var match = Picture().Match(entry.FullName);
            if (!match.Success) continue;
            var target = Path.Combine(Thumbnailer.CacheFolder, match.Groups[1].Value);
            if (File.Exists(target)) continue;
            var temp = target + ".tmp";
            entry.ExtractToFile(temp, overwrite: true);
            File.Move(temp, target);
            if (target.EndsWith(".jpg")) added++;
        }

        var lists = Lists.Where(n => zip.GetEntry(n) != null).ToDictionary(n => n, n => Text(zip.GetEntry(n)!));
        return new(about.Library ?? "", lists, added);
    }

    static string Text(ZipArchiveEntry entry)
    {
        using var reader = new StreamReader(entry.Open());
        return reader.ReadToEnd();
    }

    /// <summary>Adds the backed-up lists to this PC's. What is already here is never thrown away.</summary>
    public static void Merge(Contents backup)
    {
        foreach (var (name, json) in backup.Lists)
        {
            if (name == "favourites.json") Marks.Merge(json);
            else if (name == "bookmarks.json") Bookmarks.Merge(json);
            else if (name == "tags.json") Tags.Merge(json);
            else if (name == "history.json") History.Merge(json);
            else if (name == "places.json") Places.Merge(json);
        }
    }
}
