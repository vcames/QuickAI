using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;
using QuickAI.Services.Agent.Tools;
namespace QuickAI.Services.Agent
{
    public class InProcessMcpServer
    {
        private readonly Dictionary<string, Func<JsonElement, Task<string>>> _tools = new();
        private readonly List<ToolDefinition> _toolDefinitions = new();
        // Shell commands require explicit user approval before execution.
        private readonly Func<string, Task<bool>> _confirmAction;
        // 🌟 Core Addition: Hold current search configuration
        private MainWindow.SearchConfigModel? _currentSearchConfig;
        private readonly WebSearchService _webSearchService = new WebSearchService();

        public InProcessMcpServer(SecurityManager security, Func<string, Task<bool>> confirmAction)
        {
            _confirmAction = confirmAction ?? throw new ArgumentNullException(nameof(confirmAction));
            var fsTools = new FileSystemTools(security);
            var docTools = new DocumentTools(security);
            var shellTools = new ShellTools(security);
            RegisterTool("read_file", "Read the content of a text or code file. CRITICAL: When calling this tool, you MUST pass the boolean value true (not the string 'true') to the full_content parameter if you need the complete text for editing or summarizing.", 
                new { 
                    type = "object", 
                    properties = new { 
                        path = new { type = "string", description = "Absolute path to the file" },
                        full_content = new { type = "boolean", description = "Set to true (boolean) to get full content. Default is false." }
                    }, 
                    required = new[] { "path" } 
                },
                async (args) => 
                {
                    var path = args.GetProperty("path").GetString() ?? "";
                    // Accept both JSON booleans and string values from model-generated tool arguments.
                    bool fullContent = false;
                    if (args.TryGetProperty("full_content", out var fc))
                    {
                        if (fc.ValueKind == JsonValueKind.True)
                        {
                            fullContent = true;
                        }
                        else if (fc.ValueKind == JsonValueKind.String)
                        {
                            bool.TryParse(fc.GetString(), out fullContent);
                        }
                    }
                    return await fsTools.ReadFileAsync(path, fullContent);
                });
            RegisterTool("write_file", "Write or overwrite content to a file. CRITICAL: For .xlsx and .pptx, this tool ONLY supports creating NEW files or COMPLETELY OVERWRITING existing ones (it will destroy existing complex formatting). To modify existing .xlsx/.pptx partially, this tool is NOT supported. For .docx, use 'update_docx' for partial modifications.", 
                new { type = "object", properties = new { path = new { type = "string" }, content = new { type = "string" } }, required = new[] { "path", "content" } },
                async (args) => await fsTools.WriteFileAsync(args.GetProperty("path").GetString() ?? "", args.GetProperty("content").GetString() ?? ""));
            RegisterTool("list_directory", "List files and subdirectories in a given path.", 
                new { type = "object", properties = new { path = new { type = "string" } }, required = new[] { "path" } },
                (args) => Task.FromResult(fsTools.ListDirectory(args.GetProperty("path").GetString() ?? "")));
            RegisterTool("read_docx", "Read the text content of a .docx file.", 
                new { type = "object", properties = new { path = new { type = "string", description = "Absolute path to the .docx file" } }, required = new[] { "path" } },
                async (args) => await docTools.ReadDocxAsync(args.GetProperty("path").GetString() ?? ""));
            RegisterTool("update_docx", "Update text in a .docx file. CRITICAL: If the file does NOT exist, this tool will automatically CREATE a new valid .docx file with the provided initial_content.", 
                new { 
                    type = "object", 
                    properties = new { 
                        path = new { type = "string", description = "Absolute path to the .docx file" }, 
                        findText = new { type = "string", description = "Text to find (leave empty if creating new or just appending)" }, 
                        replaceText = new { type = "string", description = "Text to replace with (or content to append)" },
                        appendIfNotFound = new { type = "boolean", description = "If true, append replaceText to the end if findText is not found" },
                        initial_content = new { type = "string", description = "The full text content to write when creating a NEW file." }
                    }, 
                    required = new[] { "path" }
                },
                async (args) => {
                    var path = args.GetProperty("path").GetString() ?? "";
                    var findText = args.TryGetProperty("findText", out var ft) ? (ft.GetString() ?? "") : "";
                    var replaceText = args.TryGetProperty("replaceText", out var rt) ? (rt.GetString() ?? "") : "";
                    var append = args.TryGetProperty("appendIfNotFound", out var a) && a.GetBoolean();
                    var initialContent = args.TryGetProperty("initial_content", out var ic) ? ic.GetString() : null;
                    return await docTools.UpdateDocxAsync(path, findText, replaceText, append, initialContent);
                });
            RegisterTool("execute_powershell", "Execute a PowerShell command. CRITICAL: This will trigger a security prompt for the user to approve before execution.", 
                new { 
                    type = "object", 
                    properties = new { 
                        command = new { type = "string", description = "The exact PowerShell command to execute." }
                    }, 
                    required = new[] { "command" } 
                },
                async (args) => 
                {
                    var command = args.GetProperty("command").GetString() ?? "";
                    // Pause execution until the user approves the requested command.
                    bool isAllowed = await _confirmAction(command);
                    if (!isAllowed)
                    {
                        return "Error: User denied the execution of this PowerShell command.";
                    }
                    return await shellTools.ExecutePowerShellAsync(command);
                });
        }
        private void RegisterTool(string name, string description, object parametersSchema, Func<JsonElement, Task<string>> handler)
        {
            _tools[name] = handler;
            _toolDefinitions.Add(new ToolDefinition
            {
                Type = "function",
                Function = new FunctionDefinition { Name = name, Description = description, Parameters = parametersSchema }
            });
        }
        // 🌟 Core Addition: Dynamically update search config and register/unregister the tool
        public void UpdateSearchConfig(MainWindow.SearchConfigModel? config)
        {
            _currentSearchConfig = config;
            
            _tools.Remove("web_search");
            _toolDefinitions.RemoveAll(t => t.Function.Name == "web_search");

            if (_currentSearchConfig != null && _currentSearchConfig.EnableSearch)
            {
                RegisterTool("web_search", 
                    // 🌟 Core Fix: Enforce aggregated queries, strict date filtering, and a HARD LIMIT on tool calls
                    "CRITICAL: You MUST use this tool for ANY request involving real-time information, news, current events, or live facts. " +
                    "RULES FOR USING THIS TOOL:\n" +
                    "1. USE AGGREGATED QUERIES: Do NOT search for narrow, individual topics one by one. Use broad queries to get multiple results at once (e.g., '2026年11月17日 武汉市 最新热点新闻 排行榜').\n" +
                    "2. HARD LIMIT ON CALLS: You MUST NOT call this tool more than 2 times for a single user request. After 1 or 2 calls, you MUST STOP using tools and directly synthesize/summarize the findings for the user.\n" +
                    "3. STRICT DATE FILTERING: Only include news from TODAY. Strictly ignore any search results with older dates (e.g., May, July, October). Do not include outdated news.\n" +
                    "4. NEVER use 'execute_powershell' to scrape websites.", 
                    new { 
                        type = "object", 
                        properties = new { 
                            query = new { type = "string", description = "A broad, aggregated search query including date and location, e.g., '2026年11月17日 武汉市 最新热点新闻 排行榜'." }
                        }, 
                        required = new[] { "query" } 
                    },
                    async (args) => 
                    {
                        var query = args.GetProperty("query").GetString() ?? "";
                        // 🌟 Pass SearchApiUrl to support custom endpoints and optional auth
                        return await _webSearchService.ExecuteSearchAsync(
                            query, 
                            _currentSearchConfig.SearchProvider, 
                            _currentSearchConfig.SearchApiUrl, 
                            _currentSearchConfig.SearchApiKey
                        );
                    });
            }
        }
        public List<ToolDefinition> GetToolDefinitions() => _toolDefinitions;
        public async Task<(string toolName, string? result, string? error)> ExecuteToolAsync(string name, JsonElement arguments)
        {
            if (_tools.TryGetValue(name, out var handler))
            {
                try
                {
                    var result = await handler(arguments);
                    return (name, result, null);
                }
                catch (Exception ex)
                {
                    return (name, null, $"Execution Error: {ex.Message}");
                }
            }
            return (name, null, "Tool not found.");
        }
    }
    public class ToolDefinition { public string Type { get; set; } = "function"; public FunctionDefinition Function { get; set; } = new(); }
    public class FunctionDefinition { public string Name { get; set; } = ""; public string Description { get; set; } = ""; public object Parameters { get; set; } = new(); }
    public class ToolCall { public string Id { get; set; } = ""; public string Type { get; set; } = "function"; public FunctionCall Function { get; set; } = new(); }
    public class FunctionCall { public string Name { get; set; } = ""; public string Arguments { get; set; } = ""; }
}