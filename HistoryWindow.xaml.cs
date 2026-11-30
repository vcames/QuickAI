using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using QuickAI.Services;
namespace QuickAI
{
    public class HistoryNode
    {
        public string Name { get; set; } = "";
        public string FullPath { get; set; } = "";
        public bool IsDirectory { get; set; }
        public DateTime LastWriteTime { get; set; }
        public List<HistoryNode> Children { get; set; } = new();
    }
    public partial class HistoryWindow : Window
    {
        private readonly MainWindow _mainWindow = null!;
        public HistoryWindow(MainWindow owner)
        {
            try
            {
                InitializeComponent();
                _mainWindow = owner;
                this.Owner = owner;
                LoadHistoryTree();
            }
            catch (Exception ex)
            {
                CustomMessageBox.Show(this, $"Failed to initialize history window:\n{ex.Message}", "Error", MessageBoxType.Error);
            }
        }
        // Rebuild the displayed tree from the configured session directory.
        private void LoadHistoryTree()
        {
            var rootNodes = new List<HistoryNode>();
            BuildTree(_mainWindow.WorkDir, rootNodes);
            HistoryTree.ItemsSource = rootNodes;
        }
        private void BuildTree(string currentPath, List<HistoryNode> parentNodeList)
        {
            // Add folder nodes recursively, then append this directory's session files.
            try
            {
                var dirs = Directory.GetDirectories(currentPath);
                foreach (var dir in dirs)
                {
                    var dirName = Path.GetFileName(dir);
                    if (dirName.StartsWith(".")) continue;
                    var dirNode = new HistoryNode
                    {
                        Name = dirName,
                        FullPath = dir,
                        IsDirectory = true,
                        LastWriteTime = Directory.GetLastWriteTime(dir)
                    };
                    BuildTree(dir, dirNode.Children);
                    bool hasMdFiles = false;
                    try
                    {
                        hasMdFiles = Directory.GetFiles(dir, "*.md").Any(f => Path.GetFileName(f) != "qwen.md");
                    }
                    catch {  }
                    parentNodeList.Add(dirNode);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[History] Error reading directories in {currentPath}: {ex.Message}");
            }
            try
            {
                var files = Directory.GetFiles(currentPath, "*.md")
                                     .Where(f => Path.GetFileName(f) != "qwen.md")
                                     .OrderByDescending(f => File.GetLastWriteTime(f));
                foreach (var file in files)
                {
                    parentNodeList.Add(new HistoryNode
                    {
                        Name = Path.GetFileName(file),
                        FullPath = file,
                        IsDirectory = false,
                        LastWriteTime = File.GetLastWriteTime(file)
                    });
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[History] Error reading files in {currentPath}: {ex.Message}");
            }
        }
        private void LoadFile_Click(object sender, RoutedEventArgs e)
        {
            // Load the selected session through the main window before closing the manager.
            if (sender is Button btn && btn.Tag is HistoryNode node && !node.IsDirectory)
            {
                _mainWindow.LoadSession(node.FullPath);
                this.Close();
            }
        }
        private void RenameNode_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is HistoryNode node)
            {
                var newName = SimpleInputBox.Show(
                    node.IsDirectory ? "New folder name:" : "New filename (with .md):", 
                    "Rename", 
                    node.Name, 
                    this);
                if (string.IsNullOrWhiteSpace(newName) || newName == node.Name) return;
                if (!node.IsDirectory && !newName.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
                {
                    newName += ".md";
                }
                try
                {
                    var newPath = Path.Combine(Path.GetDirectoryName(node.FullPath)!, newName);
                    if (node.IsDirectory)
                    {
                        Directory.Move(node.FullPath, newPath);
                    }
                    else
                    {
                        File.Move(node.FullPath, newPath);
                        // The tool sidecar shares the session basename, so it must follow the rename.
                        ToolTraceService.MoveSidecar(node.FullPath, newPath);
                        if (_mainWindow.CurrentSessionFile == node.FullPath)
                        {
                            _mainWindow.SetCurrentSessionFile(newPath);
                        }
                    }
                    LoadHistoryTree();
                }
                catch (Exception ex)
                {
                    CustomMessageBox.Show(this, $"Failed to rename: {ex.Message}", "Error", MessageBoxType.Error);
                }
            }
        }
        private async void DeleteNode_Click(object sender, RoutedEventArgs e)
        {
            // Confirm destructive actions and clear the active session if its file is removed.
            if (sender is Button btn && btn.Tag is HistoryNode node)
            {
                var confirmMsg = node.IsDirectory 
                    ? $"Delete folder '{node.Name}' and ALL its contents?" 
                    : $"Delete file '{node.Name}'?";
                if (CustomMessageBox.Show(this, confirmMsg, "Confirm Delete", MessageBoxType.Confirm) != true)
                {
                    return;
                }
                try
                {
                    if (node.IsDirectory)
                    {
                        Directory.Delete(node.FullPath, true);
                    }
                    else
                    {
                        File.Delete(node.FullPath);
                        ToolTraceService.DeleteSidecar(node.FullPath);
                        if (_mainWindow.CurrentSessionFile == node.FullPath)
                        {
                            await _mainWindow.ClearCurrentSessionAsync();
                        }
                    }
                    LoadHistoryTree();
                }
                catch (Exception ex)
                {
                    CustomMessageBox.Show(this, $"Failed to delete: {ex.Message}", "Error", MessageBoxType.Error);
                }
            }
        }
        private void Close_Click(object sender, RoutedEventArgs e)
        {
            this.Close();
        }
        private void Border_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            this.DragMove();
        }
    }
}