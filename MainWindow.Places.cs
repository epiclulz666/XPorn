using System.Windows;
using System.Windows.Controls;

namespace Reel;

// Saved folders in the side pane, and adding FTPS servers.
public partial class MainWindow
{
    /// <summary>Everything that search, the home screen and shuffle cover.</summary>
    List<string> LibraryRoots()
    {
        var roots = Places.All.Where(p => p.InLibrary).Select(p => p.Path).Prepend(_settings.Library)
            .Where(r => r.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        // A folder inside another one would be counted twice.
        return roots.Where(r => !roots.Any(other => Paths.IsInside(r, other))).ToList();
    }

    void ShowPlaces()
    {
        SavedList.Children.Clear();
        foreach (var place in Places.All)
        {
            var link = new Button
            {
                Style = (Style)FindResource("TaskLink"),
                Content = place.Name,
                ToolTip = place.Path + (place.InLibrary ? "\nIn your library" : ""),
                ContextMenu = PlaceMenu(place)
            };
            link.Click += async (_, _) => await Open(place.Path);
            SavedList.Children.Add(link);
        }
    }

    ContextMenu PlaceMenu(Place place)
    {
        var menu = new ContextMenu();
        Add(place.InLibrary ? "Remove from library" : "Add to library", async () =>
        {
            place.InLibrary = !place.InLibrary;
            PlacesChanged();
            await Rescan();
        });
        Add("Rename…", () =>
        {
            if (App.AskText(this, "Name for this place:", place.Name) is not { Length: > 0 } name) return;
            place.Name = name;
            PlacesChanged();
        });
        if (Paths.IsRemote(place.Path)) Add("Change server sign-in…", async () => await EditServer(place));
        Add("Remove", async () =>
        {
            if (!App.Confirm(this, $"Remove \"{place.Name}\" from your saved places? Nothing is deleted from the server or NAS.")) return;
            Places.Remove(place);
            PlacesChanged();
            if (place.InLibrary) await Rescan();
        });
        return menu;

        void Add(string header, Action action)
        {
            var entry = new MenuItem { Header = header };
            entry.Click += (_, _) => action();
            menu.Items.Add(entry);
        }
    }

    void PlacesChanged()
    {
        Places.Save();
        ShowPlaces();
    }

    void SavePlace_Click(object sender, RoutedEventArgs e)
    {
        if (_view != View.Folder || _path.Length == 0)
        {
            ScanText.Text = "Open the folder you want to save first";
            return;
        }
        if (Places.All.Any(p => Paths.IsSame(p.Path, _path)))
        {
            ScanText.Text = "That folder is already saved";
            return;
        }
        var suggested = _path.TrimEnd('\\', '/');
        suggested = suggested[(suggested.LastIndexOfAny(['\\', '/']) + 1)..];
        if (App.AskText(this, "Name for this place:", suggested) is not { Length: > 0 } name) return;
        Places.All.Add(new Place { Name = name, Path = _path });
        PlacesChanged();
    }

    async void AddServer_Click(object sender, RoutedEventArgs e)
    {
        var form = new ServerForm();
        if (await AskServer(form) is not { } address) return;

        var place = Places.All.FirstOrDefault(p => Paths.IsSame(p.Path, address));
        if (place == null) Places.All.Add(place = new Place { Path = address });
        place.Name = form.Name.Length > 0 ? form.Name : form.Host;
        place.InLibrary = form.InLibrary;
        PlacesChanged();
        await Open(address);
        if (place.InLibrary) await Rescan();
    }

    async Task EditServer(Place place)
    {
        var server = Places.ServerFor(place.Path) ?? new FtpServer();
        var authority = Paths.Server(place.Path)[Paths.Scheme.Length..];
        var form = new ServerForm
        {
            Editing = true, Name = place.Name, InLibrary = place.InLibrary,
            Host = authority[..authority.LastIndexOf(':')], Port = authority[(authority.LastIndexOf(':') + 1)..],
            User = server.User, Password = Places.Password(place.Path), Implicit = server.Implicit,
            Folder = Paths.OnServer(place.Path), Certificate = server.Certificate
        };
        if (await AskServer(form) != null) ScanText.Text = "Sign-in updated";
    }

    /// <summary>Asks until the server accepts the details or the user gives up. Returns the folder's address.</summary>
    async Task<string?> AskServer(ServerForm form)
    {
        string problem = "";
        while (form.Show(this, problem))
        {
            if (!int.TryParse(form.Port, out var port) || port is < 1 or > 65535 || form.Host.Length == 0 || form.Host.Contains('/'))
            {
                problem = "Enter the server's name or IP address, without ftp://, and a port number.";
                continue;
            }
            var folder = form.Folder.Replace('\\', '/').Trim('/');
            var address = $"{Paths.Scheme}{form.Host.ToLowerInvariant()}:{port}" + (folder.Length > 0 ? "/" + folder : "");
            var server = new FtpServer { User = form.User, Implicit = form.Implicit, Certificate = form.Certificate };

            ScanText.Text = "Connecting…";
            var (error, fingerprint) = await Task.Run(() => Ftp.Test(address, server, form.Password));
            if (fingerprint != null)
            {
                var readable = string.Join(":", Enumerable.Range(0, 16).Select(i => fingerprint.Substring(i * 2, 2)));
                var warning = form.Certificate.Length > 0
                    ? "WARNING: this server's certificate has CHANGED since you last trusted it."
                    : "Windows can't verify this server's certificate. That is normal for a self-signed one, but it could also mean someone is intercepting the connection.";
                if (!App.Confirm(this, $"{warning}\n\nFingerprint (SHA-256) starts:\n{readable}\n\nTrust this certificate?"))
                {
                    ScanText.Text = "";
                    return null;
                }
                server.Certificate = form.Certificate = fingerprint;
                (error, _) = await Task.Run(() => Ftp.Test(address, server, form.Password));
            }
            ScanText.Text = "";
            if (error == null)
            {
                Places.SetServer(address, server, form.Password);
                return address;
            }
            problem = "Couldn't connect: " + error;
        }
        return null;
    }
}

/// <summary>The fields of the FTPS server dialog.</summary>
sealed class ServerForm
{
    public bool Editing;
    public string Name = "", Host = "", Port = "21", User = "", Password = "", Folder = "", Certificate = "";
    public bool Implicit, InLibrary = true;

    public bool Show(Window owner, string problem)
    {
        var body = new StackPanel { Margin = new Thickness(18, 14, 18, 14) };
        if (problem.Length > 0)
            body.Children.Add(new TextBlock { Text = problem, TextWrapping = TextWrapping.Wrap, Foreground = (System.Windows.Media.Brush)Application.Current.FindResource("Warn"), Margin = new Thickness(0, 0, 0, 8) });

        var name = Field("Name (shown in the side pane)", new TextBox { Text = Name });
        var host = Field("Server address", new TextBox { Text = Host, IsReadOnly = Editing });
        var port = Field("Port", new TextBox { Text = Port, IsReadOnly = Editing });
        var user = Field("Username", new TextBox { Text = User });
        var password = Field("Password", new PasswordBox { Password = Password, Height = 24 });
        var folder = Field("Start in folder (optional)", new TextBox { Text = Folder, IsReadOnly = Editing });

        var explicitTls = new RadioButton { Content = "Explicit TLS (usual)", IsChecked = !Implicit, Margin = new Thickness(0, 10, 0, 2) };
        var implicitTls = new RadioButton { Content = "Implicit TLS", IsChecked = Implicit };
        var library = new CheckBox { Content = "Include in my library (search, home, shuffle)", IsChecked = InLibrary, Margin = new Thickness(0, 10, 0, 0) };
        body.Children.Add(explicitTls);
        body.Children.Add(implicitTls);
        if (!Editing) body.Children.Add(library);

        if (!App.Dialog(owner, "FTPS server", body, host.Text.Length == 0 ? host : password)) return false;

        (Name, Host, Port, User) = (name.Text.Trim(), host.Text.Trim(), port.Text.Trim(), user.Text.Trim());
        (Password, Folder) = (password.Password, folder.Text.Trim());
        (Implicit, InLibrary) = (implicitTls.IsChecked == true, library.IsChecked == true);
        return true;

        T Field<T>(string label, T input) where T : Control
        {
            body.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 6, 0, 2) });
            body.Children.Add(input);
            return input;
        }
    }
}
