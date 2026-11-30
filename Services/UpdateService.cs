using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Security;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace QuickAI.Services
{
    /// <summary>One program file listed by the release manifest.</summary>
    public class UpdateFileEntry
    {
        public string Path { get; set; } = "";
        public long Size { get; set; }
        public string Sha256 { get; set; } = "";
        public string Url { get; set; } = "";
    }

    /// <summary>Contents of {server}/version.json.</summary>
    public class UpdateManifest
    {
        public string App { get; set; } = "QuickAI";
        public string Version { get; set; } = "";
        public string ReleasedAt { get; set; } = "";
        public string Notes { get; set; } = "";
        public string MinUpdaterVersion { get; set; } = "";
        public List<UpdateFileEntry> Files { get; set; } = new List<UpdateFileEntry>();
    }

    /// <summary>Result of comparing the local install against a manifest.</summary>
    public class UpdateCheckResult
    {
        public string CurrentVersion { get; set; } = "";
        public UpdateManifest Manifest { get; set; } = new UpdateManifest();
        public List<UpdateFileEntry> FilesToDownload { get; set; } = new List<UpdateFileEntry>();
        public long TotalBytes { get; set; }
        public bool HasUpdate => FilesToDownload.Count > 0;
    }

    /// <summary>Progress payload pushed to the UI while downloading.</summary>
    public class UpdateDownloadProgress
    {
        public string FileName { get; set; } = "";
        public int FileIndex { get; set; }
        public int FileCount { get; set; }
        public long BytesReceived { get; set; }
        public long TotalBytes { get; set; }
        public double BytesPerSecond { get; set; }
        public double Percent => TotalBytes <= 0 ? 0 : Math.Min(100, BytesReceived * 100.0 / TotalBytes);
    }

    /// <summary>
    /// Talks to the static release server: reads version.json, compares it against the local
    /// install by size and SHA-256, then stages the changed files under
    /// %LOCALAPPDATA%\QuickAI\updates\staging. Nothing here touches the running program files;
    /// applying the staged files is the updater executable's job.
    /// </summary>
    public class UpdateService : IDisposable
    {
        /// <summary>Default release endpoint; the user can override it in the update window.</summary>
        public const string DefaultServerUrl = "https://cloud:52252/update";

        private static readonly JsonSerializerOptions ManifestJson = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };

        private readonly HttpClient _httpClient;

        public UpdateService()
        {
            var handler = new SocketsHttpHandler
            {
                SslOptions = new SslClientAuthenticationOptions
                {
                    // The release host is an internal name behind the corporate TLS inspection.
                    RemoteCertificateValidationCallback = (sender, cert, chain, errors) => true
                },
                PooledConnectionLifetime = TimeSpan.FromMinutes(2),
                ConnectTimeout = TimeSpan.FromSeconds(15)
            };
            _httpClient = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(90) };
            _httpClient.DefaultRequestHeaders.Add("User-Agent", $"QuickAI-Updater/{CurrentVersion()}");
        }

        /// <summary>Version compiled into the running build (csproj &lt;Version&gt;).</summary>
        public static string CurrentVersion()
        {
            try
            {
                var assembly = Assembly.GetExecutingAssembly();
                var info = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
                if (!string.IsNullOrWhiteSpace(info))
                {
                    int plus = info.IndexOf('+');
                    return plus > 0 ? info.Substring(0, plus) : info;
                }
                var version = assembly.GetName().Version;
                if (version != null) return $"{version.Major}.{version.Minor}.{version.Build}";
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Update] Failed to read the assembly version: {ex.Message}");
            }
            return "0.0.0";
        }

        /// <summary>True when the manifest version is strictly newer than the local one.</summary>
        public static bool IsNewer(string remoteVersion, string localVersion)
        {
            if (Version.TryParse(remoteVersion, out var remote) && Version.TryParse(localVersion, out var local))
                return remote > local;
            return !string.Equals(remoteVersion, localVersion, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Downloads and parses {serverUrl}/version.json.</summary>
        public async Task<UpdateManifest> FetchManifestAsync(string serverUrl, CancellationToken cancellationToken)
        {
            string baseUrl = NormalizeServerUrl(serverUrl);
            // The cache buster matters: nginx would otherwise serve a cached manifest forever.
            string url = $"{baseUrl}/version.json?ts={DateTimeOffset.UtcNow.ToUnixTimeSeconds()}";
            using var response = await GetWithRetryAsync(url, HttpCompletionOption.ResponseContentRead, cancellationToken);
            response.EnsureSuccessStatusCode();
            string json = await response.Content.ReadAsStringAsync(cancellationToken);
            var manifest = JsonSerializer.Deserialize<UpdateManifest>(json, ManifestJson);
            if (manifest == null) throw new InvalidDataException("The manifest is empty.");
            if (string.IsNullOrWhiteSpace(manifest.Version)) throw new InvalidDataException("The manifest has no version field.");
            if (manifest.Files == null) manifest.Files = new List<UpdateFileEntry>();
            return manifest;
        }

        /// <summary>
        /// GET with a short retry for the TLS handshake failures that inspection proxies produce
        /// on the first attempt. Only the request is retried, never a partially read body.
        /// </summary>
        private async Task<HttpResponseMessage> GetWithRetryAsync(
            string url, HttpCompletionOption completionOption, CancellationToken cancellationToken)
        {
            const int maxRetries = 2;
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    return await _httpClient.GetAsync(url, completionOption, cancellationToken);
                }
                catch (HttpRequestException ex) when (attempt < maxRetries && IsTransientTlsFailure(ex))
                {
                    Console.WriteLine($"[Update] TLS handshake failed (retry {attempt + 1}/{maxRetries}): {ex.Message}");
                    await Task.Delay(500, cancellationToken);
                }
            }
        }

        private static bool IsTransientTlsFailure(HttpRequestException ex)
        {
            if (ex.InnerException is System.Security.Authentication.AuthenticationException) return true;
            string message = ex.Message ?? "";
            return message.Contains("SSL", StringComparison.OrdinalIgnoreCase)
                || message.Contains("TLS", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Returns the manifest entries that differ from the local install. Files whose size
        /// already differs are marked immediately; only same-sized files are hashed, which keeps
        /// the scan short on a typical upgrade. Progress is reported as a percentage so the UI
        /// bar moves during the scan instead of sitting at zero.
        /// </summary>
        public async Task<List<UpdateFileEntry>> CompareAsync(
            UpdateManifest manifest,
            string installRoot,
            IProgress<string>? status,
            IProgress<double>? percent,
            CancellationToken cancellationToken)
        {
            var pending = new List<UpdateFileEntry>();
            int total = manifest.Files.Count;
            int index = 0;

            foreach (var entry in manifest.Files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                index++;
                if (index % 10 == 1) status?.Report($"Comparing {index}/{total}…");
                if (total > 0) percent?.Report(index * 100.0 / total);
                await Task.Yield();

                string localPath = Path.Combine(installRoot, entry.Path.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(localPath))
                {
                    pending.Add(entry);
                    continue;
                }

                var info = new FileInfo(localPath);
                if (entry.Size > 0 && info.Length != entry.Size)
                {
                    pending.Add(entry);
                    continue;
                }

                string localHash = await ComputeSha256Async(localPath, cancellationToken);
                if (!string.Equals(localHash, entry.Sha256, StringComparison.OrdinalIgnoreCase))
                    pending.Add(entry);
            }

            status?.Report("Comparison finished.");
            percent?.Report(100);
            return pending;
        }

        public static async Task<string> ComputeSha256Async(string path, CancellationToken cancellationToken)
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                64 * 1024, useAsync: true);
            using var sha = SHA256.Create();
            byte[] hash = await sha.ComputeHashAsync(stream, cancellationToken);
            return Convert.ToHexString(hash).ToLowerInvariant();
        }

        /// <summary>
        /// Folder that holds staging, backups and the updater log. It sits next to the install
        /// directory (…\QuickAIUpdate) so the whole install stays portable; when that location is
        /// read-only it falls back to LOCALAPPDATA. Throws when neither is writable.
        /// </summary>
        public static string ResolveWorkRoot(string installRoot)
        {
            var candidates = new List<string>();
            string parent = Path.GetDirectoryName(TrimPath(installRoot)) ?? "";
            if (!string.IsNullOrEmpty(parent))
                candidates.Add(Path.Combine(parent, "QuickAIUpdate"));

            string localAppData = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "QuickAI", "updates");
            if (!candidates.Contains(localAppData, StringComparer.OrdinalIgnoreCase))
                candidates.Add(localAppData);

            foreach (var candidate in candidates)
            {
                if (TryPrepareWritable(candidate)) return candidate;
            }

            throw new InvalidOperationException(
                "No writable location for update files. Tried: " + string.Join(" | ", candidates));
        }

        /// <summary>Creates the folder and proves it is writable with a probe file.</summary>
        private static bool TryPrepareWritable(string directory)
        {
            try
            {
                Directory.CreateDirectory(directory);
                string probe = Path.Combine(directory, ".write-probe");
                File.WriteAllText(probe, "ok");
                File.Delete(probe);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static string TrimPath(string path)
        {
            return path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        /// <summary>Where downloaded files wait until the updater applies them.</summary>
        public static string StagingDirectory(string workRoot, string version)
        {
            string safeVersion = string.IsNullOrWhiteSpace(version) ? "unknown" : version;
            foreach (char invalid in Path.GetInvalidFileNameChars())
                safeVersion = safeVersion.Replace(invalid, '_');
            return Path.Combine(workRoot, "staging", safeVersion);
        }

        /// <summary>
        /// Streams every pending file into the staging directory, reporting throttled progress so
        /// the UI can show a live percentage and transfer speed.
        /// </summary>
        public async Task DownloadAsync(
            string serverUrl,
            string version,
            IReadOnlyList<UpdateFileEntry> files,
            string stagingDirectory,
            IProgress<UpdateDownloadProgress>? progress,
            CancellationToken cancellationToken)
        {
            if (files.Count == 0) return;
            if (Directory.Exists(stagingDirectory)) Directory.Delete(stagingDirectory, true);
            Directory.CreateDirectory(stagingDirectory);

            string baseUrl = NormalizeServerUrl(serverUrl);
            long grandTotal = files.Sum(f => Math.Max(0, f.Size));
            long grandDone = 0;
            var watch = Stopwatch.StartNew();
            var lastReport = TimeSpan.Zero;
            long lastBytes = 0;
            double smoothedSpeed = 0;

            for (int i = 0; i < files.Count; i++)
            {
                var entry = files[i];
                cancellationToken.ThrowIfCancellationRequested();

                string relative = entry.Path.Replace('/', Path.DirectorySeparatorChar);
                string target = Path.Combine(stagingDirectory, relative);
                string? directory = Path.GetDirectoryName(target);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

                string url = ResolveFileUrl(baseUrl, entry);
                using var response = await GetWithRetryAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                response.EnsureSuccessStatusCode();

                await using (var source = await response.Content.ReadAsStreamAsync(cancellationToken))
                await using (var destination = new FileStream(target, FileMode.Create, FileAccess.Write,
                    FileShare.None, 64 * 1024, useAsync: true))
                {
                    byte[] buffer = new byte[64 * 1024];
                    while (true)
                    {
                        int read = await source.ReadAsync(buffer.AsMemory(), cancellationToken);
                        if (read <= 0) break;
                        await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                        grandDone += read;

                        var now = watch.Elapsed;
                        if ((now - lastReport).TotalMilliseconds >= 150)
                        {
                            double instant = (grandDone - lastBytes) / Math.Max(0.001, (now - lastReport).TotalSeconds);
                            smoothedSpeed = smoothedSpeed <= 0 ? instant : smoothedSpeed * 0.7 + instant * 0.3;
                            lastBytes = grandDone;
                            lastReport = now;
                            Report(progress, entry, i, files.Count, grandDone, grandTotal, smoothedSpeed);
                        }
                    }
                }

                if (entry.Size > 0)
                {
                    long actual = new FileInfo(target).Length;
                    if (actual != entry.Size)
                        throw new InvalidDataException($"{entry.Path} is {actual} bytes, expected {entry.Size}.");
                }
            }

            grandDone = Math.Max(grandDone, grandTotal);
            Report(progress, files[files.Count - 1], files.Count - 1, files.Count, grandDone, grandTotal, smoothedSpeed);

            // The updater re-reads this instead of contacting the server, so applying works offline.
            var stagedManifest = new UpdateManifest
            {
                Version = version,
                Files = files.Select(f => new UpdateFileEntry
                {
                    Path = f.Path,
                    Size = f.Size,
                    Sha256 = f.Sha256,
                    Url = f.Url
                }).ToList()
            };
            await File.WriteAllTextAsync(
                Path.Combine(stagingDirectory, "manifest.json"),
                JsonSerializer.Serialize(stagedManifest, new JsonSerializerOptions { WriteIndented = true }),
                Encoding.UTF8, cancellationToken);
        }

        private static void Report(IProgress<UpdateDownloadProgress>? progress, UpdateFileEntry entry,
            int index, int count, long done, long total, double speed)
        {
            progress?.Report(new UpdateDownloadProgress
            {
                FileName = entry.Path,
                FileIndex = index + 1,
                FileCount = count,
                BytesReceived = done,
                TotalBytes = total,
                BytesPerSecond = speed
            });
        }

        /// <summary>Re-hashes every staged file so a truncated download can never be applied.</summary>
        public async Task VerifyAsync(
            IReadOnlyList<UpdateFileEntry> files,
            string stagingDirectory,
            IProgress<string>? status,
            CancellationToken cancellationToken)
        {
            for (int i = 0; i < files.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var entry = files[i];
                status?.Report($"Verifying {i + 1}/{files.Count}…");

                string relative = entry.Path.Replace('/', Path.DirectorySeparatorChar);
                string staged = Path.Combine(stagingDirectory, relative);
                if (!File.Exists(staged))
                    throw new FileNotFoundException($"Staged file is missing: {entry.Path}");

                if (string.IsNullOrWhiteSpace(entry.Sha256)) continue;
                string actual = await ComputeSha256Async(staged, cancellationToken);
                if (!string.Equals(actual, entry.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Checksum mismatch for {entry.Path}.");
            }
            status?.Report("Verification passed.");
        }

        public static string NormalizeServerUrl(string serverUrl)
        {
            string value = string.IsNullOrWhiteSpace(serverUrl) ? DefaultServerUrl : serverUrl.Trim();
            if (!value.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !value.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                value = "https://" + value.TrimStart('/');
            }

            // Only normalise the part after the scheme, otherwise "https://" itself would be
            // mangled by the colon-before-slash rule below.
            int schemeEnd = value.IndexOf("://", StringComparison.Ordinal) + 3;
            string prefix = value.Substring(0, schemeEnd);
            string rest = value.Substring(schemeEnd);
            rest = System.Text.RegularExpressions.Regex.Replace(rest, @":/+", "/");
            return (prefix + rest).TrimEnd('/');
        }

        private static string ResolveFileUrl(string baseUrl, UpdateFileEntry entry)
        {
            string url = string.IsNullOrWhiteSpace(entry.Url) ? $"files/{entry.Path}" : entry.Url;
            if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                return url;
            return $"{baseUrl}/{url.TrimStart('/')}";
        }

        /// <summary>
        /// Writes the plain-text plan the updater consumes. Deliberately not JSON so the trimmed
        /// updater build needs no serializer.
        /// </summary>
        public static string WriteApplyPlan(string stagingDirectory, string version, IReadOnlyList<UpdateFileEntry> files)
        {
            var builder = new StringBuilder();
            builder.AppendLine("version=" + version);
            foreach (var file in files)
            {
                builder.AppendLine($"file={file.Path}|{file.Size}|{file.Sha256}");
            }
            string path = Path.Combine(stagingDirectory, "apply.plan");
            File.WriteAllText(path, builder.ToString(), Encoding.UTF8);
            return path;
        }

        /// <summary>
        /// Starts the standalone updater from %TEMP% so it can replace the installed copy too.
        /// Returns immediately; the caller is expected to close the application right after.
        /// </summary>
        public static void LaunchUpdater(string stagingDirectory, string workRoot, string installRoot,
            string appFileName = "QuickAI.exe")
        {
            const string updaterName = "QuickAI.Updater.exe";
            string installDir = TrimPath(installRoot);
            string installedUpdater = Path.Combine(installDir, updaterName);
            if (!File.Exists(installedUpdater))
                throw new FileNotFoundException(
                    "QuickAI.Updater.exe was not found next to the application.", installedUpdater);

            string tempDirectory = Path.Combine(Path.GetTempPath(),
                "QuickAI.Updater." + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(tempDirectory);
            string tempUpdater = Path.Combine(tempDirectory, updaterName);
            File.Copy(installedUpdater, tempUpdater, true);

            var startInfo = new ProcessStartInfo(tempUpdater)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = tempDirectory
            };
            // ArgumentList escapes each argument itself. Building one string by hand breaks as
            // soon as a path ends with a backslash ("C:\dir\" turns into an escaped quote).
            startInfo.ArgumentList.Add("--staging");
            startInfo.ArgumentList.Add(stagingDirectory);
            startInfo.ArgumentList.Add("--work");
            startInfo.ArgumentList.Add(workRoot);
            startInfo.ArgumentList.Add("--target");
            startInfo.ArgumentList.Add(installDir);
            startInfo.ArgumentList.Add("--pid");
            startInfo.ArgumentList.Add(Process.GetCurrentProcess().Id.ToString());
            startInfo.ArgumentList.Add("--app");
            startInfo.ArgumentList.Add(appFileName);

            Process.Start(startInfo);
        }

        public void Dispose() => _httpClient?.Dispose();
    }

    /// <summary>Remembers the server URL between runs, independent of the install directory.</summary>
    public static class UpdateSettings
    {
        private static string SettingsPath =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "QuickAI", "update.json");

        public static string LoadServerUrl()
        {
            try
            {
                if (!File.Exists(SettingsPath)) return UpdateService.DefaultServerUrl;
                string json = File.ReadAllText(SettingsPath, Encoding.UTF8);
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("serverUrl", out var element) &&
                    element.ValueKind == JsonValueKind.String)
                {
                    string? value = element.GetString();
                    if (!string.IsNullOrWhiteSpace(value)) return value!;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Update] Failed to read update settings: {ex.Message}");
            }
            return UpdateService.DefaultServerUrl;
        }

        public static void SaveServerUrl(string serverUrl)
        {
            try
            {
                string path = SettingsPath;
                string? directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                string json = JsonSerializer.Serialize(new { serverUrl }, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(path, json, Encoding.UTF8);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Update] Failed to save update settings: {ex.Message}");
            }
        }
    }
}
