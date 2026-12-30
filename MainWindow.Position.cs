using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace Reel;

// Where you were in each list, and what was in the folders just visited, so going back is instant.
public partial class MainWindow
{
    readonly Dictionary<string, double> _positions = new(StringComparer.OrdinalIgnoreCase);

    // Only the last few, as their pictures stay in memory with them.
    const int ListingsKept = 12;
    readonly List<(string Path, List<Item> Items)> _listings = [];

    string Here => _view switch
    {
        View.Folder => _path,
        View.Tag => $"tag:{_tag}",
        _ => _view.ToString()
    };

    ScrollViewer? Scroller => _view == View.Home ? Home : FindScroller(Cards);

    static ScrollViewer? FindScroller(DependencyObject root)
    {
        if (root is ScrollViewer scroller) return scroller;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindScroller(VisualTreeHelper.GetChild(root, i)) is { } found) return found;
        return null;
    }

    void RememberPosition()
    {
        // Nothing to note while searching, or while a folder is still loading.
        if (SearchBox.Text.Length > 0 || (_view != View.Home && Cards.ItemsSource == null)) return;
        if (Scroller is { } scroller) _positions[Here] = scroller.VerticalOffset;
    }

    void RestorePosition()
    {
        var place = Here;
        // After the cards have been laid out at their proper size, or there is nowhere to scroll to.
        Dispatcher.BeginInvoke(() =>
        {
            if (Here != place || SearchBox.Text.Length > 0 || Scroller is not { } scroller) return;
            UpdateLayout();
            scroller.ScrollToVerticalOffset(_positions.GetValueOrDefault(place));
        }, DispatcherPriority.Background);
    }

    void RenderKeepingPlace()
    {
        RememberPosition();
        Render();
        RestorePosition();
    }

    List<Item>? Listing(string path) => _listings.FirstOrDefault(l => Paths.IsSame(l.Path, path)).Items;

    void KeepListing(string path, List<Item> items)
    {
        _listings.RemoveAll(l => Paths.IsSame(l.Path, path));
        _listings.Add((path, items));
        if (_listings.Count > ListingsKept) _listings.RemoveAt(0);
    }

    /// <summary>A fresh listing, keeping the cards (and their pictures) for anything that hasn't changed.</summary>
    static List<Item> Reuse(List<Item> fresh, List<Item> seen)
    {
        var old = seen.ToDictionary(i => i.Path, StringComparer.OrdinalIgnoreCase);
        return fresh.Select(i => old.GetValueOrDefault(i.Path) is { } known && known.IsFolder == i.IsFolder
            && known.Size == i.Size && (i.IsFolder || known.Modified == i.Modified) ? known : i).ToList();
    }
}
