using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;
using WpfToolkit.Controls;

namespace Reel;

public partial class MainWindow : Window
{
    enum View { Home, Folder, Favourites, Tag }

    static readonly string[] Sorts = ["Name", "Newest", "Largest", "Rating"];
    const int HomeRow = 8;

    readonly Settings _settings = Settings.Load();
    readonly LibraryIndex _index = LibraryIndex.Load();
    readonly Thumbnailer _thumbs;
    readonly Stack<string> _history = new();
    List<Item> _items = [];
    string _path = "";
    View _view = View.Folder;
    Item? _menuItem;
    int _load;
    CancellationTokenSource? _bulk;
    CancellationTokenSource? _scan;
    // The library folders the last scan read in full, and when, so Generate all needn't read them again.
    List<string> _scanned = [];
    long _scannedAt;
    const int ScanStaysFresh = 10 * 60 * 1000;

    CancellationTokenSource? _hover;
    Item? _hovered;
    TaskCompletionSource? _unlocked;
    List<Item> _folders = [];
    public MainWindow()
    {
        App.XpFrame(this);
        InitializeComponent();
        ApplyLook();
        _thumbs = new Thumbnailer { Remembered = () => _index.Items };
        _thumbs.BulkRemaining += left => Dispatcher.BeginInvoke(() => ShowProgress(left));
        foreach (var list in new[] { Cards, ContinueList, FolderList, RecentList, FavouriteList }) list.ContextMenu = new ContextMenu();

        SizeSlider.Value = _settings.CardWidth;
        _settings.Sort = Math.Clamp(_settings.Sort, 0, Sorts.Length - 1);
        SortButton.Content = "Sort: " + Sorts[_settings.Sort];
        ShowBoot();
        ShowPlaces();
        ShowTags();
        Tags.Changed += () =>
        {
            ShowTags();
            if (_view == View.Tag && Page.Content == null) Render();
        };
        Loaded += async (_, _) =>
        {
            ApplySize();
            if (LockPage.IsSet(_settings))
            {
                Lock();
                await _unlocked!.Task;
            }
            if (_settings.Root.Length == 0)
            {
                ShowMessage("Choose the folder on your NAS, or type a path like \\\\NAS\\videos above and press Enter.", true);
                return;
            }
            // Opening the folder first brings up the NAS sign-in if it is needed.
            await Open(_settings.Root, remember: false);
            if (_path.Length == 0) return;
            Show(View.Home);
            await Rescan(starting: true);
        };
        Closing += (_, _) => ShowBrowse();
        Activated += (_, _) => (LockScreen.Content as LockPage)?.FocusBox();
        Closed += (_, _) =>
        {
            _bulk?.Cancel();
            _scan?.Cancel();
            _settings.Save();
            _thumbs.Dispose();
        };
    }

    // ---- the start-up screen

    XpBoot? _boot;

    // Covers the whole window, title bar included, while the library loads behind it.
    void ShowBoot()
    {
        var root = (Grid)Content;
        var boot = _boot = new XpBoot();
        Tag = "boot";
        root.Children.Add(boot);
        boot.Finished += () =>
        {
            root.Children.Remove(boot);
            _boot = null;
            Tag = null;
            (LockScreen.Content as LockPage)?.FocusBox();
        };
    }

    // ---- what is on screen

    async Task Open(string path, bool remember = true, bool back = false)
    {
        path = path.Trim().Trim('"');
        if (Paths.IsRemote(path)) path = path.TrimEnd('/');
        else
        {
            path = path.Replace('/', '\\');
            if (path.Length > 3) path = path.TrimEnd('\\');
        }
        if (path.Length == 0) return;

        int load = ++_load;
        RememberPosition();
        // Going back, or refreshing, puts you where you were; going into a folder starts at the top.
        bool keepPlace = back || (_view == View.Folder && Paths.IsSame(path, _path));
        var seen = Listing(path);
        bool fromHome = _view == View.Home;
        _view = View.Folder;
        _thumbs.ClearVisible();

        // Going back shows what was there at once, then checks it for changes.
        bool shown = back && seen != null;
        if (shown)
        {
            _path = path;
            _items = seen!;
            SearchBox.Text = "";
            Render();
            RestorePosition();
        }
        else
        {
            Home.Visibility = Visibility.Collapsed;
            Cards.Visibility = Visibility.Visible;
            ShowMessage("Loading…", false);
            Cards.ItemsSource = null;
        }

        List<Item>? items = null;
        string? error = null;
        for (int attempt = 0; attempt < 2 && items == null; attempt++)
        {
            try { items = await Task.Run(() => Library.List(path)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                error = e.Message;
                if (load != _load) return;
                // A share that needs credentials gets the Windows sign-in prompt, then one retry.
                if (attempt > 0 || !path.StartsWith(@"\\")) break;
                try
                {
                    if (!Network.SignIn(new WindowInteropHelper(this).Handle, path)) break;
                }
                catch (IOException signIn) { error = signIn.Message; break; }
            }
        }
        if (load != _load) return;

        if (items == null)
        {
            _items = [];
            PathBox.Text = path;
            ShowMessage($"Couldn't open that folder.\n{error}", true);
            return;
        }

        // An empty entry stands for the home screen.
        if (remember && (fromHome || (_path.Length > 0 && _path != path))) _history.Push(fromHome ? "" : _path);
        _path = path;
        if (seen != null) items = Reuse(items, seen);
        bool unchanged = shown && items.SequenceEqual(seen!);
        _items = items;
        KeepListing(path, items);
        if (_index.Update(path, items) is { Count: > 0 } added) _ = MakeMissingCovers(added);
        if (_settings.Root.Length == 0 || !path.StartsWith(_settings.Root, StringComparison.OrdinalIgnoreCase))
            _settings.Root = path;
        bool newLibrary = _settings.Library.Length == 0 && !Network.IsServerOnly(path);
        if (newLibrary) _settings.Library = path;
        _settings.Save();

        if (!unchanged)
        {
            if (shown) RenderKeepingPlace();
            else
            {
                SearchBox.Text = "";
                Render();
                if (keepPlace) RestorePosition();
                else Scroller?.ScrollToTop();
            }
        }
        // The first folder chosen becomes the library. At start-up the scan is started by the caller.
        if (newLibrary && remember) await Rescan();
    }

    void Show(View view)
    {
        _load++; // abandons a folder that is still loading
        RememberPosition();
        _view = view;
        if (SearchBox.Text.Length > 0) SearchBox.Text = ""; // renders
        else Render();
        RestorePosition();
    }

    void Render()
    {
        var query = SearchBox.Text.Trim();
        bool home = _view == View.Home && query.Length == 0;

        StopPreview();
        _thumbs.ClearVisible();
        Home.Visibility = home ? Visibility.Visible : Visibility.Collapsed;
        Cards.Visibility = home ? Visibility.Collapsed : Visibility.Visible;
        Message.Visibility = Visibility.Collapsed;
        PathBox.Text = query.Length > 0 ? "Search results" : _view switch
        {
            View.Home => "Home",
            View.Favourites => "Favourites",
            View.Tag => $"Tag: {_tag}",
            _ => _path
        };
        BackButton.IsEnabled = query.Length > 0 || _view != View.Home;
        UpButton.IsEnabled = _view == View.Folder && query.Length == 0 && ParentOf(_path) != null;
        ShuffleFolderButton.IsEnabled = _view == View.Folder && _path.Length > 0;

        if (home) FillHome();
        else FillCards(query);
    }

    void FillCards(string query)
    {
        IEnumerable<Item> source;
        if (_view == View.Favourites) source = Favourites();
        else if (_view == View.Tag) source = Tagged(_tag);
        else if (query.Length > 0 && _index.Items.Count > 0) source = _index.Items;
        else source = _items;

        if (query.Length > 0)
        {
            // Every word has to appear somewhere in the name or the folders it sits in.
            var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            source = source.Where(i =>
            {
                var text = (_index.Below(i.Path) ?? i.Name) + " " + string.Join(" ", Tags.Get(i.Path));
                return words.All(w => text.Contains(w, StringComparison.CurrentCultureIgnoreCase));
            });
        }

        var matches = source.ToList();
        matches.ForEach(Dress);
        var folders = matches.OrderByDescending(i => i.IsFolder);
        var list = (_settings.Sort switch
        {
            1 => folders.ThenByDescending(i => i.Modified),
            2 => folders.ThenByDescending(i => i.Size),
            3 => folders.ThenByDescending(i => i.Stars).ThenBy(i => i.Name, Library.Natural),
            _ => folders.ThenBy(i => i.Name, Library.Natural)
        }).ToList();
        Cards.ItemsSource = list;
        Dispatcher.BeginInvoke(ApplySize, DispatcherPriority.Loaded);

        int count = list.Count(i => i.IsFolder);
        Status.Text = count > 0 ? $"{Count(count, "folder")} · {Count(list.Count - count, "video")}" : Count(list.Count, "video");
        if (list.Count > 0) return;
        ShowMessage(query.Length > 0 ? "Nothing matches."
            : _view == View.Favourites ? "No favourites yet. Right-click a video to add one."
            : _view == View.Tag ? "Nothing has this tag."
            : "No folders or videos here.", false);
    }

    void FillHome()
    {
        var watching = Watching().Take(HomeRow).ToList();
        var recent = _index.Items.OrderByDescending(i => i.Added).Take(HomeRow).ToList();
        var favourites = Favourites().OrderByDescending(i => i.Stars).ThenBy(i => i.Name, Library.Natural).Take(HomeRow).ToList();

        Row(ContinueRow, ContinueList, watching);
        Row(FolderRow, FolderList, _folders);
        Row(RecentRow, RecentList, recent);
        Dispatcher.BeginInvoke(RequestFolderThumbs, DispatcherPriority.Loaded);
        Row(FavouriteRow, FavouriteList, favourites);

        Status.Text = $"{Count(_index.Items.Count, "video")} in your library";
        if (watching.Count + _folders.Count + recent.Count + favourites.Count == 0)
            ShowMessage(_scan != null ? "Looking through your library…" : "Nothing in your library yet.", false);

        void Row(FrameworkElement row, ListBox list, List<Item> items)
        {
            items.ForEach(Dress);
            list.ItemsSource = items;
            row.Visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    // Every folder at the top of the library, listed off the UI thread as the NAS can be slow.
    async Task LoadFolders()
    {
        var roots = LibraryRoots();
        var folders = await Task.Run(() => roots.SelectMany(root =>
        {
            try { return Library.List(root).Where(i => i.IsFolder); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return []; }
        }).OrderBy(i => i.Name, Library.Natural).ToList());

        if (folders.Select(f => f.Path).SequenceEqual(_folders.Select(f => f.Path))) return;
        var old = _folders.ToDictionary(f => f.Path, StringComparer.OrdinalIgnoreCase);
        _folders = folders.Select(f => old.GetValueOrDefault(f.Path) ?? f).ToList();
        if (_view == View.Home && SearchBox.Text.Length == 0) Render();
    }

    // There can be hundreds, so covers are only fetched for the folders scrolled into view.
    void RequestFolderThumbs()
    {
        if (!Home.IsVisible) return;
        foreach (var item in _folders)
        {
            if (FolderList.ItemContainerGenerator.ContainerFromItem(item) is not ListBoxItem { IsLoaded: true } card) continue;
            double top = card.TranslatePoint(new Point(), Home).Y;
            if (top < Home.ViewportHeight && top + card.ActualHeight > 0) _thumbs.Request(item);
        }
    }

    void Home_Scrolled(object sender, ScrollChangedEventArgs e) => RequestFolderThumbs();
    IEnumerable<Item> Watching()
    {
        foreach (var (path, entry) in History.Recent())
        {
            if (_index.Find(path) is { } known) yield return known;
            // Outside the library. Inside it but missing means deleted or renamed.
            else if (entry.Size > 0 && !_index.Covers(path))
                yield return LibraryIndex.ToItem(path, entry.Size, entry.Modified, entry.Modified);
        }
    }
    IEnumerable<Item> Favourites()
    {
        foreach (var (path, mark) in Marks.Favourites)
        {
            if (_index.Find(path) is { } known) yield return known;
            // Gone from the library means deleted or renamed; outside it, we can't tell.
            else if (!_index.Covers(path))
                yield return LibraryIndex.ToItem(path, mark.Size, mark.Modified, mark.Modified);
        }
    }

    static void Dress(Item item)
    {
        if (item.IsFolder) return;
        item.Progress = History.Fraction(item.Path);
        item.ResumeAt = History.Position(item.Path);
        Marks.Apply(item);
    }

    static string? ParentOf(string path) => Paths.Parent(path);

    static string Count(int number, string noun) => number == 1 ? $"1 {noun}" : $"{number} {noun}s";

    void ShowMessage(string text, bool choose)
    {
        MessageText.Text = text;
        ChooseButton.Visibility = choose ? Visibility.Visible : Visibility.Collapsed;
        Message.Visibility = Visibility.Visible;
    }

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
        if (_view == View.Home || SearchBox.Text.Length > 0) RenderKeepingPlace();
    }

    async void Library_Click(object sender, RoutedEventArgs e)
    {
        if (_view != View.Folder || _path.Length == 0 || Network.IsServerOnly(_path))
        {
            ScanText.Text = "Open the folder you want first";
            return;
        }
        if (!App.Confirm(this, $"Use this folder and everything in it as your library?\n\n{_path}")) return;
        _settings.Library = _path;
        _settings.Save();
        await Rescan();
    }

    async void Rescan_Click(object sender, RoutedEventArgs e) => await Rescan();

    // ---- shuffle

    async void ShuffleLibrary_Click(object sender, RoutedEventArgs e) => await Shuffle(_index.Items);

    async void ShuffleFolder_Click(object sender, RoutedEventArgs e)
    {
        var folder = _path;
        if (_index.Covers(folder) || _index.Roots.Any(r => Paths.IsSame(r, folder)))
        {
            await Shuffle(_index.Items.Where(i => Paths.IsInside(i.Path, folder)).ToList());
            return;
        }
        // Outside the library: go and look.
        int load = _load;
        ScanText.Text = "Finding videos to shuffle…";
        var videos = await Task.Run(() => Library.Walk(folder, CancellationToken.None).ToList());
        ScanText.Text = "";
        if (load == _load && Page.Content == null && !Locked) await Shuffle(videos);
    }

    Task Shuffle(IReadOnlyCollection<Item> videos)
    {
        if (videos.Count == 0) ScanText.Text = "Nothing to shuffle yet";
        else
        {
            var list = videos.OrderBy(_ => Random.Shared.Next()).ToList();
            ShowPlayer(list, 0, History.Position(list[0].Path));
        }
        return Task.CompletedTask;
    }

    // ---- opening videos

    async Task OpenFrom(ListBox list)
    {
        if (list.SelectedItem is not Item item) return;
        if (item.IsFolder)
        {
            bool fromHome = list == FolderList;
            if (fromHome) _history.Clear();
            await Open(item.Path, remember: !fromHome);
            return;
        }

        var videos = ((IEnumerable<Item>)list.ItemsSource).Where(i => !i.IsFolder).ToList();
        // Keep watching goes straight back in; everywhere else shows the details first.
        if (list == ContinueList) Resume(videos, videos.IndexOf(item));
        else ShowDetails(item, videos);
    }

    void Resume(List<Item> videos, int index) => ShowPlayer(videos, index, History.Position(videos[index].Path));

    void KeepWatching_Click(object sender, RoutedEventArgs e)
    {
        var videos = Watching().ToList();
        if (videos.Count > 0) Resume(videos, 0);
        else ScanText.Text = "Nothing part-watched yet";
    }
    void ShowDetails(Item item, List<Item> videos)
    {
        Marks.Apply(item);
        var details = new DetailsPage(item, _thumbs);
        details.Back += ShowBrowse;
        details.Play += startAt => ShowPlayer(videos, videos.IndexOf(item), startAt);
        SetPage(details);
    }

    void ShowPlayer(List<Item> videos, int index, double startAt)
    {
        var player = new PlayerPage(videos, index, startAt, _settings, _thumbs);
        // Back goes to the details of whatever was playing last.
        player.Back += () => ShowDetails(player.Current, videos);
        SetPage(player);
    }

    void Surf_Click(object sender, RoutedEventArgs e)
    {
        var videos = (_index.Items.Count > 0 ? _index.Items : _items.Where(i => !i.IsFolder))
            .OrderBy(_ => Random.Shared.Next()).ToList();
        if (videos.Count == 0) ScanText.Text = "Nothing to surf yet";
        else ShowSpecial(new PlayerPage(videos, 0, 0, _settings, _thumbs, PlayMode.Surf));
    }

    void Reel_Click(object sender, RoutedEventArgs e)
    {
        var moments = Bookmarks.All
            .SelectMany(b => Known(b.Key) is { } item ? b.Value.Select(at => (item, at)) : [])
            .OrderBy(_ => Random.Shared.Next()).ToList();
        if (moments.Count == 0) ScanText.Text = "Bookmark some moments first (press B while watching)";
        else ShowSpecial(new PlayerPage(moments.Select(x => x.item).ToList(), 0, 0, _settings, _thumbs,
            PlayMode.Reel, moments.Select(x => x.at).ToList()));
    }

    // Surfing and the reel go straight back to browsing.
    void ShowSpecial(PlayerPage player)
    {
        player.Back += ShowBrowse;
        SetPage(player);
    }

    // Null for a video that has gone from the library.
    Item? Known(string path) => _index.Find(path)
        ?? (_index.Covers(path) ? null : LibraryIndex.ToItem(path, 0, default, default));

    // ---- tags

    string _tag = "";

    IEnumerable<Item> Tagged(string tag)
    {
        foreach (var (path, entry) in Tags.With(tag))
        {
            if (_index.Find(path) is { } known) yield return known;
            else if (!_index.Covers(path)) yield return LibraryIndex.ToItem(path, entry.Size, entry.Modified, entry.Modified);
        }
    }

    void ShowTags()
    {
        TagList.Children.Clear();
        foreach (var (name, count) in Tags.All())
        {
            var link = new Button { Style = (Style)FindResource("TaskLink"), Content = $"{name} ({count})" };
            link.Click += (_, _) => { _tag = name; Show(View.Tag); };
            TagList.Children.Add(link);
        }
        TagBox.Visibility = TagList.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Leaves the details or player screen and returns to the folder view.</summary>
    public void ShowBrowse()
    {
        if (Page.Content == null) return;
        SetPage(null);
        // Favourites, ratings and watch positions may all have changed.
        if (_view == View.Folder && SearchBox.Text.Length == 0) _items.ForEach(Dress);
        else RenderKeepingPlace();
    }

    void SetPage(UserControl? page)
    {
        StopPreview();
        var old = Page.Content;
        (old as DetailsPage)?.Leave();
        (old as PlayerPage)?.Leave();

        Page.Content = page;
        _thumbs.Paused = page is PlayerPage or DetailsPage; // both want the NAS to themselves
        Page.Visibility = page == null ? Visibility.Collapsed : Visibility.Visible;
        Browse.Visibility = page == null ? Visibility.Visible : Visibility.Hidden;

        if (old is PlayerPage player)
        {
            // Freed after the video surface has left the screen.
            Dispatcher.BeginInvoke(player.Release, DispatcherPriority.Background);
            Activate();
        }
    }

    // ---- mouse and keys

    async void CardsDoubleClick(object sender, MouseButtonEventArgs e)
    {
        // Ignore double-clicks on the scrollbar or empty space.
        var list = (ListBox)sender;
        if (ItemsControl.ContainerFromElement(list, (DependencyObject)e.OriginalSource) is ListBoxItem) await OpenFrom(list);
    }

    async void CardsKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; await OpenFrom((ListBox)sender); }
    }

    protected override async void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        // Any key skips the start-up screen; the panic key still hides the app.
        if (_boot != null)
        {
            e.Handled = true;
            if (e.Key == App.PanicKey) WindowState = WindowState.Minimized;
            else _boot.Skip();
            return;
        }
        if (Locked)
        {
            if (e.Key == App.PanicKey) { e.Handled = true; WindowState = WindowState.Minimized; }
            return;
        }
        if (Page.Content is PlayerPage player) { player.HandleKey(e); return; }
        if (Page.Content is DetailsPage details)
        {
            if (e.Key == App.PanicKey) { e.Handled = true; App.Panic(); }
            else if (e.Key is Key.Escape or Key.Back) { e.Handled = true; ShowBrowse(); }
            else details.HandleKey(e);
            return;
        }
        if (e.Key == App.PanicKey) { e.Handled = true; App.Panic(); }
        else if (e.Key == Key.F5) { e.Handled = true; await Refresh(); }
        else if (e.Key == Key.Back && Keyboard.FocusedElement is not TextBox) { e.Handled = true; await GoBack(); }
    }

    protected override async void OnPreviewMouseDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseDown(e);
        if (e.ChangedButton != MouseButton.XButton1 || Locked) return;
        if (Page.Content is DetailsPage) { e.Handled = true; ShowBrowse(); }
        else if (Page.Content == null) await GoBack();
    }

    async Task GoBack()
    {
        if (SearchBox.Text.Length > 0) SearchBox.Text = "";
        else if (_view is View.Favourites or View.Tag) Show(View.Home);
        else if (_view == View.Home) return;
        else if (_history.TryPop(out var previous) && previous.Length > 0) await Open(previous, remember: false, back: true);
        else Show(View.Home);
    }

    async Task Refresh()
    {
        if (_view == View.Folder && SearchBox.Text.Length == 0) await Open(_path, false);
        else await Rescan();
    }

    async void Back_Click(object sender, RoutedEventArgs e) => await GoBack();

    async void Up_Click(object sender, RoutedEventArgs e)
    {
        if (ParentOf(_path) is { } parent) await Open(parent, back: true);
    }

    async void Refresh_Click(object sender, RoutedEventArgs e) => await Refresh();

    void Home_Click(object sender, RoutedEventArgs e) => Show(View.Home);

    void Favourites_Click(object sender, RoutedEventArgs e) => Show(View.Favourites);

    async void Browse_Click(object sender, RoutedEventArgs e)
    {
        var folder = _path.Length > 0 ? _path : _settings.Root;
        if (folder.Length > 0) await Open(folder, false);
    }

    async void Path_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) await Open(PathBox.Text);
    }

    async void Choose_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Choose your video folder" };
        if (dialog.ShowDialog(this) == true) await Open(dialog.FolderName);
    }

    void Search_Changed(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_path.Length > 0 || _index.Items.Count > 0) Render();
    }

    void Sort_Click(object sender, RoutedEventArgs e)
    {
        _settings.Sort = (_settings.Sort + 1) % Sorts.Length;
        SortButton.Content = "Sort: " + Sorts[_settings.Sort];
        if (_path.Length > 0) Render();
    }

    void History_Click(object sender, RoutedEventArgs e)
    {
        if (!App.Confirm(this, "Forget where every video was left off?")) return;
        History.Clear();
        if (_path.Length > 0) Render();
    }

    // ---- cards

    void Card_Loaded(object sender, RoutedEventArgs e) => RequestThumb(sender);
    void Card_Changed(object sender, DependencyPropertyChangedEventArgs e) => RequestThumb(sender);

    void RequestThumb(object sender)
    {
        if (sender is not FrameworkElement { DataContext: Item item, IsLoaded: true }) return;
        if (item.IsFolder && _view == View.Home) Dispatcher.BeginInvoke(RequestFolderThumbs, DispatcherPriority.Loaded);
        else _thumbs.Request(item);
    }

    void Size_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsInitialized) return; // the slider fires while the window is still being built
        _settings.CardWidth = e.NewValue;
        if (IsLoaded) ApplySize();
    }

    void ApplySize()
    {
        var panel = FindPanel(Cards);
        if (panel != null)
            panel.ItemSize = new Size(_settings.CardWidth, Math.Round((_settings.CardWidth - 28) * 9 / 16 + 74));
    }

    static VirtualizingWrapPanel? FindPanel(DependencyObject root)
    {
        if (root is VirtualizingWrapPanel panel) return panel;
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindPanel(System.Windows.Media.VisualTreeHelper.GetChild(root, i)) is { } found) return found;
        return null;
    }

    async void Generate_Click(object sender, RoutedEventArgs e)
    {
        if (_bulk != null) { _coversStopped = true; StopBulk(); return; }
        _coversStopped = false;
        var root = _view == View.Folder ? _path : _settings.Library;
        if (root.Length == 0) return;

        var run = _bulk = new CancellationTokenSource();
        KeepAwake();
        GenerateButton.Content = "Stop generating";
        Progress.Text = "Finding videos…";
        try
        {
            var videos = await VideosIn(root, run.Token);
            if (run.IsCancellationRequested) return;
            if (videos.Count == 0) StopBulk();
            else _thumbs.RequestBulk(videos);
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>Every video under a folder, taken from the library scan where that has just read it.</summary>
    async Task<List<Item>> VideosIn(string folder, CancellationToken token)
    {
        bool Holds(string root) => Paths.IsSame(root, folder) || Paths.IsInside(folder, root);

        if (_scan != null && LibraryRoots().Any(Holds))
        {
            Progress.Text = "Waiting for the library scan…";
            while (_scan != null) await Task.Delay(250, token);
        }
        if (Paths.IsRemote(folder) && _index.Knows(folder)) // remembered, and slow to read again
            return _index.Items.Where(i => Paths.IsInside(i.Path, folder)).ToList();
        if (Environment.TickCount64 - _scannedAt < ScanStaysFresh && _scanned.Any(Holds))
            return _index.Items.Where(i => Paths.IsInside(i.Path, folder)).ToList();

        Progress.Text = "Finding videos…";
        return await Task.Run(() => Library.Walk(folder, token).ToList(), token);
    }

    bool _coversStopped; // Stop was pressed, so don't start again by ourselves

    /// <summary>Queues a thumbnail for each of these that has none yet. Ones already made are left alone.</summary>
    async Task MakeMissingCovers(IReadOnlyList<Item> videos)
    {
        if (_coversStopped) return;
        var missing = await Task.Run(() => videos.Where(Thumbnailer.NeedsPicture).ToList());
        if (missing.Count == 0 || _coversStopped) return;
        if (_bulk == null)
        {
            _bulk = new CancellationTokenSource();
            KeepAwake();
            GenerateButton.Content = "Stop generating";
        }
        _thumbs.RequestBulk(missing);
    }

    void StopBulk()
    {
        _bulk?.Cancel();
        _bulk = null;
        KeepAwake();
        _thumbs.ClearBulk();
    }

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

    void ShowProgress(int left)
    {
        Progress.Text = left > 0 ? $"Thumbnails: {left} to go" : "";
        if (left > 0) return;
        _bulk = null;
        KeepAwake();
        GenerateButton.Content = "Generate all thumbnails";
    }

    // ---- hover previews

    async void Card_Enter(object sender, MouseEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: Item { IsFolder: false } item }) return;
        StopPreview();
        var run = _hover = new CancellationTokenSource();
        _hovered = item;
        try
        {
            // Only once the mouse has settled, so passing over cards costs nothing.
            await Task.Delay(500, run.Token);
            for (int i = 0; !run.IsCancellationRequested; i = (i + 1) % Thumbnailer.SceneCount)
            {
                var frame = await Task.Run(() => _thumbs.Preview(item, i));
                if (run.IsCancellationRequested || frame == null) break;
                item.Preview = frame;
                await Task.Delay(700, run.Token);
            }
        }
        catch (Exception) { } // a file that can't be previewed just keeps its thumbnail
    }

    void Card_Leave(object sender, MouseEventArgs e) => StopPreview();

    void StopPreview()
    {
        _hover?.Cancel();
        _hover = null;
        if (_hovered != null) _hovered.Preview = null;
        _hovered = null;
    }

    // ---- PIN lock

    public bool Locked => LockScreen.Content != null;

    public void Lock()
    {
        if (Locked || !LockPage.IsSet(_settings)) return;
        ShowBrowse();
        CloseStatus(); // it lists file names
        StopPreview();
        _unlocked = new TaskCompletionSource();
        var page = new LockPage(_settings);
        page.Unlocked += () =>
        {
            LockScreen.Content = null;
            LockScreen.Visibility = Visibility.Collapsed;
            Browse.Visibility = Visibility.Visible;
            _unlocked.TrySetResult();
        };
        LockScreen.Content = page;
        LockScreen.Visibility = Visibility.Visible;
        Browse.Visibility = Visibility.Hidden;
    }

    void Lock_Click(object sender, RoutedEventArgs e)
    {
        if (LockPage.IsSet(_settings)) Lock();
        else ScanText.Text = "Set a PIN first";
    }

    void Pin_Click(object sender, RoutedEventArgs e)
    {
        if (LockPage.IsSet(_settings))
        {
            if (App.AskPin(this, "Type your current PIN.") is not { } current) return;
            if (!LockPage.Matches(_settings, current)) { ScanText.Text = "That PIN isn't right"; return; }
        }
        var ask = LockPage.IsSet(_settings)
            ? "Type a new PIN of at least 4 characters, or leave it empty to remove the lock."
            : "Choose a PIN of at least 4 characters.";
        if (App.AskPin(this, ask) is not { } pin) return;
        if (pin.Length is > 0 and < 4) { ScanText.Text = "PIN not changed: it needs at least 4 characters"; return; }
        if (pin.Length > 0 && App.AskPin(this, "Type the new PIN again.") != pin) { ScanText.Text = "PIN not changed: they didn't match"; return; }
        if (pin.Length == 0 && !LockPage.IsSet(_settings)) return;
        LockPage.SetPin(_settings, pin);
        ScanText.Text = pin.Length == 0 ? "PIN lock removed" : "PIN lock is on";
    }
    // ---- right-click menu

    // Only offer the menu over a card, built to suit that card.
    void Menu_Opening(object sender, ContextMenuEventArgs e)
    {
        var list = (ListBox)sender;
        if (ItemsControl.ContainerFromElement(list, (DependencyObject)e.OriginalSource) is not ListBoxItem { DataContext: Item item })
        {
            e.Handled = true;
            return;
        }
        _menuItem = item;
        var menu = list.ContextMenu!;
        menu.Items.Clear();
        if (list == ContinueList)
        {
            Add("Show details", () => ShowDetails(item, [item]));
            Add("Remove from Keep watching", () => { History.Forget(item.Path); Render(); });
            menu.Items.Add(new Separator());
        }
        if (!item.IsFolder)
        {
            Add(item.Favourite ? "Remove from favourites" : "Add to favourites", () => Mark(() => Marks.ToggleFavourite(item)));
            Add("Tags…", () => TagDialog.Edit(this, item));
            menu.Items.Add(new Separator());
            for (int stars = 5; stars >= 1; stars--)
            {
                int value = stars;
                Add(new string('★', value), () => Mark(() => Marks.Rate(item, value)));
            }
            if (item.Stars > 0) Add("No rating", () => Mark(() => Marks.Rate(item, 0)));
            menu.Items.Add(new Separator());
        }
        Add("New thumbnail", Regenerate);
        if (!Paths.IsRemote(item.Path)) Add("Show in Explorer", () => Process.Start("explorer.exe", $"/select,\"{_menuItem.Path}\""));

        void Add(string header, Action action)
        {
            var entry = new MenuItem { Header = header };
            entry.Click += (_, _) => action();
            menu.Items.Add(entry);
        }
    }

    void Mark(Action change)
    {
        change();
        // These views are lists of marked videos, or ordered by rating.
        if (_view != View.Folder || _settings.Sort == 3) Render();
    }

    async void Regenerate()
    {
        if (_menuItem is not { } item) return;
        if (!item.IsFolder) { await _thumbs.Regenerate(item); return; }
        if (await Task.Run(() => Library.Cover(item.Path)) is not { } cover) return;
        await _thumbs.Regenerate(cover);
        item.Thumb = cover.Thumb;
    }

    async void Clear_Click(object sender, RoutedEventArgs e)
    {
        if (!App.Confirm(this, "Delete all cached thumbnails from this PC? Your videos are not touched.")) return;
        _coversStopped = true; // or they would all be made again straight away
        StopBulk();
        _thumbs.ClearVisible();
        Thumbnailer.ClearCache();
        _index.Items.ForEach(i => i.Thumb = null);
        _listings.Clear();
        _items.ForEach(i => i.Thumb = null);
        if (_view == View.Folder && SearchBox.Text.Length == 0) await Open(_path, false);
        else if (_path.Length > 0) Render();
    }
}
