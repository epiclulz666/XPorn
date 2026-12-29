using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace Reel;

/// <summary>A live view of the thumbnail work: what is being made, what is waiting and what failed.</summary>
public sealed class StatusWindow : Window
{
    readonly TextBlock _summary = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12, 10, 12, 8) };
    readonly TextBox _log = new()
    {
        IsReadOnly = true, FontFamily = new FontFamily("Consolas"), FontSize = 12,
        Background = Brushes.Black, Foreground = Brushes.Gainsboro, BorderThickness = new Thickness(0),
        Padding = new Thickness(8), VerticalContentAlignment = VerticalAlignment.Top,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto
    };

    public StatusWindow(Thumbnailer thumbs)
    {
        Title = "Thumbnail status";
        Width = 620;
        Height = 440;
        MinWidth = 360;
        MinHeight = 240;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Style = (Style)Application.Current.FindResource("XpWindow");
        App.XpFrame(this);

        var body = new DockPanel();
        DockPanel.SetDock(_summary, Dock.Top);
        body.Children.Add(_summary);
        body.Children.Add(_log);
        // The power-on screen covers the log until it finishes, or a key or click skips it.
        var boot = new BootScreen(thumbs);
        var layers = new Grid();
        layers.Children.Add(body);
        layers.Children.Add(boot);
        boot.Finished += () => layers.Children.Remove(boot);
        boot.MouseDown += (_, _) => boot.Skip();
        Content = layers;

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == App.PanicKey)
            {
                e.Handled = true;
                App.Panic();
            }
            else if (layers.Children.Contains(boot))
            {
                e.Handled = true;
                boot.Skip();
            }
        };

        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        timer.Tick += (_, _) => Update(thumbs.Snapshot());
        timer.Start();
        Closed += (_, _) => timer.Stop();
        Update(thumbs.Snapshot());
    }

    void Update(Thumbnailer.Activity now)
    {
        _summary.Text = $"{(now.Active.Count > 0 ? "Working" : "Idle")}.  Being made: {now.Active.Count}.  "
            + $"Waiting: {now.OnScreen} on screen, {now.Bulk} from Generate all.  "
            + $"Made since XPorn opened: {now.Made}.  Failed: {now.Failed.Count}.";

        var text = new System.Text.StringBuilder("NOW\n");
        if (now.Active.Count == 0) text.Append("  nothing\n");
        foreach (var job in now.Active)
            text.Append($"  {job.What}: {job.Name}\n      {job.Step} ({job.Time.Elapsed.TotalSeconds:0} s)\n      in {job.Folder}\n");
        Section("JUST FINISHED", now.Finished);
        Section("COULDN'T READ", now.Failed);

        // Leave the text alone when nothing changed, so it can be selected and scrolled.
        var latest = text.ToString();
        if (latest == _log.Text) return;
        double offset = _log.VerticalOffset;
        _log.Text = latest;
        _log.ScrollToVerticalOffset(offset);

        void Section(string heading, List<string> lines)
        {
            if (lines.Count == 0) return;
            text.Append($"\n{heading}\n");
            foreach (var line in lines) text.Append($"  {line}\n");
        }
    }
}
