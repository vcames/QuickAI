using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using QuickAI.Services;

namespace QuickAI
{
    /// <summary>
    /// Edits per-model unit prices. Values live in data/model_prices.json, deliberately outside
    /// appsettings.json so saving the model configuration can never overwrite them.
    /// </summary>
    public partial class ModelPriceWindow : Window
    {
        /// <summary>Editable row; prices are kept as text so partial input never throws.</summary>
        public class PriceRow
        {
            public string ModelName { get; set; } = "";
            public string InputText { get; set; } = "";
            public string OutputText { get; set; } = "";
        }

        private readonly ModelPriceService _priceService = new ModelPriceService();
        private readonly List<PriceRow> _rows = new List<PriceRow>();

        public ModelPriceWindow()
        {
            InitializeComponent();
            SelectCurrency(_priceService.Currency);
            BuildRows();
        }

        private void SelectCurrency(string currency)
        {
            string target = string.IsNullOrWhiteSpace(currency) ? "CNY" : currency.Trim();
            for (int i = 0; i < CmbCurrency.Items.Count; i++)
            {
                if (CmbCurrency.Items[i] is ComboBoxItem item &&
                    string.Equals(item.Content?.ToString(), target, StringComparison.OrdinalIgnoreCase))
                {
                    CmbCurrency.SelectedIndex = i;
                    return;
                }
            }
            CmbCurrency.SelectedIndex = 0;
        }

        private string CurrentCurrency()
        {
            return (CmbCurrency.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "CNY";
        }

        /// <summary>
        /// Seeds the table from configured models, already-priced models and models that actually
        /// appear in the usage database, so nothing present in the charts is missing here.
        /// </summary>
        private void BuildRows()
        {
            var ids = new List<string>();
            void AddId(string? id)
            {
                if (string.IsNullOrWhiteSpace(id)) return;
                string trimmed = id!.Trim();
                if (ids.Any(x => string.Equals(x, trimmed, StringComparison.OrdinalIgnoreCase))) return;
                ids.Add(trimmed);
            }

            AddId("unknown");
            foreach (var id in ModelPriceService.ReadConfiguredModelIds()) AddId(id);
            foreach (var id in _priceService.Models.Keys) AddId(id);

            try
            {
                using var tokenService = new TokenUsageService("Chatlogs");
                foreach (var id in tokenService.GetKnownModelNames()) AddId(id);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ModelPrice] Usage history unavailable while seeding rows: {ex.Message}");
            }

            _rows.Clear();
            foreach (var id in ids)
            {
                var price = _priceService.TryGetPrice(id);
                _rows.Add(new PriceRow
                {
                    ModelName = id,
                    InputText = FormatPrice(price?.InputPerMTok),
                    OutputText = FormatPrice(price?.OutputPerMTok)
                });
            }
            RefreshGrid();
        }

        private static string FormatPrice(double? value)
        {
            if (value == null) return "";
            return value.Value == 0 ? "" : value.Value.ToString("0.####", CultureInfo.InvariantCulture);
        }

        private void RefreshGrid()
        {
            PriceGrid.ItemsSource = null;
            PriceGrid.ItemsSource = _rows;
        }

        private void Add_Click(object sender, RoutedEventArgs e)
        {
            string id = TxtNewModel.Text.Trim();
            if (string.IsNullOrEmpty(id))
            {
                HintText.Text = "Enter a model id first, for example: qwen3-max";
                return;
            }
            if (_rows.Any(r => string.Equals(r.ModelName, id, StringComparison.OrdinalIgnoreCase)))
            {
                HintText.Text = $"'{id}' is already listed.";
                return;
            }
            _rows.Add(new PriceRow { ModelName = id });
            TxtNewModel.Text = "";
            RefreshGrid();
            HintText.Text = $"Added '{id}'. Fill in its prices and click Save.";
        }

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            var entries = new List<KeyValuePair<string, ModelPrice>>();
            var invalid = new List<string>();

            foreach (var row in _rows)
            {
                string inputText = (row.InputText ?? "").Trim();
                string outputText = (row.OutputText ?? "").Trim();
                // Both fields blank means "unpriced": drop the entry entirely.
                if (inputText.Length == 0 && outputText.Length == 0) continue;

                if (!TryParsePrice(inputText, out double inputPrice)) invalid.Add($"{row.ModelName} (input)");
                if (!TryParsePrice(outputText, out double outputPrice)) invalid.Add($"{row.ModelName} (output)");

                entries.Add(new KeyValuePair<string, ModelPrice>(
                    row.ModelName,
                    new ModelPrice { InputPerMTok = inputPrice, OutputPerMTok = outputPrice }));
            }

            if (invalid.Count > 0)
            {
                HintText.Text = "Not a valid number: " + string.Join(", ", invalid);
                return;
            }

            try
            {
                _priceService.Save(CurrentCurrency(), entries);
                DialogResult = true;
                Close();
            }
            catch (Exception ex)
            {
                CustomMessageBox.Show(this, $"Failed to save prices: {ex.Message}", "Error", MessageBoxType.Error);
            }
        }

        private static bool TryParsePrice(string text, out double value)
        {
            value = 0;
            if (string.IsNullOrWhiteSpace(text)) return true;
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed)) return false;
            if (parsed < 0 || double.IsNaN(parsed) || double.IsInfinity(parsed)) return false;
            value = parsed;
            return true;
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }
    }
}
