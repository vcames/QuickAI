using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Extensions.Configuration;
namespace QuickAI.Services.Agent
{
    public class SecurityManager
    {
        private readonly List<string> _allowedDirectories;
        private readonly bool _allowFileModification;
        private readonly bool _allowShellExecution;
        public IReadOnlyList<string> AllowedDirectories => _allowedDirectories;
        public SecurityManager(IConfiguration config)
        {
            var dirsSection = config.GetSection("AgentPermissions:AllowedDirectories");
            // Canonicalize configured roots once so later checks use consistent paths.
            _allowedDirectories = dirsSection.GetChildren()
                .Select(c => c.Value ?? string.Empty)
                .Where(v => !string.IsNullOrWhiteSpace(v))
                .Select(d => Path.GetFullPath(d).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
                .ToList();
            _allowFileModification = bool.TryParse(config["AgentPermissions:AllowFileModification"], out var mod) && mod;
            _allowShellExecution = bool.TryParse(config["AgentPermissions:AllowShellExecution"], out var shell) && shell;
        }
        public bool IsPathAllowed(string fullPath)
        {
            if (string.IsNullOrEmpty(fullPath)) return false;
            var normalizedPath = Path.GetFullPath(fullPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            // Require a separator after the root to avoid accepting paths with a matching prefix.
            return _allowedDirectories.Any(allowed => 
                normalizedPath.Equals(allowed, StringComparison.OrdinalIgnoreCase) ||
                normalizedPath.StartsWith(allowed + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                normalizedPath.StartsWith(allowed + Path.AltDirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            );
        }
        public bool CanModifyFiles() => _allowFileModification;
        public bool CanExecuteShell() => _allowShellExecution;
        public (bool isAllowed, string errorMessage) CheckWritePermission(string filePath)
        {
            if (!IsPathAllowed(filePath))
                return (false, $"Access Denied: Path '{filePath}' is outside the allowed directories.");
            if (!CanModifyFiles())
                return (false, "Action Denied: File modification is currently disabled in Agent Permissions.");
            return (true, "");
        }
    }
}