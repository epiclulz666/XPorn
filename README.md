# XPorn

**A Windows player and organiser for your own adult video collection on a NAS, dressed up like it's 2001.**

Point it at a folder on your NAS and you get thumbnails, previews, resume and favourites, all in one self-contained `.exe`.

**[Get the latest version](#get-the-latest-version)** by building it yourself.

![Home screen](docs/home.png)

> The screenshots use computer-generated demo footage.

## Features

### Browse your collection
- Works with **SMB shares** and **FTP over TLS (FTPS)** servers
- XP-style folders, each with a cover picked from inside it
- A rolling green hill wallpaper behind your videos, which you can switch off
- Three themes: XP blue, XP dark (where the wallpaper turns to night with a moon and stars) and a grey Windows 2000 look
- Home screen with Keep watching, All folders, Recently added and Favourites
- Search across the whole library by file name, folder name or tag
- Sort by name, newest, largest or rating, and resize thumbnails with a slider
- Shuffle the whole library or just the current folder
- **Your own tags:** label videos with performers, studios or anything else, then click a tag or search for it
- **Channel surfing:** jumps into random spots in random videos; press `N` for the next
- **Highlight reel:** plays your bookmarked moments back to back, 30 seconds each
- A live thumbnail status window shows what is being built and what failed
- Keeps the PC awake while it scans or makes thumbnails (the screen can still turn off)
- Built for big libraries: several folders are read at once, and pictures you've scrolled past are let go of so memory stays in check
- Right-click a video to play it, see its details, or jump to the folder it's in
- Side pane boxes fold away, the window reopens where you left it, and the start-up screen can be switched off
- Skips sample clips and Synology housekeeping folders

![Browsing folders](docs/folders.png)

### See what's in a video before you play it

**Every video gets one thumbnail, made once.** New videos are picked up and given one automatically, and the ones already made are left alone. Scene pictures, hover flick-through and seek bar previews are only made for SMB shares and local folders, as they take too long over FTPS. An FTPS library is remembered between runs and re-read in the background once a day; opening a folder updates it straight away, and **Rescan library** updates everything.
- Thumbnails taken from a little way in, so you don't just get title screens
- A video keeps one thumbnail however you reach it
- Hover over a video to flick through scenes
- A details page with size, length, resolution and frame rate
- Ten scene pictures: click one to start there

![Details page](docs/details.png)

### Watch
- Picks up where you left off
- Picture previews while you move along the seek bar (SMB)
- Bookmarks, marked on the seek bar
- Playback speed control
- Use any frame as the video's thumbnail
- Favourites and star ratings

![Player](docs/player.png)

### Saved places
Save the folders you use most in the side pane, whether they're on SMB or FTPS, and choose which ones count towards your library.

<img src="docs/add-server.png" alt="Adding an FTPS server" width="380">

- FTPS only: plain FTP and SFTP aren't supported
- Passwords are kept in Windows Credential Manager
- Certificates Windows can't verify (such as self-signed ones) are only used once you approve them, and you're warned if one changes

### Privacy
- Optional PIN lock
- **Panic key** (`` ` ``): minimises the app at once, and locks it if a PIN is set
- No accounts and no cloud: settings and thumbnails stay on your PC

![PIN lock](docs/lock.png)

> The PIN only locks the app. It doesn't encrypt anything on disk.

## Keyboard shortcuts

Press `F1` in the app to see these.

| Key | While browsing |
| --- | --- |
| `Enter` | Open what's selected |
| `Backspace` | Back |
| `F5` | Refresh |
| `Ctrl` + `F` | Search |
| `Esc` | Clear the search |
| `Ctrl` + mouse wheel | Bigger or smaller thumbnails |
| `` ` `` | Panic |

| Key | In the player |
| --- | --- |
| `Space` | Play or pause |
| `←` `→` | Skip 5 seconds (hold `Shift` for 60) |
| `↑` `↓` | Volume |
| `M` | Mute |
| `F` or `F11` | Full screen |
| `N` `P` | Next or previous video |
| `B` | Add a bookmark |
| `G` | Edit tags |
| `T` | Use this frame as the thumbnail |
| `L` | Favourite |
| `1` to `5`, `0` | Rate, or clear the rating |
| `[` `]` | Slower or faster |
| `Esc` or `Backspace` | Back |
| `` ` `` | Panic |

## Get the latest version

Ready-made downloads on the [Releases](../../releases) page are only put up now and then, so they can be behind. **For the newest features and fixes, build it yourself.** It's one command.

You need 64-bit Windows and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (the SDK, not just the runtime).

1. Get the code: click the green **Code** button above, choose **Download ZIP** and unzip it. Or use Git: `git clone https://github.com/epiclulz666/XPorn.git`
2. Open PowerShell in that folder and run:

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

This produces `dist\XPorn.exe`. .NET and VLC are packed inside, so there's nothing else to install. The first build takes longer, as it downloads VLC and the other parts. The build is unsigned, so Windows may warn you or block it.

**Updating later:** download the ZIP again (or run `git pull`), build, and replace your old `XPorn.exe` while the app is closed. Your settings and thumbnails are kept.

## Getting started

1. Run `XPorn.exe` (from a release, or your own build in `dist`).
2. Choose your video folder, or type a path such as `\\NAS\videos` in the address bar and press Enter.
3. For FTPS, click **Add FTPS server…** in the side pane. On a Synology, turn FTPS on first under Control Panel → File Services → FTP.

## Where your data lives

Settings, history and thumbnails are kept in `%LocalAppData%\XPorn`. FTPS passwords are kept in Windows Credential Manager. Neither is part of this repository.

To move to a new PC, use **Back up…** in the side pane, then **Restore a backup…** on the other one. It takes thumbnails, favourites, ratings, tags, bookmarks, history and saved places, but not passwords or your PIN. The file isn't encrypted, so keep it somewhere private.

## Built with

[.NET](https://dotnet.microsoft.com/) and WPF, [LibVLCSharp](https://github.com/videolan/libvlcsharp) and [VLC](https://www.videolan.org/), [FluentFTP](https://github.com/robinrodricks/FluentFTP), and [VirtualizingWrapPanel](https://github.com/sbaeumlisberger/VirtualizingWrapPanel).
