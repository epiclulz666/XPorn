namespace Reel;

static class Clock
{
    /// <summary>A length or position in a video, as 4:05 or 1:02:45.</summary>
    public static string Text(double seconds) =>
        TimeSpan.FromSeconds(seconds).ToString(seconds >= 3600 ? @"h\:mm\:ss" : @"m\:ss");
}
