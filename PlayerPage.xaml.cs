using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using LibVLCSharp.Shared;
using MediaPlayer = LibVLCSharp.Shared.MediaPlayer;

namespace Reel;

/// <summary>Surf jumps into random spots; Reel plays bookmarked moments one after another.</summary>
public enum PlayMode { Normal, Surf, Reel }

public partial class PlayerPage : UserControl
{
    // How long each bookmarked moment plays for in the highlight reel.
    const double MomentSeconds = 30;

    public PlayMode Mode { get; }
    readonly IReadOnlyList<double>? _moments;
    double _jumpTo;     // surfing: how far in to jump once the length is known
    double _watched;    // seconds this one has actually played
    DateTime _started;
    volatile bool _moved; // this one has got past its first moment
    readonly List<Item> _videos;
    readonly Settings _settings;
    readonly Thumbnailer _thumbs;
    readonly LibVLC _vlc = new("--no-video-title-show", "--file-caching=1500", "--network-caching=1500");
    readonly MediaPlayer _player;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    static readonly float[] Speeds = [0.5f, 0.75f, 1f, 1.25f, 1.5f, 2f];

    int _index;
    int _speed = 2;
    Item? _playing;
    DateTime _nextSave;
    double _startAt;
    bool _updating;
    bool _full;
    DateTime _lastMove = DateTime.UtcNow;
    Point _lastPoint;

    bool _left;
    WindowState _stateBefore;

    const int SeekSlots = 60;
    int _wantedSlot = -1;
    bool _fetching;
    DateTime _noticeUntil = DateTime.MaxValue;
    string _ticked = "";
    /// <summary>The user wants to go back to the previous screen.</summary>
    public event Action? Back;

    public PlayerPage(List<Item> videos, int index, double startAt, Settings settings, Thumbnailer thumbs,
        PlayMode mode = PlayMode.Normal, IReadOnlyList<double>? moments = null)
    {
        Mode = mode;
        _moments = moments;
        _videos = videos;
        _startAt = startAt;
        _index = index;
        _settings = settings;
        _thumbs = thumbs;
        InitializeComponent();

        _player = new MediaPlayer(_vlc) { EnableMouseInput = false, EnableKeyInput = false };
        _player.TimeChanged += (_, e) => { if (e.Time > 0) _moved = true; };
        Volume.Value = settings.Volume;
        _timer.Tick += (_, _) => Tick();

        Video.Loaded += (_, _) =>
        {
            if (_left || Video.MediaPlayer != null) return;
            Video.MediaPlayer = _player;
            // Wait for the video surface to exist, or VLC opens a window of its own.
            Dispatcher.BeginInvoke(() =>
            {
                if (_left) return;
                Play(_index, _startAt);
                _timer.Start();
                Overlay.Focus();
            }, DispatcherPriority.Background);
        };
    }

    /// <summary>The video now showing, which Next and Previous may have changed.</summary>
    public Item Current => _videos[_index];

    /// <summary>Stops playback and saves the position. Call before taking the page off screen.</summary>
    public void Leave()
    {
        if (_left) return;
        _left = true;
        _timer.Stop();
        Remember();
        _player.Stop();
        Video.MediaPlayer = null;
        if (_full) ToggleFull();
    }

    /// <summary>Frees VLC. Call once the page is off screen.</summary>
    public void Release()
    {
        Video.Dispose();
        _player.Dispose();
        _vlc.Dispose();
    }

    void Play(int index, double? startAt = null)
    {
        // Surfing and the reel go round and round.
        if (Mode != PlayMode.Normal) index = (index + _videos.Count) % _videos.Count;
        if (index < 0 || index >= _videos.Count) return;
        Remember();
        _index = index;
        var item = _videos[index];
        ShowMarks();

        using var media = Bridge.Media(_vlc, item.Path);
        double start = Mode switch
        {
            PlayMode.Reel => _moments![index],
            PlayMode.Surf => 0,
            _ => startAt ?? History.Position(item.Path)
        };
        _jumpTo = Mode == PlayMode.Surf ? 0.1 + Random.Shared.NextDouble() * 0.65 : 0;
        _watched = 0;
        _moved = false;
        _started = DateTime.UtcNow;
        if (start > 0) media.AddOption(FormattableString.Invariant($":start-time={start:0.###}"));
        _playing = item;
        _nextSave = DateTime.UtcNow.AddSeconds(10);
        _player.Play(media);
        _player.SetRate(Speeds[_speed]);
        _player.Volume = _settings.Volume;
        ShowControls();
    }

    void ShowMarks()
    {
        var item = Current;
        Marks.Apply(item);
        var title = item.Stars > 0 ? $"{item.Name}   {new string('★', item.Stars)}" : item.Name;
        TitleText.Text = Mode switch
        {
            PlayMode.Surf => $"Channel surfing (N for next)  ·  {title}",
            PlayMode.Reel => $"Highlight {_index + 1} of {_videos.Count}  ·  {title}",
            _ => title
        };
        FavouriteButton.Content = item.Favourite ? "♥" : "♡";
    }

    void Favourite()
    {
        Marks.ToggleFavourite(Current);
        ShowMarks();
        ShowControls();
    }

    void Rate(int stars)
    {
        Marks.Rate(Current, stars);
        ShowMarks();
        ShowControls();
    }

    void Favourite_Click(object sender, RoutedEventArgs e) => Favourite();

    // ---- previews over the seek bar

    async void Seek_Hover(object sender, MouseEventArgs e)
    {
        double length = _player.Length / 1000.0;
        if (length <= 0 || Seek.ActualWidth <= 0) return;
        double fraction = Math.Clamp(e.GetPosition(Seek).X / Seek.ActualWidth, 0, 1);

        double left = Math.Clamp(e.GetPosition(Overlay).X - SeekPreview.Width / 2, 8, Math.Max(8, Overlay.ActualWidth - SeekPreview.Width - 8));
        SeekPreview.Margin = new Thickness(left, 0, 0, Controls.ActualHeight + 22);
        SeekTime.Text = Clock.Text(fraction * length);
        SeekPreview.Visibility = Visibility.Visible;

        // The bar is split into slots so that frames can be reused.
        _wantedSlot = Math.Min(SeekSlots - 1, (int)(fraction * SeekSlots));
        SeekImage.Source = _thumbs.Cached(Current, $"t{_wantedSlot}");
        if (SeekImage.Source != null || _fetching) return;

        // One grab at a time, always for wherever the mouse is now.
        _fetching = true;
        try
        {
            while (!_left && SeekPreview.Visibility == Visibility.Visible)
            {
                int slot = _wantedSlot;
                var item = Current;
                double at = (slot + 0.5) / SeekSlots * length;
                var frame = await Task.Run(() => _thumbs.Frame(item, $"t{slot}", at));
                if (item != Current) break;
                if (slot == _wantedSlot) { SeekImage.Source = frame; break; }
                if (_thumbs.Cached(item, $"t{_wantedSlot}") is { } ready) { SeekImage.Source = ready; break; }
            }
        }
        catch (Exception) { } // no preview for this spot
        finally { _fetching = false; }
    }

    void Seek_Left(object sender, MouseEventArgs e) => SeekPreview.Visibility = Visibility.Collapsed;

    // ---- bookmarks

    void Bookmark()
    {
        if (_player.Length <= 0) return;
        var item = Current;
        double seconds = Math.Max(0, _player.Time) / 1000.0;
        bool added = Bookmarks.Add(item.Path, seconds);
        if (added)
        {
            // Keep the picture on screen now, rather than fetching it again later.
            var file = Path.Combine(Path.GetTempPath(), $"xporn-{Guid.NewGuid():N}.png");
            try
            {
                if (_player.TakeSnapshot(0, file, 480, 0) && File.Exists(file))
                    _thumbs.SaveFrame(item, Bookmarks.Picture(seconds), file);
            }
            catch (Exception e) when (e is IOException or NotSupportedException) { }
            finally { File.Delete(file); }
        }
        TitleText.Text = added ? $"Bookmarked {Clock.Text(seconds)}" : "Already bookmarked here";
        _noticeUntil = DateTime.UtcNow.AddSeconds(2);
        ShowControls();
    }

    void Bookmark_Click(object sender, RoutedEventArgs e) => Bookmark();

    // Little orange marks on the seek bar, redrawn only when something changes.
    void DrawTicks()
    {
        double length = _player.Length / 1000.0;
        var marks = Bookmarks.Get(Current.Path);
        var state = $"{Current.Path}|{marks.Count}|{length:0}|{Ticks.ActualWidth:0}";
        if (state == _ticked) return;
        _ticked = state;
        Ticks.Children.Clear();
        if (length <= 0) return;
        foreach (var seconds in marks)
        {
            var tick = new System.Windows.Shapes.Rectangle { Width = 3, Height = 10, Fill = System.Windows.Media.Brushes.Orange };
            Canvas.SetLeft(tick, Math.Clamp(seconds / length, 0, 1) * (Ticks.ActualWidth - 3));
            Canvas.SetTop(tick, 6);
            Ticks.Children.Add(tick);
        }
    }
    // Notes where the current video is up to, for resuming.
    void Remember()
    {
        if (Mode != PlayMode.Normal || _playing == null || _player.Length <= 0) return;
        double length = _player.Length / 1000.0;
        History.Record(_playing, _player.State == VLCState.Ended ? length : _player.Time / 1000.0, length);
    }

    void ChangeSpeed(int speed)
    {
        _speed = (speed + Speeds.Length) % Speeds.Length;
        _player.SetRate(Speeds[_speed]);
        SpeedButton.Content = FormattableString.Invariant($"{Speeds[_speed]:0.##}×");
        ShowControls();
    }

    void Tick()
    {
        if (Mode != PlayMode.Normal && MoveOn()) return;
        long time = Math.Max(0, _player.Time), length = Math.Max(0, _player.Length);
        TimeText.Text = Clock.Text(time / 1000.0);
        if (_player.IsPlaying && DateTime.UtcNow > _nextSave)
        {
            _nextSave = DateTime.UtcNow.AddSeconds(10);
            Remember();
        }
        DrawTicks();
        if (DateTime.UtcNow > _noticeUntil) { _noticeUntil = DateTime.MaxValue; ShowMarks(); }
        LengthText.Text = Clock.Text(length / 1000.0);
        // Rather than leave a black screen with no explanation. VLC calls a file it couldn't open "ended".
        if (Mode == PlayMode.Normal && !_moved && _player.State is VLCState.Ended or VLCState.Error
            && DateTime.UtcNow - _started > TimeSpan.FromSeconds(1))
            TitleText.Text = $"Couldn't play {Current.Name}. Is the NAS still reachable?";

        _updating = true;
        if (Mouse.LeftButton != MouseButtonState.Pressed) Seek.Value = Math.Max(0, _player.Position);
        _updating = false;

        PlayButton.Content = _player.IsPlaying ? "\uE769" : "\uE768";

        if (_player.IsPlaying && !Controls.IsMouseOver && !TopBar.IsMouseOver && DateTime.UtcNow - _lastMove > TimeSpan.FromSeconds(2.5))
        {
            Controls.Visibility = TopBar.Visibility = Visibility.Hidden;
            SeekPreview.Visibility = Visibility.Collapsed;
            Overlay.Cursor = Cursors.None;
        }
    }

    // True if it went to the next video.
    bool MoveOn()
    {
        if (_jumpTo > 0 && _player.IsPlaying && _player.Length > 0)
        {
            _player.Time = (long)(_jumpTo * _player.Length);
            _jumpTo = 0;
        }
        if (_player.IsPlaying) _watched += _timer.Interval.TotalSeconds * _player.Rate;
        bool over = _player.State is VLCState.Ended or VLCState.Error && DateTime.UtcNow - _started > TimeSpan.FromSeconds(2);
        if (!over && !(Mode == PlayMode.Reel && _watched >= MomentSeconds)) return false;
        Play(_index + 1);
        return true;
    }

    void EditTags()
    {
        if (Window.GetWindow(this) is { } window) TagDialog.Edit(window, Current);
        Overlay.Focus();
    }


    void ShowControls()
    {
        _lastMove = DateTime.UtcNow;
        Controls.Visibility = TopBar.Visibility = Visibility.Visible;
        Overlay.Cursor = Cursors.Arrow;
    }

    void TogglePause()
    {
        if (_player.State is VLCState.Ended or VLCState.Stopped or VLCState.Error) Play(_index, 0);
        else _player.Pause();
    }

    void Skip(int seconds)
    {
        if (_player.Length > 0)
            _player.Time = Math.Clamp(_player.Time + seconds * 1000L, 0, Math.Max(0, _player.Length - 1000));
        ShowControls();
    }

    void ToggleFull()
    {
        if (Window.GetWindow(this) is not { } window) return;
        _full = !_full;
        // Changing the state of a minimised window brings it back, which the panic key mustn't.
        bool hidden = window.WindowState == WindowState.Minimized;
        if (_full) _stateBefore = window.WindowState;
        if (!hidden) window.WindowState = WindowState.Normal;
        App.SetFullScreen(window, _full);
        window.WindowStyle = _full ? WindowStyle.None : WindowStyle.SingleBorderWindow;
        window.ResizeMode = _full ? ResizeMode.NoResize : ResizeMode.CanResize;
        if (!hidden) window.WindowState = _full ? WindowState.Maximized : _stateBefore;
        else if (_stateBefore != WindowState.Maximized) WhenShown(window, _stateBefore);
        Overlay.Focus();
    }

    // Puts a minimised window into the right state once it is brought back.
    static void WhenShown(Window window, WindowState state)
    {
        void Apply(object? sender, EventArgs e)
        {
            if (window.WindowState == WindowState.Minimized) return;
            window.StateChanged -= Apply;
            window.WindowState = state;
        }
        window.StateChanged += Apply;
    }

    void Snapshot()
    {
        var file = Path.Combine(Path.GetTempPath(), $"xporn-{Guid.NewGuid():N}.png");
        try
        {
            if (_player.TakeSnapshot(0, file, 480, 0) && File.Exists(file))
            {
                _thumbs.SetFromSnapshot(_videos[_index], file);
                TitleText.Text = "Thumbnail updated";
            }
        }
        catch (Exception e) when (e is IOException or NotSupportedException) { TitleText.Text = "Couldn't save that frame"; }
        finally { File.Delete(file); }
    }

    void Keys_Down(object sender, KeyEventArgs e) => HandleKey(e);

    public void HandleKey(KeyEventArgs e)
    {
        bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        if (e.Key == App.PanicKey)
        {
            e.Handled = true;
            _player.Mute = true;
            App.Panic();
            return;
        }
        switch (e.Key)
        {
            case Key.Space: TogglePause(); break;
            case Key.Left: Skip(shift ? -60 : -5); break;
            case Key.Right: Skip(shift ? 60 : 5); break;
            case Key.Up: Volume.Value += 5; ShowControls(); break;
            case Key.Down: Volume.Value -= 5; ShowControls(); break;
            case Key.M: _player.Mute = !_player.Mute; UpdateMute(); break;
            case Key.F or Key.F11: ToggleFull(); break;
            case Key.N: Play(_index + 1); break;
            case Key.P: Play(_index - 1); break;
            case Key.T: Snapshot(); break;
            case Key.L: Favourite(); break;
            case Key.B: Bookmark(); break;
            case Key.G: EditTags(); break;
            case Key.F1:
                if (Window.GetWindow(this) is { } window) Shortcuts.Show(window);
                Overlay.Focus();
                break;
            case >= Key.D0 and <= Key.D5: Rate(e.Key - Key.D0); break;
            case >= Key.NumPad0 and <= Key.NumPad5: Rate(e.Key - Key.NumPad0); break;
            case Key.OemOpenBrackets: ChangeSpeed(Math.Max(0, _speed - 1)); break;
            case Key.OemCloseBrackets: ChangeSpeed(Math.Min(Speeds.Length - 1, _speed + 1)); break;
            case Key.Escape: if (_full) ToggleFull(); else Back?.Invoke(); break;
            case Key.Back or Key.BrowserBack: Back?.Invoke(); break;
            default: return;
        }
        e.Handled = true;
    }

    void Overlay_MouseMove(object sender, MouseEventArgs e)
    {
        // Layout changes can raise a move without the mouse going anywhere.
        var point = e.GetPosition(Overlay);
        if (point == _lastPoint) return;
        _lastPoint = point;
        ShowControls();
    }

    void Overlay_MouseDown(object sender, MouseButtonEventArgs e)
    {
        Overlay.Focus();
        if (e.ClickCount == 2) ToggleFull();
    }

    void Controls_MouseDown(object sender, MouseButtonEventArgs e) => e.Handled = true;
    void Overlay_Wheel(object sender, MouseWheelEventArgs e) => Volume.Value += Math.Sign(e.Delta) * 5;

    void Seek_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updating || _player == null) return;
        if (_player.State == VLCState.Ended) Play(_index, 0);
        _player.Position = (float)e.NewValue;
    }

    void Volume_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_player == null) return;
        _settings.Volume = _player.Volume = (int)e.NewValue;
    }

    void UpdateMute()
    {
        MuteButton.Content = _player.Mute ? "\uE74F" : "\uE767";
        ShowControls();
    }

    void Mute_Click(object sender, RoutedEventArgs e) { _player.ToggleMute(); Dispatcher.BeginInvoke(UpdateMute, DispatcherPriority.Background); }
    void Back_Click(object sender, RoutedEventArgs e) => Back?.Invoke();

    void Overlay_SideButton(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.XButton1) return;
        e.Handled = true;
        Back?.Invoke();
    }

    void Speed_Click(object sender, RoutedEventArgs e) => ChangeSpeed(_speed + 1);
    void Play_Click(object sender, RoutedEventArgs e) => TogglePause();
    void Previous_Click(object sender, RoutedEventArgs e) => Play(_index - 1);
    void Next_Click(object sender, RoutedEventArgs e) => Play(_index + 1);
    void Full_Click(object sender, RoutedEventArgs e) => ToggleFull();
    void Snapshot_Click(object sender, RoutedEventArgs e) => Snapshot();
}
