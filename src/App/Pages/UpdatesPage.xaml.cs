using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TuneForge.Core;

namespace TuneForge.App.Pages
{
    public class UpdateRow : Observable
    {
        bool _selected;
        string _state = "";
        public SoftwareUpdate Update { get; private set; }
        public Action Changed;
        public UpdateRow(SoftwareUpdate u) { Update = u; }
        public string Name { get { return Update.Name; } }
        public string Id { get { return Update.Id; } }
        public string Current { get { return Update.Current; } }
        public string Available { get { return Update.Available; } }
        public bool Selected { get { return _selected; } set { if (Set(ref _selected, value) && Changed != null) Changed(); } }
        public bool CanSelect { get { return _state != "Updated" && _state != "Updating…"; } }
        public string State { get { return _state; } set { _state = value; Raise("State"); Raise("StateBrush"); Raise("CanSelect"); } }
        public Brush StateBrush { get { return _state == "Updated" ? Ui.Res("Ok") : (_state == "Failed" ? Ui.Res("Crit") : Ui.Res("TextDim")); } }
    }

    public partial class UpdatesPage : UserControl, IPage
    {
        List<UpdateRow> _rows = new List<UpdateRow>();
        bool _loaded, _busy;
        CancellationTokenSource _cts;

        public UpdatesPage() { InitializeComponent(); }

        public void OnShown()
        {
            if (_loaded) return;
            _loaded = true;
            Check();
        }

        void OnCheckClick(object sender, RoutedEventArgs e) { Check(); }

        async void Check()
        {
            if (_busy) return;
            _busy = true;
            CheckButton.IsEnabled = false; UpdateButton.IsEnabled = false;
            Busy.Visibility = Visibility.Visible;
            EmptyText.Visibility = Visibility.Collapsed;
            StatusLine.Text = "Asking winget…";
            string error = null;
            List<SoftwareUpdate> found = new List<SoftwareUpdate>();
            try
            {
                found = await Ui.Bg<List<SoftwareUpdate>>(delegate { string err; List<SoftwareUpdate> l = Winget.ListUpgrades(CancellationToken.None, out err); error = err; return l; });
            }
            catch (Exception ex) { error = ex.Message; }

            _rows = new List<UpdateRow>();
            foreach (SoftwareUpdate u in found)
            {
                UpdateRow r = new UpdateRow(u);
                r.Changed = UpdateTotals;
                _rows.Add(r);
            }
            UpdateList.ItemsSource = _rows;
            SelectAll.IsChecked = false;
            _busy = false;
            CheckButton.IsEnabled = true;
            Busy.Visibility = Visibility.Hidden;
            if (error != null) { EmptyText.Text = error; EmptyText.Visibility = Visibility.Visible; StatusLine.Text = ""; }
            else if (found.Count == 0) { EmptyText.Text = "Everything winget knows about is up to date."; EmptyText.Visibility = Visibility.Visible; StatusLine.Text = ""; }
            UpdateTotals();
        }

        void UpdateTotals()
        {
            int sel = 0;
            foreach (UpdateRow r in _rows) if (r.Selected) sel++;
            if (_rows.Count > 0) StatusLine.Text = Fmt.Count(_rows.Count, "update") + " available, " + sel + " selected";
            UpdateButton.IsEnabled = !_busy && sel > 0;
        }

        void OnSelectAllClick(object sender, RoutedEventArgs e)
        {
            bool on = SelectAll.IsChecked == true;
            foreach (UpdateRow r in _rows) if (r.CanSelect) r.Selected = on;
        }

        async void OnUpdateClick(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            List<UpdateRow> chosen = new List<UpdateRow>();
            foreach (UpdateRow r in _rows) if (r.Selected && r.CanSelect) chosen.Add(r);
            if (chosen.Count == 0) return;
            if (!await Ui.Shell.Confirm("Update " + Fmt.Count(chosen.Count, "app") + "?",
                "winget downloads each installer from the publisher, verifies it, and installs it silently. Apps being updated may close. " +
                "Windows may ask for permission for apps installed for all users. By continuing you accept each app's license terms.", "Update", false)) return;

            _busy = true;
            CheckButton.IsEnabled = false; UpdateButton.IsEnabled = false;
            Output.Clear(); Output.Visibility = Visibility.Visible;
            ConsoleSink sink = new ConsoleSink(Output);
            _cts = new CancellationTokenSource();
            int ok = 0, failed = 0;
            foreach (UpdateRow row in chosen)
            {
                row.State = "Updating…";
                StatusLine.Text = "Updating " + row.Name + "…";
                sink.Line("=== " + row.Name + " ===");
                SoftwareUpdate u = row.Update;
                ProcessResult r = null;
                try
                {
                    CancellationToken ct = _cts.Token;
                    r = await Ui.Bg<ProcessResult>(delegate { return Winget.Upgrade(u, delegate(string line) { if (IsUseful(line)) sink.Line(line); }, ct); });
                }
                catch (Exception ex) { sink.Line(ex.Message); }
                if (r != null && r.Success) { row.State = "Updated"; row.Selected = false; ok++; }
                else { row.State = "Failed"; failed++; }
            }
            _cts.Dispose(); _cts = null;
            _busy = false;
            CheckButton.IsEnabled = true;
            UpdateTotals();
            Ui.Shell.ShowToast(ok + " updated" + (failed > 0 ? ", " + failed + " failed. See the output for details." : "."));
        }

        /// <summary>winget prints spinner and progress-bar frames; keep only real messages.</summary>
        static bool IsUseful(string line)
        {
            string t = (line ?? "").Trim();
            if (t.Length < 3) return false;
            if (t.IndexOf('█') >= 0 || t.IndexOf('▒') >= 0) return false;
            return true;
        }
    }
}
