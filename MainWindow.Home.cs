using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace Reel;

// The home screen, the lists built from your own marks, and letting go of pictures not in use.
public partial class MainWindow
{
    const int HomeRow = 8;

    List<Item> _folders = [];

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
        if (_view == View.Home && !_showingSearch) Render();
    }

    // There can be hundreds, so covers are only fetched for the folders scrolled into view.
    void RequestFolderThumbs()
    {
        foreach (var item in FoldersInView()) _thumbs.Request(item);
    }

    IEnumerable<Item> FoldersInView()
    {
        if (!Home.IsVisible) yield break;
        foreach (var item in _folders)
        {
            if (FolderList.ItemContainerGenerator.ContainerFromItem(item) is not ListBoxItem { IsLoaded: true } card) continue;
            double top = card.TranslatePoint(new Point(), Home).Y;
            if (top < Home.ViewportHeight && top + card.ActualHeight > 0) yield return item;
        }
    }

    void Home_Scrolled(object sender, ScrollChangedEventArgs e) => RequestFolderThumbs();

    // ---- pictures in memory

    // A big library has far more pictures than would fit in memory, so those not on screen are
    // let go of once there are many. They load again from disk when scrolled back to.
    readonly DispatcherTimer _tidy = new() { Interval = TimeSpan.FromSeconds(1) };

    void StartTidying()
    {
        _tidy.Tick += (_, _) => { if (_thumbs.HoldingTooMany) _thumbs.Trim(CardsInUse()); };
        _tidy.Start();
    }

    // Everything that has a card at the moment, and so must keep its picture.
    HashSet<Item> CardsInUse()
    {
        var inUse = FoldersInView().ToHashSet();
        foreach (var list in new[] { Cards, ContinueList, RecentList, FavouriteList }) Collect(list);
        return inUse;

        void Collect(DependencyObject node)
        {
            if (node is ListBoxItem { DataContext: Item item }) { inUse.Add(item); return; }
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++) Collect(VisualTreeHelper.GetChild(node, i));
        }
    }

    // ---- what you've watched and marked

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
}
