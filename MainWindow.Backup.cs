using System.IO;
using System.Text.Json;
using System.Windows;
using Microsoft.Win32;

namespace Reel;

// Moving everything to another PC.
public partial class MainWindow
{
    async void Backup_Click(object sender, RoutedEventArgs e)
    {
        if (!App.Confirm(this, "Back up your thumbnails, favourites, tags, bookmarks, history and saved places?\n\n" +
            "The file isn't encrypted and shows what is in your collection, so keep it somewhere private. " +
            "Passwords and your PIN are not included.")) return;
        var dialog = new SaveFileDialog { FileName = "XPorn backup.zip", Filter = "XPorn backup|*.zip", AddToRecent = false };
        if (dialog.ShowDialog(this) != true) return;
        await SaveBackup(dialog.FileName);
    }

    async void Restore_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "XPorn backup|*.zip", AddToRecent = false };
        if (dialog.ShowDialog(this) != true) return;
        await RestoreBackup(dialog.FileName);
    }

    async Task SaveBackup(string file)
    {
        await WithBackupButtonsOff(async progress =>
        {
            var library = _settings.Library;
            int pictures = await Task.Run(() => Backup.Save(file, library, progress));
            return $"Backed up {Count(pictures, "thumbnail")} and your lists";
        });
    }

    async Task RestoreBackup(string file)
    {
        await WithBackupButtonsOff(async progress =>
        {
            var backup = await Task.Run(() => Backup.Open(file, progress));
            Backup.Merge(backup);
            if (_settings.Library.Length == 0 && backup.Library.Length > 0)
            {
                _settings.Library = backup.Library;
                _settings.Save();
            }
            PlacesChanged();
            ShowTags();
            if (_view == View.Folder && SearchBox.Text.Length == 0 && _path.Length > 0) await Open(_path, false);
            else Render();
            _ = Rescan();
            return $"Restored {Count(backup.Pictures, "new thumbnail")} and your lists";
        });
    }

    async Task WithBackupButtonsOff(Func<IProgress<string>, Task<string>> work)
    {
        BackupButton.IsEnabled = RestoreButton.IsEnabled = false;
        bool finished = false;
        var progress = new Progress<string>(text => { if (!finished) Progress.Text = text; });
        try
        {
            var done = await work(progress);
            finished = true;
            Progress.Text = done;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            finished = true;
            Progress.Text = "";
            App.Confirm(this, $"That didn't work: {e.Message}");
        }
        finally { BackupButton.IsEnabled = RestoreButton.IsEnabled = true; }
    }
}
