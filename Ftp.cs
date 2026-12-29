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

    // Signing in takes several round trips, so while files are being read a few connections are
    // signed in ahead of time. Unused ones are hung up before the server would time them out.
    const int Spares = 3, IdleSeconds = 45;

    sealed class Pool
    {
        public readonly SemaphoreSlim All = new(Connections);
        public readonly SemaphoreSlim Background = new(BackgroundConnections);
        // Signed in and waiting, newest on top. Guarded by locking Idle, as are the counts.
        public readonly Stack<(FtpClient Client, long Since)> Idle = new();
        public int Open, Warming; // Open counts every connection, including ones still signing in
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

    static readonly Timer Tidy = new(_ =>
    {
        foreach (var pool in Pools.Values) HangUp(pool, IdleSeconds);
    }, null, TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(15));

    static void HangUp(Pool pool, int olderThan)
    {
        var old = new List<FtpClient>();
        lock (pool.Idle)
        {
            var keep = new List<(FtpClient Client, long Since)>();
            foreach (var spare in pool.Idle)
                if (Environment.TickCount64 - spare.Since >= olderThan * 1000L) old.Add(spare.Client);
                else keep.Add(spare);
            if (old.Count == 0) return;
            pool.Idle.Clear();
            for (int i = keep.Count - 1; i >= 0; i--) pool.Idle.Push(keep[i]);
        }
        foreach (var client in old) Close(pool, null, client);
    }

    static void Close(Pool pool, Stream? stream, FtpClient client)
    {
        Drop(stream, client);
        lock (pool.Idle) { pool.Open--; Monitor.PulseAll(pool.Idle); }
    }

    static void Keep(Pool pool, FtpClient client)
    {
        lock (pool.Idle) { pool.Idle.Push((client, Environment.TickCount64)); Monitor.PulseAll(pool.Idle); }
    }

    /// <summary>A signed-in connection: a waiting one if there is one, otherwise a new one.</summary>
    static FtpClient Take(Pool pool, string address)
    {
        HangUp(pool, IdleSeconds);
        lock (pool.Idle)
        {
            while (true)
            {
                if (pool.Idle.TryPop(out var spare)) return spare.Client;
                if (pool.Open < Connections) break;
                Monitor.Wait(pool.Idle); // the last free place is a connection still signing in
            }
            pool.Open++;
        }
        try { return Connect(address); }
        catch
        {
            lock (pool.Idle) { pool.Open--; Monitor.PulseAll(pool.Idle); }
            throw;
        }
    }

    /// <summary>Signs in spare connections in the background, within the connection limit.</summary>
    static void Warm(Pool pool, string address)
    {
        lock (pool.Idle)
        {
            while (pool.Idle.Count + pool.Warming < Spares && pool.Open < Connections)
            {
                pool.Open++;
                pool.Warming++;
                Task.Run(() =>
                {
                    FtpClient? client = null;
                    try { client = Connect(address); }
                    catch (Exception) { } // the request that needs one will report the problem
                    lock (pool.Idle)
                    {
                        pool.Warming--;
                        if (client == null) pool.Open--;
                        else pool.Idle.Push((client, Environment.TickCount64));
                        Monitor.PulseAll(pool.Idle);
                    }
                });
            }
        }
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
                    client = Take(pool, address);
                    var result = action(client);
                    Keep(pool, client);
                    return result;
                }
                catch (Exception e)
                {
                    if (client != null) Close(pool, null, client);
                    HangUp(pool, 0); // if one had gone stale, the others probably have too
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
    /// while the video is paused, is picked up again where it stopped. For thumbnails
    /// (<paramref name="background"/>), parts already fetched come from <see cref="BlockCache"/>.
    /// </summary>
    public static void Copy(string file, long start, long count, Stream output, bool background)
    {
        var pool = Pools.GetOrAdd(Paths.Server(file), _ => new Pool());
        long size = Size(file);
        int failures = 0;
        while (count > 0)
        {
            if (background && BlockCache.Get(file, size, start / BlockCache.Block) is { } kept)
            {
                if (!Send(output, kept, ref start, ref count)) return;
                continue;
            }

            if (background) pool.Background.Wait();
            pool.All.Wait();
            FtpClient? client = null;
            Stream? stream = null;
            try
            {
                client = Take(pool, file);
                Warm(pool, file);
                long position = start - start % BlockCache.Block;
                stream = client.OpenRead(Paths.OnServer(file), FtpDataType.Binary, position, false);
                while (count > 0)
                {
                    var block = new byte[Math.Min(BlockCache.Block, size - position)];
                    stream.ReadExactly(block);
                    if (background) BlockCache.Put(file, size, position / BlockCache.Block, block);
                    failures = 0;
                    if (!Send(output, block, ref start, ref count)) return;
                    position += block.Length;
                    // The rest may already be here, in which case stop asking the server for it.
                    if (background && count > 0 && BlockCache.Get(file, size, position / BlockCache.Block) != null) break;
                }
            }
            catch (Exception) when (++failures < 3) { }
            finally
            {
                // A connection that has carried a transfer is not reused.
                if (client != null) Close(pool, stream, client);
                pool.All.Release();
                if (background) pool.Background.Release();
            }
        }
    }

    /// <summary>Writes the wanted part of a block. False once the player has moved on.</summary>
    static bool Send(Stream output, byte[] block, ref long start, ref long count)
    {
        int skip = (int)(start % BlockCache.Block);
        int length = (int)Math.Min(block.Length - skip, count);
        if (length <= 0) return false;
        try { output.Write(block, skip, length); }
        catch (IOException) { return false; }
        start += length;
        count -= length;
        return true;
    }
}
