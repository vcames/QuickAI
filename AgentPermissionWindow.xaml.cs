using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using System.Windows;
using WinForms = System.Windows.Forms;
namespace QuickAI
{
    public partial class AgentPermissionWindow : Window
    {
        private readonly string _configPath;
        private List<string> _allowedDirs = new();
        public AgentPermissionWindow()
        {
            InitializeComponent();
            _configPath = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
            LoadConfig();
        }
        // Load the current Agent access rules and global action permissions.
        private void LoadConfig()
        {
            if (!File.Exists(_configPath)) return;
            try
            {
                var json = File.ReadAllText(_configPath);
                var rootNode = JsonNode.Parse(json)?.AsObject();
                if (rootNode == null) return;
                _allowedDirs = new List<string>();
                if (rootNode["AgentPermissions"] is JsonObject perm)
                {
                    if (perm["AllowedDirectories"] is JsonArray dirs)
                    {
                        foreach (var dir in dirs)
                        {
                            var val = dir?.GetValue<string>();
                            if (!string.IsNullOrEmpty(val)) _allowedDirs.Add(val);
                        }
                    }
                    AllowModifyCheckBox.IsChecked = perm["AllowFileModification"]?.GetValue<bool>() ?? false;
                    AllowShellCheckBox.IsChecked = perm["AllowShellExecution"]?.GetValue<bool>() ?? false;
                }
                DirListBox.ItemsSource = _allowedDirs;
            }
            catch
            {
            }
        }
        private void BrowseDir_Click(object sender, RoutedEventArgs e)
        {
            using var dialog = new WinForms.FolderBrowserDialog
            {
                Description = "Select a directory for AI Agent to access",
                UseDescriptionForTitle = true
            };
            if (dialog.ShowDialog() == WinForms.DialogResult.OK)
            {
                NewDirTextBox.Text = dialog.SelectedPath.Replace("\\", "/");
            }
        }
        private void AddDir_Click(object sender, RoutedEventArgs e)
        {
            var dir = NewDirTextBox.Text.Trim();
            if (!string.IsNullOrEmpty(dir) && !_allowedDirs.Contains(dir))
            {
                _allowedDirs.Add(dir);
                DirListBox.ItemsSource = null;
                DirListBox.ItemsSource = _allowedDirs;
                NewDirTextBox.Text = "";
            }
        }
        private void RemoveDir_Click(object sender, RoutedEventArgs e)
        {
            if (DirListBox.SelectedItem is string selectedDir)
            {
                _allowedDirs.Remove(selectedDir);
                DirListBox.ItemsSource = null;
                DirListBox.ItemsSource = _allowedDirs;
            }
        }
        private void Save_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // Update only the AgentPermissions section while preserving the rest of the configuration.
                var json = File.ReadAllText(_configPath);
                var rootNode = JsonNode.Parse(json)?.AsObject();
                if (rootNode == null) throw new Exception("Invalid JSON structure");
                var permNode = new JsonObject
                {
                    ["AllowedDirectories"] = JsonValue.Create(_allowedDirs),
                    ["AllowFileModification"] = AllowModifyCheckBox.IsChecked ?? false,
                    ["AllowShellExecution"] = AllowShellCheckBox.IsChecked ?? false
                };
                rootNode["AgentPermissions"] = permNode;
                var options = new JsonSerializerOptions 
                { 
                    WriteIndented = true,
                    TypeInfoResolver = new DefaultJsonTypeInfoResolver() 
                };
                File.WriteAllText(_configPath, rootNode.ToJsonString(options));
                this.DialogResult = true;
                this.Close();
            }
            catch (Exception ex)
            {
                CustomMessageBox.Show(this, $"Failed to save permissions: {ex.Message}", "Error", MessageBoxType.Error);
            }
        }
        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            this.DialogResult = false;
            this.Close();
        }
    }
}