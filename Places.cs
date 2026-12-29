using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Reel;

/// <summary>A folder saved in the side pane.</summary>
public sealed class Place
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public bool InLibrary { get; set; }
}

/// <summary>How to reach an FTPS server. The password lives in Windows Credential Manager, not here.</summary>
public sealed class FtpServer
{
    public string User { get; set; } = "";
    public bool Implicit { get; set; }
    /// <summary>Fingerprint of a certificate Windows can't verify but the user chose to trust.</summary>
    public string Certificate { get; set; } = "";
}

public static class Places
{
    sealed class Saved
    {
        public List<Place> Places { get; set; } = [];
        public Dictionary<string, FtpServer> Servers { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    static string FilePath => System.IO.Path.Combine(Settings.Folder, "places.json");
    static readonly Saved Data = Load();

    public static List<Place> All => Data.Places;

    static Saved Load()
    {
        try
        {
            if (JsonSerializer.Deserialize<Saved>(File.ReadAllText(FilePath)) is { } saved)
            {
                saved.Servers = new(saved.Servers, StringComparer.OrdinalIgnoreCase);
                return saved;
            }
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
        return new Saved();
    }

    public static void Save()
    {
        try
        {
            Directory.CreateDirectory(Settings.Folder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(Data));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Adds saved places from a backup. Their passwords aren't in it.</summary>
    public static void Merge(string json)
    {
        if (JsonSerializer.Deserialize<Saved>(json) is not { } theirs) return;
        foreach (var place in theirs.Places)
            if (!Data.Places.Any(p => Paths.IsSame(p.Path, place.Path))) Data.Places.Add(place);
        foreach (var (address, server) in theirs.Servers) Data.Servers.TryAdd(address, server);
        Save();
    }

    public static FtpServer? ServerFor(string path) => Data.Servers.GetValueOrDefault(Paths.Server(path));

    public static void SetServer(string address, FtpServer server, string password)
    {
        Data.Servers[Paths.Server(address)] = server;
        WritePassword(Paths.Server(address), server.User, password);
        Save();
    }

    public static void Remove(Place place)
    {
        Data.Places.Remove(place);
        // Forget a server, and its password, once nothing saved points at it.
        if (Paths.IsRemote(place.Path))
        {
            var server = Paths.Server(place.Path);
            if (!Data.Places.Any(p => Paths.IsRemote(p.Path) && Paths.Server(p.Path) == server))
            {
                Data.Servers.Remove(server);
                CredDelete(Target(server), Generic, 0);
            }
        }
        Save();
    }

    // ---- Windows Credential Manager

    const int Generic = 1, LocalMachine = 2;

    static string Target(string server) => "XPorn:" + server;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Credential
    {
        public int Flags, Type;
        public string TargetName;
        public string? Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public int BlobSize;
        public IntPtr Blob;
        public int Persist, AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias;
        public string UserName;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredWrite(ref Credential credential, int flags);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredRead(string target, int type, int flags, out IntPtr credential);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    static extern bool CredDelete(string target, int type, int flags);
    [DllImport("advapi32.dll")]
    static extern void CredFree(IntPtr buffer);

    static void WritePassword(string server, string user, string password)
    {
        var blob = Marshal.StringToCoTaskMemUni(password);
        try
        {
            var credential = new Credential
            {
                Type = Generic, TargetName = Target(server), UserName = user,
                Blob = blob, BlobSize = password.Length * 2, Persist = LocalMachine
            };
            if (!CredWrite(ref credential, 0)) throw new IOException("Windows couldn't save the password.");
        }
        finally { Marshal.ZeroFreeCoTaskMemUnicode(blob); }
    }

    public static string Password(string path)
    {
        if (!CredRead(Target(Paths.Server(path)), Generic, 0, out var pointer)) return "";
        try
        {
            var credential = Marshal.PtrToStructure<Credential>(pointer);
            return credential.BlobSize == 0 ? "" : Marshal.PtrToStringUni(credential.Blob, credential.BlobSize / 2);
        }
        finally { CredFree(pointer); }
    }
}
