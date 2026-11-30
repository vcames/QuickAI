using System;
using System.Diagnostics;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
namespace QuickAI.Services.Agent.Tools
{
    public class ShellTools
    {
        private readonly SecurityManager _security;
        public ShellTools(SecurityManager security) => _security = security;
        public async Task<string> ExecutePowerShellAsync(string command)
        {
            // Check global permissions and reject common destructive commands before process creation.
            if (!_security.CanExecuteShell())
            {
                return "Error: Shell execution is disabled. Please enable 'Allow AI to execute shell commands' in Agent Permissions.";
            }
            var lowerCmd = command.ToLowerInvariant();
            if (lowerCmd.Contains("format c:") || lowerCmd.Contains("rm -rf /") || lowerCmd.Contains("remove-item -recurse -force /"))
            {
                return "Error: Command blocked by security filter (Destructive operation detected).";
            }
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = $"-NoProfile -ExecutionPolicy Bypass -Command \"{command.Replace("\"", "\\\"")}\"",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = Environment.CurrentDirectory
                };
                using var process = new Process { StartInfo = psi };
                var output = new StringBuilder();
                var error = new StringBuilder();
                process.OutputDataReceived += (sender, e) => { if (e.Data != null) output.AppendLine(e.Data); };
                process.ErrorDataReceived += (sender, e) => { if (e.Data != null) error.AppendLine(e.Data); };
                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                try
                {
                    await process.WaitForExitAsync(cts.Token);
                }
                catch (OperationCanceledException)
                {
                    // Stop the full process tree when the command exceeds its execution limit.
                    process.Kill(true);
                    return "Error: Command execution timed out (exceeded 15 seconds).";
                }
                if (process.ExitCode != 0 || error.Length > 0)
                {
                    return $"Execution Failed (Exit Code: {process.ExitCode})\nError:\n{error.ToString().Trim()}";
                }
                return $"Execution Successful.\nOutput:\n{output.ToString().Trim()}";
            }
            catch (Exception ex)
            {
                return $"Error: Failed to execute PowerShell command. {ex.Message}";
            }
        }
    }
}