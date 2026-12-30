using System.Windows;
using System.Windows.Media;

namespace Reel;

/// <summary>
/// The two-pixel 3D edge of Windows 2000, laid over a control. Only the classic theme shows it.
/// </summary>
public sealed class Edge : FrameworkElement
{
    public static readonly DependencyProperty SunkenProperty = DependencyProperty.Register(
        nameof(Sunken), typeof(bool), typeof(Edge),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public bool Sunken
    {
        get => (bool)GetValue(SunkenProperty);
        set => SetValue(SunkenProperty, value);
    }

    static readonly Brush White = Solid(0xFF, 0xFF, 0xFF), Light = Solid(0xE6, 0xE3, 0xDD),
        Shadow = Solid(0x80, 0x80, 0x80), Black = Solid(0x40, 0x40, 0x40);

    static Brush Solid(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    public Edge()
    {
        IsHitTestVisible = false;
        SnapsToDevicePixels = true;
    }

    protected override void OnRender(DrawingContext d)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 4 || h < 4) return;

        void Ring(double inset, Brush topLeft, Brush bottomRight)
        {
            d.DrawRectangle(topLeft, null, new Rect(inset, inset, w - inset * 2, 1));
            d.DrawRectangle(topLeft, null, new Rect(inset, inset, 1, h - inset * 2));
            d.DrawRectangle(bottomRight, null, new Rect(inset, h - inset - 1, w - inset * 2, 1));
            d.DrawRectangle(bottomRight, null, new Rect(w - inset - 1, inset, 1, h - inset * 2));
        }

        Ring(0, Sunken ? Shadow : White, Sunken ? White : Black);
        Ring(1, Sunken ? Black : Light, Sunken ? Light : Shadow);
    }
}
