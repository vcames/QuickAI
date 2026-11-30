using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace QuickAI.Services
{
    /// <summary>One tool invocation inside a "tool_calls" record.</summary>
    public class ToolTraceCallInfo
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string Arguments { get; set; } = "";
    }

    /// <summary>
    /// One line of the session sidecar file. Two record kinds exist:
    /// "tool_calls" carries the assistant preamble plus the requested calls,
    /// "tool_result" carries the outcome of a single call.
    /// </summary>
    public class ToolTraceEntry
    {
        public int V { get; set; } = 1;
        public string Ts { get; set; } = "";
        public int Turn { get; set; }
        public string Kind { get; set; } = "";
        public string? Model { get; set; }
        public string? Content { get; set; }
        public List<ToolTraceCallInfo>? Calls { get; set; }
        public string? ToolCallId { get; set; }
        public string? Name { get; set; }
        public bool Ok { get; set; }
        public long DurationMs { get; set; }
        public string? Result { get; set; }
        public long Bytes { get; set; }
        public bool Truncated { get; set; }
        public string? Sha256 { get; set; }
    }

    /// <summary>Compact row shape handed to the chat renderer.</summary>
    public class ToolTraceUiRow
    {
        public string Name { get; set; } = "";
        public string Args { get; set; } = "";
        public bool Ok { get; set; }
        public long Ms { get; set; }
        public string Result { get; set; } = "";
        public bool Truncated { get; set; }
    }

    /// <summary>
    /// Persists tool calls and tool results beside the session markdown file.
    /// A sidecar lives at "&lt;session&gt;.tools.jsonl" so every rename, move or delete of
    /// the session file maps to the sidecar by name alone, with no extra state to keep
    /// in sync. The history tree only globs "*.md" and the RAG indexer does the same,
    /// so the sidecar stays invisible to both.
    /// </summary>
    public static class ToolTraceService
    {
        /// <summary>Per-result storage cap. Anything larger is cut and fingerprinted.</summary>
        public const int MaxResultBytes = 16 * 1024;

        private const string SidecarExtension = ".tools.jsonl";
        private const long MaxSidecarBytes = 8 * 1024 * 1024;

        private static readonly JsonSerializerOptions LineOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        private static readonly JsonSerializerOptions UiOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        /// <summary>Sidecar path for a session file; empty when the session path is unknown.</summary>
        public static string GetSidecarPath(string? sessionPath)
        {
            if (string.IsNullOrWhiteSpace(sessionPath)) return "";
            return Path.ChangeExtension(sessionPath, SidecarExtension);
        }

        /// <summary>
        /// Cuts a tool result down to <see cref="MaxResultBytes"/> and reports the original
        /// size plus a SHA-256 of the untruncated payload, so the stored trace always proves
        /// what the model actually received.
        /// </summary>
        public static string TruncateForStorage(string? text, out bool truncated, out string sha256Hex, out long originalBytes)
        {
            truncated = false;
            sha256Hex = "";
            originalBytes = 0;
            string value = text ?? "";
            byte[] full = Encoding.UTF8.GetBytes(value);
            originalBytes = full.LongLength;
            sha256Hex = Convert.ToHexString(SHA256.HashData(full)).ToLowerInvariant();
            if (full.LongLength <= MaxResultBytes) return value;

            truncated = true;
            int lo = 0;
            int hi = value.Length;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                if (Encoding.UTF8.GetByteCount(value.AsSpan(0, mid)) <= MaxResultBytes) lo = mid;
                else hi = mid - 1;
            }
            // Never end on a dangling high surrogate, which would produce invalid text.
            if (lo > 0 && char.IsHighSurrogate(value[lo - 1])) lo--;
            return value.Substring(0, lo);
        }

        private static string SerializeLine(ToolTraceEntry entry)
        {
            return JsonSerializer.Serialize(entry, LineOptions);
        }

        /// <summary>
        /// Counts the assistant turns already present in a session file. Numbering the sidecar
        /// from the file itself (instead of from the in-memory message list) keeps the two in
        /// lockstep across history reloads, resets and any manual edit of the markdown.
        /// </summary>
        public static int CountTurns(string? sessionPath)
        {
            if (string.IsNullOrWhiteSpace(sessionPath) || !File.Exists(sessionPath)) return 0;
            int count = 0;
            try
            {
                foreach (var line in File.ReadLines(sessionPath!, Encoding.UTF8))
                {
                    if (line.Trim() == "[AI]") count++;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ToolTrace] Failed to count turns: {ex.Message}");
            }
            return count;
        }

        /// <summary>Appends one turn's records. Creates the sidecar when it does not exist yet.</summary>
        public static void AppendTurn(string? sessionPath, IEnumerable<ToolTraceEntry> entries)
        {
            string sidecar = GetSidecarPath(sessionPath);
            if (string.IsNullOrEmpty(sidecar) || entries == null) return;
            var list = entries.Where(e => e != null).ToList();
            if (list.Count == 0) return;
            try
            {
                string? dir = Path.GetDirectoryName(sidecar);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                var sb = new StringBuilder();
                foreach (var entry in list) sb.AppendLine(SerializeLine(entry));
                File.AppendAllText(sidecar, sb.ToString(), Encoding.UTF8);
                Console.WriteLine($"[ToolTrace] Appended {list.Count} record(s) for turn {list[0].Turn} to {sidecar}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ToolTrace] Failed to append sidecar: {ex.Message}");
            }
        }

        /// <summary>Replaces the sidecar with the given records, used when a session is rewritten.</summary>
        public static void WriteAll(string? sessionPath, IEnumerable<ToolTraceEntry> entries)
        {
            string sidecar = GetSidecarPath(sessionPath);
            if (string.IsNullOrEmpty(sidecar)) return;
            try
            {
                var list = entries?.Where(e => e != null).ToList() ?? new List<ToolTraceEntry>();
                if (list.Count == 0)
                {
                    DeleteSidecar(sessionPath);
                    return;
                }
                var sb = new StringBuilder();
                foreach (var entry in list) sb.AppendLine(SerializeLine(entry));
                File.WriteAllText(sidecar, sb.ToString(), Encoding.UTF8);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ToolTrace] Failed to write sidecar: {ex.Message}");
            }
        }

        public static List<ToolTraceEntry> LoadAll(string? sessionPath)
        {
            var result = new List<ToolTraceEntry>();
            string sidecar = GetSidecarPath(sessionPath);
            if (string.IsNullOrEmpty(sidecar) || !File.Exists(sidecar)) return result;
            try
            {
                var info = new FileInfo(sidecar);
                if (info.Length > MaxSidecarBytes)
                {
                    Console.WriteLine($"[ToolTrace] Sidecar too large ({info.Length} bytes), skipping: {sidecar}");
                    return result;
                }
                foreach (var line in File.ReadLines(sidecar, Encoding.UTF8))
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    try
                    {
                        var entry = JsonSerializer.Deserialize<ToolTraceEntry>(line, LineOptions);
                        if (entry != null) result.Add(entry);
                    }
                    catch
                    {
                        // A single corrupt line must never break loading the whole session.
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ToolTrace] Failed to load sidecar: {ex.Message}");
            }
            return result;
        }

        /// <summary>Groups records by the 1-based assistant turn they belong to.</summary>
        public static Dictionary<int, List<ToolTraceEntry>> LoadByTurn(string? sessionPath)
        {
            var grouped = new Dictionary<int, List<ToolTraceEntry>>();
            foreach (var entry in LoadAll(sessionPath))
            {
                if (!grouped.TryGetValue(entry.Turn, out var list))
                {
                    list = new List<ToolTraceEntry>();
                    grouped[entry.Turn] = list;
                }
                list.Add(entry);
            }
            return grouped;
        }

        /// <summary>Builds the compact structure the chat renderer turns into the fold-out block.</summary>
        public static string ToUiJson(IEnumerable<ToolTraceEntry>? entries)
        {
            if (entries == null) return "null";
            var list = entries.Where(e => e != null).ToList();
            if (list.Count == 0) return "null";

            var rows = new List<ToolTraceUiRow>();
            var byCallId = new Dictionary<string, ToolTraceUiRow>(StringComparer.Ordinal);
            foreach (var entry in list)
            {
                if (string.Equals(entry.Kind, "tool_calls", StringComparison.OrdinalIgnoreCase))
                {
                    if (entry.Calls == null) continue;
                    foreach (var call in entry.Calls)
                    {
                        var row = new ToolTraceUiRow
                        {
                            Name = string.IsNullOrEmpty(call.Name) ? "tool" : call.Name,
                            Args = call.Arguments ?? "",
                            Ok = false,
                            Ms = 0,
                            Result = "",
                            Truncated = false
                        };
                        rows.Add(row);
                        if (!string.IsNullOrEmpty(call.Id)) byCallId[call.Id] = row;
                    }
                }
                else if (string.Equals(entry.Kind, "tool_result", StringComparison.OrdinalIgnoreCase))
                {
                    ToolTraceUiRow? row = null;
                    if (!string.IsNullOrEmpty(entry.ToolCallId) &&
                        byCallId.TryGetValue(entry.ToolCallId!, out var matchedRow))
                    {
                        row = matchedRow;
                    }
                    if (row == null)
                    {
                        row = new ToolTraceUiRow { Name = string.IsNullOrEmpty(entry.Name) ? "tool" : entry.Name! };
                        rows.Add(row);
                    }
                    row.Ok = entry.Ok;
                    row.Ms = entry.DurationMs;
                    row.Result = entry.Result ?? "";
                    row.Truncated = entry.Truncated;
                }
            }
            if (rows.Count == 0) return "null";
            return JsonSerializer.Serialize(rows, UiOptions);
        }

        public static void MoveSidecar(string? oldSessionPath, string? newSessionPath)
        {
            string from = GetSidecarPath(oldSessionPath);
            string to = GetSidecarPath(newSessionPath);
            if (string.IsNullOrEmpty(to)) return;
            try
            {
                if (!string.IsNullOrEmpty(from) && File.Exists(from) && !string.Equals(from, to, StringComparison.OrdinalIgnoreCase))
                {
                    string? dir = Path.GetDirectoryName(to);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    File.Move(from, to, true);
                }
                else if (File.Exists(to) && (string.IsNullOrEmpty(from) || !File.Exists(from)))
                {
                    // The renamed session had no sidecar; drop any stale one at the destination.
                    File.Delete(to);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ToolTrace] Failed to move sidecar: {ex.Message}");
            }
        }

        public static void DeleteSidecar(string? sessionPath)
        {
            string sidecar = GetSidecarPath(sessionPath);
            if (string.IsNullOrEmpty(sidecar)) return;
            try
            {
                if (File.Exists(sidecar)) File.Delete(sidecar);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ToolTrace] Failed to delete sidecar: {ex.Message}");
            }
        }
    }
}
