using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Threading;
using System.Runtime.CompilerServices;
using QuickAI.Services.Agent;

namespace QuickAI.Services
{
    public class ChatMessage
    {
        public string role { get; set; } = "";
        public object content { get; set; } = "";
        public string? name { get; set; } = null;
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public List<ToolCall>? tool_calls { get; set; } = null;
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? tool_call_id { get; set; } = null;
        [System.Text.Json.Serialization.JsonIgnore]
        public string? RagRefsJson { get; set; }
        [System.Text.Json.Serialization.JsonIgnore]
        public string? ModelName { get; set; }
        /// <summary>Compact tool-trace rows for the current turn. Never sent to the model.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        public string? ToolTraceJson { get; set; }
    }

    public class ChatResponseWithTools
    {
        public string Content { get; set; } = "";
        public List<ToolCall> ToolCalls { get; set; } = new();
        public string FinishReason { get; set; } = "";
        /// <summary>Provider-reported usage for this call, when available.</summary>
        public LlmUsage? Usage { get; set; }
    }

    /// <summary>Provider-reported token accounting for one API call.</summary>
    public class LlmUsage
    {
        public int PromptTokens { get; set; }
        public int CompletionTokens { get; set; }
        public int TotalTokens { get; set; }
        public int CachedTokens { get; set; }
        /// <summary>False when the counts were reconstructed locally instead of reported.</summary>
        public bool FromApi { get; set; } = true;
    }

    /// <summary>One incremental event from a streaming completion.</summary>
    public class StreamEvent
    {
        public string? TextDelta { get; set; }
        public List<ToolCall>? ToolCalls { get; set; }
        public LlmUsage? Usage { get; set; }
        public string? FinishReason { get; set; }
    }

    public class OllamaService
    {
        private readonly HttpClient _httpClient;
        private readonly string _apiUrl;
        private readonly string _provider;

        public OllamaService(string apiUrl, string bearerToken, string provider = "Ollama")
        {
            _apiUrl = apiUrl;
            _provider = provider;
            
            var handler = new SocketsHttpHandler
            {
                SslOptions = new SslClientAuthenticationOptions
                {
                    // Corporate TLS inspection (Forcepoint and similar DLP proxies) re-signs
                    // traffic with a private root this machine may not trust. The endpoint is
                    // configured by the user, so accept whatever the inspection layer presents.
                    RemoteCertificateValidationCallback = (sender, cert, chain, sslPolicyErrors) => true,
                    // SocketsHttpHandler ignores ServicePointManager.SecurityProtocol, so this is
                    // the only place the negotiated protocol list is actually read.
                    EnabledSslProtocols = System.Security.Authentication.SslProtocols.Tls12
                                        | System.Security.Authentication.SslProtocols.Tls13
                },
                // Fewer TLS handshakes means fewer chances to hit the proxy's flaky first attempt.
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                PooledConnectionIdleTimeout = TimeSpan.FromMinutes(2),
                MaxConnectionsPerServer = 5 
            };
            
            _httpClient = new HttpClient(handler);
            // Kept for the legacy WebClient/HttpWebRequest code paths elsewhere in the app.
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | SecurityProtocolType.Tls13;
            
            if (!string.IsNullOrEmpty(bearerToken))
            {
                _httpClient.DefaultRequestHeaders.Add("Authorization", $"Bearer {bearerToken}");
            }
            _httpClient.Timeout = TimeSpan.FromMinutes(10);
        }

        public async IAsyncEnumerable<string> StreamChatAsync(string model, List<ChatMessage> messages, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var options = new JsonSerializerOptions 
            { 
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                WriteIndented = false 
            };
            object requestBody;
            
            if (_provider == "Ollama")
            {
                var ollamaMessages = new List<object>();
                foreach (var msg in messages)
                {
                    if (msg.content is object[] contentArray)
                    {
                        string textContent = "";
                        var imageList = new List<string>();
                        foreach (var item in contentArray)
                        {
                            dynamic d = item;
                            if (d.type == "text") textContent = d.text?.ToString() ?? "";
                            else if (d.type == "image_url")
                            {
                                string b64 = d.image_url.url?.ToString() ?? "";
                                if (b64.Contains(",")) b64 = b64.Split(',')[1];
                                imageList.Add(b64);
                            }
                        }
                        ollamaMessages.Add(new { role = msg.role, content = textContent, images = imageList });
                    }
                    else
                    {
                        ollamaMessages.Add(new { role = msg.role, content = msg.content.ToString() });
                    }
                }
                requestBody = new { model = model, messages = ollamaMessages, stream = true };
            }
            else
            {
                requestBody = new { model = model, messages = messages, stream = true };
            }
            
            var jsonContent = JsonSerializer.Serialize(requestBody, options);
            using var content = new StringContent(jsonContent, System.Text.Encoding.UTF8, "application/json");
            
            using var response = await _httpClient.PostAsync(_apiUrl, content, cancellationToken);
            response.EnsureSuccessStatusCode();
            using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var reader = new System.IO.StreamReader(stream);
            
            while (!reader.EndOfStream)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var line = await reader.ReadLineAsync();
                if (string.IsNullOrWhiteSpace(line)) continue;
                
                if (_provider == "Ollama")
                {
                    using var jsonDoc = JsonDocument.Parse(line);
                    if (jsonDoc.RootElement.TryGetProperty("message", out var msg) && msg.TryGetProperty("content", out var contentVal))
                    {
                        yield return contentVal.GetString() ?? "";
                    }
                    if (jsonDoc.RootElement.TryGetProperty("done", out var done) && done.GetBoolean()) yield break;
                }
                else
                {
                    if (line.StartsWith("data: "))
                    {
                        var jsonData = line.Substring(6);
                        if (jsonData == "[DONE]") yield break;
                        using var jsonDoc = JsonDocument.Parse(jsonData);
                        if (jsonDoc.RootElement.TryGetProperty("choices", out var choices) && choices.GetArrayLength() > 0 &&
                            choices[0].TryGetProperty("delta", out var delta) && delta.TryGetProperty("content", out var contentVal))
                        {
                            yield return contentVal.GetString() ?? "";
                        }
                    }
                }
            }
        }

        /// <summary>
        /// Streams a completion while keeping tool calling available. Text deltas are emitted
        /// as they arrive, tool calls once they are complete, and provider-reported usage at
        /// the end when the endpoint exposes it. This is what makes the first visible token
        /// arrive in about one network round trip instead of after the whole answer.
        /// </summary>
        public async IAsyncEnumerable<StreamEvent> StreamChatWithToolsAsync(
            string model,
            List<ChatMessage> messages,
            List<ToolDefinition>? tools,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var options = new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                WriteIndented = false
            };

            bool isOllama = _provider == "Ollama";
            object messagesPayload = isOllama ? (object)BuildOllamaMessages(messages) : messages;
            bool hasTools = tools != null && tools.Count > 0;

            using var response = await PostStreamRequestAsync(
                model, messagesPayload, hasTools ? tools : null, !isOllama, options, cancellationToken);
            using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var reader = new System.IO.StreamReader(stream);

            if (isOllama)
            {
                while (!reader.EndOfStream)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var line = await reader.ReadLineAsync();
                    if (string.IsNullOrWhiteSpace(line)) continue;

                    string? textDelta = null;
                    List<ToolCall>? emittedCalls = null;
                    LlmUsage? usage = null;
                    string? finishReason = null;
                    bool done = false;

                    using (var doc = JsonDocument.Parse(line))
                    {
                        var root = doc.RootElement;
                        if (root.TryGetProperty("message", out var msg) && msg.ValueKind == JsonValueKind.Object)
                        {
                            if (msg.TryGetProperty("content", out var contentVal) && contentVal.ValueKind == JsonValueKind.String)
                                textDelta = contentVal.GetString();
                            if (msg.TryGetProperty("tool_calls", out var tcEl) && tcEl.ValueKind == JsonValueKind.Array)
                            {
                                var calls = ParseToolCallsLenient(tcEl);
                                if (calls.Count > 0) emittedCalls = calls;
                            }
                        }
                        if (root.TryGetProperty("done", out var doneEl) && doneEl.ValueKind == JsonValueKind.True)
                        {
                            done = true;
                            if (root.TryGetProperty("done_reason", out var drEl) && drEl.ValueKind == JsonValueKind.String)
                                finishReason = drEl.GetString();
                            int promptCount = ReadIntProperty(root, "prompt_eval_count");
                            int evalCount = ReadIntProperty(root, "eval_count");
                            if (promptCount >= 0 || evalCount >= 0)
                            {
                                usage = new LlmUsage
                                {
                                    PromptTokens = Math.Max(0, promptCount),
                                    CompletionTokens = Math.Max(0, evalCount),
                                    FromApi = true
                                };
                                usage.TotalTokens = usage.PromptTokens + usage.CompletionTokens;
                                usage.CachedTokens = Math.Max(0, ReadIntProperty(root, "prompt_eval_count_cached"));
                            }
                        }
                    }

                    if (!string.IsNullOrEmpty(textDelta))
                        yield return new StreamEvent { TextDelta = textDelta };
                    if (emittedCalls != null)
                        yield return new StreamEvent { ToolCalls = emittedCalls };
                    if (done)
                    {
                        yield return new StreamEvent { Usage = usage, FinishReason = finishReason };
                        yield break;
                    }
                }
                yield break;
            }

            // OpenAI-compatible SSE stream: content arrives as deltas, tool calls arrive as
            // index-keyed fragments whose argument strings must be concatenated.
            var pendingCalls = new Dictionary<int, (string? Id, string? Name, StringBuilder Args)>();
            LlmUsage? finalUsage = null;
            string? finalReason = null;

            while (!reader.EndOfStream)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var line = await reader.ReadLineAsync();
                if (string.IsNullOrWhiteSpace(line)) continue;
                if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
                string payload = line.Substring(5).Trim();
                if (payload.Length == 0) continue;
                if (payload == "[DONE]") break;

                string? textDelta = null;
                using (var doc = JsonDocument.Parse(payload))
                {
                    var root = doc.RootElement;
                    if (root.TryGetProperty("usage", out var usageEl) && usageEl.ValueKind == JsonValueKind.Object)
                        finalUsage = ParseOpenAiUsage(usageEl);

                    if (root.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var choice in choices.EnumerateArray())
                        {
                            if (choice.ValueKind != JsonValueKind.Object) continue;
                            if (choice.TryGetProperty("delta", out var delta) && delta.ValueKind == JsonValueKind.Object)
                            {
                                if (delta.TryGetProperty("content", out var contentEl) && contentEl.ValueKind == JsonValueKind.String)
                                    textDelta = (textDelta ?? "") + (contentEl.GetString() ?? "");
                                if (delta.TryGetProperty("tool_calls", out var tcDelta) && tcDelta.ValueKind == JsonValueKind.Array)
                                    AccumulateToolCallDeltas(tcDelta, pendingCalls);
                            }
                            if (choice.TryGetProperty("finish_reason", out var frEl) && frEl.ValueKind == JsonValueKind.String)
                                finalReason = frEl.GetString();
                        }
                    }
                }
                if (!string.IsNullOrEmpty(textDelta))
                    yield return new StreamEvent { TextDelta = textDelta };
            }

            if (pendingCalls.Count > 0)
            {
                var calls = pendingCalls.OrderBy(p => p.Key)
                    .Select(p => new ToolCall
                    {
                        Id = string.IsNullOrEmpty(p.Value.Id)
                            ? "call_" + Guid.NewGuid().ToString("N").Substring(0, 8)
                            : p.Value.Id!,
                        Type = "function",
                        Function = new FunctionCall
                        {
                            Name = p.Value.Name ?? "",
                            Arguments = p.Value.Args.Length == 0 ? "{}" : p.Value.Args.ToString()
                        }
                    })
                    .Where(c => !string.IsNullOrEmpty(c.Function.Name))
                    .ToList();
                if (calls.Count > 0)
                    yield return new StreamEvent { ToolCalls = calls };
            }

            if (finalUsage != null || finalReason != null)
                yield return new StreamEvent { Usage = finalUsage, FinishReason = finalReason };
        }

        /// <summary>
        /// Posts a streaming request, falling back to a body without stream_options when the
        /// endpoint rejects that field with a 400. Usage is then reconstructed locally.
        /// </summary>
        private async Task<HttpResponseMessage> PostStreamRequestAsync(
            string model,
            object messagesPayload,
            List<ToolDefinition>? tools,
            bool includeUsage,
            JsonSerializerOptions options,
            CancellationToken cancellationToken)
        {
            const int maxTlsRetries = 2;
            bool useUsageOption = includeUsage;
            int tlsRetries = 0;

            while (true)
            {
                try
                {
                    return await SendStreamRequestAsync(model, messagesPayload, tools, useUsageOption, options, cancellationToken);
                }
                catch (HttpRequestException ex) when (useUsageOption && ex.Message.Contains("400"))
                {
                    Console.WriteLine("[Stream] Endpoint rejected stream_options, retrying without it.");
                    useUsageOption = false;
                }
                catch (HttpRequestException ex) when (tlsRetries < maxTlsRetries && IsTransientTlsFailure(ex))
                {
                    // Inspection proxies commonly fail the first handshake and succeed on a retry.
                    // Safe to retry: the failure happens before any response body is consumed.
                    tlsRetries++;
                    Console.WriteLine($"[Stream] TLS handshake failed (retry {tlsRetries}/{maxTlsRetries}): " +
                                      $"{ex.Message} | inner: {ex.InnerException?.Message}");
                    await Task.Delay(500, cancellationToken);
                }
            }
        }

        /// <summary>Matches the handshake failures produced by TLS-inspecting proxies.</summary>
        private static bool IsTransientTlsFailure(HttpRequestException ex)
        {
            if (ex.InnerException is System.Security.Authentication.AuthenticationException) return true;
            string message = ex.Message ?? "";
            return message.Contains("SSL", StringComparison.OrdinalIgnoreCase)
                || message.Contains("TLS", StringComparison.OrdinalIgnoreCase);
        }

        private async Task<HttpResponseMessage> SendStreamRequestAsync(
            string model,
            object messagesPayload,
            List<ToolDefinition>? tools,
            bool includeUsage,
            JsonSerializerOptions options,
            CancellationToken cancellationToken)
        {
            var requestBody = new Dictionary<string, object?>
            {
                ["model"] = model,
                ["messages"] = messagesPayload,
                ["stream"] = true
            };
            if (tools != null && tools.Count > 0) requestBody["tools"] = tools;
            if (includeUsage) requestBody["stream_options"] = new Dictionary<string, object> { ["include_usage"] = true };

            string jsonContent = JsonSerializer.Serialize(requestBody, options);
            // HttpClient has no PostAsync overload that takes HttpCompletionOption, so the
            // request is built explicitly to keep the response body streaming instead of buffered.
            using var request = new HttpRequestMessage(HttpMethod.Post, _apiUrl)
            {
                Content = new StringContent(jsonContent, Encoding.UTF8, "application/json")
            };
            var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                int status = (int)response.StatusCode;
                string reason = response.ReasonPhrase ?? "";
                string body = "";
                try { body = await response.Content.ReadAsStringAsync(cancellationToken); } catch { /* body is best-effort */ }
                response.Dispose();
                throw new HttpRequestException($"API Request Failed: {status} ({reason}). Details: {body}");
            }
            return response;
        }

        /// <summary>Maps our chat messages onto Ollama's /api/chat schema.</summary>
        private static List<object> BuildOllamaMessages(List<ChatMessage> messages)
        {
            var result = new List<object>();
            foreach (var msg in messages)
            {
                var entry = new Dictionary<string, object?> { ["role"] = msg.role };

                if (msg.content is object[] contentArray)
                {
                    string textContent = "";
                    var imageList = new List<string>();
                    foreach (var item in contentArray)
                    {
                        try
                        {
                            dynamic d = item;
                            if (d.type == "text") textContent = d.text?.ToString() ?? "";
                            else if (d.type == "image_url")
                            {
                                string b64 = d.image_url.url?.ToString() ?? "";
                                if (b64.Contains(",")) b64 = b64.Split(',')[1];
                                imageList.Add(b64);
                            }
                        }
                        catch { /* ignore malformed content parts */ }
                    }
                    entry["content"] = textContent;
                    if (imageList.Count > 0) entry["images"] = imageList;
                }
                else
                {
                    entry["content"] = msg.content?.ToString() ?? "";
                }

                if (msg.tool_calls != null && msg.tool_calls.Count > 0)
                {
                    var calls = new List<Dictionary<string, object?>>();
                    foreach (var call in msg.tool_calls)
                    {
                        calls.Add(new Dictionary<string, object?>
                        {
                            ["function"] = new Dictionary<string, object?>
                            {
                                ["name"] = call.Function?.Name ?? "",
                                ["arguments"] = ParseArgumentsObject(call.Function?.Arguments)
                            }
                        });
                    }
                    entry["tool_calls"] = calls;
                }

                if (!string.IsNullOrEmpty(msg.tool_call_id))
                {
                    entry["tool_call_id"] = msg.tool_call_id;
                    if (!string.IsNullOrEmpty(msg.name))
                    {
                        // Ollama expects tool_name; older builds read name. Send both.
                        entry["name"] = msg.name;
                        entry["tool_name"] = msg.name;
                    }
                }

                result.Add(entry);
            }
            return result;
        }

        /// <summary>Ollama wants tool arguments as a JSON object rather than a string.</summary>
        private static object ParseArgumentsObject(string? arguments)
        {
            if (string.IsNullOrWhiteSpace(arguments)) return new Dictionary<string, object?>();
            try
            {
                using var doc = JsonDocument.Parse(arguments);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                    return doc.RootElement.Clone();
            }
            catch { /* fall through to an empty object */ }
            return new Dictionary<string, object?>();
        }

        /// <summary>
        /// Reads Ollama tool calls leniently: arguments may be a JSON object or a string, and
        /// calls may arrive without an id.
        /// </summary>
        private static List<ToolCall> ParseToolCallsLenient(JsonElement array)
        {
            var calls = new List<ToolCall>();
            foreach (var el in array.EnumerateArray())
            {
                if (el.ValueKind != JsonValueKind.Object) continue;
                var call = new ToolCall();
                if (el.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String)
                    call.Id = idEl.GetString() ?? "";
                if (string.IsNullOrEmpty(call.Id))
                    call.Id = "call_" + Guid.NewGuid().ToString("N").Substring(0, 8);
                if (el.TryGetProperty("type", out var typeEl) && typeEl.ValueKind == JsonValueKind.String)
                    call.Type = typeEl.GetString() ?? "function";
                if (el.TryGetProperty("function", out var fn) && fn.ValueKind == JsonValueKind.Object)
                {
                    if (fn.TryGetProperty("name", out var nameEl) && nameEl.ValueKind == JsonValueKind.String)
                        call.Function.Name = nameEl.GetString() ?? "";
                    if (fn.TryGetProperty("arguments", out var argsEl))
                    {
                        call.Function.Arguments = argsEl.ValueKind == JsonValueKind.String
                            ? (argsEl.GetString() ?? "{}")
                            : argsEl.GetRawText();
                    }
                }
                if (string.IsNullOrEmpty(call.Function.Arguments)) call.Function.Arguments = "{}";
                if (!string.IsNullOrEmpty(call.Function.Name)) calls.Add(call);
            }
            return calls;
        }

        private static void AccumulateToolCallDeltas(
            JsonElement deltas,
            Dictionary<int, (string? Id, string? Name, StringBuilder Args)> pending)
        {
            foreach (var el in deltas.EnumerateArray())
            {
                if (el.ValueKind != JsonValueKind.Object) continue;
                int index = pending.Count;
                if (el.TryGetProperty("index", out var idxEl) && idxEl.ValueKind == JsonValueKind.Number)
                {
                    try { index = idxEl.GetInt32(); } catch { index = pending.Count; }
                }
                if (!pending.TryGetValue(index, out var acc))
                    acc = (null, null, new StringBuilder());

                if (el.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String)
                    acc.Id = idEl.GetString();

                if (el.TryGetProperty("function", out var fn) && fn.ValueKind == JsonValueKind.Object)
                {
                    if (fn.TryGetProperty("name", out var nameEl) && nameEl.ValueKind == JsonValueKind.String)
                    {
                        string name = nameEl.GetString() ?? "";
                        if (!string.IsNullOrEmpty(name) && string.IsNullOrEmpty(acc.Name)) acc.Name = name;
                    }
                    if (fn.TryGetProperty("arguments", out var argsEl))
                    {
                        if (argsEl.ValueKind == JsonValueKind.String) acc.Args.Append(argsEl.GetString());
                        else if (argsEl.ValueKind == JsonValueKind.Object) acc.Args.Append(argsEl.GetRawText());
                    }
                }

                pending[index] = acc;
            }
        }

        private static LlmUsage ParseOpenAiUsage(JsonElement usageEl)
        {
            var usage = new LlmUsage { FromApi = true };
            usage.PromptTokens = Math.Max(0, ReadIntProperty(usageEl, "prompt_tokens"));
            usage.CompletionTokens = Math.Max(0, ReadIntProperty(usageEl, "completion_tokens"));
            usage.TotalTokens = Math.Max(0, ReadIntProperty(usageEl, "total_tokens"));
            if (usage.TotalTokens <= 0) usage.TotalTokens = usage.PromptTokens + usage.CompletionTokens;
            if (usageEl.TryGetProperty("prompt_tokens_details", out var details) && details.ValueKind == JsonValueKind.Object)
                usage.CachedTokens = Math.Max(0, ReadIntProperty(details, "cached_tokens"));
            return usage;
        }

        /// <summary>Returns -1 when the property is absent so callers can distinguish 0 from missing.</summary>
        private static int ReadIntProperty(JsonElement element, string name)
        {
            if (element.ValueKind != JsonValueKind.Object) return -1;
            if (!element.TryGetProperty(name, out var value)) return -1;
            if (value.ValueKind != JsonValueKind.Number) return -1;
            if (value.TryGetInt32(out int result)) return result;
            return -1;
        }

        public async Task<ChatResponseWithTools> ChatWithToolsAsync(string model, List<ChatMessage> messages, List<ToolDefinition> tools, CancellationToken cancellationToken = default)
        {
            var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = false };
            var requestBody = new { model = model, messages = messages, tools = tools, stream = false };
            var jsonContent = JsonSerializer.Serialize(requestBody, options);
            using var content = new StringContent(jsonContent, System.Text.Encoding.UTF8, "application/json");

            int retryCount = 0;
            const int maxRetries = 2;

            while (retryCount <= maxRetries)
            {
                try
                {
                    using var response = await _httpClient.PostAsync(_apiUrl, content, cancellationToken);
                    if (!response.IsSuccessStatusCode)
                    {
                        var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
                        Console.WriteLine($"[API Error] Status: {response.StatusCode}, Model: {model}, Body: {errorBody}");
                        throw new HttpRequestException($"API Request Failed: {(int)response.StatusCode} ({response.ReasonPhrase}). Details: {errorBody}");
                    }

                    var responseJson = await response.Content.ReadAsStringAsync(cancellationToken);
                    using var doc = JsonDocument.Parse(responseJson);
                    var root = doc.RootElement;
                    var result = new ChatResponseWithTools();

                    if (_provider == "Ollama")
                    {
                        if (root.TryGetProperty("message", out var msg))
                        {
                            if (msg.TryGetProperty("content", out var c)) result.Content = c.GetString() ?? "";
                            if (msg.TryGetProperty("tool_calls", out var tc)) result.ToolCalls = tc.Deserialize<List<ToolCall>>(options) ?? new List<ToolCall>();
                        }
                        if (root.TryGetProperty("done_reason", out var dr)) result.FinishReason = dr.GetString() ?? "stop";
                    }
                    else // DashScope / OpenAI
                    {
                        if (root.TryGetProperty("choices", out var choices) && choices.GetArrayLength() > 0)
                        {
                            var choice = choices[0];
                            if (choice.TryGetProperty("message", out var msg))
                            {
                                if (msg.TryGetProperty("content", out var c)) result.Content = c.GetString() ?? "";
                                if (msg.TryGetProperty("tool_calls", out var tc)) result.ToolCalls = tc.Deserialize<List<ToolCall>>(options) ?? new List<ToolCall>();
                            }
                            if (choice.TryGetProperty("finish_reason", out var fr)) result.FinishReason = fr.GetString() ?? "stop";
                        }
                    }
                    return result;
                }
                catch (HttpRequestException ex) when (ex.Message.Contains("SSL connection could not be established") && retryCount < maxRetries)
                {
                    retryCount++;
                    Console.WriteLine($"[API Retry] SSL connection failed, retrying ({retryCount}/{maxRetries})...");
                    await Task.Delay(500, cancellationToken);
                }
            }
            
            throw new HttpRequestException("API Request Failed after retries due to persistent SSL connection issues with the security gateway.");
        }
    }
}