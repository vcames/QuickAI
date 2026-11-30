using System;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace QuickAI.Services.Agent
{
    public class WebSearchService
    {
        private readonly HttpClient _httpClient;

        public WebSearchService()
        {
            // 🌟 Core Fix: Ignore SSL certificate validation errors for internal/self-signed certificates
            var handler = new HttpClientHandler
            {
                ServerCertificateCustomValidationCallback = (message, cert, chain, errors) => true
            };
            _httpClient = new HttpClient(handler);
        }

        // 🌟 Updated Signature: Now accepts apiUrl to support custom endpoints
        public async Task<string> ExecuteSearchAsync(string query, string provider, string apiUrl, string apiKey)
        {
            try
            {
                if (provider == "DeepSeek")
                {
                    if (string.IsNullOrWhiteSpace(apiKey))
                        return "Error: DeepSeek API Key is missing.";
                    return await ExecuteDeepSeekSearchAsync(query, apiKey);
                }
                else if (provider == "SearXNG")
                {
                    // 🌟 apiKey is now optional for local unauthenticated testing
                    return await ExecuteLocalSearchAsync(query, apiUrl, apiKey);
                }
                else
                {
                    return $"Error: Search provider '{provider}' is not supported.";
                }
            }
            catch (Exception ex)
            {
                return $"Error executing web search: {ex.Message}";
            }
        }

        private async Task<string> ExecuteDeepSeekSearchAsync(string query, string apiKey)
        {
            var requestBody = new { query = query, count = 5, need_content = false };
            var content = new StringContent(JsonSerializer.Serialize(requestBody), Encoding.UTF8, "application/json");
            
            _httpClient.DefaultRequestHeaders.Clear();
            _httpClient.DefaultRequestHeaders.Add("Authorization", $"Bearer {apiKey}");

            var response = await _httpClient.PostAsync("https://api.deepseek.com/v1/tools/search", content);
            response.EnsureSuccessStatusCode();
            
            var json = await response.Content.ReadAsStringAsync();
            return FormatDeepSeekResultsToMarkdown(json);
        }

        // 🌟 Core Fix: Supports custom apiUrl and optional bearerToken (for local testing without auth)
        private async Task<string> ExecuteLocalSearchAsync(string query, string apiUrl, string bearerToken)
        {
            // Use provided apiUrl, or fallback to a default if empty
            var baseUrl = string.IsNullOrWhiteSpace(apiUrl) ? "https://cloud:52252" : apiUrl.TrimEnd('/');
            var url = $"{baseUrl}/search";

            _httpClient.DefaultRequestHeaders.Clear();
            
            // 🌟 Key Fix: Only add Authorization header if bearerToken is provided
            if (!string.IsNullOrWhiteSpace(bearerToken))
            {
                _httpClient.DefaultRequestHeaders.Add("Authorization", $"Bearer {bearerToken}");
            }

            var requestBody = new { q = query, max_results = 10 };
            var content = new StringContent(JsonSerializer.Serialize(requestBody), Encoding.UTF8, "application/json");

            try
            {
                var response = await _httpClient.PostAsync(url, content);
                
                if (!response.IsSuccessStatusCode)
                {
                    var errorBody = await response.Content.ReadAsStringAsync();
                    return $"Error: Search request failed with status {response.StatusCode}. Details: {errorBody}";
                }
                
                var json = await response.Content.ReadAsStringAsync();
                return FormatLocalSearchResultsToMarkdown(json);
            }
            catch (Exception ex)
            {
                return $"Error executing web search: {ex.Message}";
            }
        }

        private string FormatDeepSeekResultsToMarkdown(string json)
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("results", out var results))
            {
                var sb = new StringBuilder();
                sb.AppendLine("### Web Search Results:");
                foreach (var item in results.EnumerateArray())
                {
                    var title = item.TryGetProperty("title", out var t) ? t.GetString() : "No Title";
                    var url = item.TryGetProperty("url", out var u) ? u.GetString() : "#";
                    var snippet = item.TryGetProperty("snippet", out var s) ? s.GetString() : "No summary available.";
                    var date = item.TryGetProperty("date", out var d) ? d.GetString() : "Unknown Date";
                    
                    sb.AppendLine($"- **[{title}]({url})** ({date})\n  > {snippet}");
                }
                return sb.ToString();
            }
            return "No search results found.";
        }

        private string FormatLocalSearchResultsToMarkdown(string json)
        {
            using var doc = JsonDocument.Parse(json);
            
            if (doc.RootElement.TryGetProperty("results", out var results))
            {
                var sb = new StringBuilder();
                sb.AppendLine("### Web Search Results:");
                
                int count = 0;
                foreach (var item in results.EnumerateArray())
                {
                    if (count >= 10) break;
                    
                    var title = item.TryGetProperty("title", out var t) ? t.GetString() : "No Title";
                    var url = item.TryGetProperty("url", out var u) ? u.GetString() : "#";
                    var snippet = item.TryGetProperty("content", out var c) ? c.GetString() : "No summary available.";
                    var engine = item.TryGetProperty("engine", out var e) ? e.GetString() : "DuckDuckGo";
                    
                    sb.AppendLine($"- **[{title}]({url})** *(Source: {engine})*\n  > {snippet}");
                    count++;
                }
                return sb.ToString();
            }
            return "No search results found.";
        }
    }
}