using System.Windows;
using System.Windows.Controls;

namespace Reel;

/// <summary>The list of keys, shown with F1.</summary>
public static class Shortcuts
{
    static readonly (string Heading, (string Key, string Does)[] Keys)[] Groups =
    [
        ("Browsing",
        [
            ("Enter", "Open what's selected"),
            ("Backspace", "Back"),
            ("F5", "Refresh"),
            ("Ctrl + F", "Search"),
            ("Esc", "Clear the search"),
            ("Ctrl + wheel", "Bigger or smaller thumbnails")
        ]),
        ("Watching",
        [
            ("Space", "Play or pause"),
            ("← →", "Skip 5 seconds (with Shift, 60)"),
            ("↑ ↓ or wheel", "Volume"),
            ("M", "Mute"),
            ("F or F11", "Full screen"),
            ("N  P", "Next or previous video"),
            ("B", "Bookmark this spot"),
            ("T", "Use this frame as the thumbnail"),
            ("[  ]", "Slower or faster"),
            ("Esc", "Back")
        ]),
        ("Anywhere",
        [
            ("L", "Favourite the video you're on"),
            ("1 to 5, 0", "Rate it, or clear the rating"),
            ("G", "Edit its tags"),
            ("F1", "This list"),
            ("`  (left of 1)", "Hide the app at once")
        ])
    ];

    public static void Show(Window owner)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());

        foreach (var (heading, keys) in Groups)
        {
            var title = Row(heading, 0);
            title.FontWeight = FontWeights.Bold;
            title.Margin = new Thickness(0, grid.RowDefinitions.Count > 1 ? 10 : 0, 0, 3);
            Grid.SetColumnSpan(title, 2);

            foreach (var (key, does) in keys)
            {
                Row(key, 0);
                var text = new TextBlock { Text = does, Margin = new Thickness(0, 1, 0, 1) };
                Grid.SetRow(text, grid.RowDefinitions.Count - 1);
                Grid.SetColumn(text, 1);
                grid.Children.Add(text);
            }
        }

        var list = new ScrollViewer
        {
            Content = grid, MaxHeight = 440, Margin = new Thickness(0, 0, 0, 14),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        App.Dialog(owner, "Keyboard shortcuts", list, panic: true, cancel: false);

        TextBlock Row(string words, int column)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var text = new TextBlock { Text = words, Margin = new Thickness(0, 1, 0, 1) };
            Grid.SetRow(text, grid.RowDefinitions.Count - 1);
            Grid.SetColumn(text, column);
            grid.Children.Add(text);
            return text;
        }
    }
}
