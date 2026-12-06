using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TuneForge.Core;

namespace TuneForge.App.Pages
{
    public class CategoryRow : Observable
    {
        bool _selected;
        CategoryScan _scan;
        public CleanCategory Category { get; private set; }
        public Action Changed;

        public CategoryRow(CleanCategory c) { Category = c; }

        public string Group { get { return Category.Group.ToUpperInvariant(); } }
        public string Name { get { return Category.Name; } }
        public string Description { get { return Category.Description; } }

        public CategoryScan Scan
        {
            get { return _scan; }
            set
            {
                _scan = value;
                Raise("SizeText"); Raise("FilesText"); Raise("StatusText"); Raise("StatusVisibility"); Raise("StatusBrush"); Raise("CanSelect");
            }
        }

        public bool IsSelected
        {
            get { return _selected; }
            set { if (Set(ref _selected, value) && Changed != null) Changed(); }
        }

        public bool CanSelect { get { return _scan != null && _scan.Availability == CleanAvailability.Ready && _scan.Files > 0; } }
        public string SizeText { get { return _scan == null ? "…" : Fmt.Bytes(_scan.Bytes); } }
        public string FilesText { get { return _scan == null ? "" : (_scan.Files == 1 ? "1 item" : _scan.Files.ToString("N0") + " items"); } }

        public string StatusText
        {
            get
            {
                if (_scan == null) return "";
                switch (_scan.Availability)
                {
                    case CleanAvailability.NeedsAdmin: return "Needs administrator";
                    case CleanAvailability.AppRunning: return "Close " + Category.BlockingAppName + " first";
                }
                return "";
            }
        }

        public Visibility StatusVisibility { get { return StatusText.Length > 0 ? Visibility.Visible : Visibility.Collapsed; } }
        public Brush StatusBrush { get { return _scan != null && _scan.Availability == CleanAvailability.AppRunning ? Ui.Res("Warn") : Ui.Res("AccentText"); } }
    }

    public partial class CleanerPage : UserControl, IPage
    {
        public ObservableCollection<CategoryRow> Rows { get; private set; }
        bool _loaded, _cleaning;
        int _scansRunning;

        public CleanerPage()
        {
            Rows = new ObservableCollection<CategoryRow>();
            DataContext = this;
            InitializeComponent();
        }

        public void OnShown()
        {
            if (_loaded) return;
            _loaded = true;
            ScanAll(true);
        }

        void OnScanClick(object sender, RoutedEventArgs e) { ScanAll(false); }

        async void OnStatusClick(object sender, RoutedEventArgs e)
        {
            CategoryRow row = ((FrameworkElement)sender).DataContext as CategoryRow;
            if (row == null || row.Scan == null) return;
            if (row.Scan.Availability == CleanAvailability.NeedsAdmin) await Ui.Shell.EnsureAdmin("Cleaning " + row.Name.ToLowerInvariant());
            else if (row.Scan.Availability == CleanAvailability.AppRunning)
                Ui.Shell.ShowToast("Close " + row.Category.BlockingAppName + " completely (check the system tray), then choose Scan again.");
        }

        async void ScanAll(bool applyDefaults)
        {
            if (_scansRunning > 0 || _cleaning) return;
            try
            {
                Dictionary<string, bool> previous = new Dictionary<string, bool>();
                foreach (CategoryRow r in Rows) previous[r.Category.Id] = r.IsSelected;
                bool first = Rows.Count == 0;

                _scansRunning++; // covers the catalog build
                UpdateState();
                List<CleanCategory> catalog;
                try { catalog = await Ui.Bg<List<CleanCategory>>(CleanerEngine.BuildCatalog); }
                finally { _scansRunning--; }

                Rows.Clear();
                foreach (CleanCategory c in catalog)
                {
                    CategoryRow row = new CategoryRow(c);
                    row.Changed = UpdateState;
                    Rows.Add(row);
                }
                // A few categories at a time; each row fills in as soon as its own scan finishes, and
                // finished rows can be cleaned while big folders (npm has tens of thousands) are still counted.
                SemaphoreSlim gate = new SemaphoreSlim(4);
                List<Task> scans = new List<Task>();
                foreach (CategoryRow row in Rows) scans.Add(ScanRow(row, gate, first || applyDefaults, previous));
                await Task.WhenAll(scans);
                gate.Dispose();
            }
            catch (Exception ex) { Ui.Shell.ShowToast("Scan failed: " + ex.Message); }
            UpdateState();
        }

        async Task ScanRow(CategoryRow row, SemaphoreSlim gate, bool useDefaults, Dictionary<string, bool> previous)
        {
            _scansRunning++;
            UpdateState();
            try
            {
                if (gate != null) await gate.WaitAsync();
                CategoryScan scan;
                try { scan = await Ui.Bg<CategoryScan>(delegate { return CleanerEngine.Scan(row.Category, CancellationToken.None); }); }
                finally { if (gate != null) gate.Release(); }
                row.Scan = scan;
                bool want;
                if (useDefaults || previous == null || !previous.TryGetValue(row.Category.Id, out want)) want = row.Category.DefaultOn;
                row.IsSelected = want && row.CanSelect;
            }
            finally { _scansRunning--; }
            UpdateState();
        }

        /// <summary>Totals, status line and button states, derived from the rows.</summary>
        void UpdateState()
        {
            long bytes = 0; int files = 0, cats = 0, pending = 0;
            foreach (CategoryRow r in Rows)
            {
                if (r.Scan == null) { pending++; continue; }
                if (!r.IsSelected) continue;
                bytes += r.Scan.Bytes; files += r.Scan.Files; cats++;
            }
            SelectedSize.Text = Fmt.Bytes(bytes);
            SelectedCaption.Text = "selected in " + cats + (cats == 1 ? " category, " : " categories, ") + files.ToString("N0") + " items";
            bool scanning = _scansRunning > 0;
            if (!_cleaning)
            {
                if (Rows.Count == 0) StatusLine.Text = "Scanning…";
                else if (scanning) StatusLine.Text = pending > 0 ? "Still measuring " + pending + (pending == 1 ? " large category" : " categories") + "… You can already clean what is listed." : "Scanning…";
                else StatusLine.Text = "Scan complete. Review the list, then choose Clean selected.";
                Progress.IsIndeterminate = scanning;
                Progress.Visibility = scanning ? Visibility.Visible : Visibility.Hidden;
            }
            ScanButton.IsEnabled = !scanning && !_cleaning;
            CleanButton.IsEnabled = !_cleaning && cats > 0;
        }

        async void OnCleanClick(object sender, RoutedEventArgs e)
        {
            if (_cleaning) return;
            List<CategoryRow> chosen = new List<CategoryRow>();
            long bytes = 0;
            bool recycle = false;
            foreach (CategoryRow r in Rows)
            {
                if (!r.IsSelected || r.Scan == null) continue;
                chosen.Add(r); bytes += r.Scan.Bytes;
                if (r.Category.IsRecycleBin) recycle = true;
            }
            if (chosen.Count == 0) return;

            string msg = "This permanently removes " + Fmt.Bytes(bytes) + " from " + chosen.Count + (chosen.Count == 1 ? " category" : " categories") +
                         ". These are caches and temporary files that get recreated when needed. Files in use are skipped.";
            if (recycle) msg += "\n\nThe Recycle Bin is included: everything in it will be gone for good.";
            if (Settings.LoadFailed)
            {
                await Ui.Shell.Inform("Settings could not be read", "The settings file is damaged, so TuneForge cannot tell which locations you asked it never to clean. Nothing will be cleaned until you open Settings and reset them.");
                Ui.Shell.Navigate("settings");
                return;
            }
            if (!await Ui.Shell.Confirm("Clean " + Fmt.Bytes(bytes) + "?", msg, "Clean", recycle)) return;

            _cleaning = true;
            UpdateState();
            Progress.IsIndeterminate = false; Progress.Value = 0; Progress.Visibility = Visibility.Visible;
            long freed = 0; int skipped = 0, done = 0;
            try
            {
                foreach (CategoryRow row in chosen)
                {
                    StatusLine.Text = "Cleaning " + row.Name + "…";
                    CategoryScan scan = row.Scan;
                    CleanOutcome o = await Ui.Bg<CleanOutcome>(delegate { return CleanerEngine.Clean(scan, CancellationToken.None, null); });
                    freed += o.BytesFreed; skipped += o.Skipped;
                    done++;
                    Progress.Value = 100.0 * done / chosen.Count;
                }
            }
            catch (Exception ex) { Ui.Shell.ShowToast("Cleaning stopped: " + ex.Message); }
            _cleaning = false;

            Ui.Shell.ShowToast("Freed " + Fmt.Bytes(freed) + (skipped > 0 ? ". " + skipped.ToString("N0") + " files were in use, too new or protected, and were kept." : "."));
            // Re-measure just the categories that were cleaned.
            List<Task> rescans = new List<Task>();
            foreach (CategoryRow row in chosen) { row.Scan = null; row.IsSelected = false; rescans.Add(ScanRow(row, null, false, null)); }
            UpdateState();
            await Task.WhenAll(rescans);
            foreach (CategoryRow row in chosen) row.IsSelected = false; // nothing is re-selected automatically after a clean
            UpdateState();
        }
    }
}
