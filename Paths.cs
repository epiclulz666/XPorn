using System.IO;

namespace Reel;

/// <summary>Folder arithmetic that works for Windows paths and ftps:// addresses alike.</summary>
public static class Paths
{
    public const string Scheme = "ftps://";

    public static bool IsRemote(string path) => path.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase);

    public static string Combine(string parent, string name) =>
        IsRemote(parent) ? parent.TrimEnd('/') + "/" + name : Path.Combine(parent, name);

    /// <summary>"ftps://host:port" from any address on that server.</summary>
    public static string Server(string path)
    {
        int slash = path.IndexOf('/', Scheme.Length);
        return (slash < 0 ? path : path[..slash]).ToLowerInvariant();
    }

    /// <summary>The path on the server itself, always starting with a slash.</summary>
    public static string OnServer(string path)
    {
        int slash = path.IndexOf('/', Scheme.Length);
        return slash < 0 ? "/" : path[slash..];
    }

    public static string? Parent(string path)
    {
        if (IsRemote(path))
        {
            int slash = path.TrimEnd('/').LastIndexOf('/');
            return slash < Scheme.Length ? null : path[..slash];
        }
        if (path.Length == 0 || Network.IsServerOnly(path)) return null;
        var parent = Path.GetDirectoryName(path);
        if (parent != null) return parent;
        // \\server\share goes up to the list of shares.
        return path.StartsWith(@"\\") ? path[..path.LastIndexOf('\\')] : null;
    }

    public static bool IsInside(string path, string folder)
    {
        folder = folder.TrimEnd('\\', '/');
        return folder.Length > 0 && path.Length > folder.Length + 1 && path[folder.Length] is '\\' or '/'
            && path.StartsWith(folder, StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsSame(string a, string b) =>
        a.TrimEnd('\\', '/').Equals(b.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
}
