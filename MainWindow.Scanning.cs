using System.IO;
using System.Windows;

namespace Reel;

// Reading the library through, and making its thumbnails.
public partial class MainWindow
{
    CancellationTokenSource? _bulk;
    CancellationTokenSource? _scan;
    // The library folders the last scan read in full, and when, so Generate all needn't read them again.
    List<string> _scanned = [];
    long _scannedAt;
    const int ScanStaysFresh = 10 * 60 * 1000;

    // ---- the library

    // FTPS is slow to read, so at start-up a server scanned in the last day is left as it was remembered.
    async Task Rescan(bool starting = false)
    {
        var roots = LibraryRoots();
        if (roots.Count == 0) return;
        _scan?.Cancel();
        var run = _scan = new CancellationTokenSource();
        KeepAwake();
        ScanText.Text = "Scanning library…";
        _scanned = [];
        await LoadFolders();
        if (run.IsCancellationRequested) return;
        var found = new Progress<int>(n => { if (_scan == run) ScanText.Text = $"Scanning library: {n} found"; });
        try
        {
            var skipped = starting ? roots.Where(r => Paths.IsRemote(r) && _index.Knows(r) && !_index.Due(r)).ToList() : [];
            var failed = await _index.Scan(roots, found, run.Token, skipped);
            _scanned = roots.Except(failed).Except(skipped).ToList();
            _scannedAt = Environment.TickCount64;
            ScanText.Text = failed.Count == 0 ? "" : $"Couldn't reach {string.Join(", ", failed)}";
        }
        catch (OperationCanceledException) { return; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            ScanText.Text = "Couldn't reach the library folder";
        }
        if (_scan != run) return;
        _scan = null;
        KeepAwake();
        _thumbs.LookForCoversAgain();
        _ = MakeMissingCovers(_index.Items);
        if (_view == View.Home || _showingSearch) RenderKeepingPlace();
    }

    async void Library_Click(object sender, RoutedEventArgs e)
    {
        if (_view != View.Folder || _path.Length == 0 || Network.IsServerOnly(_path))
        {
            Say("Open the folder you want first");
            return;
        }
        if (!App.Confirm(this, $"Use this folder and everything in it as your library?\n\n{_path}")) return;
        _settings.Library = _path;
        _settings.Save();
        await Rescan();
    }

    async void Rescan_Click(object sender, RoutedEventArgs e) => await Rescan();

    void History_Click(object sender, RoutedEventArgs e)
    {
        if (!App.Confirm(this, "Forget where every video was left off?")) return;
        History.Clear();
        if (_path.Length > 0) Render();
        Say("Watch history cleared");
    }

    // ---- thumbnails

    async void Generate_Click(object sender, RoutedEventArgs e)
    {
        if (_bulk != null) { _coversStopped = true; StopBulk(); return; }
        _coversStopped = false;
        var root = _view == View.Folder ? _path : _settings.Library;
        if (root.Length == 0) return;

        var run = StartBulk();
        Progress.Text = "Finding videos…";
        try
        {
            var videos = await VideosIn(root, run.Token);
            if (run.IsCancellationRequested) return;
            if (videos.Count == 0) { StopBulk(); Say(Progress, "No videos there"); }
            else _thumbs.RequestBulk(videos);
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>Every video under a folder, taken from the library scan where that has just read it.</summary>
    async Task<List<Item>> VideosIn(string folder, CancellationToken token)
    {
        bool Holds(string root) => Paths.IsSame(root, folder) || Paths.IsInside(folder, root);
        List<Item> Remembered() => _index.Items.Where(i => Paths.IsInside(i.Path, folder)).ToList();

        if (_scan != null && LibraryRoots().Any(Holds))
        {
            Progress.Text = "Waiting for the library scan…";
            while (_scan != null) await Task.Delay(250, token);
        }
        if (Paths.IsRemote(folder) && _index.Knows(folder)) return Remembered(); // slow to read again
        if (Environment.TickCount64 - _scannedAt < ScanStaysFresh && _scanned.Any(Holds)) return Remembered();

        Progress.Text = "Finding videos…";
        return await Task.Run(() => Library.Walk(folder, token), token);
    }

    bool _coversStopped; // Stop was pressed, so don't start again by ourselves

    CancellationTokenSource StartBulk()
    {
        var run = _bulk = new CancellationTokenSource();
        KeepAwake();
        GenerateButton.Content = "Stop generating";
        return run;
    }

    /// <summary>Queues a thumbnail for each of these that has none yet. Ones already made are left alone.</summary>
    async Task MakeMissingCovers(IReadOnlyList<Item> videos)
    {
        if (_coversStopped) return;
        var missing = await Task.Run(() => Thumbnailer.WithoutPictures(videos));
        if (missing.Count == 0 || _coversStopped) return;
        if (_bulk == null) StartBulk();
        _thumbs.RequestBulk(missing);
    }

    void StopBulk()
    {
        _bulk?.Cancel();
        _bulk = null;
        KeepAwake();
        _thumbs.ClearBulk();
    }

    void ShowProgress(int left)
    {
        Progress.Text = left > 0 ? $"Thumbnails: {left} to go" : "";
        if (left > 0) return;
        _bulk = null;
        KeepAwake();
        GenerateButton.Content = "Generate all thumbnails";
    }

    async void Clear_Click(object sender, RoutedEventArgs e)
    {
        if (!App.Confirm(this, "Delete all cached thumbnails from this PC? Your videos are not touched.")) return;
        _coversStopped = true; // or they would all be made again straight away
        StopBulk();
        _thumbs.ClearVisible();
        // Thousands of files take a while to delete, so the window carries on meanwhile.
        Progress.Text = "Clearing thumbnails…";
        await Task.Run(Thumbnailer.ClearCache);
        _thumbs.ForgetPictures();
        foreach (var item in _index.Items.Concat(_items).Concat(_folders)) item.Thumb = null;
        _listings.Clear();
        Say(Progress, "Thumbnails cleared");
        if (_view == View.Folder && !_showingSearch) await Open(_path, false);
        else if (_path.Length > 0) Render();
    }

    // ---- the status window

    StatusWindow? _status;

    void Status_Click(object sender, RoutedEventArgs e)
    {
        if (_status == null)
        {
            _status = new StatusWindow(_thumbs) { Owner = this };
            _status.Closed += (_, _) => _status = null;
            _status.Show();
        }
        else _status.Activate();
    }

    public void CloseStatus() => _status?.Close();
}
