using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;

namespace Reel;

/// <summary>SMB helpers. Sign-in uses the standard Windows prompt, so the app never handles the password.</summary>
public static class Network
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct NetResource
    {
        public int Scope, Type, DisplayType, Usage;
        public string? LocalName, RemoteName, Comment, Provider;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ShareInfo1
    {
        public string Name;
        public uint Type;
        public string Remark;
    }

    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    static extern int WNetAddConnection3(IntPtr owner, ref NetResource resource, string? password, string? user, int flags);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    static extern int NetShareEnum(string server, int level, out IntPtr buffer, int maxLength,
        out int read, out int total, IntPtr resume);

    [DllImport("netapi32.dll")]
    static extern int NetApiBufferFree(IntPtr buffer);

    const int Disk = 1, Interactive = 0x8, Prompt = 0x10, Cancelled = 1223;

    public static bool IsServerOnly(string path) =>
        path.StartsWith(@"\\") && !path.TrimEnd('\\')[2..].Contains('\\');

    /// <summary>Shows the Windows credential dialog. Returns false if the user cancels it.</summary>
    public static bool SignIn(IntPtr owner, string path)
    {
        var parts = path.TrimStart('\\').Split('\\', StringSplitOptions.RemoveEmptyEntries);
        var target = IsServerOnly(path) ? $@"\\{parts[0]}\IPC$" : $@"\\{parts[0]}\{parts[1]}";
        var resource = new NetResource { Type = IsServerOnly(path) ? 0 : Disk, RemoteName = target };

        int result = WNetAddConnection3(owner, ref resource, null, null, Interactive | Prompt);
        if (result == Cancelled) return false;
        if (result != 0) throw new IOException(new Win32Exception(result).Message);
        return true;
    }

    public static List<string> Shares(string path)
    {
        int result = NetShareEnum(path.TrimEnd('\\'), 1, out var buffer, -1, out int read, out _, IntPtr.Zero);
        if (result == 5) throw new UnauthorizedAccessException("Sign-in needed.");
        if (result != 0) throw new IOException(new Win32Exception(result).Message);
        try
        {
            var shares = new List<string>();
            int size = Marshal.SizeOf<ShareInfo1>();
            for (int i = 0; i < read; i++)
            {
                var info = Marshal.PtrToStructure<ShareInfo1>(buffer + i * size);
                if (info.Type == 0) shares.Add(info.Name); // ordinary disk shares only
            }
            return shares;
        }
        finally { NetApiBufferFree(buffer); }
    }
}
