using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace WpfApp1.Services
{
    public record FoundFile(string Path, long Size, DateTime LastWrite, string Category);

    // RemovedPaths holds the files that are gone from disk; files that could not be deleted are only counted.
    public record DeleteResult(long FreedBytes, IReadOnlyCollection<string> RemovedPaths, int FailedCount, bool Canceled);

    // OpenBrowsers names the browsers whose caches were left out because they are running
    public record CacheScan(List<FoundFile> Files, IReadOnlyList<string> OpenBrowsers);

    public class FileScanner
    {
        private static readonly string[] Extensions = new[]
        {
            ".tmp", ".log", ".cache", ".bak", ".old", ".crdownload", ".part", ".dmp"
        };

        private static readonly string[] TempFolderNames = new[]
        {
            "temp", "tmp", "cache"
        };

        // Junk scan categories, in the order they are shown
        public const string UserTempBucket = "User temp";
        public const string DownloadsBucket = "Downloads";
        public const string SystemTempBucket = "System temp";
        public const string OtherBucket = "Other";
        public static readonly IReadOnlyList<string> Buckets = new[] { UserTempBucket, DownloadsBucket, SystemTempBucket, OtherBucket };

        // FILE_ATTRIBUTE_RECALL_ON_OPEN | FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS: cloud files with no local content
        private const FileAttributes OnlineOnly = (FileAttributes)(0x00040000 | 0x00400000);

        // Most of the time goes on waiting for the disk, so more threads than this gains little
        private static readonly int WorkerCount = Math.Clamp(Environment.ProcessorCount, 2, 8);

        // Windows and application files, which the large file search must never offer for deletion
        private static readonly HashSet<string> ProtectedDirs = new[]
            {
                Environment.SpecialFolder.Windows,
                Environment.SpecialFolder.ProgramFiles,
                Environment.SpecialFolder.ProgramFilesX86,
                Environment.SpecialFolder.CommonApplicationData,
                Environment.SpecialFolder.LocalApplicationData,
                Environment.SpecialFolder.ApplicationData
            }
            .Select(Environment.GetFolderPath)
            .Where(p => !string.IsNullOrEmpty(p))
            .Select(NormalizePath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Weight is the folder's share of the whole scan, used to report progress
        private record PendingFolder(DirectoryInfo Dir, string Category, double Weight);

        public Task<List<FoundFile>> ScanAsync(CancellationToken cancellationToken, IProgress<double> progress)
        {
            return Task.Run(() => ScanInternalAsync(cancellationToken, progress), cancellationToken);
        }

        public Task<List<FoundFile>> FindLargeFilesAsync(string root, long minBytes, CancellationToken cancellationToken, IProgress<double> progress)
        {
            return Task.Run(() => FindLargeFilesInternalAsync(root, minBytes, cancellationToken, progress), cancellationToken);
        }

        // Files that quick clean deletes without asking, so this must only ever return disposable ones
        public virtual Task<CacheScan> FindCacheFilesAsync(CancellationToken cancellationToken)
        {
            return Task.Run(() => FindCacheFilesInternalAsync(cancellationToken), cancellationToken);
        }

        public static bool IsProtected(string path)
        {
            var full = NormalizePath(path);
            return ProtectedDirs.Any(p =>
                full.Equals(p, StringComparison.OrdinalIgnoreCase)
                || full.StartsWith(p + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
        }

        private static Task<List<FoundFile>> ScanInternalAsync(CancellationToken cancellationToken, IProgress<double> progress)
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

            // The first two are usually the same folder; normalizing lets DistinctBy drop the repeat
            var candidateDirs = new List<(string Path, string Category)>
                {
                    (Path.GetTempPath(), UserTempBucket),
                    (Path.Combine(localAppData, "Temp"), UserTempBucket),
                    (Path.Combine(userProfile, "Downloads"), DownloadsBucket),
                    (Path.Combine(windows, "Temp"), SystemTempBucket)
                }
                .Concat(GetCacheRoots(out _).Select(c => (c.Path, Category: OtherBucket)))
                .Select(d => (Path: NormalizePath(d.Path), d.Category))
                .DistinctBy(d => d.Path, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var cutoff = DateTime.Now.AddDays(-30);

            // Include by extension or if located under a temp-like folder,
            // plus small files in Downloads older than 30 days, and everything in the cache folders
            return WalkAsync(candidateDirs, cancellationToken, progress, (fi, category) =>
                Extensions.Contains(fi.Extension, StringComparer.OrdinalIgnoreCase)
                || IsUnderTempPath(fi.DirectoryName)
                || (category == OtherBucket && (fi.Attributes & FileAttributes.System) == 0)
                || (category == DownloadsBucket && fi.LastWriteTime < cutoff && fi.Length < 10 * 1024 * 1024));
        }

        private static Task<List<FoundFile>> FindLargeFilesInternalAsync(string root, long minBytes, CancellationToken cancellationToken, IProgress<double> progress)
        {
            root = NormalizePath(root);
            if (IsProtected(root))
                return Task.FromResult(new List<FoundFile>());

            return WalkAsync(new[] { (root, "Large Files") }, cancellationToken, progress,
                (fi, _) => fi.Length >= minBytes && (fi.Attributes & (FileAttributes.System | OnlineOnly)) == 0,
                dir => ProtectedDirs.Contains(dir.FullName));
        }

        public const string TempCategory = "Temp files";
        public const string BrowserCategory = "Browser cache";
        public const string SystemCategory = "System cache";

        private static async Task<CacheScan> FindCacheFilesInternalAsync(CancellationToken cancellationToken)
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var roots = GetCacheRoots(out var openBrowsers);
            roots.Add((Path.GetTempPath(), TempCategory));
            roots.Add((Path.Combine(local, "Temp"), TempCategory));

            // Without administrator rights these files can be listed but mostly not deleted
            if (Environment.IsPrivilegedProcess)
                roots.Add((Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp"), TempCategory));

            // Recent temp files may belong to a running program or installer. Extracted files keep an old
            // modified date, so the created date counts too.
            var cutoff = DateTime.Now.AddHours(-24);
            var normalized = roots.Select(r => (Path: NormalizePath(r.Path), r.Category))
                .DistinctBy(r => r.Path, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var files = await WalkAsync(normalized, cancellationToken, new Progress<double>(), (fi, category) =>
                (fi.Attributes & FileAttributes.System) == 0
                && (category != TempCategory || (fi.LastWriteTime < cutoff && fi.CreationTime < cutoff)));

            return new CacheScan(files, openBrowsers);
        }

        // Browser and system cache folders, leaving out browsers that are running
        private static List<(string Path, string Category)> GetCacheRoots(out List<string> openBrowsers)
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var roots = new List<(string Path, string Category)>
            {
                (Path.Combine(local, "D3DSCache"), SystemCategory),
                (Path.Combine(local, @"Microsoft\Windows\INetCache"), SystemCategory)
            };

            var browsers = new[]
            {
                (Name: "Chrome", Process: "chrome", Profiles: @"Google\Chrome\User Data", Caches: new[] { "Cache", "Code Cache", "GPUCache" }),
                (Name: "Edge", Process: "msedge", Profiles: @"Microsoft\Edge\User Data", Caches: new[] { "Cache", "Code Cache", "GPUCache" }),
                (Name: "Brave", Process: "brave", Profiles: @"BraveSoftware\Brave-Browser\User Data", Caches: new[] { "Cache", "Code Cache", "GPUCache" }),
                (Name: "Firefox", Process: "firefox", Profiles: @"Mozilla\Firefox\Profiles", Caches: new[] { "cache2" })
            };
            openBrowsers = new List<string>();

            foreach (var browser in browsers)
            {
                var caches = GetEntries(new DirectoryInfo(Path.Combine(local, browser.Profiles)))
                    .OfType<DirectoryInfo>()
                    .SelectMany(profile => browser.Caches.Select(cache => Path.Combine(profile.FullName, cache)))
                    .Where(Directory.Exists)
                    .ToList();

                if (caches.Any() && IsRunning(browser.Process))
                    openBrowsers.Add(browser.Name);
                else
                    roots.AddRange(caches.Select(c => (c, BrowserCategory)));
            }

            return roots;
        }

        // Windows Temp can usually be listed only by an administrator
        public static bool CanReadSystemTemp()
        {
            try
            {
                Directory.GetDirectories(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp"));
                return true;
            }
            catch { return false; }
        }

        private static bool IsRunning(string processName)
        {
            var processes = Process.GetProcessesByName(processName);
            foreach (var process in processes)
                process.Dispose();
            return processes.Length > 0;
        }

        // Walks all roots at once: workers take folders from a shared queue and add the subfolders they find.
        // include is called from several threads at the same time.
        private static async Task<List<FoundFile>> WalkAsync(
            IReadOnlyCollection<(string Path, string Category)> roots,
            CancellationToken cancellationToken,
            IProgress<double> progress,
            Func<FileInfo, string, bool> include,
            Func<DirectoryInfo, bool>? skipDir = null)
        {
            var found = new ConcurrentBag<FoundFile>();
            using var queue = new BlockingCollection<PendingFolder>(new ConcurrentStack<PendingFolder>());
            int pending = roots.Count;
            var progressLock = new object();
            double completed = 0, reported = 0;

            foreach (var (path, category) in roots)
                queue.Add(new PendingFolder(new DirectoryInfo(path), category, 1.0 / roots.Count));

            void ProcessFolder(PendingFolder folder)
            {
                var subDirs = new List<DirectoryInfo>();

                foreach (var entry in GetEntries(folder.Dir))
                {
                    try
                    {
                        if (entry is DirectoryInfo dir)
                        {
                            if (!IsLink(dir) && skipDir?.Invoke(dir) != true)
                                subDirs.Add(dir);
                        }
                        else if (entry is FileInfo fi && include(fi, folder.Category))
                        {
                            found.Add(new FoundFile(fi.FullName, fi.Length, fi.LastWriteTime, folder.Category));
                        }
                    }
                    catch { /* ignore per-file errors */ }
                }

                // The folder splits its share of the progress between itself and its subfolders
                double share = folder.Weight / (subDirs.Count + 1);
                Interlocked.Add(ref pending, subDirs.Count);
                foreach (var dir in subDirs)
                    queue.Add(new PendingFolder(dir, folder.Category, share));

                lock (progressLock)
                {
                    completed += share;
                    if (completed - reported >= 0.01)
                    {
                        reported = completed;
                        progress.Report(Math.Min(1.0, completed));
                    }
                }
            }

            void Work()
            {
                foreach (var folder in queue.GetConsumingEnumerable(cancellationToken))
                {
                    try
                    {
                        ProcessFolder(folder);
                    }
                    finally
                    {
                        // The last folder to finish releases the workers waiting for more
                        if (Interlocked.Decrement(ref pending) == 0)
                            queue.CompleteAdding();
                    }
                }
            }

            await Task.WhenAll(Enumerable.Range(0, WorkerCount)
                .Select(_ => Task.Factory.StartNew(Work, cancellationToken, TaskCreationOptions.LongRunning, TaskScheduler.Default)));
            cancellationToken.ThrowIfCancellationRequested();

            // Roots can overlap if %TEMP% has been moved, so drop repeats
            return found.DistinctBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(f => f.Size)
                .ToList();
        }

        // One listing returns files and folders with their sizes and dates, which saves a disk lookup per file
        private static FileSystemInfo[] GetEntries(DirectoryInfo dir)
        {
            try { return dir.GetFileSystemInfos(); }
            catch { return Array.Empty<FileSystemInfo>(); }
        }

        // Symbolic links and junctions are not followed: that could list (and delete) files outside the scanned folder
        private static bool IsLink(DirectoryInfo dir)
        {
            // OneDrive folders are reparse points too, but have no link target
            try { return (dir.Attributes & FileAttributes.ReparsePoint) != 0 && dir.LinkTarget != null; }
            catch { return true; }
        }

        private static bool IsUnderTempPath(string? dir)
        {
            // Match whole folder names, so that e.g. "templates" does not count as "temp"
            return dir != null
                && dir.Split(Path.DirectorySeparatorChar).Any(name => TempFolderNames.Contains(name, StringComparer.OrdinalIgnoreCase));
        }

        // Full path without a trailing separator, and with 8.3 names (common in %TEMP%) expanded
        private static string NormalizePath(string path)
        {
            var full = Path.GetFullPath(path);

            var buffer = new char[short.MaxValue];
            uint length = GetLongPathName(full, buffer, (uint)buffer.Length);
            if (length > 0 && length < buffer.Length)
                full = new string(buffer, 0, (int)length);

            return Path.TrimEndingDirectorySeparator(full);
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetLongPathNameW")]
        private static extern uint GetLongPathName(string shortPath, [Out] char[] longPath, uint bufferLength);

        // Cancellation is reported through DeleteResult rather than thrown, so the caller still learns what was deleted
        public Task<DeleteResult> DeleteFilesAsync(IEnumerable<FoundFile> toDelete, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
        {
            return Task.Run(() => DeleteInternal(toDelete, progress, cancellationToken));
        }

        private static DeleteResult DeleteInternal(IEnumerable<FoundFile> toDelete, IProgress<double>? progress, CancellationToken cancellationToken)
        {
            var list = toDelete.ToList();
            var removed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long freed = 0;
            int failed = 0;
            double reported = 0;

            for (int i = 0; i < list.Count; i++)
            {
                if (cancellationToken.IsCancellationRequested)
                    return new DeleteResult(freed, removed, failed, true);

                try
                {
                    var fi = new FileInfo(list[i].Path);
                    if (fi.Exists)
                    {
                        long size = fi.Length;
                        fi.Delete();
                        freed += size;
                    }
                    removed.Add(list[i].Path);
                }
                catch
                {
                    failed++;
                }

                double completed = (double)(i + 1) / list.Count;
                if (completed - reported >= 0.01 || i == list.Count - 1)
                {
                    reported = completed;
                    progress?.Report(completed);
                }
            }

            return new DeleteResult(freed, removed, failed, false);
        }
    }
}
