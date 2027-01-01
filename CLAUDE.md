# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

OpenCleaner is an open source Windows cleanup app: a single WPF project (`net10.0-windows`, no NuGet dependencies) that scans for junk files and deletes the ones the user selects.

## Commands

Run from the repository root (the solution is nested one level down, the project two):

```powershell
dotnet build OpenCleaner/OpenCleaner.slnx
dotnet run --project OpenCleaner/OpenCleaner/OpenCleaner.csproj
```

`installer/build.ps1` publishes the app with .NET included and packs it with Inno Setup (`installer/OpenCleaner.iss`) into `artifacts/`. The version comes from `<Version>` in the project file. Never change `AppId` in the `.iss`: upgrades depend on it.

There is no test project and no lint configuration.

**Deleting in the running app is permanent** (`File.Delete`, no Recycle Bin) and acts on the current user's real files. "Delete selected" asks first; "Clean cache" in the side panel and "Clean now" in the startup popup do not. Scanning is read-only. Don't press the delete buttons to verify a change without the user's agreement: use throwaway files (`FindCacheFilesAsync` is virtual so a test can substitute its own list).

## Architecture

- The root namespace in code is `WpfApp1` (template leftover), not `OpenCleaner`, although the assembly is `OpenCleaner`. New files and XAML `clr-namespace` references must match `WpfApp1.*`.
- There is no MVVM layer. `MainWindow.xaml.cs` wires events in the constructor and sets named controls directly. Only the results list uses binding, to `DisplayItem` and `FileGroup` in `ResultItems.cs`.
- `Services/FileScanner.cs` holds all file system work and has no UI dependency. It has three searches: `ScanAsync` (junk), `FindLargeFilesAsync` (a folder the user picks) and `FindCacheFilesAsync` (quick clean). All go through `WalkAsync`, where up to 8 threads share a folder queue, so the `include` callback must be thread-safe.
- `MainWindow.DeleteAsync` is the single path for every deletion and drives `Controls/CleaningAnimation.cs`. `BeginOperation`/`EndOperation` own the cancellation token and the enabled state of the buttons.
- `Themes/Theme.xaml` holds the colours and control styles. Code-driven and repeating animations check `SystemParameters.ClientAreaAnimation`, the Windows setting for turning animations off.

- Junk results are always shown in the four `FileScanner.Buckets`, in that order and even when empty (`GroupNames` is filled in up front). Large file results have a single group. Groups start collapsed; each title card gets its icon and colours from `FileGroup`.

## Behaviours to keep

- Scans return tens of thousands of files, so the results list must stay virtualized. This relies on `IsVirtualizingWhenGrouping` and on the group expander's toggle being named `HeaderSite`. Containers are recycled while scrolling, so selection and expansion state lives in `FileGroup`/`DisplayItem`, never in the controls.
- `GetCacheRoots` feeds both quick clean and the "Other" junk bucket, and leaves out browsers that are running.
- Quick clean deletes without confirmation, so `FindCacheFilesAsync` must only return disposable files. It skips temp files created or modified in the last 24 hours, system files, the caches of browsers that are running, and Windows Temp unless the app runs as administrator.
- The large file search skips `ProtectedDirs` (Windows, Program Files, ProgramData, AppData), system files and cloud files with no local copy.
- Symbolic links and junctions are never followed, since that could delete files outside the scanned folder.
- Searches throw `OperationCanceledException` when canceled. `DeleteFilesAsync` does not: it returns a `DeleteResult` with `Canceled` set, so the UI knows which files are already gone. Files that could not be deleted are counted and stay in the list.
- Paths are normalized (trailing separator, 8.3 names) before roots are de-duplicated, because `Path.GetTempPath()` and `LocalApplicationData\Temp` are usually the same folder.
