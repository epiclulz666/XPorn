namespace Reel;

/// <summary>
/// Remembers, in memory and only briefly, the start and end of videos being thumbnailed over
/// FTPS. Most formats keep their index there, and it would otherwise be downloaded twice.
/// </summary>
public static class BlockCache
{
    public const int Block = 64 * 1024;
    const long Head = 4 << 20, Tail = 8 << 20, Limit = 96 << 20;
    const int KeepSeconds = 60;

    sealed class Entry
    {
        public readonly Dictionary<long, byte[]> Blocks = [];
        public long Bytes, Used;
    }

    static readonly Dictionary<(string File, long Size), Entry> Files = [];
    static long _total;

    static readonly Timer Tidy = new(_ =>
    {
        lock (Files)
            foreach (var (key, entry) in Files.ToList())
                if (Environment.TickCount64 - entry.Used > KeepSeconds * 1000L) Remove(key);
    }, null, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));

    public static byte[]? Get(string file, long size, long index)
    {
        lock (Files)
        {
            if (!Files.TryGetValue((file, size), out var entry)) return null;
            entry.Used = Environment.TickCount64;
            return entry.Blocks.GetValueOrDefault(index);
        }
    }

    public static void Put(string file, long size, long index, byte[] block)
    {
        long start = index * Block;
        if (start >= Head && start + block.Length <= size - Tail) return; // the middle isn't kept
        lock (Files)
        {
            if (!Files.TryGetValue((file, size), out var entry)) Files[(file, size)] = entry = new Entry();
            entry.Used = Environment.TickCount64;
            if (!entry.Blocks.TryAdd(index, block)) return;
            entry.Bytes += block.Length;
            _total += block.Length;
            while (_total > Limit) Remove(Files.MinBy(f => f.Value.Used).Key);
        }
    }

    static void Remove((string, long) key)
    {
        if (Files.Remove(key, out var entry)) _total -= entry.Bytes;
    }
}
