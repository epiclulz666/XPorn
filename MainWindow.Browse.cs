using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using WpfToolkit.Controls;

namespace Reel;

// Opening folders, showing their cards, search and sorting.
public partial class MainWindow
{
    static readonly string[] Sorts = ["Name", "Newest", "Largest", "Rating"];

    readonly Stack<string> _history = new();
    List<Item> _items = [];
    string _path = "";
    View _view = View.Folder;
    int _load;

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
            ClearSearch();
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
                ClearSearch();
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
        ClearSearch();
        Render();
        RestorePosition();
    }

    void Render()
    {
        var query = SearchBox.Text.Trim();
        _showingSearch = query.Length > 0;
        bool home = _view == View.Home && !_showingSearch;

        StopPreview();
        _thumbs.ClearVisible();
        Home.Visibility = home ? Visibility.Visible : Visibility.Collapsed;
        Cards.Visibility = home ? Visibility.Collapsed : Visibility.Visible;
        Message.Visibility = Visibility.Collapsed;
        PathBox.Text = _showingSearch ? "Search results" : _view switch
        {
            View.Home => "Home",
            View.Favourites => "Favourites",
            View.Tag => $"Tag: {_tag}",
            _ => _path
        };
        BackButton.IsEnabled = _showingSearch || _view != View.Home;
        UpButton.IsEnabled = _view == View.Folder && !_showingSearch && Paths.Parent(_path) != null;
        ShuffleFolderButton.IsEnabled = _view == View.Folder && _path.Length > 0;

        if (home) FillHome();
        else FillCards(query);
    }

    void FillCards(string query)
    {
        bool searching = query.Length > 0;
        bool wholeLibrary = searching && _view is View.Home or View.Folder && _index.Items.Count > 0;

        IEnumerable<Item> source;
        if (_view == View.Favourites) source = Favourites();
        else if (_view == View.Tag) source = Tagged(_tag);
        else if (wholeLibrary) source = _settings.Sort == 0 ? _index.ByName : _index.Items;
        else source = _items;

        if (searching)
        {
            var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            source = source.Where(item => Matches(item, words));
        }

        var matches = source.ToList();
        matches.ForEach(Dress);
        var folders = matches.OrderByDescending(i => i.IsFolder);
        var list = wholeLibrary && _settings.Sort == 0 ? matches : (_settings.Sort switch // already in name order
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
        ShowMessage(searching ? "Nothing matches."
            : _view == View.Favourites ? "No favourites yet. Right-click a video to add one."
            : _view == View.Tag ? "Nothing has this tag."
            : "No folders or videos here.", false);
    }

    // Every word has to appear somewhere in the name, the folders it sits in or its tags.
    bool Matches(Item item, string[] words)
    {
        var below = _index.Below(item.Path);
        if (below.IsEmpty) below = item.Name;
        var tags = Tags.Get(item.Path);
        foreach (var word in words)
            if (!below.Contains(word, StringComparison.OrdinalIgnoreCase)
                && !tags.Any(t => t.Contains(word, StringComparison.OrdinalIgnoreCase))) return false;
        return true;
    }

    static void Dress(Item item)
    {
        if (item.IsFolder) return;
        item.Progress = History.Fraction(item.Path);
        item.ResumeAt = History.Position(item.Path);
        Marks.Apply(item);
    }

    static string Count(int number, string noun) => number == 1 ? $"1 {noun}" : $"{number} {noun}s";

    void ShowMessage(string text, bool choose)
    {
        MessageText.Text = text;
        ChooseButton.Visibility = choose ? Visibility.Visible : Visibility.Collapsed;
        Message.Visibility = Visibility.Visible;
    }

    // ---- getting around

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
        if (_view == View.Folder && !_showingSearch) await Open(_path, false);
        else await Rescan();
    }

    async void Back_Click(object sender, RoutedEventArgs e) => await GoBack();

    async void Up_Click(object sender, RoutedEventArgs e)
    {
        if (Paths.Parent(_path) is { } parent) await Open(parent, back: true);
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

    // ---- search and sort

    // Searching a big library on every letter makes typing stick, so it waits for a short pause.
    readonly DispatcherTimer _searchWait = new() { Interval = TimeSpan.FromMilliseconds(150) };
    // Whether the cards showing are search results.
    bool _showingSearch;
    bool _clearing;

    void SetUpSearch()
    {
        _searchWait.Tick += (_, _) => SearchNow();
        SearchBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; SearchNow(); } };
    }

    void SearchNow()
    {
        _searchWait.Stop();
        if (_path.Length == 0 && _index.Items.Count == 0) return;
        Render();
        Scroller?.ScrollToTop();
    }

    void Search_Changed(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_clearing) return;
        _searchWait.Stop();
        if (SearchBox.Text.Trim().Length == 0)
        {
            // Back to where you were before searching.
            if (!_showingSearch) return;
            Render();
            RestorePosition();
            return;
        }
        if (!_showingSearch) RememberPosition();
        _searchWait.Start();
    }

    // Empties the search box without drawing anything; the caller does that.
    void ClearSearch()
    {
        _searchWait.Stop();
        _clearing = true;
        SearchBox.Text = "";
        _clearing = false;
    }

    void Sort_Click(object sender, RoutedEventArgs e)
    {
        _settings.Sort = (_settings.Sort + 1) % Sorts.Length;
        SortButton.Content = "Sort: " + Sorts[_settings.Sort];
        if (_path.Length > 0) Render();
    }

    // ---- cards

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
        var panel = Find<VirtualizingWrapPanel>(Cards);
        if (panel != null)
            panel.ItemSize = new Size(_settings.CardWidth, Math.Round((_settings.CardWidth - 28) * 9 / 16 + 74));
    }

    static T? Find<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T wanted) return wanted;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (Find<T>(VisualTreeHelper.GetChild(root, i)) is { } found) return found;
        return null;
    }

    // ---- hover previews

    CancellationTokenSource? _hover;
    Item? _hovered;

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
}
