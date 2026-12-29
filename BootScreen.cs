using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Reel;

/// <summary>A power-on screen in the style of an early-2000s BIOS, shown before the thumbnail log.</summary>
public sealed class BootScreen : Grid
{
    const int Tick = 60; // milliseconds

    readonly TextBlock _text = new()
    {
        FontFamily = new FontFamily("Lucida Console"), FontSize = 13, LineHeight = 16,
        Foreground = new SolidColorBrush(Color.FromRgb(0xC0, 0xC0, 0xC0)), Margin = new Thickness(14, 12, 14, 0)
    };
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(Tick) };
    readonly List<Func<bool>> _steps = []; // each runs every tick until it returns true
    readonly System.Text.StringBuilder _done = new();
    int _step, _ticks;

    public event Action? Finished;

    public BootScreen(Thumbnailer thumbs)
    {
        Background = Brushes.Black;
        Children.Add(_text);
        Children.Add(Logo());

        long memory = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 1024;
        var (files, megabytes) = Cache();
        var now = thumbs.Snapshot();

        Line("XPornBIOS(C)2001 XPorn Megatrends, Inc.");
        Line("XPB-2001 BIOS Date: 10/25/01  Ver: 08.00.02");
        Line("");
        Line($"CPU : {Processor()}");
        Line($" Cores : {Environment.ProcessorCount}");
        Line("");
        Line("Press DEL to run Setup (not really)");
        Line("Press any key to skip the memory test");
        Line("");
        Count("Memory Testing : ", memory, "K", " OK");
        Line("");
        Detect("Auto-Detecting Pri Master.. ", "VLC Media Engine");
        Detect("Auto-Detecting Pri Slave... ", $"Thumbnail Cache ({files} pictures, {megabytes} MB)");
        Detect("Auto-Detecting Sec Master.. ", $"Frame Grabber x{Thumbnailer.Workers}");
        Detect("Auto-Detecting Sec Slave... ", $"{now.OnScreen + now.Bulk} videos in queue");
        Line("");
        Line("Checking NVRAM..");
        Wait(8);
        Line("Booting status log...");
        Wait(12);

        _timer.Tick += (_, _) => Advance();
        _timer.Start();
        Unloaded += (_, _) => _timer.Stop();
    }

    public void Skip()
    {
        if (!_timer.IsEnabled) return;
        _timer.Stop();
        Finished?.Invoke();
    }

    void Advance()
    {
        _ticks++;
        if (_step < _steps.Count && _steps[_step]()) { _step++; _ticks = 0; }
        if (_step >= _steps.Count) Skip();
    }

    void Show(string current = "") => _text.Text = _done + current + "_";

    void Line(string line) => _steps.Add(() =>
    {
        _done.Append(line).Append('\n');
        Show();
        return true;
    });

    void Wait(int ticks) => _steps.Add(() => _ticks >= ticks);

    // The number races up, as the old memory test did.
    void Count(string label, long total, string unit, string after) => _steps.Add(() =>
    {
        const int length = 22;
        var value = total * Math.Min(_ticks, length) / length;
        Show($"{label}{value}{unit}");
        if (_ticks < length) return false;
        _done.Append($"{label}{total}{unit}{after}\n");
        return true;
    });

    void Detect(string label, string found) => _steps.Add(() =>
    {
        Show(label);
        if (_ticks < 5) return false;
        _done.Append(label).Append(found).Append('\n');
        Show();
        return true;
    });

    static string Processor()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
        return (key?.GetValue("ProcessorNameString") as string)?.Trim() ?? "Unknown";
    }

    static (int Files, long Megabytes) Cache()
    {
        try
        {
            var pictures = new DirectoryInfo(Thumbnailer.CacheFolder).GetFiles("*.jpg");
            return (pictures.Length, pictures.Sum(f => f.Length) >> 20);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return (0, 0); }
    }

    // Our own badge, sitting where the maker's logo used to.
    static FrameworkElement Logo()
    {
        var badge = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 10, 16, 0)
        };
        badge.Children.Add(new System.Windows.Shapes.Polygon
        {
            Points = [new(0, 30), new(24, 0), new(48, 30), new(36, 30), new(24, 15), new(12, 30)],
            Fill = new SolidColorBrush(Color.FromRgb(0xD0, 0x20, 0x20)), HorizontalAlignment = HorizontalAlignment.Center
        });
        badge.Children.Add(new TextBlock
        {
            Text = "XMI", Foreground = Brushes.White, FontFamily = new FontFamily("Arial Black"),
            FontSize = 17, FontStyle = FontStyles.Italic, HorizontalAlignment = HorizontalAlignment.Center
        });
        return badge;
    }
}
