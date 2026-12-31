using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Reel;

// The side pane's own behaviour, and passing messages in the status bar.
public partial class MainWindow
{
    void SetUpSidePane()
    {
        SizeSlider.Value = _settings.CardWidth;
        _settings.Sort = Math.Clamp(_settings.Sort, 0, Sorts.Length - 1);
        SortButton.Content = "Sort: " + Sorts[_settings.Sort];
        ShowStartScreenChoice();
        ShowPlaces();
        ShowTags();
        Tags.Changed += () =>
        {
            ShowTags();
            if (_view == View.Tag && Page.Content == null) Render();
        };

        // Boxes stay folded up or open as you left them.
        foreach (var box in SidePane.Children.OfType<Expander>())
        {
            var title = (string)box.Header;
            box.IsExpanded = !_settings.Folded.Contains(title);
            box.Collapsed += (_, _) => Fold(title, true);
            box.Expanded += (_, _) => Fold(title, false);
        }

        void Fold(string title, bool folded)
        {
            _settings.Folded.Remove(title);
            if (folded) _settings.Folded.Add(title);
            _settings.Save();
        }
    }

    void ShowStartScreenChoice() => StartScreenButton.Content = "Start-up screen: " + (_settings.StartScreen ? "On" : "Off");

    void StartScreen_Click(object sender, RoutedEventArgs e)
    {
        _settings.StartScreen = !_settings.StartScreen;
        _settings.Save();
        ShowStartScreenChoice();
    }

    void Shortcuts_Click(object sender, RoutedEventArgs e) => Shortcuts.Show(this);

    // A message that clears itself after a few seconds, unless something else has replaced it.
    void Say(string message) => Say(ScanText, message);

    static void Say(TextBlock where, string message)
    {
        where.Text = message;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (where.Text == message) where.Text = "";
        };
        timer.Start();
    }
}
