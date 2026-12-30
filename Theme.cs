using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Reel;

/// <summary>Swaps between XP blue, XP dark and Windows 2000, and supplies the wallpaper for each.</summary>
public static class Theme
{
    public static readonly string[] Names = ["Blue", "Dark", "Classic"];
    static BitmapSource? _day, _night, _desktop;

    public static bool Classic { get; private set; }

    public static void Apply(string name, bool wallpaper)
    {
        Classic = name == "Classic";
        var resources = Application.Current.Resources;
        resources.MergedDictionaries[0] = new ResourceDictionary
        {
            Source = new Uri($"pack://application:,,,/Themes/{(name == "Blue" ? "Light" : name)}.xaml")
        };
        // Names and headings get a backing only when there is a picture behind them.
        resources["Plate"] = wallpaper ? resources["PlateOn"] : Brushes.Transparent;
    }

    public static BitmapSource Wallpaper(string name)
    {
        // Windows 2000 had a plain blue desktop.
        if (name == "Classic")
            return _desktop ??= Freeze(BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgr32, null, new byte[] { 0xA5, 0x6E, 0x3A, 0 }, 4));
        _day ??= Freeze(new BitmapImage(new Uri("pack://application:,,,/wallpaper.jpg")));
        return name == "Dark" ? _night ??= Night(_day) : _day;
    }

    static BitmapSource Freeze(BitmapSource image)
    {
        if (image.CanFreeze) image.Freeze();
        return image;
    }

    // The same hill after dark: moonlight on the grass, and a moon and stars where the sky was blue.
    static BitmapSource Night(BitmapSource day)
    {
        var source = new FormatConvertedBitmap(day, PixelFormats.Bgr32, null, 0);
        int width = source.PixelWidth, height = source.PixelHeight, stride = width * 4;
        var pixels = new byte[stride * height];
        source.CopyPixels(pixels, stride, 0);
        var sky = new bool[width * height];

        for (int i = 0; i < sky.Length; i++)
        {
            int p = i * 4;
            double b = pixels[p], g = pixels[p + 1], r = pixels[p + 2];
            sky[i] = b > g + 20 && i / width < height * 0.62;
            double light = 0.11 * b + 0.59 * g + 0.30 * r;
            pixels[p] = Clamp(light * 0.30 + b * 0.10 + 10);
            pixels[p + 1] = Clamp(light * 0.22 + g * 0.08 + 4);
            pixels[p + 2] = Clamp(light * 0.17 + r * 0.04 + 2);
        }

        void Glow(double x, double y, double radius, double amount)
        {
            for (int row = Math.Max(0, (int)(y - radius)); row < Math.Min(height, (int)(y + radius) + 1); row++)
            for (int column = Math.Max(0, (int)(x - radius)); column < Math.Min(width, (int)(x + radius) + 1); column++)
            {
                double far = Math.Sqrt((column - x) * (column - x) + (row - y) * (row - y)) / radius;
                if (far >= 1 || !sky[row * width + column]) continue;
                double add = amount * (1 - far) * (1 - far);
                int p = (row * width + column) * 4;
                pixels[p] = Clamp(pixels[p] + add);
                pixels[p + 1] = Clamp(pixels[p + 1] + add);
                pixels[p + 2] = Clamp(pixels[p + 2] + add * 0.9);
            }
        }

        var random = new Random(2001); // the same stars every time
        for (int star = 0; star < 420; star++)
        {
            double x = random.NextDouble() * width, y = random.NextDouble() * height * 0.6;
            bool bright = star % 23 == 0;
            Glow(x, y, bright ? 3.2 : 1.6, bright ? 255 : 90 + random.Next(130));
        }

        double moonX = width * 0.66, moonY = height * 0.2, moon = height * 0.042;
        Glow(moonX, moonY, moon * 5, 70);
        for (int row = (int)(moonY - moon) - 1; row <= moonY + moon + 1; row++)
        for (int column = (int)(moonX - moon) - 1; column <= moonX + moon + 1; column++)
        {
            double cover = Math.Clamp(moon - Math.Sqrt((column - moonX) * (column - moonX) + (row - moonY) * (row - moonY)), 0, 1);
            int p = (row * width + column) * 4;
            pixels[p] = Clamp(pixels[p] + (225 - pixels[p]) * cover);
            pixels[p + 1] = Clamp(pixels[p + 1] + (238 - pixels[p + 1]) * cover);
            pixels[p + 2] = Clamp(pixels[p + 2] + (240 - pixels[p + 2]) * cover);
        }

        return Freeze(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, pixels, stride));
    }

    static byte Clamp(double value) => (byte)Math.Clamp(value, 0, 255);
}
