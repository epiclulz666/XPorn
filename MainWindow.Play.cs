using System.Windows;
using System.Windows.Controls;

namespace Reel;

// Opening what is picked, and the Surprise Me links.
public partial class MainWindow
{
    async Task OpenFrom(ListBox list)
    {
        if (list.SelectedItem is not Item item) return;
        if (item.IsFolder) await OpenFolder(list, item);
        // Keep watching goes straight back in; everywhere else shows the details first.
        else if (list == ContinueList) PlayFrom(list, item);
        else ShowDetails(item, VideosBeside(list));
    }

    async Task OpenFolder(ListBox list, Item folder)
    {
        bool fromHome = list == FolderList;
        if (fromHome) _history.Clear();
        await Open(folder.Path, remember: !fromHome);
    }

    // The videos in the same list, which Next and Previous move through.
    static List<Item> VideosBeside(ListBox list) => ((IEnumerable<Item>)list.ItemsSource).Where(i => !i.IsFolder).ToList();

    void PlayFrom(ListBox list, Item item)
    {
        var videos = VideosBeside(list);
        Resume(videos, videos.IndexOf(item));
    }

    void Resume(List<Item> videos, int index) => ShowPlayer(videos, index, History.Position(videos[index].Path));

    void KeepWatching_Click(object sender, RoutedEventArgs e)
    {
        var videos = Watching().ToList();
        if (videos.Count > 0) Resume(videos, 0);
        else Say("Nothing part-watched yet");
    }

    // ---- shuffle

    static List<Item> Shuffled(IEnumerable<Item> videos)
    {
        var list = videos.ToArray();
        Random.Shared.Shuffle(list);
        return [.. list];
    }

    void Shuffle(IEnumerable<Item> videos)
    {
        var list = Shuffled(videos);
        if (list.Count == 0) Say("Nothing to shuffle yet");
        else Resume(list, 0);
    }

    void ShuffleLibrary_Click(object sender, RoutedEventArgs e) => Shuffle(_index.Items);

    async void ShuffleFolder_Click(object sender, RoutedEventArgs e)
    {
        var folder = _path;
        if (_index.Covers(folder) || _index.Roots.Any(r => Paths.IsSame(r, folder)))
        {
            Shuffle(_index.Items.Where(i => Paths.IsInside(i.Path, folder)));
            return;
        }
        // Outside the library: go and look.
        int load = _load;
        ScanText.Text = "Finding videos to shuffle…";
        var videos = await Task.Run(() => Library.Walk(folder, CancellationToken.None));
        ScanText.Text = "";
        if (load == _load && Page.Content == null && !Locked) Shuffle(videos);
    }

    void Surf_Click(object sender, RoutedEventArgs e)
    {
        var videos = Shuffled(_index.Items.Count > 0 ? _index.Items : _items.Where(i => !i.IsFolder));
        if (videos.Count == 0) Say("Nothing to surf yet");
        else ShowSpecial(new PlayerPage(videos, 0, 0, _settings, _thumbs, PlayMode.Surf));
    }

    void Reel_Click(object sender, RoutedEventArgs e)
    {
        var moments = Bookmarks.All
            .SelectMany(b => Known(b.Key) is { } item ? b.Value.Select(at => (item, at)) : [])
            .OrderBy(_ => Random.Shared.Next()).ToList();
        if (moments.Count == 0) Say("Bookmark some moments first (press B while watching)");
        else ShowSpecial(new PlayerPage(moments.Select(x => x.item).ToList(), 0, 0, _settings, _thumbs,
            PlayMode.Reel, moments.Select(x => x.at).ToList()));
    }

    // Surfing and the reel go straight back to browsing.
    void ShowSpecial(PlayerPage player)
    {
        player.Back += ShowBrowse;
        SetPage(player);
    }
}
