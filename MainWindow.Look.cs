using System.Windows;

namespace Reel;

public partial class MainWindow
{
    void ApplyLook()
    {
        Theme.Apply(_settings.Dark, _settings.Wallpaper);
        Wallpaper.Source = _settings.Wallpaper ? Theme.Wallpaper(_settings.Dark) : null;
        WallpaperButton.Content = "Wallpaper: " + (_settings.Wallpaper ? "On" : "Off");
        DarkButton.Content = "Dark mode: " + (_settings.Dark ? "On" : "Off");
    }

    void Wallpaper_Click(object sender, RoutedEventArgs e)
    {
        _settings.Wallpaper = !_settings.Wallpaper;
        _settings.Save();
        ApplyLook();
    }

    void Dark_Click(object sender, RoutedEventArgs e)
    {
        _settings.Dark = !_settings.Dark;
        _settings.Save();
        ApplyLook();
    }
}
