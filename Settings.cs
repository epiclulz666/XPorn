using System.IO;

namespace Reel;

public sealed class Settings
{
    public string Root { get; set; } = "";
    public double CardWidth { get; set; } = 260;
    public int Sort { get; set; }
    public int Volume { get; set; } = 80;
    public bool Wallpaper { get; set; } = true;
    public bool Dark { get; set; }
    /// <summary>"Blue", "Dark" or "Classic"; empty in settings saved before there were three.</summary>
    public string Theme { get; set; } = "";
    /// <summary>The folder that search, the home screen and shuffle cover.</summary>
    public string Library { get; set; } = "";

    public string PinHash { get; set; } = "";
    public string PinSalt { get; set; } = "";

    /// <summary>Whether the black start-up screen shows.</summary>
    public bool StartScreen { get; set; } = true;
    /// <summary>Where the window was: left, top, width, height.</summary>
    public double[]? Window { get; set; }
    public bool Maximized { get; set; }
    /// <summary>Boxes in the side pane that are folded up.</summary>
    public List<string> Folded { get; set; } = [];

    public static readonly string Folder = FindFolder();

    // The app used to be called Reel: carry its thumbnails, settings and history over.
    static string FindFolder()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string folder = Path.Combine(local, "XPorn"), old = Path.Combine(local, "Reel");
        try
        {
            if (!Directory.Exists(folder) && Directory.Exists(old)) Directory.Move(old, folder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return old; }
        return folder;
    }

    const string FileName = "settings.json";

    public static Settings Load() => Store.Load<Settings>(FileName) ?? new();

    public void Save() => Store.Save(FileName, this);
}
