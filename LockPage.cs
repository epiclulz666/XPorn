using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Reel;

/// <summary>
/// The PIN screen, in the manner of XP's welcome screen. It keeps people out of the app;
/// it does not encrypt what the app has saved.
/// </summary>
public sealed class LockPage : UserControl
{
    readonly Settings _settings;
    readonly PasswordBox _box = new() { Width = 180, Height = 28, FontSize = 16, VerticalContentAlignment = VerticalAlignment.Center };
    readonly TextBlock _message = new() { Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 0) };
    readonly Button _go;
    int _wrong;

    public event Action? Unlocked;

    public static bool IsSet(Settings settings) => settings.PinHash.Length > 0;

    static byte[] Hash(string pin, byte[] salt) =>
        Rfc2898DeriveBytes.Pbkdf2(pin, salt, 100_000, HashAlgorithmName.SHA256, 32);

    /// <summary>An empty PIN removes the lock.</summary>
    public static void SetPin(Settings settings, string pin)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        settings.PinSalt = pin.Length == 0 ? "" : Convert.ToBase64String(salt);
        settings.PinHash = pin.Length == 0 ? "" : Convert.ToBase64String(Hash(pin, salt));
        settings.Save();
    }

    public static bool Matches(Settings settings, string pin)
    {
        try
        {
            return CryptographicOperations.FixedTimeEquals(
                Hash(pin, Convert.FromBase64String(settings.PinSalt)), Convert.FromBase64String(settings.PinHash));
        }
        catch (FormatException) { return false; }
    }

    public LockPage(Settings settings)
    {
        _settings = settings;
        Background = new SolidColorBrush(Color.FromRgb(0x5A, 0x7E, 0xDC));
        FontFamily = new FontFamily("Tahoma");

        _go = new Button { Content = "➜", Width = 34, Height = 28, Padding = new Thickness(0), Margin = new Thickness(8, 0, 0, 0), Foreground = Brushes.White, FontSize = 16 };
        _go.SetResourceReference(BackgroundProperty, "Green");
        _go.Click += (_, _) => Try();
        _box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Try(); } };

        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        row.Children.Add(_box);
        row.Children.Add(_go);

        var middle = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        middle.Children.Add(new TextBlock { Text = "XPorn", Foreground = Brushes.White, FontSize = 42, FontWeight = FontWeights.Bold, FontStyle = FontStyles.Italic, HorizontalAlignment = HorizontalAlignment.Center });
        middle.Children.Add(new TextBlock { Text = "Type your PIN", Foreground = Brushes.White, FontSize = 14, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 16) });
        middle.Children.Add(row);
        middle.Children.Add(_message);

        var dark = new SolidColorBrush(Color.FromRgb(0x00, 0x33, 0x99));
        var layout = new DockPanel();
        foreach (var dock in new[] { Dock.Top, Dock.Bottom })
        {
            var band = new Border { Height = 70, Background = dark, BorderBrush = new SolidColorBrush(Color.FromRgb(0xF2, 0x9E, 0x3A)), BorderThickness = dock == Dock.Top ? new Thickness(0, 0, 0, 2) : new Thickness(0, 2, 0, 0) };
            DockPanel.SetDock(band, dock);
            layout.Children.Add(band);
        }
        layout.Children.Add(middle);
        Content = layout;

        Loaded += (_, _) => FocusBox();
    }

    public void FocusBox() => Dispatcher.BeginInvoke(() => { _box.Focus(); }, System.Windows.Threading.DispatcherPriority.Input);

    async void Try()
    {
        if (!_go.IsEnabled || _box.Password.Length == 0) return;
        if (Matches(_settings, _box.Password)) { Unlocked?.Invoke(); return; }

        _box.Clear();
        _message.Text = "That PIN isn't right.";
        // Slows down anyone guessing.
        if (++_wrong >= 3)
        {
            _go.IsEnabled = _box.IsEnabled = false;
            _message.Text = "Too many tries. Wait a moment.";
            await Task.Delay(TimeSpan.FromSeconds(Math.Min(60, 5 * (_wrong - 2))));
            _go.IsEnabled = _box.IsEnabled = true;
            _message.Text = "";
        }
        FocusBox();
    }
}
