<img src="OpenCleaner/OpenCleaner/Assets/OpenCleaner.png" width="96" alt="OpenCleaner icon">

# OpenCleaner

An open source cleanup app for Windows. See what is taking up space, choose what to delete, and clear temp files and caches with one click.

![Scan results sorted into User temp, Downloads, System temp and Other](docs/images/results.png)

## Features

### Scan for junk

Finds temp files, old or unfinished downloads, and browser and system caches, and sorts them into groups. Open a group to pick single files, or tick it to select everything in it.

### Find large files

Searches a folder you choose for files over 50 MB, 100 MB, 500 MB or 1 GB. Windows, Program Files, ProgramData and AppData are skipped.

![Large files listed by size, with two selected](docs/images/large-files.png)

### Quick clean

Clears temp files and caches with one click. If a lot has built up, OpenCleaner offers to clean it when it starts.

![Popup offering to clean temp and cache files](docs/images/popup.png)

![Cleaning in progress](docs/images/cleaning.png)

*The screenshots use sample files.*

## Before you delete

- **Deletion is permanent.** Files do not go to the Recycle Bin.
- **Quick clean does not ask first.** It keeps temp files from the last 24 hours and skips the caches of browsers that are open.
- **Scan for junk also lists recent temp files**, which a running program or installer may still need. Nothing in the list is deleted until you select it and confirm.
- Files that are in use are left alone, and the app tells you how many could not be deleted.

## Install

Download the setup file from [Releases](https://github.com/jibinshaju10/OpenCleaner/releases) and run it. It includes .NET and does not need administrator rights.

Needs 64-bit Windows 10 (version 1809 or later) or Windows 11. The setup file is not signed yet, so Windows may show a warning: choose **More info**, then **Run anyway**.

To include the System temp group, run OpenCleaner as administrator.

## Build

Needs the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0):

```powershell
dotnet run --project OpenCleaner/OpenCleaner/OpenCleaner.csproj
```

To build the installer, also install [Inno Setup](https://jrsoftware.org/isinfo.php) 6.3 or later. The setup file is written to `artifacts`:

```powershell
powershell -ExecutionPolicy Bypass -File installer/build.ps1
```

## License

[MIT](LICENSE)
