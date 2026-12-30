using System.Windows;

namespace Reel;

public partial class MainWindow
{
    void ApplyLook()
    {
        if (!Theme.Names.Contains(_settings.Theme)) _settings.Theme = _settings.Dark ? "Dark" : "Blue";
        Theme.Apply(_settings.Theme, _settings.Wallpaper);
        App.RefreshFrame(this);
        Wallpaper.Source = _settings.Wallpaper ? Theme.Wallpaper(_settings.Theme) : null;
        WallpaperButton.Content = "Wallpaper: " + (_settings.Wallpaper ? "On" : "Off");
        ThemeButton.Content = "Theme: " + _settings.Theme switch
        {
            "Dark" => "XP Dark",
            "Classic" => "Windows 2000",
            _ => "XP Blue"
        };
    }

    void Wallpaper_Click(object sender, RoutedEventArgs e)
    {
        _settings.Wallpaper = !_settings.Wallpaper;
        _settings.Save();
        ApplyLook();
    }

    void Theme_Click(object sender, RoutedEventArgs e)
    {
        _settings.Theme = Theme.Names[(Array.IndexOf(Theme.Names, _settings.Theme) + 1) % Theme.Names.Length];
        _settings.Save();
        ApplyLook();
    }
}
