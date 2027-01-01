using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows.Media;
using WpfApp1.Services;

namespace WpfApp1
{
    // One row in the results list
    public class DisplayItem : INotifyPropertyChanged
    {
        private bool _isSelected;

        public DisplayItem(FoundFile source, FileGroup group)
        {
            Source = source;
            Group = group;
            group.Items.Add(this);
        }

        public FoundFile Source { get; }
        public FileGroup Group { get; }
        public string Path => Source.Path;
        public string FileName => System.IO.Path.GetFileName(Source.Path);
        public string? Folder => System.IO.Path.GetDirectoryName(Source.Path);
        public string Size => SizeText.Format(Source.Size);
        public string LastWrite => Source.LastWrite.ToShortDateString();

        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (SetSelected(value))
                    Group.NotifySelectionChanged();
            }
        }

        // Does not notify the group, so that selecting a whole group updates it only once
        internal bool SetSelected(bool value)
        {
            if (_isSelected == value) return false;
            _isSelected = value;
            Group.SelectedCount += value ? 1 : -1;
            Group.SelectedBytes += value ? Source.Size : -Source.Size;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
            return true;
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    // A category of results. Holds the selection and expansion state, because list containers are recycled while scrolling.
    public class FileGroup : INotifyPropertyChanged
    {
        public FileGroup(string title)
        {
            Title = title;
            (Icon, Brush, SoftBrush, Description) = title switch
            {
                FileScanner.UserTempBucket => ("\uE77B", Frozen("#0B7A5B"), Frozen("#E0F0EA"), "Temporary files left behind by your apps"),
                FileScanner.DownloadsBucket => ("\uE896", Frozen("#2563A8"), Frozen("#E2ECF7"), "Old or unfinished downloads"),
                FileScanner.SystemTempBucket => ("\uE770", Frozen("#8A5A00"), Frozen("#F7ECD6"), "Temporary files left behind by Windows"),
                FileScanner.OtherBucket => ("\uE74C", Frozen("#75489C"), Frozen("#EFE6F6"), "Browser and system caches"),
                _ => ("\uE8B7", Frozen("#A13D63"), Frozen("#F8E4EB"), "The biggest files in the folder you chose")
            };
        }

        public string Icon { get; }
        public Brush Brush { get; }
        public Brush SoftBrush { get; }
        public string Description { get; }

        // Shown on the title card. Note replaces the file count when there is something to explain.
        public string SizeLabel => SizeText.Format(Items.Sum(i => i.Source.Size));
        public string CountLabel => Note ?? SizeText.Files(Items.Count);
        public string? Note { get; set; }
        public double Share { get; set; }
        public bool HasItems => Items.Count > 0;

        public string Title { get; }
        public List<DisplayItem> Items { get; } = new List<DisplayItem>();
        public int SelectedCount { get; internal set; }
        public long SelectedBytes { get; internal set; }
        public bool IsExpanded { get; set; }

        // null means that only some of the files are selected
        public bool? IsSelected
        {
            get => SelectedCount == 0 ? false : SelectedCount == Items.Count ? true : null;
            set
            {
                foreach (var item in Items)
                    item.SetSelected(value == true);
                NotifySelectionChanged();
            }
        }

        internal void NotifySelectionChanged()
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
            SelectionChanged?.Invoke();
        }

        private static Brush Frozen(string color)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
            brush.Freeze();
            return brush;
        }

        public event Action? SelectionChanged;
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    public static class SizeText
    {
        public static string Files(int count) => count == 1 ? "1 file" : $"{count:N0} files";

        public static string Format(double bytes)
        {
            if (bytes < 1024) return $"{bytes:0} B";
            double kb = bytes / 1024;
            if (kb < 1024) return $"{kb:0.0} KB";
            double mb = kb / 1024;
            if (mb < 1024) return $"{mb:0.0} MB";
            return $"{mb / 1024:0.00} GB";
        }
    }
}
