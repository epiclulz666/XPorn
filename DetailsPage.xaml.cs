using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace Reel;

/// <summary>Shown before playing: the file's details and frames from across the video.</summary>
public partial class DetailsPage : UserControl
{

    readonly Item _item;
    readonly Thumbnailer _thumbs;
    readonly CancellationTokenSource _closed = new();

    /// <summary>Play was chosen, starting this many seconds in.</summary>
    public event Action<double>? Play;
    public event Action? Back;

    public DetailsPage(Item item, Thumbnailer thumbs)
    {
        _item = item;
        _thumbs = thumbs;
        InitializeComponent();

        NameText.Text = item.Name;
        // The card's picture may not be in memory, say after a shuffle: show it as soon as it is.
        Poster.SetBinding(Image.SourceProperty, new Binding(nameof(Item.Thumb)) { Source = item });
        thumbs.Request(item);

        for (int i = 1; i <= 5; i++)
        {
            int value = i;
            var star = new Button { Style = (Style)FindResource("Tool"), FontSize = 20, ToolTip = $"{value} (press {value})" };
            // Clicking the current rating takes it off.
            star.Click += (_, _) => Rate(_item.Stars == value ? 0 : value);
            StarRow.Children.Add(star);
        }
        ShowMarks();
        ShowTags();

        double resume = History.Position(item.Path);
        PlayButton.Content = resume > 0 ? $"▶  Resume at {Clock.Text(resume)}" : "▶  Play";
        RestartButton.Visibility = resume > 0 ? Visibility.Visible : Visibility.Collapsed;

        AddFact("Size", item.SizeText);
        AddFact("Type", Path.GetExtension(item.Path).TrimStart('.').ToUpperInvariant());
        AddFact("Modified", item.Modified.ToLocalTime().ToString("d MMM yyyy"));
        AddFact("Folder", Paths.Parent(item.Path) ?? "");

        Loaded += async (_, _) => { PlayButton.Focus(); await Fill(); };
    }

    /// <summary>Stops fetching scene frames. Call before taking the page off screen.</summary>
    public void Leave() => _closed.Cancel();

    void ShowMarks()
    {
        FavouriteButton.Content = _item.Favourite ? "♥  In favourites" : "♡  Add to favourites";
        for (int i = 0; i < StarRow.Children.Count; i++)
        {
            var star = (Button)StarRow.Children[i];
            star.Content = i < _item.Stars ? "★" : "☆";
            star.Foreground = new SolidColorBrush(i < _item.Stars ? Color.FromRgb(0xE8, 0x9C, 0x00) : Colors.Gray);
        }
    }

    void ShowTags()
    {
        var tags = Tags.Get(_item.Path);
        TagText.Text = tags.Count > 0 ? "Tags: " + string.Join(", ", tags) : "No tags yet";
    }

    void EditTags()
    {
        if (Window.GetWindow(this) is { } window) TagDialog.Edit(window, _item);
        ShowTags();
    }

    void Tags_Click(object sender, RoutedEventArgs e) => EditTags();

    void Rate(int stars) { Marks.Rate(_item, stars); ShowMarks(); }

    void Favourite_Click(object sender, RoutedEventArgs e) { Marks.ToggleFavourite(_item); ShowMarks(); }

    public void HandleKey(KeyEventArgs e)
    {
        if (e.Key == Key.G) EditTags();
        else if (e.Key == Key.L) { Marks.ToggleFavourite(_item); ShowMarks(); }
        else if (e.Key is >= Key.D0 and <= Key.D5) Rate(e.Key - Key.D0);
        else if (e.Key is >= Key.NumPad0 and <= Key.NumPad5) Rate(e.Key - Key.NumPad0);
        else return;
        e.Handled = true;
    }


    void AddFact(string label, string value)
    {
        if (value.Length == 0) return;
        int row = Facts.RowDefinitions.Count;
        Facts.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var name = new TextBlock { Text = label, Margin = new Thickness(0, 4, 0, 4) };
        name.SetResourceReference(TextBlock.ForegroundProperty, "Dim");
        var text = new TextBlock { Text = value, Margin = new Thickness(0, 4, 0, 4), TextWrapping = TextWrapping.Wrap };
        Grid.SetRow(name, row);
        Grid.SetRow(text, row);
        Grid.SetColumn(text, 1);
        Facts.Children.Add(name);
        Facts.Children.Add(text);
    }

    async Task Fill()
    {
        try
        {
            var info = await Task.Run(() => _thumbs.Probe(_item));
            if (_closed.IsCancellationRequested) return;

            if (info.Seconds > 0) AddFact("Length", Clock.Text(info.Seconds));
            if (info.Width > 0) AddFact("Resolution", $"{info.Width} × {info.Height}");
            if (info.FrameRate > 0) AddFact("Frame rate", $"{info.FrameRate:0.##} fps");
            AddFact("Video", info.VideoCodec);
            AddFact("Audio", info.Audio);

            await ShowBookmarks();

            if (info.Seconds < Thumbnailer.SceneCount)
            {
                ScenesTitle.Text = "No scene previews for this video.";
                return;
            }

            // Over FTPS only pictures made earlier are shown, so don't lay out ten black boxes.
            if (Paths.IsRemote(_item.Path) && _thumbs.Cached(_item, "s0") == null)
            {
                ScenesTitle.Text = "Scene pictures aren't made for FTPS videos.";
                return;
            }

            // Lay out the empty slots first so the frames fill in without the page jumping.
            var slots = new Image[Thumbnailer.SceneCount];
            for (int i = 0; i < slots.Length; i++)
            {
                double at = info.Seconds * (i + 0.5) / slots.Length;
                slots[i] = new Image { Stretch = Stretch.UniformToFill };
                Scenes.Children.Add(Slot(slots[i], at));
            }

            for (int i = 0; i < slots.Length && !_closed.IsCancellationRequested; i++)
            {
                int index = i;
                double at = info.Seconds * (i + 0.5) / slots.Length;
                slots[i].Source = await Task.Run(() => _thumbs.Scene(_item, index, at, info.AspectFix));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException
                                      or LibVLCSharp.Shared.VLCException)
        {
            ScenesTitle.Text = "Couldn't read scene previews from this file.";
        }
    }

    async Task ShowBookmarks()
    {
        var waiting = new List<(Image, double)>();
        foreach (var seconds in Bookmarks.Get(_item.Path).ToList())
        {
            var image = new Image { Stretch = Stretch.UniformToFill };
            var tile = new StackPanel { Margin = new Thickness(0, 0, 8, 8) };
            tile.Children.Add(Slot(image, seconds));

            var remove = new Button { Content = "Remove", Style = (Style)FindResource("Tool"), HorizontalAlignment = HorizontalAlignment.Center };
            remove.Click += (_, _) =>
            {
                Bookmarks.Remove(_item.Path, seconds);
                BookmarkList.Children.Remove(tile);
                if (BookmarkList.Children.Count == 0) BookmarkArea.Visibility = Visibility.Collapsed;
            };
            tile.Children.Add(remove);
            BookmarkList.Children.Add(tile);
            waiting.Add((image, seconds));
        }
        if (waiting.Count > 0) BookmarkArea.Visibility = Visibility.Visible;

        foreach (var (image, seconds) in waiting)
        {
            if (_closed.IsCancellationRequested) return;
            image.Source = await Task.Run(() => _thumbs.Frame(_item, Bookmarks.Picture(seconds), seconds));
        }
    }
    Button Slot(Image image, double seconds)
    {
        var label = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xC0, 0, 0, 0)),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(5, 1, 5, 1),
            Margin = new Thickness(4),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Child = new TextBlock { Text = Clock.Text(seconds), FontSize = 11, Foreground = Brushes.White }
        };
        var tile = new Grid { Width = 184, Height = 104, ClipToBounds = true, Background = Brushes.Black };
        tile.Children.Add(image);
        tile.Children.Add(label);

        var button = new Button { Content = tile, Padding = new Thickness(4) };
        button.Click += (_, _) => Start(seconds);
        return button;
    }

    void Start(double seconds) => Play?.Invoke(seconds);

    void Back_Click(object sender, RoutedEventArgs e) => Back?.Invoke();
    void Play_Click(object sender, RoutedEventArgs e) => Start(History.Position(_item.Path));
    void Restart_Click(object sender, RoutedEventArgs e) => Start(0);
}
