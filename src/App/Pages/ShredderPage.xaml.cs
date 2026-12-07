using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TuneForge.Core;

namespace TuneForge.App.Pages
{
    public class ShredRow
    {
        public string Path { get; set; }
        public long Size { get; set; }
        public string Name { get { return System.IO.Path.GetFileName(Path); } }
        public string Folder { get { return System.IO.Path.GetDirectoryName(Path); } }
        public string SizeText { get { return Fmt.Bytes(Size); } }
    }

    public partial class ShredderPage : UserControl, IPage
    {
        readonly List<ShredRow> _rows = new List<ShredRow>();
        bool _busy;

        public ShredderPage()
        {
            InitializeComponent();
            if (Elevation.IsElevated)
            {
                Notice.Visibility = Visibility.Visible;
                AddButton.IsEnabled = false;
            }
        }

        public void OnShown() { Refresh(); }

        void Refresh()
        {
            _rows.RemoveAll(delegate(ShredRow r) { return !File.Exists(r.Path); });
            FileList.ItemsSource = null; FileList.ItemsSource = _rows;
            EmptyText.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            long bytes = 0;
            foreach (ShredRow r in _rows) bytes += r.Size;
            ShredButton.Content = _rows.Count == 0 ? "Shred" : "Shred " + Fmt.Count(_rows.Count, "file");
            ShredButton.IsEnabled = !_busy && _rows.Count > 0 && !Elevation.IsElevated;
            if (!_busy) Status.Text = _rows.Count == 0 ? "" : Fmt.Count(_rows.Count, "file") + ", " + Fmt.Bytes(bytes) + ". Shredding cannot be undone.";
        }

        /// <summary>Adds a file after checking it is one that may be shredded. Returns the reason when it is not.</summary>
        string Add(string path)
        {
            path = (path ?? "").Trim().Trim('"');
            if (path.Length == 0) return "Paste a file's full path first.";
            string why = Shredder.WhyNot(path);
            if (why != null) return System.IO.Path.GetFileName(path) + " was not added: " + why + ".";
            string full = SafePath.Normalize(path);
            if (_rows.Exists(delegate(ShredRow r) { return string.Equals(r.Path, full, StringComparison.OrdinalIgnoreCase); })) return "That file is already on the list.";
            ShredRow row = new ShredRow();
            row.Path = full;
            try { row.Size = new FileInfo(full).Length; } catch { }
            _rows.Add(row);
            return null;
        }

        void OnPathKeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) OnAddClick(sender, e); }

        void OnAddClick(object sender, RoutedEventArgs e)
        {
            string error = Add(PathBox.Text);
            if (error == null) PathBox.Clear(); else Ui.Shell.ShowToast(error);
            Refresh();
        }

        void OnBrowseClick(object sender, RoutedEventArgs e)
        {
            Microsoft.Win32.OpenFileDialog dlg = new Microsoft.Win32.OpenFileDialog();
            dlg.Title = "Choose the files to shred";
            dlg.Multiselect = true;
            dlg.CheckFileExists = true;
            if (dlg.ShowDialog(Ui.Shell) != true) return;
            string firstError = null;
            int refused = 0;
            foreach (string f in dlg.FileNames)
            {
                string error = Add(f);
                if (error != null) { refused++; if (firstError == null) firstError = error; }
            }
            if (firstError != null) Ui.Shell.ShowToast(refused == 1 ? firstError : firstError + " " + (refused - 1) + " more were not added either.");
            Refresh();
        }

        void OnTakeOffClick(object sender, RoutedEventArgs e)
        {
            string path = ((Button)sender).Tag as string;
            _rows.RemoveAll(delegate(ShredRow r) { return r.Path == path; });
            Refresh();
        }

        async void OnShredClick(object sender, RoutedEventArgs e)
        {
            if (_busy || _rows.Count == 0) return;
            List<string> paths = new List<string>();
            long bytes = 0;
            string names = "";
            foreach (ShredRow r in _rows)
            {
                paths.Add(r.Path); bytes += r.Size;
                if (paths.Count <= 6) names += "\n• " + r.Name;
            }
            if (paths.Count > 6) names += "\n• and " + (paths.Count - 6) + " more";
            if (!await Ui.Shell.Confirm("Shred " + Fmt.Count(paths.Count, "file") + " for good?",
                Fmt.Bytes(bytes) + " in total. The contents are overwritten and the files deleted. They do not go to the Recycle Bin and cannot be brought back, by you or by TuneForge." + names,
                "Shred", true)) return;

            _busy = true;
            ShredButton.IsEnabled = false;
            Busy.Visibility = Visibility.Visible;
            Refusals.ItemsSource = null;
            ShredResult result = null;
            try
            {
                result = await Ui.Bg<ShredResult>(delegate
                {
                    return Shredder.ShredAll(paths, delegate(string name) { Dispatcher.BeginInvoke(new Action(delegate { Status.Text = "Shredding " + name + "…"; })); });
                });
            }
            catch (Exception ex) { Ui.Shell.ShowToast("Shredding stopped: " + ex.Message); }
            _busy = false;
            Busy.Visibility = Visibility.Hidden;
            Refresh();
            if (result != null)
            {
                Refusals.ItemsSource = result.Refused;
                Ui.Shell.ShowToast("Shredded " + Fmt.Count(result.Shredded, "file") + ", " + Fmt.Bytes(result.Bytes) + "." + (result.Refused.Count > 0 ? " " + result.Refused.Count + " were left untouched; see why below." : ""));
            }
        }
    }
}
