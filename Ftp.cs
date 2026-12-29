using System.Collections.Concurrent;
using System.IO;
using System.Net.Security;
using System.Security.Cryptography;
using FluentFTP;

namespace Reel;

/// <summary>FTP over TLS. Both the sign-in and the files are always encrypted.</summary>
public static class Ftp
{
    // Servers limit how many connections one account may hold. Thumbnails may use all but two,
    // so there is always room for playback and browsing.
    const int Connections = 10, BackgroundConnections = 8;

    sealed class Pool
    {
        public readonly SemaphoreSlim All = new(Connections);
        public readonly SemaphoreSlim Background = new(BackgroundConnections);
        public readonly ConcurrentBag<FtpClient> Idle = [];
    }

    static readonly ConcurrentDictionary<string, Pool> Pools = new(StringComparer.OrdinalIgnoreCase);
    static readonly ConcurrentDictionary<string, long> Sizes = new(StringComparer.Ordinal);

    static FtpClient Create(string address, FtpServer server, string password, Action<string>? untrusted = null)
    {
        var authority = Paths.Server(address)[Paths.Scheme.Length..];
        int colon = authority.LastIndexOf(':');
        var config = new FtpConfig
        {
            EncryptionMode = server.Implicit ? FtpEncryptionMode.Implicit : FtpEncryptionMode.Explicit,
            DataConnectionEncryption = true,
            ConnectTimeout = 15000,
            ReadTimeout = 20000,
            DataConnectionConnectTimeout = 15000,
            DataConnectionReadTimeout = 20000
        };
        var client = new FtpClient(authority[..colon], server.User, password, int.Parse(authority[(colon + 1)..]), config);
        client.ValidateCertificate += (_, e) =>
        {
            var fingerprint = Convert.ToHexString(SHA256.HashData(e.Certificate.GetRawCertData()));
            e.Accept = e.PolicyErrors == SslPolicyErrors.None || fingerprint == server.Certificate;
            if (!e.Accept) untrusted?.Invoke(fingerprint);
        };
        return client;
    }

    /// <summary>Tries to sign in. A certificate Windows can't verify comes back for the user to judge.</summary>
    public static (string? Error, string? Fingerprint) Test(string address, FtpServer server, string password)
    {
        string? fingerprint = null;
        try
        {
            using var client = Create(address, server, password, f => fingerprint = f);
            client.Connect();
            client.GetListing(Paths.OnServer(address));
            return (null, null);
        }
        catch (Exception e) { return (Explain(e), fingerprint); }
    }

    static string Explain(Exception e)
    {
        while (e.InnerException != null) e = e.InnerException;
        return e.Message;
    }

    static FtpClient Connect(string address)
    {
        var server = Places.ServerFor(address)
            ?? throw new IOException("That server hasn't been added. Use Add FTPS server in the side pane.");
        var client = Create(address, server, Places.Password(address));
        try { client.Connect(); }
        catch { client.Dispose(); throw; }
        return client;
    }

    // Hang up without saying goodbye: a connection cut off mid-transfer may never answer, and
    // it has to be gone before another is opened or the server's connection limit is exceeded.
    static void Drop(IDisposable? stream, FtpClient client)
    {
        client.Config.DisconnectWithQuit = false;
        client.Config.StaleDataCheck = false;
        try { client.Dispose(); } catch (Exception) { }
        try { stream?.Dispose(); } catch (Exception) { }
    }

    /// <summary>Runs one request on a pooled connection, retrying once if an idle one had gone stale.</summary>
    static T Use<T>(string address, Func<FtpClient, T> action)
    {
        var pool = Pools.GetOrAdd(Paths.Server(address), _ => new Pool());
        pool.All.Wait();
        try
        {
            for (int attempt = 0; ; attempt++)
            {
                FtpClient? client = null;
                try
                {
                    if (!pool.Idle.TryTake(out client)) client = Connect(address);
                    var result = action(client);
                    pool.Idle.Add(client);
                    return result;
                }
                catch (Exception e)
                {
                    if (client != null) Drop(null, client);
                    if (attempt > 0) throw e as IOException ?? new IOException(Explain(e), e);
                }
            }
        }
        finally { pool.All.Release(); }
    }

    public sealed record Entry(string Name, bool IsFolder, long Size, DateTime Modified);

    public static List<Entry> List(string folder) => Use(folder, client =>
    {
        var entries = new List<Entry>();
        foreach (var item in client.GetListing(Paths.OnServer(folder)))
        {
            if (item.Name is "." or ".." || item.Name.StartsWith('.')) continue;
            bool isFolder = item.Type == FtpObjectType.Directory;
            if (!isFolder && item.Type != FtpObjectType.File) continue;
            var modified = item.Modified == DateTime.MinValue ? DateTime.UnixEpoch : item.Modified.ToUniversalTime();
            entries.Add(new Entry(item.Name, isFolder, Math.Max(0, item.Size), modified));
            if (!isFolder) Sizes[Paths.Combine(folder, item.Name)] = item.Size;
        }
        return entries;
    });

    public static long Size(string file)
    {
        if (Sizes.TryGetValue(file, out var known)) return known;
        var size = Use(file, client => client.GetFileSize(Paths.OnServer(file), -1));
        if (size < 0) throw new IOException("The server wouldn't say how big the file is.");
        return Sizes[file] = size;
    }

    /// <summary>
    /// Sends part of a file to <paramref name="output"/>. A transfer the server drops, for instance
    /// while the video is paused, is picked up again where it stopped.
    /// </summary>
    public static void Copy(string file, long start, long count, Stream output, bool background)
    {
        var pool = Pools.GetOrAdd(Paths.Server(file), _ => new Pool());
        if (background) pool.Background.Wait();
        pool.All.Wait();
        try
        {
            var buffer = new byte[64 * 1024];
            int failures = 0;
            while (count > 0)
            {
                FtpClient? client = null;
                Stream? stream = null;
                try
                {
                    if (!pool.Idle.TryTake(out client)) client = Connect(file);
                    stream = client.OpenRead(Paths.OnServer(file), FtpDataType.Binary, start, false);
                    while (count > 0)
                    {
                        int read = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, count));
                        if (read <= 0) throw new EndOfStreamException();
                        try { output.Write(buffer, 0, read); }
                        catch (IOException) { return; } // the player moved on
                        start += read;
                        count -= read;
                        failures = 0;
                    }
                }
                catch (Exception) when (++failures < 3) { }
                finally
                {
                    // A connection that has carried a transfer is not reused.
                    if (client != null) Drop(stream, client);
                }
            }
        }
        finally
        {
            pool.All.Release();
            if (background) pool.Background.Release();
        }
    }
}
