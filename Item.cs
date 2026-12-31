using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media.Imaging;

namespace Reel;

/// <summary>A video or folder, as a card shows it.</summary>
public sealed class Item : INotifyPropertyChanged
{
    public required string Path { get; init; }
    public required string Name { get; init; }
    public bool IsFolder { get; init; }
    public long Size { get; init; }
    public DateTime Modified { get; init; }

    /// <summary>When the library first saw this file.</summary>
    public DateTime Added { get; init; }

    /// <summary>The name its saved pictures go by, worked out once.</summary>
    internal string? PictureKey;

    BitmapSource? _thumb, _preview;
    string _duration = "";
    double _progress, _resumeAt;
    bool _favourite;
    int _stars;

    public BitmapSource? Thumb
    {
        get => _thumb;
        set => Change(ref _thumb, value);
    }

    /// <summary>The frame showing while the mouse rests on the card.</summary>
    public BitmapSource? Preview
    {
        get => _preview;
        set => Change(ref _preview, value);
    }

    public string Duration
    {
        get => _duration;
        set => Change(ref _duration, value);
    }

    /// <summary>How far through the video was left off, 0 to 1.</summary>
    public double Progress
    {
        get => _progress;
        set => Change(ref _progress, value);
    }

    /// <summary>Seconds in to where it was left off, or 0.</summary>
    public double ResumeAt
    {
        get => _resumeAt;
        set { if (Change(ref _resumeAt, value)) Raise(nameof(Detail)); }
    }

    public bool Favourite
    {
        get => _favourite;
        set { if (Change(ref _favourite, value)) Raise(nameof(Badge)); }
    }

    public int Stars
    {
        get => _stars;
        set { if (Change(ref _stars, value)) Raise(nameof(Badge)); }
    }

    /// <summary>The heart and stars shown on a card.</summary>
    public string Badge => ((Favourite ? "♥ " : "") + new string('★', Stars)).Trim();

    public string Glyph => IsFolder ? "\uE8B7" : "\uE714";

    public string Detail => IsFolder ? "Folder" : ResumeAt > 0 ? $"{SizeText} · left off at {Clock.Text(ResumeAt)}" : SizeText;

    public string SizeText => Size >= 1L << 30 ? $"{Size / (double)(1L << 30):0.0} GB" : $"{Size / (double)(1L << 20):0} MB";

    public event PropertyChangedEventHandler? PropertyChanged;

    void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    bool Change<T>(ref T field, T value, [CallerMemberName] string name = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(name);
        return true;
    }
}
