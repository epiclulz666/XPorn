using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Reel;

// The window itself: starting up, closing, the screens that sit over the folder view, and keys.
// The rest of it is in the other MainWindow files, one for each job.
public partial class MainWindow : Window
{
    enum View { Home, Folder, Favourites, Tag }

    readonly Settings _settings = Settings.Load();
    readonly LibraryIndex _index = LibraryIndex.Load();
    readonly Thumbnailer _thumbs;
    TaskCompletionSource? _unlocked;

    public MainWindow()
    {
        App.XpFrame(this);
        InitializeComponent();
        RestoreWindowPlace();
        ApplyLook();
        _thumbs = new Thumbnailer { Remembered = () => _index.Items };
        _thumbs.BulkRemaining += left => Dispatcher.BeginInvoke(() => ShowProgress(left));
        foreach (var list in new[] { Cards, ContinueList, FolderList, RecentList, FavouriteList }) list.ContextMenu = new ContextMenu();

        SetUpSidePane();
        SetUpSearch();
        StartTidying();
        if (_settings.StartScreen) ShowBoot();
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
        Closing += (_, _) =>
        {
            ShowBrowse(); // leaves the player, which saves the position and drops full screen
            RememberWindowPlace();
        };
        Activated += (_, _) => (LockScreen.Content as LockPage)?.FocusBox();
        Closed += (_, _) =>
        {
            _bulk?.Cancel();
            _scan?.Cancel();
            _settings.Save();
            _index.Flush();
            _thumbs.Dispose();
        };
    }

    // ---- where the window was

    void RestoreWindowPlace()
    {
        if (_settings.Window is [var left, var top, var width, var height] && width >= MinWidth && height >= MinHeight
            // Only if enough of the title bar would be on a screen to take hold of.
            && left + width > SystemParameters.VirtualScreenLeft + 100
            && left < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 100
            && top > SystemParameters.VirtualScreenTop - 10
            && top < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 40)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            (Left, Top, Width, Height) = (left, top, width, height);
        }
        if (_settings.Maximized)
        {
            WindowState = WindowState.Maximized;
            App.FitFrame(this); // nothing announces the change for a window that starts this way
        }
    }

    void RememberWindowPlace()
    {
        var bounds = RestoreBounds;
        if (bounds.IsEmpty) return; // never shown
        _settings.Window = [bounds.Left, bounds.Top, bounds.Width, bounds.Height];
        if (WindowState != WindowState.Minimized) _settings.Maximized = WindowState == WindowState.Maximized;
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

    // ---- the details and player screens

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

    /// <summary>Leaves the details or player screen and returns to the folder view.</summary>
    public void ShowBrowse()
    {
        if (Page.Content == null) return;
        SetPage(null);
        // Favourites, ratings and watch positions may all have changed.
        if (_view == View.Folder && !_showingSearch) _items.ForEach(Dress);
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

    // ---- keys and the extra mouse buttons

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
        if (e.Key == App.PanicKey) { e.Handled = true; App.Panic(); return; }
        if (e.Key == Key.F1) { e.Handled = true; Shortcuts.Show(this); return; }
        if (Page.Content is DetailsPage details)
        {
            if (e.Key is Key.Escape or Key.Back) { e.Handled = true; ShowBrowse(); }
            else details.HandleKey(e);
            return;
        }
        if (e.Key == Key.F5) { e.Handled = true; await Refresh(); }
        else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            SearchBox.Focus();
            SearchBox.SelectAll();
        }
        else if (e.Key == Key.Escape && SearchBox.Text.Length > 0) { e.Handled = true; SearchBox.Text = ""; }
        else if (e.Key == Key.Back && Keyboard.FocusedElement is not TextBox) { e.Handled = true; await GoBack(); }
    }

    protected override async void OnPreviewMouseDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseDown(e);
        if (e.ChangedButton != MouseButton.XButton1 || Locked) return;
        if (Page.Content is DetailsPage) { e.Handled = true; ShowBrowse(); }
        else if (Page.Content == null) await GoBack();
    }

    // Ctrl and the wheel change the thumbnail size, as in Explorer.
    protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
    {
        base.OnPreviewMouseWheel(e);
        if (Keyboard.Modifiers != ModifierKeys.Control || Page.Content != null || Locked || _boot != null) return;
        e.Handled = true;
        SizeSlider.Value += Math.Sign(e.Delta) * 20;
    }
}
