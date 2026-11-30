using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Extensions.Configuration;
using QuickAI.Services;
using WinForms = System.Windows.Forms;
namespace QuickAI
{
    public partial class RagSettingsWindow : Window
    {
        private readonly IConfiguration _config;
        public RagSettingsWindow()
        {
            InitializeComponent();
            _config = new ConfigurationBuilder()
                .SetBasePath(AppContext.BaseDirectory)
                .AddJsonFile("appsettings.json", optional: false, reloadOnChange: false)
                .Build();
            LoadSettings();
            UpdateStats();
        }
        // Populate the controls from the current RAG configuration.
        private void LoadSettings()
        {
            var ragSection = _config.GetSection("App:Rag");
            ChkEnableRag.IsChecked = bool.TryParse(ragSection["Enabled"], out var enabled) && enabled;
            TxtEmbeddingApiUrl.Text = ragSection["EmbeddingApiUrl"] ?? "https://cloud:52252/embeddings";
            TxtTopK.Text = ragSection["TopK"]?.ToString() ?? "3";
            TxtKnowledgeBaseDir.Text = ragSection["KnowledgeBaseDir"] ?? "";
            string encryptedKey = ragSection["EmbeddingApiKey"] ?? "";
            PwdEmbeddingApiKey.Password = DecryptToken(encryptedKey);
        }
        private void UpdateStats()
        {
            try
            {
                using var tempService = new RagService(_config);
                var stats = tempService.GetStats();
                TxtStats.Text = $"Indexed chunks: {stats.count} | Database size: {stats.sizeMb} MB";
            }
            catch (Exception ex)
            {
                TxtStats.Text = $"Stats pending... ({ex.GetType().Name})";
                Console.WriteLine($"[RAG Stats] Failed to read immediately: {ex.Message}");
            }
        }
        private void BtnApply_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // Persist RAG settings while leaving unrelated application configuration intact.
                var path = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
                var json = File.ReadAllText(path);
                var rootNode = JsonNode.Parse(json)?.AsObject();
                if (rootNode == null) throw new Exception("Invalid JSON structure");
                if (rootNode["App"] is not JsonObject appNode)
                {
                    appNode = new JsonObject();
                    rootNode["App"] = appNode;
                }
                if (appNode["Rag"] is not JsonObject ragNode)
                {
                    ragNode = new JsonObject();
                    appNode["Rag"] = ragNode;
                }
                ragNode["Enabled"] = ChkEnableRag.IsChecked ?? true;
                ragNode["EmbeddingApiUrl"] = TxtEmbeddingApiUrl.Text.Trim();
                ragNode["EmbeddingApiKey"] = EncryptToken(PwdEmbeddingApiKey.Password);
                if (int.TryParse(TxtTopK.Text.Trim(), out int topK))
                {
                    ragNode["TopK"] = topK;
                }
                ragNode["ChunkRounds"] = 5; 
                ragNode["KnowledgeBaseDir"] = TxtKnowledgeBaseDir.Text.Trim();
                var options = new JsonSerializerOptions { WriteIndented = true };
                File.WriteAllText(path, rootNode.ToJsonString(options));
                this.DialogResult = true;
                this.Close();
            }
            catch (Exception ex)
            {
                CustomMessageBox.Show(this, $"Failed to save: {ex.Message}", "Error", MessageBoxType.Error);
                this.DialogResult = false;
            }
        }
        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            this.DialogResult = false;
            this.Close();
        }
        private async void BtnRebuild_Click(object sender, RoutedEventArgs e)
        {
            // Recreate the index from saved conversations and the configured knowledge base.
            if (CustomMessageBox.Show(this, "This will delete all existing index and rebuild from scratch.\n\nContinue?", "Confirm", MessageBoxType.Confirm) == true)
            {
                BtnRebuild.IsEnabled = false;
                BtnRebuild.Content = "Rebuilding...";
                BtnClear.IsEnabled = false;
                try
                {
                    var workDir = _config["App:WorkDir"] ?? "Chatlogs";
                    var fullWorkDir = Path.Combine(AppContext.BaseDirectory, workDir);
                    using var service = new RagService(_config);
                    int insertedChunks = await service.RebuildIndexAsync(fullWorkDir);
                    CustomMessageBox.Show(this, $"Index rebuilt successfully!\n\nNewly inserted chunks: {insertedChunks}", "Success", MessageBoxType.Info);
                    await Task.Delay(500); 
                    UpdateStats();
                }
                catch (Exception ex)
                {
                    CustomMessageBox.Show(this, $"Failed to rebuild index:\n{ex.Message}", "Error", MessageBoxType.Error);
                }
                finally
                {
                    BtnRebuild.IsEnabled = true;
                    BtnRebuild.Content = "🔄 Rebuild Index";
                    BtnClear.IsEnabled = true;
                }
            }
        }
        private async void BtnClear_Click(object sender, RoutedEventArgs e)
        {
            // Clear indexed chunks without changing the configured RAG settings.
            if (CustomMessageBox.Show(this, "This will delete all index data permanently.\n\nContinue?", "Confirm", MessageBoxType.Confirm) == true)
            {
                BtnClear.IsEnabled = false;
                BtnRebuild.IsEnabled = false;
                try
                {
                    using var service = new RagService(_config);
                    service.ClearIndex();
                    CustomMessageBox.Show(this, "Index cleared successfully.", "Info", MessageBoxType.Info);
                    await Task.Delay(500);
                    UpdateStats();
                }
                catch (Exception ex)
                {
                    CustomMessageBox.Show(this, $"Failed to clear index:\n{ex.Message}", "Error", MessageBoxType.Error);
                }
                finally
                {
                    BtnClear.IsEnabled = true;
                    BtnRebuild.IsEnabled = true;
                }
            }
        }
        private void BtnBrowseKbDir_Click(object sender, RoutedEventArgs e)
        {
            using var dialog = new WinForms.FolderBrowserDialog
            {
                Description = "Select your Knowledge Base Directory (e.g., D:/MyNotes)",
                UseDescriptionForTitle = true,
                SelectedPath = TxtKnowledgeBaseDir.Text.Trim()
            };
            if (dialog.ShowDialog() == WinForms.DialogResult.OK)
            {
                TxtKnowledgeBaseDir.Text = dialog.SelectedPath.Replace("\\", "/");
            }
        }
        private string EncryptToken(string plainText)
        {
            if (string.IsNullOrEmpty(plainText)) return "";
            try
            {
                byte[] plainBytes = Encoding.UTF8.GetBytes(plainText);
                byte[] encryptedBytes = ProtectedData.Protect(plainBytes, null, DataProtectionScope.CurrentUser);
                return Convert.ToBase64String(encryptedBytes);
            }
            catch { return ""; }
        }
        private string DecryptToken(string encryptedBase64)
        {
            if (string.IsNullOrEmpty(encryptedBase64)) return "";
            try
            {
                byte[] encryptedBytes = Convert.FromBase64String(encryptedBase64);
                byte[] plainBytes = ProtectedData.Unprotect(encryptedBytes, null, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(plainBytes);
            }
            catch { return ""; }
        }
    }
}