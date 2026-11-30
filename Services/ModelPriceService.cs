using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace QuickAI.Services
{
    /// <summary>Unit price for one model, expressed per one million tokens.</summary>
    public class ModelPrice
    {
        public double InputPerMTok { get; set; }
        public double OutputPerMTok { get; set; }
    }

    /// <summary>Serialized shape of data/model_prices.json.</summary>
    public class PriceBookDocument
    {
        public string Currency { get; set; } = "CNY";
        public Dictionary<string, ModelPrice> Models { get; set; } = new Dictionary<string, ModelPrice>();
    }

    /// <summary>
    /// Stores per-model unit prices outside appsettings.json so that saving the model
    /// configuration can never overwrite them. Missing entries mean "unpriced", which
    /// makes the computed cost exactly 0 instead of failing.
    /// </summary>
    public class ModelPriceService
    {
        public const string SupportedCurrencyDefault = "CNY";

        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            WriteIndented = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };

        private readonly string _filePath;
        private readonly Dictionary<string, ModelPrice> _prices = new Dictionary<string, ModelPrice>(StringComparer.OrdinalIgnoreCase);

        public ModelPriceService()
        {
            string dataDir = Path.Combine(AppContext.BaseDirectory, "data");
            try { Directory.CreateDirectory(dataDir); } catch { /* directory may already exist */ }
            _filePath = Path.Combine(dataDir, "model_prices.json");
            Load();
        }

        public string FilePath => _filePath;
        public string Currency { get; private set; } = SupportedCurrencyDefault;
        public IReadOnlyDictionary<string, ModelPrice> Models => _prices;

        /// <summary>Reloads the price book from disk, tolerating a missing or corrupt file.</summary>
        public void Load()
        {
            _prices.Clear();
            Currency = SupportedCurrencyDefault;
            try
            {
                if (!File.Exists(_filePath)) return;
                string json = File.ReadAllText(_filePath, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(json)) return;
                var doc = JsonSerializer.Deserialize<PriceBookDocument>(json, JsonOptions);
                if (doc == null) return;
                if (!string.IsNullOrWhiteSpace(doc.Currency)) Currency = doc.Currency.Trim();
                if (doc.Models == null) return;
                foreach (var pair in doc.Models)
                {
                    if (string.IsNullOrWhiteSpace(pair.Key) || pair.Value == null) continue;
                    _prices[pair.Key.Trim()] = pair.Value;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ModelPrice] Failed to load price book: {ex.Message}");
            }
        }

        /// <summary>Replaces the whole price book on disk.</summary>
        public void Save(string currency, IEnumerable<KeyValuePair<string, ModelPrice>> entries)
        {
            string safeCurrency = string.IsNullOrWhiteSpace(currency) ? SupportedCurrencyDefault : currency.Trim();
            var doc = new PriceBookDocument
            {
                Currency = safeCurrency,
                Models = new Dictionary<string, ModelPrice>(StringComparer.Ordinal)
            };
            foreach (var pair in entries)
            {
                if (string.IsNullOrWhiteSpace(pair.Key)) continue;
                doc.Models[pair.Key.Trim()] = new ModelPrice
                {
                    InputPerMTok = pair.Value?.InputPerMTok ?? 0,
                    OutputPerMTok = pair.Value?.OutputPerMTok ?? 0
                };
            }

            string json = JsonSerializer.Serialize(doc, JsonOptions);
            string? dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(_filePath, json, Encoding.UTF8);

            _prices.Clear();
            Currency = safeCurrency;
            foreach (var pair in doc.Models) _prices[pair.Key] = pair.Value;
        }

        /// <summary>True when an entry exists for the model, even if its price is 0.</summary>
        public bool HasPrice(string? modelId)
        {
            if (string.IsNullOrWhiteSpace(modelId)) return false;
            if (_prices.ContainsKey(modelId)) return true;
            return _prices.Keys.Any(k => string.Equals(k, modelId, StringComparison.OrdinalIgnoreCase));
        }

        public ModelPrice? TryGetPrice(string? modelId)
        {
            if (string.IsNullOrWhiteSpace(modelId)) return null;
            if (_prices.TryGetValue(modelId, out var price)) return price;
            foreach (var pair in _prices)
            {
                if (string.Equals(pair.Key, modelId, StringComparison.OrdinalIgnoreCase)) return pair.Value;
            }
            return null;
        }

        /// <summary>Cost of one call. Unpriced models always cost 0.</summary>
        public double CalculateCost(string? modelId, int inputTokens, int outputTokens)
        {
            var price = TryGetPrice(modelId);
            if (price == null) return 0;
            double cost = (inputTokens / 1_000_000d) * price.InputPerMTok
                        + (outputTokens / 1_000_000d) * price.OutputPerMTok;
            return double.IsNaN(cost) || double.IsInfinity(cost) ? 0 : cost;
        }

        /// <summary>True when at least one model carries a non-zero unit price.</summary>
        public bool AnyPriceConfigured =>
            _prices.Values.Any(p => p != null && (p.InputPerMTok > 0 || p.OutputPerMTok > 0));

        /// <summary>Model ids declared in appsettings.json, used to seed the price editor.</summary>
        public static List<string> ReadConfiguredModelIds()
        {
            var ids = new List<string>();
            try
            {
                string configPath = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
                if (!File.Exists(configPath)) return ids;
                string json = File.ReadAllText(configPath, Encoding.UTF8);
                using var doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("Models", out var models) || models.ValueKind != JsonValueKind.Array)
                    return ids;
                foreach (var item in models.EnumerateArray())
                {
                    string? id = ReadStringProperty(item, "modelId") ?? ReadStringProperty(item, "ModelId");
                    if (string.IsNullOrWhiteSpace(id)) id = ReadStringProperty(item, "displayName") ?? ReadStringProperty(item, "DisplayName");
                    if (!string.IsNullOrWhiteSpace(id) && !ids.Contains(id, StringComparer.OrdinalIgnoreCase)) ids.Add(id);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ModelPrice] Failed to read model ids: {ex.Message}");
            }
            return ids;
        }

        private static string? ReadStringProperty(JsonElement element, string name)
        {
            if (element.ValueKind != JsonValueKind.Object) return null;
            if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String) return null;
            return value.GetString();
        }
    }
}
