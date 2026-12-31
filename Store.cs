using System.IO;
using System.Text.Json;

namespace Reel;

/// <summary>
/// The app's own files, kept as JSON. Each is written beside the old one and then swapped in, so a
/// crash or power cut part way through can't leave half a file and lose a list.
/// </summary>
static class Store
{
    public static string PathOf(string name) => Path.Combine(Settings.Folder, name);

    /// <summary>Null if there is no file yet or it can't be read.</summary>
    public static T? Load<T>(string name) where T : class
    {
        var path = PathOf(name);
        try { return JsonSerializer.Deserialize<T>(File.ReadAllText(path)); }
        catch (JsonException)
        {
            // Keep a copy of the damaged file, as the next save writes over it.
            try { File.Copy(path, path + ".damaged", overwrite: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return null;
    }

    public static void Save<T>(string name, T value)
    {
        try
        {
            Directory.CreateDirectory(Settings.Folder);
            var temp = PathOf(name) + ".tmp";
            using (var stream = File.Create(temp))
            {
                JsonSerializer.Serialize(stream, value);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, PathOf(name), overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
