using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LibVLCSharp.Shared;
using MediaPlayer = LibVLCSharp.Shared.MediaPlayer;

namespace Reel;

/// <summary>
/// Grabs frames with VLC into memory and caches them as JPEGs. What is on screen is served
/// first (newest request wins); bulk "generate all" work runs behind it.
/// Over FTPS, which is slow, each video gets its one thumbnail but no scene or preview frames.
/// </summary>
public sealed class Thumbnailer : IDisposable
{
    public const int Workers = 8;
    // How many pictures are made at once from a share or a disk; over FTPS it is every worker.
    static readonly int LocalWorkers = Math.Clamp(Environment.ProcessorCount / 3, 2, 4);
    readonly SemaphoreSlim _local = new(LocalWorkers), _localBulk = new(LocalWorkers);
    const uint MaxWidth = 480;

    static bool CanGrabExtras(Item item) => !Paths.IsRemote(item.Path);

    public static readonly string CacheFolder = Path.Combine(Settings.Folder, "thumbs");

    // Loading VLC takes a moment, so it is done in the background and the window needn't wait.
    readonly Lazy<LibVLC> _engine = new(() => new LibVLC("--quiet", "--no-audio", "--no-spu", "--no-osd", "--no-video-title-show"));
    LibVLC Vlc => _engine.Value;
    readonly LinkedList<Item> _visible = new();
    readonly Queue<Item> _bulk = new();
    readonly HashSet<string> _queued = new(StringComparer.OrdinalIgnoreCase);
    // Background videos being worked on now, and which run of the queue they belong to.
    int _bulkBusy, _batch;

    /// <summary>Holds back the background queue while a video is being looked at or played.</summary>
    public volatile bool Paused;
    // On-screen requests being worked on, and folders that had no picture to show, with when.
    readonly HashSet<Item> _busy = [];
    readonly Dictionary<string, long> _noCover = new(StringComparer.OrdinalIgnoreCase);
    const int LookAgain = 2 * 60 * 1000;
    readonly HashSet<string> _failed = new(StringComparer.OrdinalIgnoreCase);
    readonly SemaphoreSlim _signal = new(0), _bulkSignal = new(0);
    readonly object _lock = new();
    readonly CancellationTokenSource _stop = new();

    public event Action<int>? BulkRemaining;

    /// <summary>Every video the library remembers, for covering folders without reading them.</summary>
    public Func<IReadOnlyList<Item>> Remembered { get; set; } = () => [];

    /// <summary>Lets folders that had no picture be tried again.</summary>
    public void LookForCoversAgain() { lock (_lock) _noCover.Clear(); }

    // Over FTPS a folder borrows a picture already on this PC from one of its videos.
    Item? SavedCover(string folder) => Remembered()
        .Where(v => Paths.IsInside(v.Path, folder))
        .FirstOrDefault(v => File.Exists(CacheFile(v, ".jpg")));

    // ---- what is going on, for the status window

    public sealed class Job(Item item, string what) : IDisposable
    {
        public string Name { get; } = item.Name;
        public string Folder { get; } = Paths.Parent(item.Path) ?? "";
        public string What { get; } = what;
        public System.Diagnostics.Stopwatch Time { get; } = System.Diagnostics.Stopwatch.StartNew();
        public volatile string Step = "Starting";
        internal Action<Job>? Finished;
        public void Dispose() => Finished?.Invoke(this);
    }

    public sealed record Activity(List<Job> Active, int OnScreen, int Bulk, int Made, List<string> Finished, List<string> Failed);

    readonly List<Job> _jobs = [];
    readonly List<string> _finished = [], _couldNot = [];
    int _made;

    Job Track(Item item, string what)
    {
        var job = new Job(item, what) { Finished = done => { lock (_lock) _jobs.Remove(done); } };
        lock (_lock) _jobs.Add(job);
        return job;
    }

    public Activity Snapshot()
    {
        lock (_lock) return new([.. _jobs], _visible.Count, _bulk.Count, _made, [.. _finished], [.. _couldNot]);
    }

    // Newest first, and only as many as are worth reading.
    static void Note(List<string> list, string line)
    {
        list.Insert(0, line);
        if (list.Count > 100) list.RemoveAt(100);
    }

    public sealed record VideoInfo(double Seconds, uint Width, uint Height, double FrameRate,
        string VideoCodec, string Audio, double AspectFix);

    public async Task<VideoInfo> Probe(Item item)
    {
        var media = await Parse(item.Path);

        var info = new VideoInfo(Math.Max(0, media.Duration) / 1000.0, 0, 0, 0, "", "", 1);
        foreach (var track in media.Tracks)
        {
            if (track.TrackType == TrackType.Video)
            {
                var v = track.Data.Video;
                info = info with
                {
                    Width = v.Width,
                    Height = v.Height,
                    FrameRate = v.FrameRateDen > 0 ? v.FrameRateNum / (double)v.FrameRateDen : 0,
                    VideoCodec = media.CodecDescription(TrackType.Video, track.Codec),
                    AspectFix = PixelShape(v)
                };
            }
            else if (track.TrackType == TrackType.Audio)
            {
                info = info with { Audio = $"{media.CodecDescription(TrackType.Audio, track.Codec)}, {track.Data.Audio.Channels} channels" };
            }
        }
        Retire(media);
        return info;
    }

    // Pixels aren't always square.
    static double PixelShape(VideoTrack video) =>
        video is { SarNum: > 0, SarDen: > 0 } ? video.SarNum / (double)video.SarDen : 1;

    async Task<Media> Parse(string path)
    {
        var media = Bridge.Media(Vlc, path, background: true);
        await media.Parse(MediaParseOptions.ParseLocal | MediaParseOptions.ParseNetwork, 15000, _stop.Token);
        // Parse finishes on one of VLC's own threads; carry on from one of ours.
        await Task.Yield();
        return media;
    }

    // VLC can still be using a parsed file for a moment, and releasing it straight away crashes the app.
    static void Retire(Media media)
    {
        media.ParseStop();
        _ = Task.Delay(TimeSpan.FromSeconds(10)).ContinueWith(_ => media.Dispose());
    }

    /// <summary>One frame of the scene strip, cached alongside the thumbnails.</summary>
    public async Task<BitmapSource?> Scene(Item item, int index, double seconds, double aspectFix)
    {
        var file = CacheFile(item, $"_s{index}.jpg");
        if (File.Exists(file)) return Load(file);
        if (!CanGrabExtras(item)) return null;
        using var job = Track(item, "Scene picture");
        job.Step = $"Grabbing the frame at {Clock.Text(seconds)}";
        var (frame, _) = await Grab(item.Path, seconds, aspectFix);
        if (frame != null) Save(frame, file);
        return frame;
    }

    public const int SceneCount = 10;

    readonly System.Collections.Concurrent.ConcurrentDictionary<string, Task<VideoInfo>> _info = new(StringComparer.OrdinalIgnoreCase);
    readonly SemaphoreSlim _onDemand = new(2);

    async Task<VideoInfo> Info(Item item)
    {
        var reading = _info.GetOrAdd(item.Path, _ => Probe(item));
        bool read = false;
        try
        {
            var info = await reading;
            read = info.Seconds > 0;
            return info;
        }
        // A file that couldn't be read, say while the NAS was away, is tried again next time.
        finally { if (!read) _info.TryRemove(new KeyValuePair<string, Task<VideoInfo>>(item.Path, reading)); }
    }

    public BitmapSource? Cached(Item item, string name)
    {
        var file = CacheFile(item, $"_{name}.jpg");
        try { return File.Exists(file) ? Load(file) : null; }
        catch (Exception e) when (e is IOException or NotSupportedException) { return null; }
    }

    /// <summary>The frame at a given time, from the cache or grabbed now.</summary>
    public async Task<BitmapSource?> Frame(Item item, string name, double seconds)
    {
        if (Cached(item, name) is { } saved) return saved;
        if (!CanGrabExtras(item)) return null;
        await _onDemand.WaitAsync(_stop.Token);
        try
        {
            using var job = Track(item, "Scene picture");
            job.Step = "Reading the file";
            var info = await Info(item);
            job.Step = $"Grabbing the frame at {Clock.Text(seconds)}";
            var (frame, _) = await Grab(item.Path, seconds, info.AspectFix);
            if (frame != null) Save(frame, CacheFile(item, $"_{name}.jpg"));
            return frame;
        }
        finally { _onDemand.Release(); }
    }

    /// <summary>One of the evenly spaced frames shown when the mouse rests on a card.</summary>
    public async Task<BitmapSource?> Preview(Item item, int index)
    {
        if (Cached(item, $"s{index}") is { } saved) return saved;
        if (!CanGrabExtras(item)) return null;
        var info = await Info(item);
        if (info.Seconds < SceneCount) return null;
        return await Frame(item, $"s{index}", info.Seconds * (index + 0.5) / SceneCount);
    }

    public void SaveFrame(Item item, string name, string snapshot) => Save(
        BitmapFrame.Create(new Uri(snapshot), BitmapCreateOptions.None, BitmapCacheOption.OnLoad),
        CacheFile(item, $"_{name}.jpg"));
    static BitmapImage Load(string path)
    {
        var image = new BitmapImage();
        using (var stream = File.OpenRead(path))
        {
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            image.EndInit();
        }
        image.Freeze();
        return image;
    }

    public Thumbnailer()
    {
        Directory.CreateDirectory(CacheFolder);
        Task.Run(() => Vlc);
        // Separate workers, so what is on screen is never stuck behind the background queue.
        for (int i = 0; i < Workers; i++)
        {
            Task.Run(() => Work(bulk: false));
            Task.Run(() => Work(bulk: true));
        }
    }

    static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..32];

    // By file name and exact size, so a video has one thumbnail however it is reached (SMB or FTPS).
    static string Key(Item item) => item.PictureKey ??= item.Size > 0
        ? Hash($"{Path.GetFileName(item.Path).ToLowerInvariant()}|{item.Size}")
        : PathKey(item);

    // How pictures were named before; ones made then are renamed as they are found.
    static string PathKey(Item item) => Hash($"{item.Path.ToLowerInvariant()}|{item.Size}|{item.Modified.Ticks}");

    static string CacheFile(Item item, string extension)
    {
        var file = Path.Combine(CacheFolder, Key(item) + extension);
        if (!File.Exists(file))
        {
            var old = Path.Combine(CacheFolder, PathKey(item) + extension);
            if (File.Exists(old))
            {
                try { File.Move(old, file); }
                catch (IOException) { } // another worker got there first
                if (extension == ".jpg") CacheFile(item, ".txt"); // its length travels with it
            }
        }
        return file;
    }

    public static bool NeedsPicture(Item item) => !File.Exists(CacheFile(item, ".jpg"));

    /// <summary>The videos with no picture yet, found with one look at the cache folder rather than one per video.</summary>
    public static List<Item> WithoutPictures(IReadOnlyList<Item> videos)
    {
        var saved = Directory.EnumerateFiles(CacheFolder, "*.jpg").Select(file => Path.GetFileName(file))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return videos.Where(v => !saved.Contains(Key(v) + ".jpg") && !saved.Contains(PathKey(v) + ".jpg")).ToList();
    }

    // ---- pictures in memory

    // A loaded picture takes around a megabyte and a library has thousands, so only about this
    // many are kept. The ones on screen are never let go of.
    public const int PicturesKept = 400;
    // Cards holding a picture, the one wanted longest ago first. Both are guarded by locking _held.
    readonly LinkedList<Item> _held = new();
    readonly Dictionary<Item, LinkedListNode<Item>> _heldAt = new();

    public bool HoldingTooMany { get { lock (_held) return _held.Count > PicturesKept; } }

    // Gives a card a picture, or with none given notes that the one it has is still wanted.
    void Hold(Item item, BitmapSource? picture = null)
    {
        lock (_held)
        {
            if (picture != null) item.Thumb = picture;
            if (_heldAt.TryGetValue(item, out var node)) _held.Remove(node);
            else _heldAt[item] = node = new(item);
            _held.AddLast(node);
        }
    }

    /// <summary>
    /// Lets go of the pictures wanted longest ago, leaving those of <paramref name="onScreen"/> alone.
    /// A card that comes back into view asks for its picture again. Call on the screen's thread.
    /// </summary>
    public void Trim(IReadOnlySet<Item> onScreen)
    {
        lock (_held)
        {
            var node = _held.First;
            while (node != null && _held.Count > PicturesKept)
            {
                var next = node.Next;
                if (!onScreen.Contains(node.Value))
                {
                    node.Value.Thumb = null;
                    _heldAt.Remove(node.Value);
                    _held.Remove(node);
                }
                node = next;
            }
        }
    }

    /// <summary>Call when the saved pictures have been deleted.</summary>
    public void ForgetPictures()
    {
        lock (_held) { _held.Clear(); _heldAt.Clear(); }
    }

    // ---- the queues

    // Called again and again as the screen scrolls, so one that is already in hand is not added twice.
    public void Request(Item item)
    {
        if (item.Thumb != null) { Hold(item); return; }

        lock (_lock)
        {
            if (_busy.Contains(item)) return;
            if (item.IsFolder && _noCover.TryGetValue(item.Path, out var when) && Environment.TickCount64 - when < LookAgain) return;
            bool waiting = _visible.Remove(item);
            _visible.AddFirst(item); // newest first either way
            if (waiting) return;
        }
        _signal.Release();
    }

    public void RequestBulk(IEnumerable<Item> items)
    {
        int added = 0, total;
        lock (_lock)
        {
            foreach (var item in items)
                if (_queued.Add(item.Path)) { _bulk.Enqueue(item); added++; }
            total = _bulk.Count + _bulkBusy;
        }
        if (added > 0) _bulkSignal.Release(added);
        BulkRemaining?.Invoke(total);
    }

    public void ClearVisible() { lock (_lock) _visible.Clear(); }

    public void ClearBulk()
    {
        lock (_lock) { _bulk.Clear(); _queued.Clear(); _bulkBusy = 0; _batch++; }
        BulkRemaining?.Invoke(0);
    }

    async Task Work(bool bulk)
    {
        while (!_stop.IsCancellationRequested)
        {
            try { await (bulk ? _bulkSignal : _signal).WaitAsync(_stop.Token); }
            catch (OperationCanceledException) { return; }

            // The background queue waits for the screen, and for a video being looked at or played.
            while (bulk && !_stop.IsCancellationRequested)
            {
                lock (_lock) if (!Paused && _visible.Count == 0 && _busy.Count == 0) break;
                await Task.Delay(200);
            }

            Item? item = null;
            int batch = 0;
            lock (_lock)
            {
                if (bulk)
                {
                    if (_bulk.TryDequeue(out item)) { _queued.Remove(item.Path); _bulkBusy++; batch = _batch; }
                }
                else if (_visible.First is { } node) { item = node.Value; _visible.RemoveFirst(); _busy.Add(item); }
            }
            if (item == null) continue;
            // Only making a picture is rationed; one already saved is loaded straight away.
            bool saved = !item.IsFolder && !NeedsPicture(item);
            var gate = saved || Paths.IsRemote(item.Path) ? null : bulk ? _localBulk : _local;
            try
            {
                if (gate != null) await gate.WaitAsync(_stop.Token);
                try { await Process(item, show: !bulk); }
                finally { gate?.Release(); }
            }
            catch (OperationCanceledException) { }
            catch (Exception) { lock (_lock) Note(_couldNot, item.Path); } // one unreadable file must not stop the queue
            finally
            {
                if (!bulk)
                    lock (_lock)
                    {
                        _busy.Remove(item);
                        if (item.IsFolder && item.Thumb == null) _noCover[item.Path] = Environment.TickCount64;
                    }
            }

            if (!bulk) continue;
            int left;
            lock (_lock)
            {
                if (batch != _batch) continue; // stopped meanwhile, which has been reported already
                left = _bulk.Count + --_bulkBusy;
            }
            BulkRemaining?.Invoke(left);
        }
    }

    async Task Process(Item item, bool show)
    {
        if (item.IsFolder)
        {
            var cover = CanGrabExtras(item) ? null : SavedCover(item.Path);
            if (cover == null)
            {
                using Job job = Track(item, "Folder cover");
                job.Step = "Looking for a video in the folder";
                cover = Library.Cover(item.Path);
            }
            if (cover != null && await EnsurePicture(cover)) ShowSaved(item, cover);
            return;
        }

        if (await EnsurePicture(item) && show) ShowSaved(item, item);
    }

    // Makes the video's picture if it has none yet. False if it can't be made.
    async Task<bool> EnsurePicture(Item video)
    {
        var jpg = CacheFile(video, ".jpg");
        if (File.Exists(jpg)) return true;
        lock (_lock) if (_failed.Contains(video.Path)) return false;
        if (await GenerateOnce(video, jpg)) return true;
        lock (_lock) _failed.Add(video.Path);
        return false;
    }

    // A card on screen and the background queue can want the same video at once; only one makes it.
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, Lazy<Task<bool>>> _making = new(StringComparer.OrdinalIgnoreCase);

    async Task<bool> GenerateOnce(Item item, string file)
    {
        var mine = _making.GetOrAdd(file, _ => new(() => Generate(item)));
        try { return await mine.Value; }
        finally { _making.TryRemove(new KeyValuePair<string, Lazy<Task<bool>>>(file, mine)); }
    }

    // Puts a video's saved picture on a card: the video's own, or its folder's.
    void ShowSaved(Item card, Item video)
    {
        var picture = Load(CacheFile(video, ".jpg"));

        var length = CacheFile(video, ".txt");
        if (!card.IsFolder && File.Exists(length)) card.Duration = File.ReadAllText(length);
        Hold(card, picture);
    }

    /// <summary>Replaces a thumbnail with a frame from somewhere else in the video. A folder gets a new cover.</summary>
    public async Task Regenerate(Item item)
    {
        var video = item.IsFolder ? await Task.Run(() => Library.Cover(item.Path)) : item;
        if (video == null) return;
        lock (_lock) _failed.Remove(video.Path);
        if (await Task.Run(() => Generate(video, 0.05 + Random.Shared.NextDouble() * 0.85))) ShowSaved(item, video);
    }

    /// <summary>Uses a picture taken by the player as the thumbnail.</summary>
    public void SetFromSnapshot(Item item, string snapshot)
    {
        var frame = BitmapFrame.Create(new Uri(snapshot), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        Save(frame, CacheFile(item, ".jpg"));
        ShowSaved(item, item);
    }

    static void Save(BitmapSource image, string path)
    {
        var encoder = new JpegBitmapEncoder { QualityLevel = 85 };
        encoder.Frames.Add(BitmapFrame.Create(image));
        var temp = path + Guid.NewGuid().ToString("N") + ".tmp";
        using (var stream = File.Create(temp)) encoder.Save(stream);
        File.Move(temp, path, overwrite: true);
    }

    // Far enough in to be past title screens; later times are only used if the frame is dark.
    static readonly double[] GrabSeconds = [20, 40, 80];

    static double[] GrabTimes(double total, double? fraction)
    {
        if (total <= 0) return GrabSeconds; // length unreadable, so still aim 20 seconds in
        if (fraction is { } f) return [total * f];
        if (total < 25) return [total / 2];
        return GrabSeconds.Where(s => s < total * 0.95).ToArray();
    }

    async Task<bool> Generate(Item item, double? fraction = null)
    {
        using var job = Track(item, "Thumbnail");
        job.Step = "Reading the file";
        var probe = await Parse(item.Path);
        long length = probe.Duration;

        double aspectFix = 1;
        foreach (var track in probe.Tracks)
            if (track.TrackType == TrackType.Video) aspectFix = PixelShape(track.Data.Video);

        Retire(probe);

        // Intros are often black, so try further in before settling for a dark frame.
        BitmapSource? best = null;
        foreach (var seconds in GrabTimes(length / 1000.0, fraction))
        {
            job.Step = $"Grabbing the frame at {Clock.Text(seconds)}";
            var (frame, brightness) = await Grab(item.Path, seconds, aspectFix);
            if (frame != null) best = frame;
            if (frame == null || brightness > 24) break;
        }
        // Short or badly indexed files may not seek; fall back to the start.
        if (best == null)
        {
            job.Step = "Trying the first frame";
            best = (await Grab(item.Path, 0, aspectFix)).Frame;
        }
        if (best == null)
        {
            lock (_lock) Note(_couldNot, item.Path);
            return false;
        }

        Save(best, CacheFile(item, ".jpg"));
        if (length > 0) File.WriteAllText(CacheFile(item, ".txt"), Clock.Text(length / 1000.0));
        lock (_lock)
        {
            _made++;
            Note(_finished, $"{item.Name}  ({job.Time.Elapsed.TotalSeconds:0.0} s)");
        }
        return true;
    }


    // A NAS can be slow to answer, so frames from one are given longer.
    static bool OnNetwork(string path) => Paths.IsRemote(path) || path.StartsWith(@"\\")
        || Path.GetPathRoot(path) is { Length: > 0 } root && new DriveInfo(root).DriveType == DriveType.Network;

    async Task<(BitmapSource? Frame, double Brightness)> Grab(string path, double seconds, double aspectFix)
    {
        using var media = Bridge.Media(Vlc, path, background: true);
        media.AddOption(":avcodec-hw=none");
        media.AddOption(":input-fast-seek");
        media.AddOption(FormattableString.Invariant($":start-time={seconds:0.###}"));
        using var player = new MediaPlayer(media);

        IntPtr buffer = IntPtr.Zero;
        uint width = 0, height = 0, pitch = 0;
        int frames = 0;
        byte[]? pixels = null;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        MediaPlayer.LibVLCVideoFormatCb format = (ref IntPtr _, IntPtr chroma, ref uint w, ref uint h,
            ref uint pitches, ref uint lines) =>
        {
            double aspect = w * aspectFix / Math.Max(1, h);
            width = MaxWidth;
            height = (uint)Math.Clamp(width / aspect, 90, 960);
            pitch = width * 4;
            Marshal.Copy("RV32"u8.ToArray(), 0, chroma, 4);
            w = width;
            h = height;
            pitches = pitch;
            lines = (height + 31) / 32 * 32;
            if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
            buffer = Marshal.AllocHGlobal((int)(pitch * lines) + 64);
            return 1;
        };
        MediaPlayer.LibVLCVideoCleanupCb cleanup = (ref IntPtr _) => { };
        MediaPlayer.LibVLCVideoLockCb @lock = (_, planes) =>
        {
            Marshal.WriteIntPtr(planes, (IntPtr)(((long)buffer + 63) & ~63L));
            return IntPtr.Zero;
        };
        MediaPlayer.LibVLCVideoDisplayCb display = (_, _) =>
        {
            // The first frames after a seek can be grey or partial.
            if (++frames != 4) return;
            var copy = new byte[pitch * height];
            Marshal.Copy((IntPtr)(((long)buffer + 63) & ~63L), copy, 0, copy.Length);
            pixels = copy;
            done.TrySetResult();
        };
        EventHandler<EventArgs> ended = (_, _) => done.TrySetResult();

        player.SetVideoFormatCallbacks(format, cleanup);
        player.SetVideoCallbacks(@lock, null, display);
        player.EndReached += ended;
        player.EncounteredError += ended;
        try
        {
            player.Play();
            await Task.WhenAny(done.Task, Task.Delay(OnNetwork(path) ? 30000 : 12000, _stop.Token));
        }
        finally
        {
            player.Stop();
            if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
            GC.KeepAlive(format);
            GC.KeepAlive(cleanup);
            GC.KeepAlive(@lock);
            GC.KeepAlive(display);
        }

        if (pixels == null) return (null, 0);

        long sum = 0;
        int samples = 0;
        for (int i = 0; i + 2 < pixels.Length; i += 4 * 37, samples++)
            sum += pixels[i] + pixels[i + 1] + pixels[i + 2];

        var image = BitmapSource.Create((int)width, (int)height, 96, 96, PixelFormats.Bgr32, null, pixels, (int)pitch);
        image.Freeze();
        return (image, sum / (3.0 * Math.Max(1, samples)));
    }

    public static void ClearCache()
    {
        foreach (var file in Directory.EnumerateFiles(CacheFolder))
        {
            try { File.Delete(file); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    public void Dispose() => _stop.Cancel();
}
