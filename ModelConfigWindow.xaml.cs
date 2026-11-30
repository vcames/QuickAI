using System;
using System.Security.Cryptography;
using System.Text;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using WinForms = System.Windows.Forms;
namespace QuickAI
{
    public partial class ModelConfigWindow : Window
    {
        private List<MainWindow.ModelConfig> _models = new();
        private MainWindow.ModelConfig? _currentEditingItem = null;
        public ModelConfigWindow()
        {
            InitializeComponent();
            LoadConfig();
        }
        private void AppExpander_Expanded(object sender, RoutedEventArgs e)
        {
            if (ModelsExpander != null && ModelsExpander.IsExpanded) ModelsExpander.IsExpanded = false;
        }
        private void ModelsExpander_Expanded(object sender, RoutedEventArgs e)
        {
            if (AppExpander != null && AppExpander.IsExpanded) AppExpander.IsExpanded = false;
        }
        // Load model, application, and TTS settings into the editor controls.
        private void LoadConfig()
        {
            var path = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
            if (!File.Exists(path))
            {
                CustomMessageBox.Show(Application.Current.MainWindow, "appsettings.json not found!", "Error", MessageBoxType.Error);
                return;
            }
            try
            {
                var json = File.ReadAllText(path);
                var options = new JsonSerializerOptions 
                { 
                    PropertyNameCaseInsensitive = true, 
                    AllowTrailingCommas = true,
                    NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowReadingFromString | 
                                     System.Text.Json.Serialization.JsonNumberHandling.WriteAsString
                };
                var root = JsonSerializer.Deserialize<JsonNode>(json, options)?.AsObject();
                if (root != null)
                {
                    if (root["Models"] is JsonArray modelsArray)
                    {
                        _models.Clear();
                        foreach (var item in modelsArray)
                        {
                            var model = item.Deserialize<MainWindow.ModelConfig>(options);
                            if (model != null) _models.Add(model);
                        }
                    }
                    if (root["App"] is JsonObject appNode)
                    {
                        TxtWorkDir.Text = appNode["WorkDir"]?.GetValue<string>() ?? "Chatlogs";
                        SelectComboBoxItem(CmbTheme, appNode["Theme"]?.GetValue<string>() ?? "Light");
                        if (appNode["Tts"] is JsonObject ttsNode)
                        {
                            TxtTtsApiUrl.Text = ttsNode["ApiUrl"]?.GetValue<string>() ?? "";
                            TxtTtsVoice.Text = ttsNode["Voice"]?.GetValue<string>() ?? "";
                            TxtTtsSpeed.Text = ttsNode["Speed"]?.GetValue<object>()?.ToString() ?? "1.0";
                            string encryptedToken = ttsNode["BearerToken"]?.GetValue<string>() ?? "";
                            PwdTtsBearerToken.Password = DecryptToken(encryptedToken);
                        }
                    }
                    ModelListBox.ItemsSource = null; 
                    ModelListBox.ItemsSource = _models;
                    if (_models.Count > 0) ModelListBox.SelectedIndex = 0;
                }
            }
            catch (Exception ex)
            {
                CustomMessageBox.Show(Application.Current.MainWindow, $"Failed to load config: {ex.Message}", "Error", MessageBoxType.Error);
            }
        }
        private void UpdateRealtimeControlsState()
        {
            if (_currentEditingItem == null) return;
            bool isAudio = _currentEditingItem.Type == "audio";
            TxtVoice.IsEnabled = isAudio;
            TxtTranscriptionModel.IsEnabled = isAudio;
            CmbInputAudioFormat.IsEnabled = isAudio;
            CmbOutputAudioFormat.IsEnabled = isAudio;
            CmbVadType.IsEnabled = isAudio;
            TxtVadThreshold.IsEnabled = isAudio;
            TxtVadSilenceDurationMs.IsEnabled = isAudio;
        }
        private void CmbType_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_currentEditingItem != null)
            {
                _currentEditingItem.Type = (CmbType.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "mix";
                UpdateRealtimeControlsState();
            }
        }
        private void SaveCurrentToItem()
        {
            if (_currentEditingItem != null)
            {
                _currentEditingItem.DisplayName = TxtDisplayName.Text.Trim();
                _currentEditingItem.ModelId = TxtModelId.Text.Trim();
                _currentEditingItem.Provider = (CmbProvider.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Ollama";
                _currentEditingItem.ApiUrl = TxtApiUrl.Text.Trim();
                _currentEditingItem.BearerToken = EncryptToken(PwdModelBearerToken.Password);
                _currentEditingItem.Type = (CmbType.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "mix";
                if (_currentEditingItem.RealtimeConfig == null)
                    _currentEditingItem.RealtimeConfig = new MainWindow.RealtimeConfigModel();
                _currentEditingItem.RealtimeConfig.Voice = TxtVoice.Text.Trim();
                _currentEditingItem.RealtimeConfig.TranscriptionModel = TxtTranscriptionModel.Text.Trim();
                _currentEditingItem.RealtimeConfig.InputAudioFormat = (CmbInputAudioFormat.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "pcm16";
                _currentEditingItem.RealtimeConfig.OutputAudioFormat = (CmbOutputAudioFormat.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "pcm16";
                _currentEditingItem.RealtimeConfig.VadType = (CmbVadType.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "server_vad";
                if (double.TryParse(TxtVadThreshold.Text, out double threshold)) _currentEditingItem.RealtimeConfig.VadThreshold = threshold;
                if (int.TryParse(TxtVadSilenceDurationMs.Text, out int duration)) _currentEditingItem.RealtimeConfig.VadSilenceDurationMs = duration;
                // 🌟 Core Addition: Save Web Search Configuration
                if (_currentEditingItem.SearchConfig == null)
                    _currentEditingItem.SearchConfig = new MainWindow.SearchConfigModel();
                    
                _currentEditingItem.SearchConfig.EnableSearch = ChkEnableSearch.IsChecked ?? false;
                _currentEditingItem.SearchConfig.SearchProvider = (CmbSearchProvider.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "DeepSeek";
                _currentEditingItem.SearchConfig.SearchApiUrl = TxtSearchApiUrl.Text.Trim(); 
                _currentEditingItem.SearchConfig.SearchApiKey = EncryptToken(PwdSearchApiKey.Password);
                
                ModelListBox.Items.Refresh(); 
            }
        }
        private void ModelListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            // Persist edits to the previous selection before displaying the newly selected model.
            SaveCurrentToItem(); 
            _currentEditingItem = ModelListBox.SelectedItem as MainWindow.ModelConfig;
            if (_currentEditingItem != null)
            {
                DetailPanel.IsEnabled = true;
                TxtDisplayName.Text = _currentEditingItem.DisplayName;
                TxtModelId.Text = _currentEditingItem.ModelId;
                SelectComboBoxItem(CmbProvider, _currentEditingItem.Provider);
                TxtApiUrl.Text = _currentEditingItem.ApiUrl;
                PwdModelBearerToken.Password = DecryptToken(_currentEditingItem.BearerToken);
                SelectComboBoxItem(CmbType, _currentEditingItem.Type);
                var rt = _currentEditingItem.RealtimeConfig ?? new MainWindow.RealtimeConfigModel();
                TxtVoice.Text = rt.Voice ?? "longanqian";
                TxtTranscriptionModel.Text = rt.TranscriptionModel ?? "";
                SelectComboBoxItem(CmbInputAudioFormat, rt.InputAudioFormat ?? "pcm16");
                SelectComboBoxItem(CmbOutputAudioFormat, rt.OutputAudioFormat ?? "pcm16");
                SelectComboBoxItem(CmbVadType, rt.VadType ?? "server_vad");
                TxtVadThreshold.Text = rt.VadThreshold.ToString();
                TxtVadSilenceDurationMs.Text = rt.VadSilenceDurationMs.ToString();
                // 🌟 Core Addition: Load Web Search Configuration
                var searchConfig = _currentEditingItem.SearchConfig ?? new MainWindow.SearchConfigModel();
                ChkEnableSearch.IsChecked = searchConfig.EnableSearch;
                SelectComboBoxItem(CmbSearchProvider, searchConfig.SearchProvider ?? "DeepSeek");
                TxtSearchApiUrl.Text = searchConfig.SearchApiUrl ?? ""; 
                PwdSearchApiKey.Password = DecryptToken(searchConfig.SearchApiKey ?? "");
                
                UpdateRealtimeControlsState();
            }
            else { DetailPanel.IsEnabled = false; }
        }
        private void SelectComboBoxItem(ComboBox cmb, string value)
        {
            foreach (ComboBoxItem item in cmb.Items)
            {
                if (item.Content?.ToString() == value) { cmb.SelectedItem = item; return; }
            }
            cmb.SelectedIndex = 0;
        }
        private void Add_Click(object sender, RoutedEventArgs e)
        {
            SaveCurrentToItem();
            var newItem = new MainWindow.ModelConfig { DisplayName = "New Model", ModelId = "new-model", Type = "text" };
            _models.Add(newItem);
            ModelListBox.Items.Refresh();
            ModelListBox.SelectedItem = newItem;
        }
        private void Delete_Click(object sender, RoutedEventArgs e)
        {
            if (_currentEditingItem == null) return;
            if (CustomMessageBox.Show(this, $"Delete model '{_currentEditingItem.DisplayName}'?", "Confirm", MessageBoxType.Confirm) == true)
            {
                _models.Remove(_currentEditingItem);
                _currentEditingItem = null;
                ModelListBox.Items.Refresh();
                if (_models.Count > 0) ModelListBox.SelectedIndex = 0;
                else DetailPanel.IsEnabled = false;
            }
        }
        private void MoveUp_Click(object sender, RoutedEventArgs e)
        {
            if (_currentEditingItem == null) return;
            int index = _models.IndexOf(_currentEditingItem);
            if (index > 0)
            {
                _models.RemoveAt(index);
                _models.Insert(index - 1, _currentEditingItem);
                ModelListBox.ItemsSource = null;
                ModelListBox.ItemsSource = _models;
                ModelListBox.SelectedIndex = index - 1;
            }
        }
        private void MoveDown_Click(object sender, RoutedEventArgs e)
        {
            if (_currentEditingItem == null) return;
            int index = _models.IndexOf(_currentEditingItem);
            if (index < _models.Count - 1)
            {
                _models.RemoveAt(index);
                _models.Insert(index + 1, _currentEditingItem);
                ModelListBox.ItemsSource = null;
                ModelListBox.ItemsSource = _models;
                ModelListBox.SelectedIndex = index + 1;
            }
        }
        private void Save_Click(object sender, RoutedEventArgs e)
        {
            // Write the edited models and application settings back to the existing JSON document.
            SaveCurrentToItem(); 
            try
            {
                var path = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
                var json = File.ReadAllText(path);
                var rootNode = JsonNode.Parse(json)?.AsObject();
                if (rootNode == null) throw new Exception("Invalid JSON structure");
                var modelsArray = new JsonArray();
                foreach (var model in _models)
                {
                    var modelJson = JsonSerializer.SerializeToNode(model);
                    if (modelJson != null)
                    {
                        modelsArray.Add(modelJson);
                    }
                }
                rootNode["Models"] = modelsArray;
                if (rootNode["App"] is not JsonObject appNode)
                {
                    appNode = new JsonObject();
                    rootNode["App"] = appNode;
                }
                appNode["WorkDir"] = TxtWorkDir.Text.Trim();
                appNode["Theme"] = (CmbTheme.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Light";
                if (appNode["Tts"] is not JsonObject ttsNode)
                {
                    ttsNode = new JsonObject();
                    appNode["Tts"] = ttsNode;
                }
                ttsNode["ApiUrl"] = TxtTtsApiUrl.Text.Trim();
                ttsNode["Voice"] = TxtTtsVoice.Text.Trim();
                if (double.TryParse(TxtTtsSpeed.Text, out double speed)) 
                    ttsNode["Speed"] = speed;
                else 
                    ttsNode["Speed"] = 1.0;
                ttsNode["BearerToken"] = EncryptToken(PwdTtsBearerToken.Password);
                if (ttsNode["UseStream"] == null) ttsNode["UseStream"] = true;
                var options = new JsonSerializerOptions { WriteIndented = true };
                File.WriteAllText(path, rootNode.ToJsonString(options));
                this.Close();
            }
            catch (Exception ex)
            {
                CustomMessageBox.Show(Application.Current.MainWindow, $"Failed to save config: {ex.Message}", "Error", MessageBoxType.Error);
            }
        }
        private void Close_Click(object sender, RoutedEventArgs e) { this.Close(); }
        private void BrowseWorkDir_Click(object sender, RoutedEventArgs e)
        {
            using var dialog = new WinForms.FolderBrowserDialog
            {
                Description = "Select Working Directory for Quick AI",
                UseDescriptionForTitle = true,
                SelectedPath = Path.IsPathRooted(TxtWorkDir.Text) ? TxtWorkDir.Text.Replace("/", "\\") : ""
            };
            if (dialog.ShowDialog() == WinForms.DialogResult.OK)
            {
                string selectedPath = dialog.SelectedPath.Replace("\\", "/");
                TxtWorkDir.Text = selectedPath;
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
            catch
            {
                return ""; 
            }
        }
        private void InsertEmoji_Click(object sender, RoutedEventArgs e)
        {
            var picker = new EmojiPickerWindow { Owner = this };
            if (picker.ShowDialog() == true && !string.IsNullOrEmpty(picker.SelectedEmoji))
            {
                int caretIndex = TxtDisplayName.CaretIndex;
                TxtDisplayName.Text = TxtDisplayName.Text.Insert(caretIndex, picker.SelectedEmoji);
                TxtDisplayName.CaretIndex = caretIndex + picker.SelectedEmoji.Length;
                TxtDisplayName.Focus();
            }
        }
    }
}