# XPorn

A Windows player and organiser for your own adult video collection on a NAS, with a Windows XP look. Built with .NET, WPF and VLC.

## Features

- Browse folders over SMB or FTP with TLS (FTPS)
- Thumbnails, hover previews and scene pictures
- Keep watching, favourites, star ratings and bookmarks
- Search, shuffle and saved places
- Optional PIN lock and a panic key (`` ` ``)

The PIN only locks the app. It does not encrypt anything on disk.

## Build

You need Windows and the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

This produces `dist\XPorn.exe`, a single self-contained file.

## Where your data lives

Settings, history and thumbnails are kept in `%LocalAppData%\XPorn`. FTPS passwords are kept in Windows Credential Manager. Neither is part of this repository.
