using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace QuickAI.Updater
{
    /// <summary>
    /// Applies a staged update. Kept deliberately dependency-free (no JSON, no reflection) so the
    /// trimmed single-file build stays small and trimming cannot break manifest parsing.
    ///
    /// Invocation, prepared by the main application:
    ///   QuickAI.Updater.exe --staging &lt;dir&gt; --target &lt;installRoot&gt; --pid &lt;pid&gt; [--app QuickAI.exe]
    /// </summary>
    internal static class Program
    {
        private static readonly object LogLock = new object();
        // Fallback so a failure before the work folder is resolved still leaves a trace.
        private static string _logFile =
            Path.Combine(Path.GetTempPath(), "QuickAI.Updater.log");

        private sealed class PlanFile
        {
            public string Path = "";
            public long Size;
            public string Sha256 = "";
        }

        private static int Main(string[] args)
        {
            try
            {
                return Run(args);
            }
            catch (Exception ex)
            {
                Log($"FATAL: {ex}");
                return 1;
            }
        }

        private static int Run(string[] args)
        {
            string? rawStaging = Arg(args, "--staging");
            string? rawTarget = Arg(args, "--target");
            if (string.IsNullOrWhiteSpace(rawStaging) || string.IsNullOrWhiteSpace(rawTarget))
                return Fail("Missing --staging or --target.");

            string staging = Path.GetFullPath(rawStaging!);
            string target = Path.GetFullPath(rawTarget!);
            string appName = Arg(args, "--app") ?? "QuickAI.exe";
            string pidText = Arg(args, "--pid") ?? "0";

            // The main app decides where update artifacts live; keep the old default for safety.
            string? rawWork = Arg(args, "--work");
            string workRoot = string.IsNullOrWhiteSpace(rawWork)
                ? Path.Combine(target, "updates")
                : Path.GetFullPath(rawWork!);

            PrepareLog(workRoot);
            Log("======== QuickAI updater ========");
            Log($"staging = {staging}");
            Log($"work    = {workRoot}");
            Log($"target  = {target}");

            if (!Directory.Exists(staging)) return Fail("The staging directory does not exist.");
            string planPath = Path.Combine(staging, "apply.plan");
            if (!File.Exists(planPath)) return Fail("apply.plan is missing from the staging directory.");
            if (!File.Exists(Path.Combine(target, appName))) return Fail($"{appName} was not found in the target directory.");

            // A running exe cannot overwrite itself, so re-launch from %TEMP% first.
            if (string.Equals(TrimDir(AppContext.BaseDirectory), TrimDir(target), StringComparison.OrdinalIgnoreCase))
                return RelaunchFromTemp(args);

            int pid = int.TryParse(pidText, out int parsed) ? parsed : 0;
            if (pid > 0)
            {
                Log($"Waiting for process {pid} to exit…");
                if (!WaitForExit(pid, TimeSpan.FromMinutes(2)))
                    return Fail("The application is still running; nothing was changed.");
                // Give the OS a moment to release file handles.
                Thread.Sleep(800);
            }

            var plan = ReadPlan(planPath);
            Log($"Plan contains {plan.Count} file(s).");
            if (plan.Count == 0) return Fail("The plan is empty.");

            // A leftover state file means a previous run was interrupted mid-apply.
            RestoreLeftoverState(workRoot, target);

            if (!ApplyFiles(staging, target, workRoot, plan))
            {
                Log("Update failed; the previous version was restored.");
                StartApplication(target, appName);
                return 1;
            }

            Log("Update applied successfully.");
            TryDeleteDirectory(staging);

            StartApplication(target, appName);
            Log("======== done ========");
            return 0;
        }

        /// <summary>
        /// If an earlier run died half way through, put the backed-up files back before doing
        /// anything else. A completed run always deletes the state file, so seeing one here means
        /// the install is in an unknown state.
        /// </summary>
        private static void RestoreLeftoverState(string workRoot, string target)
        {
            string stateFile = Path.Combine(workRoot, "apply.state");
            if (!File.Exists(stateFile)) return;

            try
            {
                string backupDirectory = "";
                foreach (var raw in File.ReadAllLines(stateFile))
                {
                    string line = raw.Trim();
                    if (line.StartsWith("backup=", StringComparison.Ordinal))
                    {
                        backupDirectory = line.Substring(7);
                        break;
                    }
                }

                Log("WARNING: found a leftover apply.state; an earlier update was interrupted.");
                if (!string.IsNullOrEmpty(backupDirectory) && Directory.Exists(backupDirectory))
                {
                    int restored = 0;
                    foreach (var file in Directory.GetFiles(backupDirectory, "*", SearchOption.AllDirectories))
                    {
                        string relative = Path.GetRelativePath(backupDirectory, file);
                        string destination = Path.Combine(target, relative);
                        string? directory = Path.GetDirectoryName(destination);
                        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                        File.Copy(file, destination, true);
                        restored++;
                    }
                    Log($"Restored {restored} file(s) from {backupDirectory}.");
                }
                File.Delete(stateFile);
            }
            catch (Exception ex)
            {
                Log($"WARNING: could not restore the interrupted update: {ex.Message}");
            }
        }

        private static void StartApplication(string target, string appName)
        {
            string appPath = Path.Combine(target, appName);
            if (!File.Exists(appPath))
            {
                Log($"WARNING: {appPath} does not exist; cannot restart.");
                return;
            }
            try
            {
                Process.Start(new ProcessStartInfo(appPath)
                {
                    UseShellExecute = true,
                    WorkingDirectory = target
                });
                Log("Application restarted.");
            }
            catch (Exception ex)
            {
                Log($"WARNING: could not restart the application: {ex.Message}");
            }
        }

        // ----------------------------------------------------------------
        // Apply / rollback
        // ----------------------------------------------------------------

        private static bool ApplyFiles(string staging, string target, string workRoot, List<PlanFile> plan)
        {
            string backupRoot = Path.Combine(workRoot, "backup", DateTime.Now.ToString("yyyyMMdd_HHmmss"));
            string stateFile = Path.Combine(workRoot, "apply.state");
            var applied = new List<(string Target, string? Backup)>();

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(stateFile)!);
                File.WriteAllText(stateFile, "backup=" + backupRoot);

                foreach (var file in plan)
                {
                    string relative = file.Path.Replace('/', Path.DirectorySeparatorChar);
                    string source = Path.Combine(staging, relative);
                    string destination = Path.Combine(target, relative);

                    if (!File.Exists(source))
                        throw new FileNotFoundException("Staged file is missing.", source);

                    string? directory = Path.GetDirectoryName(destination);
                    if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

                    string? backup = null;
                    if (File.Exists(destination))
                    {
                        backup = Path.Combine(backupRoot, relative);
                        string? backupDirectory = Path.GetDirectoryName(backup);
                        if (!string.IsNullOrEmpty(backupDirectory)) Directory.CreateDirectory(backupDirectory);
                        File.Copy(destination, backup, true);
                    }

                    File.Copy(source, destination, true);

                    if (file.Size > 0)
                    {
                        long actual = new FileInfo(destination).Length;
                        if (actual != file.Size)
                            throw new InvalidDataException($"{file.Path} has {actual} bytes after copy, expected {file.Size}.");
                    }

                    applied.Add((destination, backup));
                    Log($"  applied {file.Path}");
                }

                TryDeleteFile(stateFile);
                return true;
            }
            catch (Exception ex)
            {
                Log($"ERROR while applying: {ex.Message}");
                Rollback(applied);
                TryDeleteFile(stateFile);
                return false;
            }
        }

        private static void Rollback(List<(string Target, string? Backup)> applied)
        {
            Log("Rolling back…");
            for (int i = applied.Count - 1; i >= 0; i--)
            {
                try
                {
                    var entry = applied[i];
                    if (entry.Backup != null && File.Exists(entry.Backup))
                    {
                        File.Copy(entry.Backup, entry.Target, true);
                        Log($"  restored {Path.GetFileName(entry.Target)}");
                    }
                    else if (File.Exists(entry.Target))
                    {
                        // The file did not exist before this update.
                        File.Delete(entry.Target);
                        Log($"  removed {Path.GetFileName(entry.Target)}");
                    }
                }
                catch (Exception ex)
                {
                    Log($"  rollback failed for {applied[i].Target}: {ex.Message}");
                }
            }
        }

        // ----------------------------------------------------------------
        // Helpers
        // ----------------------------------------------------------------

        private static List<PlanFile> ReadPlan(string planPath)
        {
            var files = new List<PlanFile>();
            foreach (var raw in File.ReadAllLines(planPath, Encoding.UTF8))
            {
                string line = raw.Trim();
                if (!line.StartsWith("file=", StringComparison.Ordinal)) continue;
                string[] parts = line.Substring(5).Split('|');
                if (parts.Length < 3) continue;
                files.Add(new PlanFile
                {
                    Path = parts[0],
                    Size = long.TryParse(parts[1], out long size) ? size : 0,
                    Sha256 = parts[2]
                });
            }
            return files;
        }

        private static bool WaitForExit(int pid, TimeSpan timeout)
        {
            var watch = Stopwatch.StartNew();
            while (watch.Elapsed < timeout)
            {
                if (!IsRunning(pid)) return true;
                Thread.Sleep(400);
            }
            return !IsRunning(pid);
        }

        private static bool IsRunning(int pid)
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                return !process.HasExited;
            }
            catch (ArgumentException)
            {
                return false; // no such process
            }
            catch
            {
                return false;
            }
        }

        private static int RelaunchFromTemp(string[] args)
        {
            Log("Running from the install directory; relaunching from %TEMP% so the install can be replaced.");
            string tempDirectory = Path.Combine(Path.GetTempPath(),
                "QuickAI.Updater." + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(tempDirectory);

            string self = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "QuickAI.Updater.exe");
            string copy = Path.Combine(tempDirectory, "QuickAI.Updater.exe");
            File.Copy(self, copy, true);

            var startInfo = new ProcessStartInfo(copy)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = tempDirectory
            };
            foreach (var arg in args) startInfo.ArgumentList.Add(arg);
            Process.Start(startInfo);
            return 0;
        }

        private static string? Arg(string[] args, string name)
        {
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
                    return args[i + 1];
            }
            return null;
        }

        private static string TrimDir(string path)
        {
            return path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        private static void PrepareLog(string workRoot)
        {
            try
            {
                Directory.CreateDirectory(workRoot);
                _logFile = Path.Combine(workRoot, "updater.log");
            }
            catch
            {
                // Keep the %TEMP% fallback so the failure is still recorded somewhere.
            }
        }

        private static void Log(string message)
        {
            try
            {
                lock (LogLock)
                {
                    if (string.IsNullOrEmpty(_logFile)) return;
                    File.AppendAllText(_logFile,
                        $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}");
                }
            }
            catch
            {
                // Logging must never break the update.
            }
        }

        private static void TryDeleteFile(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }

        private static void TryDeleteDirectory(string path)
        {
            try { if (Directory.Exists(path)) Directory.Delete(path, true); } catch { }
        }

        private static int Fail(string message)
        {
            Log("FAILED: " + message);
            return 1;
        }
    }
}
