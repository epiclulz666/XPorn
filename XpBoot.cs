using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Reel;

/// <summary>The black start-up screen: flag, name and the sliding blue blocks.</summary>
public sealed class XpBoot : Grid
{
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(4) };

    public event Action? Finished;

    public XpBoot()
    {
        Background = Brushes.Black;
        var canvas = new Canvas { Width = 600, Height = 520 };

        // Red, green, blue and yellow panes, rippling like a flag.
        Pane("M222,46 C250,28 285,28 320,47 L297,134 C265,117 235,116 201,132 Z", "#FF7A3C", "#D8360A");
        Pane("M329,61 C360,80 403,84 438,66 L413,153 C380,170 343,168 307,150 Z", "#B4FF3C", "#4E9A06");
        Pane("M196,140 C225,124 260,124 293,142 L270,230 C237,212 205,212 172,228 Z", "#8AA4FF", "#1E2FC4");
        Pane("M303,157 C335,175 373,178 409,161 L384,249 C350,268 315,264 279,245 Z", "#FFE04A", "#DB9A00");

        var name = new TextBlock
        {
            Text = "XPorn", Width = 600, TextAlignment = TextAlignment.Center, Foreground = Brushes.White,
            FontFamily = new FontFamily("Franklin Gothic Medium, Tahoma"), FontWeight = FontWeights.Bold, FontSize = 112
        };
        Canvas.SetTop(name, 260);
        canvas.Children.Add(name);
        canvas.Children.Add(Bar());

        Children.Add(new Viewbox { Child = canvas, MaxWidth = 600, Margin = new Thickness(20) });

        _timer.Tick += (_, _) => Skip();
        _timer.Start();
        MouseDown += (_, e) => { e.Handled = true; Skip(); };

        void Pane(string shape, string light, string dark) => canvas.Children.Add(new Path
        {
            Data = Geometry.Parse(shape),
            Fill = new LinearGradientBrush(Colour(light), Colour(dark), new Point(0.3, 0), new Point(0.7, 1))
        });
    }

    public void Skip()
    {
        if (!_timer.IsEnabled) return;
        _timer.Stop();
        Finished?.Invoke();
    }

    static Color Colour(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    static FrameworkElement Bar()
    {
        const double width = 260, block = 16, gap = 3;
        var blocks = new StackPanel { Orientation = Orientation.Horizontal };
        for (int i = 0; i < 3; i++)
            blocks.Children.Add(new Border
            {
                Width = block, Height = 16, Margin = new Thickness(0, 0, gap, 0), CornerRadius = new CornerRadius(2),
                Background = new LinearGradientBrush(Colour("#A9B8FF"), Colour("#2A3FD8"), 90)
            });

        var track = new Canvas { Width = width, Height = 16, ClipToBounds = true };
        track.Children.Add(blocks);
        blocks.BeginAnimation(Canvas.LeftProperty, new DoubleAnimation(-3 * (block + gap), width, TimeSpan.FromSeconds(1.8))
        {
            RepeatBehavior = RepeatBehavior.Forever
        });

        var frame = new Border
        {
            Child = track, BorderBrush = new SolidColorBrush(Colour("#B4B4B4")), BorderThickness = new Thickness(3),
            CornerRadius = new CornerRadius(8), Padding = new Thickness(3)
        };
        Canvas.SetLeft(frame, (600 - width - 12) / 2);
        Canvas.SetTop(frame, 440);
        return frame;
    }
}
