<img src="OpenCleaner/OpenCleaner/Assets/OpenCleaner.png" width="96" alt="OpenCleaner icon">

# OpenCleaner
Open source Windows Cleanup App called OpenCleaner

- **Scan for junk:** temp files, old downloads, and browser and system caches, sorted into groups.
- **Find large files:** search any folder for files over a size you choose.
- **Quick clean:** clear temp and cache files with one click.

Deleted files do not go to the Recycle Bin.

## Build

Needs the .NET 10 SDK:

```powershell
dotnet run --project OpenCleaner/OpenCleaner/OpenCleaner.csproj
```

To build the installer, also install [Inno Setup](https://jrsoftware.org/isinfo.php) 6.3 or later. The setup file is written to `artifacts`, and includes .NET:

```powershell
powershell -ExecutionPolicy Bypass -File installer/build.ps1
```

## License

[MIT](LICENSE)
