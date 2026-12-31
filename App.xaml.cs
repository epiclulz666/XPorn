using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Shell;

namespace Reel;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        LibVLCSharp.Shared.Core.Initialize(Path.Combine(AppContext.BaseDirectory, "libvlc", "win-x64"));
        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show(args.Exception.Message, "XPorn");
            args.Handled = true;
        };
    }

    /// <summary>The key left of 1.</summary>
    public const Key PanicKey = Key.OemTilde;

    /// <summary>Stops everything and gets Reel off the screen at once.</summary>
    public static void Panic()
    {
        var main = (MainWindow)Current.MainWindow;
        main.CloseStatus();
        main.WindowState = WindowState.Minimized;
        main.ShowBrowse();
        main.Lock();
    }

    static WindowChrome Chrome() => new()
    {
        CaptionHeight = (double)Current.FindResource("TitleHeight"), ResizeBorderThickness = new Thickness(5),
        GlassFrameThickness = new Thickness(0), UseAeroCaptionButtons = false,
        CornerRadius = Reel.Theme.Classic ? new CornerRadius(0) : new CornerRadius(8, 8, 0, 0)
    };

    /// <summary>The title bar changes height and shape with the theme.</summary>
    public static void RefreshFrame(Window window)
    {
        if (window.Tag is not "full") WindowChrome.SetWindowChrome(window, Chrome());
    }

    /// <summary>Gives a window the XP title bar and its three buttons.</summary>
    public static void XpFrame(Window window)
    {
        WindowChrome.SetWindowChrome(window, Chrome());
        window.CommandBindings.Add(new CommandBinding(SystemCommands.CloseWindowCommand, (_, _) => window.Close()));
        window.CommandBindings.Add(new CommandBinding(SystemCommands.MinimizeWindowCommand, (_, _) => SystemCommands.MinimizeWindow(window)));
        window.CommandBindings.Add(new CommandBinding(SystemCommands.MaximizeWindowCommand, (_, _) => SystemCommands.MaximizeWindow(window)));
        window.CommandBindings.Add(new CommandBinding(SystemCommands.RestoreWindowCommand, (_, _) => SystemCommands.RestoreWindow(window)));
        window.StateChanged += (_, _) => FitFrame(window);
    }

    // A maximised window hangs over the screen edges by the width of its resize border.
    public static void FitFrame(Window window) => window.Padding =
        new Thickness(window.WindowState == WindowState.Maximized && window.Tag is not "full" ? 8 : 0);

    public static void SetFullScreen(Window window, bool full)
    {
        window.Tag = full ? "full" : null;
        WindowChrome.SetWindowChrome(window, full ? null : Chrome());
        FitFrame(window);
    }

    /// <summary>An OK / Cancel question in the app's own style.</summary>
    public static bool Confirm(Window owner, string question) => Dialog(owner, question, null);

    /// <summary>A message with just an OK button.</summary>
    public static void Tell(Window owner, string message) => Dialog(owner, message, null, cancel: false);

    /// <summary>Asks for a line of text. Null if cancelled.</summary>
    public static string? AskText(Window owner, string question, string current)
    {
        var box = new TextBox { Text = current, Margin = new Thickness(0, 0, 0, 16) };
        return Dialog(owner, question, box, box) ? box.Text.Trim() : null;
    }

    /// <summary>Asks for a PIN. Null if cancelled.</summary>
    public static string? AskPin(Window owner, string question)
    {
        var box = new PasswordBox { Margin = new Thickness(0, 0, 0, 16), Height = 24 };
        return Dialog(owner, question, box, box) ? box.Password : null;
    }

    public static bool Dialog(Window owner, string question, UIElement? input, Control? focus = null, bool panic = false,
        bool cancel = true)
    {
        var dialog = new Window
        {
            Owner = owner, Title = "XPorn", Width = 380, SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Style = (Style)Current.FindResource("XpWindow")
        };
        XpFrame(dialog);
        // Lets the panic key work from a dialog that shows names.
        if (panic) dialog.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != PanicKey) return;
            e.Handled = true;
            dialog.DialogResult = false;
            Current.Dispatcher.BeginInvoke(Panic);
        };
        if (focus != null) dialog.Loaded += (_, _) => focus.Focus();

        // A lone OK button is also what Esc presses.
        var ok = new Button { Content = "OK", MinWidth = 76, IsDefault = true, IsCancel = !cancel };
        ok.Click += (_, _) => dialog.DialogResult = true;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        buttons.Children.Add(ok);
        if (cancel) buttons.Children.Add(new Button { Content = "Cancel", MinWidth = 76, IsCancel = true, Margin = new Thickness(8, 0, 0, 0) });

        var body = new StackPanel { Margin = new Thickness(18, 16, 18, 14) };
        body.Children.Add(new TextBlock { Text = question, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, input == null ? 16 : 8) });
        if (input != null) body.Children.Add(input);
        body.Children.Add(buttons);
        dialog.Content = body;
        return dialog.ShowDialog() == true;
    }
}
