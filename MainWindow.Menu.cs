using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Reel;

// The right-click menu on a card.
public partial class MainWindow
{
    // Only offer the menu over a card, built to suit that card.
    void Menu_Opening(object sender, ContextMenuEventArgs e)
    {
        var list = (ListBox)sender;
        if (ItemsControl.ContainerFromElement(list, (DependencyObject)e.OriginalSource) is not ListBoxItem { DataContext: Item item })
        {
            e.Handled = true;
            return;
        }
        var menu = list.ContextMenu!;
        menu.Items.Clear();

        if (item.IsFolder) Add("Open", async () => await OpenFolder(list, item));
        else
        {
            Add("Play", () => PlayFrom(list, item));
            Add("Show details", () => ShowDetails(item, VideosBeside(list)));
            // Where the list isn't the folder itself, offer the way there.
            if (_view != View.Folder || _showingSearch) Add("Show in its folder", async () => await ShowInFolder(item));
            if (list == ContinueList) Add("Remove from Keep watching", () => { History.Forget(item.Path); Render(); });
            Separate();
            Add(item.Favourite ? "Remove from favourites" : "Add to favourites", () => Mark(() => Marks.ToggleFavourite(item)));
            Add("Tags…", () => TagDialog.Edit(this, item));
            Separate();
            for (int stars = 5; stars >= 1; stars--)
            {
                int value = stars;
                Add(new string('★', value), () => Mark(() => Marks.Rate(item, value)));
            }
            if (item.Stars > 0) Add("No rating", () => Mark(() => Marks.Rate(item, 0)));
        }
        Separate();
        Add("New thumbnail", async () => await _thumbs.Regenerate(item));
        if (!Paths.IsRemote(item.Path)) Add("Show in Explorer", () => Process.Start("explorer.exe", $"/select,\"{item.Path}\""));

        void Separate() => menu.Items.Add(new Separator());

        void Add(string header, Action action)
        {
            var entry = new MenuItem { Header = header };
            entry.Click += (_, _) => action();
            menu.Items.Add(entry);
        }
    }

    // Opens the folder a video is in and picks the video out.
    async Task ShowInFolder(Item video)
    {
        if (Paths.Parent(video.Path) is not { } folder) return;
        await Open(folder);
        // After the list has been drawn and any remembered position put back.
        _ = Dispatcher.BeginInvoke(() =>
        {
            if (Cards.Items.Cast<Item>().FirstOrDefault(i => Paths.IsSame(i.Path, video.Path)) is not { } found) return;
            Cards.SelectedItem = found;
            Cards.ScrollIntoView(found);
        }, DispatcherPriority.ContextIdle);
    }

    void Mark(Action change)
    {
        change();
        // These views are lists of marked videos, or ordered by rating.
        if (_view != View.Folder || _settings.Sort == 3) Render();
    }
}
