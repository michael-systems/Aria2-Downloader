# Aria2 Downloader

[Русская версия](README.ru.md)

Aria2 Downloader is a portable C# Windows Forms interface for [aria2](https://github.com/aria2/aria2). It runs `aria2c.exe` as a background process and displays download progress in a single window.

![Aria2 Downloader showing file progress, speed, and status](docs/screenshot.png)

## Features

- Paste one HTTP, HTTPS, or FTP link per line to start one or several downloads.
- Choose a destination in the Windows folder picker. The application remembers the last folder and handles paths with spaces and Cyrillic characters.
- Track progress, speed, and status for each file. aria2 can use up to eight connections per file and run up to three downloads at a time.
- Stop and resume the queue. The application restores unfinished transfers on restart. Resuming at the saved offset requires server support.
- See the installed aria2 version and check GitHub for the latest stable release. The application asks before installing and checks the official SHA-256 or SHA-512 and Microsoft Defender scan before replacement. It saves a backup and restores it if replacement verification fails. Active or queued transfers must finish or be paused first.

## Requirements

- Windows 11 x64 with .NET Framework 4.8 or later in the 4.x family.
- The [official Windows x64 build of aria2](https://github.com/aria2/aria2/releases/latest). Version 1.37.0 was used for testing.
- A folder you can write to. Microsoft Defender is required for updates installed through the interface.

## Run

1. Download and extract `Aria2-Downloader-v1.0.0-win-x64.zip` from [Releases](https://github.com/michael-systems/Aria2-Downloader/releases/latest).
2. Download the [official aria2 Windows x64 ZIP](https://github.com/aria2/aria2/releases/download/release-1.37.0/aria2-1.37.0-win-64bit-build1.zip). Put its contents in the same folder so `aria2c.exe` sits beside `Aria2-Downloader.exe`. Keep the original notices from the aria2 archive.
3. Double-click `Aria2-Downloader.exe`, paste your links, choose a folder, and click **Скачать** (Download). The interface in this release is in Russian.

The application requires no installation or administrator rights. Its `.aria2-downloader` folder holds the last destination and the pending queue, including download URLs. Keep that folder private when sharing a portable copy.

To verify the wrapper archive, compare this result with `SHA256SUMS.txt` from the same release.

```powershell
Get-FileHash .\Aria2-Downloader-v1.0.0-win-x64.zip -Algorithm SHA256
```

## Build

Clone the repository and run the build script from its root in Windows PowerShell or PowerShell on Windows. The first build needs internet access to fetch two pinned NuGet packages. The script checks their SHA-256 hashes, uses them from a local cache, and produces a deterministic x64 executable in `dist/Aria2-Downloader.exe`. The compiler and reference assemblies are build tools only.

```powershell
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File .\build.ps1
```

To test the build, put official `aria2c.exe` beside the resulting executable and run the latter.

## License

The Windows Forms wrapper is available under the [MIT License](LICENSE). The separately downloaded aria2 executable is distributed by the upstream project under its own terms. See [third-party notices](THIRD-PARTY-NOTICES.md), the [changelog](CHANGELOG.md), and the [security policy](SECURITY.md).
