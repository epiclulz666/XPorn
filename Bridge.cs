using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using LibVLCSharp.Shared;

namespace Reel;

/// <summary>
/// Hands FTPS files to VLC. A tiny web server that only this PC can reach turns VLC's
/// requests into encrypted FTP transfers, so VLC never sees the server or the password.
/// </summary>
public static class Bridge
{
    static readonly string Secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
    static readonly ConcurrentDictionary<(string Path, bool Background), int> Ids = new();
    static readonly ConcurrentDictionary<int, (string Path, bool Background)> Files = new();
    static readonly Lazy<int> Port = new(Start);
    static int _next;

    public static Media Media(LibVLC vlc, string path, bool background = false) => Paths.IsRemote(path)
        ? new Media(vlc, Url(path, background), FromType.FromLocation)
        : new Media(vlc, path, FromType.FromPath);

    static string Url(string path, bool background)
    {
        int id = Ids.GetOrAdd((path, background), _ => Interlocked.Increment(ref _next));
        Files[id] = (path, background);
        // The extension helps VLC recognise the format.
        return $"http://127.0.0.1:{Port.Value}/{Secret}/{id}/video{System.IO.Path.GetExtension(path)}";
    }

    static int Start()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        new Thread(() =>
        {
            while (true)
            {
                var client = listener.AcceptTcpClient();
                new Thread(() => Serve(client)) { IsBackground = true }.Start();
            }
        }) { IsBackground = true }.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    static void Serve(TcpClient client)
    {
        using (client)
        {
            try
            {
                var stream = client.GetStream();
                stream.ReadTimeout = 15000;
                var reader = new StreamReader(stream, Encoding.ASCII);
                var request = reader.ReadLine()?.Split(' ');
                string? range = null;
                while (reader.ReadLine() is { Length: > 0 } header)
                    if (header.StartsWith("Range:", StringComparison.OrdinalIgnoreCase)) range = header[6..].Trim();

                var parts = request?.Length > 1 ? request[1].Split('/') : [];
                if (parts.Length < 3 || parts[1] != Secret || !int.TryParse(parts[2], out var id) || !Files.TryGetValue(id, out var file))
                {
                    Reply(stream, "404 Not Found", "Content-Length: 0");
                    return;
                }

                long size = Ftp.Size(file.Path), start = 0, end = size - 1;
                if (range != null && range.StartsWith("bytes="))
                {
                    var bounds = range[6..].Split('-');
                    if (long.TryParse(bounds[0], out var from)) start = from;
                    if (bounds.Length > 1 && long.TryParse(bounds[1], out var to)) end = Math.Min(to, end);
                }
                if (start > end)
                {
                    Reply(stream, "416 Range Not Satisfiable", $"Content-Range: bytes */{size}", "Content-Length: 0");
                    return;
                }

                long length = end - start + 1;
                if (range == null) Reply(stream, "200 OK", "Accept-Ranges: bytes", $"Content-Length: {length}");
                else Reply(stream, "206 Partial Content", "Accept-Ranges: bytes", $"Content-Range: bytes {start}-{end}/{size}", $"Content-Length: {length}");
                if (request![0] == "GET") Ftp.Copy(file.Path, start, length, stream, file.Background);
            }
            catch (Exception) { } // VLC sees the connection close and reports the file as unreadable
        }
    }

    static void Reply(Stream stream, string status, params string[] headers) => stream.Write(Encoding.ASCII.GetBytes(
        $"HTTP/1.1 {status}\r\n{string.Join("\r\n", headers)}\r\nContent-Type: application/octet-stream\r\nConnection: close\r\n\r\n"));
}
