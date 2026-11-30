using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using QuickAI.Services;
using QuickAI.Services.Agent;

namespace QuickAI
{
    /// <summary>
    /// Streaming, token accounting and tool-trace plumbing. Kept in its own partial file so the
    /// chat handler stays readable; the handler itself only swaps one call and posts the results.
    /// </summary>
    public partial class MainWindow
    {
        /// <summary>How long deltas may accumulate before they are pushed to the WebView.</summary>
        private const int StreamFlushIntervalMs = 60;

        private readonly ModelPriceService _priceService = new ModelPriceService();

        // Per-turn provider-reported usage. Populated by StreamCompletionIntoUiAsync.
        private int _usageIn;
        private int _usageOut;
        private int _usageCached;
        private bool _usageFromApi;

        /// <summary>Tool records of the turn in flight, written to the session sidecar on save.</summary>
        private List<ToolTraceEntry>? _pendingToolTrace;

        private void BeginTurnTracking()
        {
            _usageIn = 0;
            _usageOut = 0;
            _usageCached = 0;
            _usageFromApi = true;
            _pendingToolTrace = null;
        }

        /// <summary>
        /// Streams one round of the agent loop into the current AI bubble and returns the same
        /// shape the previous non-streaming call returned, so the loop keeps its structure.
        /// </summary>
        private async Task<ChatResponseWithTools> StreamCompletionIntoUiAsync(
            OllamaService service,
            string model,
            List<ChatMessage> messages,
            List<ToolDefinition>? tools,
            CancellationToken cancellationToken)
        {
            var text = new StringBuilder();
            var calls = new List<ToolCall>();
            var pending = new StringBuilder();
            var flushWatch = Stopwatch.StartNew();
            LlmUsage? usage = null;
            bool firstChunk = true;

            await foreach (var ev in service.StreamChatWithToolsAsync(model, messages, tools, cancellationToken))
            {
                if (!string.IsNullOrEmpty(ev.TextDelta))
                {
                    text.Append(ev.TextDelta);
                    pending.Append(ev.TextDelta);
                    if (firstChunk || flushWatch.ElapsedMilliseconds >= StreamFlushIntervalMs)
                    {
                        firstChunk = false;
                        flushWatch.Restart();
                        await FlushStreamTextAsync(pending);
                    }
                }
                if (ev.ToolCalls != null && ev.ToolCalls.Count > 0) calls.AddRange(ev.ToolCalls);
                if (ev.Usage != null) usage = ev.Usage;
            }

            await FlushStreamTextAsync(pending);

            if (usage != null)
            {
                _usageIn += Math.Max(0, usage.PromptTokens);
                _usageOut += Math.Max(0, usage.CompletionTokens);
                _usageCached += Math.Max(0, usage.CachedTokens);
                if (!usage.FromApi) _usageFromApi = false;
            }
            else
            {
                _usageFromApi = false;
            }

            // Text emitted in a round that ends in tool calls is a preamble, not the answer.
            if (calls.Count > 0 && text.Length > 0)
                await ExecJsAsync("markPreambleLastAiMessage()");

            return new ChatResponseWithTools
            {
                Content = text.ToString(),
                ToolCalls = calls,
                Usage = usage
            };
        }

        /// <summary>Pushes buffered deltas into the page and clears the buffer.</summary>
        private async Task FlushStreamTextAsync(StringBuilder buffer)
        {
            if (buffer.Length == 0) return;
            string chunk = buffer.ToString();
            buffer.Clear();
            await ExecJsAsync($"appendAiTextStream({EscapeForScript(JsonSerializer.Serialize(chunk))})");
        }

        /// <summary>Runs page script, tolerating a WebView that is not ready or already closed.</summary>
        private async Task ExecJsAsync(string script)
        {
            var core = ChatWebView?.CoreWebView2;
            if (core == null) return;
            try
            {
                await core.ExecuteScriptAsync(script);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[WebView] Script execution failed: {ex.Message}");
            }
        }

        /// <summary>
        /// Turns a JSON literal into something safe to splice into an ExecuteScript call.
        /// A null or empty payload becomes the JS literal null.
        /// </summary>
        private static string EscapeForScript(string? jsonLiteral)
        {
            if (string.IsNullOrEmpty(jsonLiteral) || jsonLiteral == "null") return "null";
            return jsonLiteral!.Replace("<", "\\u003c").Replace(">", "\\u003e");
        }

        /// <summary>
        /// Rebuilds this turn's tool records from the conversation buffer. Doing it after the loop
        /// (instead of instrumenting every step) keeps the hot path untouched and still captures
        /// exactly what the model saw.
        /// </summary>
        private List<ToolTraceEntry>? BuildTurnTrace(
            List<ChatMessage> apiMessages,
            int turnIndex,
            Dictionary<string, long> durations,
            string model)
        {
            var entries = new List<ToolTraceEntry>();
            string timestamp = DateTime.Now.ToString("o");

            foreach (var message in apiMessages)
            {
                if (message.role == "assistant" && message.tool_calls != null && message.tool_calls.Count > 0)
                {
                    string preamble = message.content?.ToString() ?? "";
                    entries.Add(new ToolTraceEntry
                    {
                        V = 1,
                        Ts = timestamp,
                        Turn = turnIndex,
                        Kind = "tool_calls",
                        Model = model,
                        Content = string.IsNullOrEmpty(preamble) ? null : preamble,
                        Calls = message.tool_calls.Select(c => new ToolTraceCallInfo
                        {
                            Id = c.Id,
                            Name = c.Function.Name,
                            Arguments = c.Function.Arguments
                        }).ToList()
                    });
                }
                else if (message.role == "tool" && !string.IsNullOrEmpty(message.tool_call_id))
                {
                    string payload = message.content?.ToString() ?? "";
                    string stored = ToolTraceService.TruncateForStorage(
                        payload, out bool truncated, out string sha256, out long originalBytes);
                    long duration = 0;
                    if (!string.IsNullOrEmpty(message.tool_call_id))
                        durations.TryGetValue(message.tool_call_id!, out duration);
                    // ExecuteToolAsync reports failures through the payload, not by throwing.
                    bool ok = !payload.StartsWith("Execution Error:", StringComparison.Ordinal)
                              && payload != "Tool not found.";
                    entries.Add(new ToolTraceEntry
                    {
                        V = 1,
                        Ts = timestamp,
                        Turn = turnIndex,
                        Kind = "tool_result",
                        ToolCallId = message.tool_call_id,
                        Name = message.name ?? "",
                        Ok = ok,
                        DurationMs = duration,
                        Result = stored,
                        Bytes = originalBytes,
                        Truncated = truncated,
                        Sha256 = truncated ? sha256 : null
                    });
                }
            }

            return entries.Count == 0 ? null : entries;
        }

        /// <summary>
        /// Local fallback estimate, used only when no provider reported usage.
        /// Counts CJK characters as one token and everything else at 3.5 characters per token.
        /// </summary>
        private static int EstimateTokens(string? text)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            int cjk = 0, other = 0;
            foreach (char ch in text)
            {
                if (ch >= 0x2E80) cjk++;
                else other++;
            }
            return cjk + (int)Math.Ceiling(other / 3.5);
        }

        private static int EstimateTokens(IEnumerable<ChatMessage> messages)
        {
            int total = 0;
            foreach (var message in messages)
            {
                if (message.content is string text) total += EstimateTokens(text);
                else if (message.content != null) total += EstimateTokens(message.content.ToString());
                if (message.tool_calls == null) continue;
                foreach (var call in message.tool_calls) total += EstimateTokens(call.Function.Arguments) + 8;
            }
            return total;
        }

        /// <summary>Parses model-generated tool arguments, tolerating malformed JSON.</summary>
        private static JsonElement ParseToolArguments(string? arguments)
        {
            if (!string.IsNullOrWhiteSpace(arguments))
            {
                try
                {
                    using var doc = JsonDocument.Parse(arguments);
                    return doc.RootElement.Clone();
                }
                catch
                {
                    Console.WriteLine("[Agent] Tool arguments were not valid JSON, using an empty object.");
                }
            }
            using var empty = JsonDocument.Parse("{}");
            return empty.RootElement.Clone();
        }
    }
}
