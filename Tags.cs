using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace Reel;

/// <summary>Your own labels on videos: performers, studios, whatever is worth finding again.</summary>
public static class Tags
{
    // Size and date are kept so a tagged video can be listed without asking the NAS about it.
    public sealed record Entry(List<string> Names, long Size, DateTime Modified);

    static string FilePath => Path.Combine(Settings.Folder, "tags.json");
    static readonly Dictionary<string, Entry> Entries = Load();

    public static event Action? Changed;

    static Dictionary<string, Entry> Load()
    {
        try
        {
            var saved = JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(FilePath));
            if (saved != null) return new(saved, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
        return new(StringComparer.OrdinalIgnoreCase);
    }

    public static IReadOnlyList<string> Get(string path) => Entries.TryGetValue(path, out var e) ? e.Names : [];

    public static IEnumerable<KeyValuePair<string, Entry>> With(string tag) =>
        Entries.Where(e => e.Value.Names.Contains(tag, StringComparer.CurrentCultureIgnoreCase));

    /// <summary>Every tag in use and how many videos have it.</summary>
    public static List<(string Name, int Count)> All() => Entries.Values.SelectMany(e => e.Names)
        .GroupBy(n => n, StringComparer.CurrentCultureIgnoreCase)
        .Select(g => (g.First(), g.Count()))
        .OrderBy(t => t.Item1, StringComparer.CurrentCultureIgnoreCase)
        .ToList();

    public static void Set(Item item, IEnumerable<string> names)
    {
        // One spelling per tag: the one already in use wins.
        var existing = All().Select(t => t.Name).ToList();
        var clean = names.Select(n => n.Trim()).Where(n => n.Length > 0)
            .Select(n => existing.FirstOrDefault(x => x.Equals(n, StringComparison.CurrentCultureIgnoreCase)) ?? n)
            .Distinct(StringComparer.CurrentCultureIgnoreCase).ToList();
        if (clean.Count == 0) Entries.Remove(item.Path);
        else Entries[item.Path] = new Entry(clean, item.Size, item.Modified);
        Save();
    }

    public static void Merge(string json)
    {
        foreach (var (path, theirs) in JsonSerializer.Deserialize<Dictionary<string, Entry>>(json) ?? [])
            Entries[path] = Entries.TryGetValue(path, out var mine)
                ? mine with { Names = mine.Names.Union(theirs.Names, StringComparer.CurrentCultureIgnoreCase).ToList() }
                : theirs;
        Save();
    }

    static void Save()
    {
        try
        {
            Directory.CreateDirectory(Settings.Folder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(Entries));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        Changed?.Invoke();
    }
}

/// <summary>Tick the tags already in use, or type new ones.</summary>
public static class TagDialog
{
    public static void Edit(Window owner, Item item)
    {
        var current = Tags.Get(item.Path);
        var ticks = Tags.All().Select(t => new CheckBox
        {
            Content = new TextBlock { Text = t.Name },
            IsChecked = current.Contains(t.Name, StringComparer.CurrentCultureIgnoreCase),
            Margin = new Thickness(0, 0, 12, 6)
        }).ToList();

        var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 16) };
        var wrap = new WrapPanel();
        foreach (var tick in ticks) wrap.Children.Add(tick);
        if (ticks.Count > 0) panel.Children.Add(new ScrollViewer { Content = wrap, MaxHeight = 200, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        panel.Children.Add(new TextBlock { Text = "New tags, separated by commas", Margin = new Thickness(0, 6, 0, 2) });
        var box = new TextBox();
        panel.Children.Add(box);

        if (!App.Dialog(owner, $"Tags for {item.Name}", panel, box, panic: true)) return;
        Tags.Set(item, ticks.Where(t => t.IsChecked == true).Select(t => ((TextBlock)t.Content).Text)
            .Concat(box.Text.Split(',')));
    }
}
