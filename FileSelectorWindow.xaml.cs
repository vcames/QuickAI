using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
namespace QuickAI
{
    public partial class FileSelectorWindow : Window
    {
        public string? SelectedPath { get; private set; }
        private readonly string[] _allowedDirs;
        public FileSelectorWindow(string[] allowedDirs)
        {
            InitializeComponent();
            _allowedDirs = allowedDirs;
            LoadTree();
        }
        // Display only configured roots and populate their initial directory entries.
        private void LoadTree()
        {
            FileTree.Items.Clear();
            foreach (var dir in _allowedDirs)
            {
                if (Directory.Exists(dir))
                {
                    var rootNode = new TreeViewItem { Header = $"📁 {dir}", Tag = dir, FontWeight = FontWeights.Bold, IsExpanded = true };
                    LoadDirectory(rootNode, dir, 1);
                    FileTree.Items.Add(rootNode);
                }
            }
        }
        private void LoadDirectory(TreeViewItem parent, string path, int depth)
        {
            if (depth > 5) return;
            try
            {
                foreach (var dir in Directory.GetDirectories(path))
                {
                    var dirName = Path.GetFileName(dir);
                    var node = new TreeViewItem { Header = $"📁 {dirName}", Tag = dir };
                    try {
                        if (Directory.GetDirectories(dir).Length > 0 || Directory.GetFiles(dir).Length > 0) {
                            node.Items.Add(new TreeViewItem { Header = "Loading..." }); 
                        }
                    } catch {}
                    node.Expanded += (s, e) => ExpandNode(node, dir);
                    parent.Items.Add(node);
                }
                foreach (var file in Directory.GetFiles(path))
                {
                    var fileName = Path.GetFileName(file);
                    parent.Items.Add(new TreeViewItem { Header = $"📄 {fileName}", Tag = file, Foreground = Brushes.DarkBlue });
                }
            }
            catch { }
        }
        private void ExpandNode(TreeViewItem node, string path)
        {
            // Replace the placeholder entry with actual children when a folder is expanded.
            if (node.Items.Count == 1 && node.Items[0] is TreeViewItem dummy && dummy.Header.ToString() == "Loading...")
            {
                node.Items.Clear();
                LoadDirectory(node, path, 4);
            }
        }
        private void FileTree_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            // Only file entries can be returned as the selected target.
            if (FileTree.SelectedItem is TreeViewItem item && item.Tag is string path)
            {
                if (File.Exists(path))
                {
                    SelectedPath = path;
                    this.DialogResult = true;
                    this.Close();
                }
            }
        }
        private void Select_Click(object sender, RoutedEventArgs e)
        {
            if (FileTree.SelectedItem is TreeViewItem item && item.Tag is string path)
            {
                if (File.Exists(path))
                {
                    SelectedPath = path;
                    this.DialogResult = true;
                    this.Close();
                }
            }
        }
        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            this.DialogResult = false;
            this.Close();
        }
    }
}