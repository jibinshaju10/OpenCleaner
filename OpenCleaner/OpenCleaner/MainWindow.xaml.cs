using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Win32;
using WpfApp1.Services;

namespace WpfApp1
{
    /// <summary>
    /// Interaction logic for MainWindow.xaml
    /// </summary>
    public partial class MainWindow : Window
    {
        private readonly FileScanner _scanner = new FileScanner();
        private CancellationTokenSource? _cts;
        private List<FoundFile> _found = new List<FoundFile>();
        private List<FileGroup> _groups = new List<FileGroup>();
        private TaskCompletionSource<bool>? _dialogResult;
        private long _cacheBytes;
        private int _cacheRefresh;

        // The popup appears at startup when either of these is reached
        private const long ToastMinBytes = 500L * 1024 * 1024;
        private const int ToastMinFiles = 2000;

        // Animated, so that the total counts up to its new value
        private static readonly DependencyProperty ShownBytesProperty = DependencyProperty.Register(
            "ShownBytes", typeof(double), typeof(MainWindow),
            new PropertyMetadata(0.0, (d, e) => ((MainWindow)d).FoundSize.Text = SizeText.Format((double)e.NewValue)));

        public MainWindow()
        {
            InitializeComponent();
            ScanButton.Click += ScanButton_Click;
            LargeFilesButton.Click += LargeFilesButton_Click;
            CleanButton.Click += CleanButton_Click;
            CancelButton.Click += CancelButton_Click;
            QuickCleanButton.Click += QuickCleanButton_Click;
            ToastCleanButton.Click += QuickCleanButton_Click;
            ToastLaterButton.Click += (_, _) => Toast.Visibility = Visibility.Collapsed;
            Loaded += MainWindow_Loaded;
            DialogCloseButton.Click += (_, _) => _dialogResult?.TrySetResult(false);
            DialogDeleteButton.Click += (_, _) => _dialogResult?.TrySetResult(true);
            PreviewKeyDown += MainWindow_PreviewKeyDown;

            ShowEmptyState("\uE721", "See what's taking up space",
                "Scan for junk checks temp folders, Downloads and caches. Find large files searches a folder you choose. You choose what to delete from the results.");
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);

            // Match the title bar to the page (Windows 11; earlier versions ignore it)
            var color = ((SolidColorBrush)Background).Color;
            int colorRef = color.R | color.G << 8 | color.B << 16;
            const int DWMWA_CAPTION_COLOR = 35;
            _ = DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, DWMWA_CAPTION_COLOR, ref colorRef, sizeof(int));
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        private async void ScanButton_Click(object? sender, RoutedEventArgs e)
        {
            await RunScanAsync("Checking temp folders, Downloads and caches", (token, progress) => _scanner.ScanAsync(token, progress));
        }

        private async void LargeFilesButton_Click(object? sender, RoutedEventArgs e)
        {
            var dialog = new OpenFolderDialog
            {
                Title = "Choose a folder to search for large files",
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            };
            if (dialog.ShowDialog(this) != true)
                return;

            var folder = dialog.FolderName;
            if (FileScanner.IsProtected(folder))
            {
                await ShowDialogAsync("Choose another folder", "This folder holds Windows or application files, so OpenCleaner doesn't search it.", "OK");
                return;
            }

            long minBytes = long.Parse((string)MinSizeComboBox.SelectedValue) * 1024 * 1024;
            await RunScanAsync($"Searching {folder}", (token, progress) => _scanner.FindLargeFilesAsync(folder, minBytes, token, progress));
        }

        private async Task RunScanAsync(string description, Func<CancellationToken, IProgress<double>, Task<List<FoundFile>>> scan)
        {
            ShowResults(new List<FoundFile>());
            ShowEmptyState("\uE721", "Scanning", description);
            SetSpinner(true);
            var token = BeginOperation("Scanning...");

            try
            {
                var results = await scan(token, new Progress<double>(SetProgress));
                StatusText.Text = $"{SizeText.Files(results.Count)} found";

                if (results.Any())
                    ShowResults(results);
                else
                    ShowEmptyState("\uE73E", "Nothing to clean here", "No matching files were found.");
            }
            catch (OperationCanceledException)
            {
                StatusText.Text = "Scan canceled";
                ShowEmptyState("\uE711", "Scan canceled", "Start another scan when you're ready.");
            }
            catch (Exception ex)
            {
                StatusText.Text = "Scan failed";
                ShowEmptyState("\uE783", "The scan couldn't finish", ex.Message);
            }
            finally
            {
                SetSpinner(false);
                EndOperation();
            }
        }

        private async void CleanButton_Click(object? sender, RoutedEventArgs e)
        {
            var selected = _groups.SelectMany(g => g.Items).Where(d => d.IsSelected).Select(d => d.Source).ToList();
            if (!selected.Any())
                return;

            // Selected files can be in a collapsed bucket, so spell out where they all are
            var breakdown = string.Join("\n", _groups.Where(g => g.SelectedCount > 0)
                .Select(g => $"{g.Title}: {SizeText.Files(g.SelectedCount)}, {SizeText.Format(g.SelectedBytes)}"));

            bool confirmed = await ShowDialogAsync(
                $"Delete {SizeText.Files(selected.Count)}?",
                $"{breakdown}\n\nThe files are deleted permanently and don't go to the Recycle Bin.",
                "Keep files", offerDelete: true);
            if (!confirmed)
                return;

            await DeleteAsync(_ => Task.FromResult(selected));
        }

        // One click, no confirmation: FindCacheFilesAsync returns only files that are safe to lose
        private async void QuickCleanButton_Click(object? sender, RoutedEventArgs e)
        {
            await DeleteAsync(async token => (await _scanner.FindCacheFilesAsync(token)).Files);
        }

        private async Task DeleteAsync(Func<CancellationToken, Task<List<FoundFile>>> getFiles)
        {
            var token = BeginOperation("Deleting...");
            ResultsPanel.IsEnabled = false;
            CleaningText.Text = "Getting ready";
            CleaningLayer.Visibility = Visibility.Visible;
            FadeIn(CleaningLayer);
            Cleaning.Start();

            try
            {
                var files = await getFiles(token);
                CleaningText.Text = $"Deleting {SizeText.Files(files.Count)}";

                var result = await _scanner.DeleteFilesAsync(files, new Progress<double>(p =>
                {
                    SetProgress(p);
                    Cleaning.SetProgress(p);
                }), token);

                var failed = result.FailedCount > 0 ? $". {SizeText.Files(result.FailedCount)} could not be deleted" : "";
                StatusText.Text = $"{(result.Canceled ? "Canceled after freeing" : "Freed")} {SizeText.Format(result.FreedBytes)}{failed}";

                if (!result.Canceled)
                {
                    CancelButton.IsEnabled = false;
                    CleaningText.Text = $"Freed {SizeText.Format(result.FreedBytes)}";
                    await Cleaning.FinishAsync();
                }

                // files that could not be deleted stay in the list
                var remaining = _found.Where(f => !result.RemovedPaths.Contains(f.Path)).ToList();
                ShowResults(remaining);
                if (!remaining.Any())
                {
                    if (result.Canceled)
                        ShowEmptyState("\uE711", "Cleaning canceled", $"Freed {SizeText.Format(result.FreedBytes)} before stopping.");
                    else
                        ShowEmptyState("\uE73E", result.FailedCount > 0 ? "Cleaning finished" : "All clean", $"Freed {SizeText.Format(result.FreedBytes)}{failed}.");
                }
            }
            catch (OperationCanceledException)
            {
                StatusText.Text = "Cleaning canceled";
            }
            catch (Exception ex)
            {
                StatusText.Text = "Delete failed";
                await ShowDialogAsync("The files couldn't be deleted", ex.Message, "Close");
            }
            finally
            {
                Cleaning.Stop();
                CleaningLayer.Visibility = Visibility.Collapsed;
                ResultsPanel.IsEnabled = true;
                EndOperation();
            }

            await RefreshCacheAsync();
        }

        // Updates the quick clean panel. Only reads; returns what was found, or null if it could not be checked.
        private async Task<CacheScan?> RefreshCacheAsync()
        {
            int refresh = ++_cacheRefresh;
            _cacheBytes = 0;
            UpdateSelection();

            CacheScan scan;
            try
            {
                scan = await _scanner.FindCacheFilesAsync(CancellationToken.None);
            }
            catch (Exception)
            {
                CacheSize.Text = "Unavailable";
                return null;
            }
            if (refresh != _cacheRefresh)
                return null;

            string SizeOf(string category) => SizeText.Format(scan.Files.Where(f => f.Category == category).Sum(f => f.Size));
            _cacheBytes = scan.Files.Sum(f => f.Size);
            CacheSize.Text = SizeText.Format(_cacheBytes);
            TempCacheSize.Text = SizeOf(FileScanner.TempCategory);
            BrowserCacheSize.Text = SizeOf(FileScanner.BrowserCategory);
            SystemCacheSize.Text = SizeOf(FileScanner.SystemCategory);
            OpenBrowsersText.Text = $"Close {string.Join(" and ", scan.OpenBrowsers)} to clean {(scan.OpenBrowsers.Count == 1 ? "its cache" : "their caches")} too.";
            OpenBrowsersText.Visibility = scan.OpenBrowsers.Any() ? Visibility.Visible : Visibility.Collapsed;
            UpdateSelection();
            return scan;
        }

        private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            var scan = await RefreshCacheAsync();
            if (scan == null || _cts != null || _dialogResult != null
                || (_cacheBytes < ToastMinBytes && scan.Files.Count < ToastMinFiles))
                return;

            ToastTitle.Text = $"{SizeText.Format(_cacheBytes)} of temp and cache files";
            ToastText.Text = $"{SizeText.Files(scan.Files.Count)} can be cleaned now. They will be deleted permanently.";
            Toast.Visibility = Visibility.Visible;
            FadeIn(Toast, ToastMove, 48);
        }

        private void CancelButton_Click(object? sender, RoutedEventArgs e)
        {
            CancelButton.IsEnabled = false;
            _cts?.Cancel();
        }

        private CancellationToken BeginOperation(string status)
        {
            ScanButton.IsEnabled = false;
            LargeFilesButton.IsEnabled = false;
            MinSizeComboBox.IsEnabled = false;
            CleanButton.IsEnabled = false;
            QuickCleanButton.IsEnabled = false;
            Toast.Visibility = Visibility.Collapsed;
            CancelButton.IsEnabled = true;
            CancelButton.Visibility = Visibility.Visible;
            StatusText.Text = status;

            ProgressScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            ProgressTrack.Opacity = 1;
            Sweep.Opacity = 1;
            if (SystemParameters.ClientAreaAnimation)
            {
                SweepMove.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-240, ActualWidth, TimeSpan.FromSeconds(1.4))
                {
                    RepeatBehavior = RepeatBehavior.Forever
                });
            }

            _cts = new CancellationTokenSource();
            return _cts.Token;
        }

        private void EndOperation()
        {
            _cts?.Dispose();
            _cts = null;
            ScanButton.IsEnabled = true;
            LargeFilesButton.IsEnabled = true;
            MinSizeComboBox.IsEnabled = true;
            CancelButton.Visibility = Visibility.Collapsed;

            Sweep.Opacity = 0;
            SweepMove.BeginAnimation(TranslateTransform.XProperty, null);
            Animate(ProgressScale, ScaleTransform.ScaleXProperty, 0, 400);
            UpdateSelection();
        }

        private void SetProgress(double value)
        {
            // Ignore reports that arrive after the operation ended
            if (_cts != null)
                Animate(ProgressScale, ScaleTransform.ScaleXProperty, value, 300);
        }

        private void ShowResults(List<FoundFile> results)
        {
            _found = results;
            var openGroups = _groups.Where(g => g.IsExpanded).Select(g => g.Title).ToHashSet();
            _groups = new List<FileGroup>();
            var items = new List<DisplayItem>(results.Count);

            // A junk scan always shows all its buckets, even the empty ones
            bool isJunk = results.Any(f => FileScanner.Buckets.Contains(f.Category));
            var byCategory = results.ToLookup(f => f.Category);
            long total = results.Sum(f => f.Size);

            foreach (var category in isJunk ? FileScanner.Buckets : byCategory.Select(c => c.Key))
            {
                var group = new FileGroup(category) { IsExpanded = openGroups.Contains(category) };
                group.SelectionChanged += UpdateSelection;
                _groups.Add(group);
                items.AddRange(byCategory[category].Select(f => new DisplayItem(f, group)));
                group.Share = total > 0 ? (double)byCategory[category].Sum(f => f.Size) / total : 0;

                if (category == FileScanner.SystemTempBucket && !group.HasItems && !FileScanner.CanReadSystemTemp())
                    group.Note = "Needs administrator";
            }

            // Naming the groups up front keeps their order and shows the empty ones
            var grouping = new PropertyGroupDescription(nameof(DisplayItem.Group));
            foreach (var group in _groups)
                grouping.GroupNames.Add(group);

            var view = new ListCollectionView(items);
            view.GroupDescriptions.Add(grouping);
            FilesListView.ItemsSource = view;

            if (results.Any())
            {
                EmptyState.Visibility = Visibility.Collapsed;
                ResultsPanel.Visibility = Visibility.Visible;
                FadeIn(ResultsPanel, ListMove, 24);
            }

            Animate(this, ShownBytesProperty, results.Sum(f => f.Size), 700);
            UpdateSelection();
        }

        private void ShowEmptyState(string icon, string title, string text)
        {
            EmptyIcon.Text = icon;
            EmptyTitle.Text = title;
            EmptyText.Text = text;
            ResultsPanel.Visibility = Visibility.Collapsed;
            EmptyState.Visibility = Visibility.Visible;
            FadeIn(EmptyState);
        }

        private void SetSpinner(bool on)
        {
            Spinner.Opacity = on ? 1 : 0;
            SpinnerRotate.BeginAnimation(RotateTransform.AngleProperty, on && SystemParameters.ClientAreaAnimation
                ? new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1.1)) { RepeatBehavior = RepeatBehavior.Forever }
                : null);
        }

        private void UpdateSelection()
        {
            int count = _groups.Sum(g => g.SelectedCount);
            SelectionText.Text = count == 0
                ? "No files selected"
                : $"{SizeText.Files(count)} selected, {SizeText.Format(_groups.Sum(g => g.SelectedBytes))}";
            CleanButton.IsEnabled = count > 0 && _cts == null;
            QuickCleanButton.IsEnabled = _cacheBytes > 0 && _cts == null;
        }

        // Returns true only if the user chose to delete
        private async Task<bool> ShowDialogAsync(string title, string text, string closeLabel, bool offerDelete = false)
        {
            var previousFocus = Keyboard.FocusedElement;
            DialogTitle.Text = title;
            DialogText.Text = text;
            DialogCloseButton.Content = closeLabel;
            DialogDeleteButton.Visibility = offerDelete ? Visibility.Visible : Visibility.Collapsed;
            MainContent.IsHitTestVisible = false;
            DialogLayer.Visibility = Visibility.Visible;
            FadeIn(DialogLayer, DialogMove, 16);
            DialogLayer.UpdateLayout();
            DialogCloseButton.Focus();

            _dialogResult = new TaskCompletionSource<bool>();
            try
            {
                return await _dialogResult.Task;
            }
            finally
            {
                _dialogResult = null;
                DialogLayer.Visibility = Visibility.Collapsed;
                MainContent.IsHitTestVisible = true;
                previousFocus?.Focus();
            }
        }

        private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape)
                return;

            if (_dialogResult != null)
                _dialogResult.TrySetResult(false);
            else if (_cts != null)
                CancelButton_Click(sender, e);
            else
                return;

            e.Handled = true;
        }

        private static void FadeIn(UIElement element, TranslateTransform? move = null, double distance = 0)
        {
            if (!SystemParameters.ClientAreaAnimation)
            {
                element.Opacity = 1;
                return;
            }

            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var duration = TimeSpan.FromMilliseconds(320);
            element.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration) { EasingFunction = ease });
            move?.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(distance, 0, duration) { EasingFunction = ease });
        }

        // Moves a value from where it is now; jumps straight there if Windows animations are turned off
        private static void Animate(IAnimatable target, DependencyProperty property, double to, int milliseconds)
        {
            target.BeginAnimation(property, new DoubleAnimation(to, TimeSpan.FromMilliseconds(SystemParameters.ClientAreaAnimation ? milliseconds : 0))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });
        }
    }
}
