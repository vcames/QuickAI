using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Input;
namespace QuickAI
{
    public class DirectoryNode
    {
        public string Name { get; set; } = "";
        public string FullPath { get; set; } = "";
        public bool IsRoot { get; set; } = false;
        public List<DirectoryNode> Children { get; set; } = new();
    }
    public partial class SaveSessionWindow : Window
    {
        private readonly string _workDir;
        public SaveSessionWindow(string workDir, string defaultFileName)
        {
            InitializeComponent();
            _workDir = workDir;
            TxtFileName.Text = defaultFileName;
            LoadDirectoryTree();
        }
        // Build the selectable save-location tree rooted at the working directory.
        private void LoadDirectoryTree()
        {
            var rootNodes = new List<DirectoryNode>();
            var rootNode = new DirectoryNode
            {
                Name = "Chatlogs",
                FullPath = _workDir,
                IsRoot = true,
                Children = new List<DirectoryNode>()
            };
            BuildDirectoryTree(_workDir, rootNode.Children);
            rootNodes.Add(rootNode);
            DirectoryTree.ItemsSource = rootNodes;
        }
        private void BuildDirectoryTree(string currentPath, List<DirectoryNode> parentNodeList)
        {
            try
            {
                var dirs = Directory.GetDirectories(currentPath);
                foreach (var dir in dirs)
                {
                    var dirName = Path.GetFileName(dir);
                    if (dirName.StartsWith(".")) continue;
                    var node = new DirectoryNode
                    {
                        Name = dirName,
                        FullPath = dir,
                        Children = new List<DirectoryNode>()
                    };
                    BuildDirectoryTree(dir, node.Children);
                    parentNodeList.Add(node);
                }
            }
            catch
            {
            }
        }
        private void Save_Click(object sender, RoutedEventArgs e)
        {
            // Validate the chosen folder and filename before returning the final path.
            var selectedItem = DirectoryTree.SelectedItem as DirectoryNode;
            if (selectedItem == null)
            {
                CustomMessageBox.Show(this, "Please select a directory.", "Warning", MessageBoxType.Warning);
                return;
            }
            string fileName = TxtFileName.Text.Trim();
            if (string.IsNullOrWhiteSpace(fileName))
            {
                CustomMessageBox.Show(this, "Please enter a file name.", "Warning", MessageBoxType.Warning);
                return;
            }
            if (!fileName.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
            {
                fileName += ".md";
            }
            this.Tag = Path.Combine(selectedItem.FullPath, fileName);
            this.DialogResult = true;
            this.Close();
        }
        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            this.DialogResult = false;
            this.Close();
        }
        private void NewSession_Click(object sender, RoutedEventArgs e)
        {
            this.Tag = "__NEW_SESSION__";
            this.DialogResult = true;
            this.Close();
        }
        private void Border_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            this.DragMove();
        }
    }
}