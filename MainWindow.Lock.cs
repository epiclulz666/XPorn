using System.Windows;

namespace Reel;

// The PIN lock.
public partial class MainWindow
{
    public bool Locked => LockScreen.Content != null;

    public void Lock()
    {
        if (Locked || !LockPage.IsSet(_settings)) return;
        ShowBrowse();
        CloseStatus(); // it lists file names
        StopPreview();
        _unlocked = new TaskCompletionSource();
        var page = new LockPage(_settings);
        page.Unlocked += () =>
        {
            LockScreen.Content = null;
            LockScreen.Visibility = Visibility.Collapsed;
            Browse.Visibility = Visibility.Visible;
            _unlocked.TrySetResult();
        };
        LockScreen.Content = page;
        LockScreen.Visibility = Visibility.Visible;
        Browse.Visibility = Visibility.Hidden;
    }

    void Lock_Click(object sender, RoutedEventArgs e)
    {
        if (LockPage.IsSet(_settings)) Lock();
        else Say("Set a PIN first");
    }

    void Pin_Click(object sender, RoutedEventArgs e)
    {
        if (LockPage.IsSet(_settings))
        {
            if (App.AskPin(this, "Type your current PIN.") is not { } current) return;
            if (!LockPage.Matches(_settings, current)) { Say("That PIN isn't right"); return; }
        }
        var ask = LockPage.IsSet(_settings)
            ? "Type a new PIN of at least 4 characters, or leave it empty to remove the lock."
            : "Choose a PIN of at least 4 characters.";
        if (App.AskPin(this, ask) is not { } pin) return;
        if (pin.Length is > 0 and < 4) { Say("PIN not changed: it needs at least 4 characters"); return; }
        if (pin.Length > 0 && App.AskPin(this, "Type the new PIN again.") != pin) { Say("PIN not changed: they didn't match"); return; }
        if (pin.Length == 0 && !LockPage.IsSet(_settings)) return;
        LockPage.SetPin(_settings, pin);
        Say(pin.Length == 0 ? "PIN lock removed" : "PIN lock is on");
    }
}
