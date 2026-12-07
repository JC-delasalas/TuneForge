using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;

namespace TuneForge.App.Pages
{
    /// <summary>The "File tools" page: a row of tabs over the five file tools.</summary>
    public partial class FilesPage : UserControl, IPage
    {
        readonly Dictionary<string, UserControl> _tools = new Dictionary<string, UserControl>();
        string _current;
        bool _ready;

        public FilesPage()
        {
            InitializeComponent();
            _ready = true;
            Show("large");
        }

        /// <summary>True when the name is one of this page's tabs (used for "--page duplicates" and the like).</summary>
        public static bool IsTab(string key)
        {
            return key == "duplicates" || key == "emptyfolders" || key == "shortcuts" || key == "shredder";
        }

        RadioButton TabFor(string key)
        {
            switch (key)
            {
                case "duplicates": return TabDuplicates;
                case "emptyfolders": return TabEmpty;
                case "shortcuts": return TabShortcuts;
                case "shredder": return TabShredder;
            }
            return TabLarge;
        }

        public void Show(string key)
        {
            RadioButton tab = TabFor(key);
            if (tab.IsChecked != true) { tab.IsChecked = true; return; } // Checked comes back here
            string name = (string)tab.Tag;
            UserControl tool;
            if (!_tools.TryGetValue(name, out tool))
            {
                switch (name)
                {
                    case "duplicates": tool = new DuplicatesPage(); break;
                    case "emptyfolders": tool = new EmptyFoldersPage(); break;
                    case "shortcuts": tool = new ShortcutsPage(); break;
                    case "shredder": tool = new ShredderPage(); break;
                    default: tool = new LargeFilesPage(); break;
                }
                _tools[name] = tool;
            }
            _current = name;
            Host.Content = tool;
            IPage page = tool as IPage;
            if (page != null) page.OnShown();
        }

        void OnTabChecked(object sender, RoutedEventArgs e)
        {
            if (_ready) Show((string)((RadioButton)sender).Tag);
        }

        public void OnShown()
        {
            UserControl tool;
            if (_current != null && _tools.TryGetValue(_current, out tool))
            {
                IPage page = tool as IPage;
                if (page != null) page.OnShown();
            }
        }
    }
}
