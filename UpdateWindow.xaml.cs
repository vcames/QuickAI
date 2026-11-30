using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using QuickAI.Services;

namespace QuickAI
{
    /// <summary>
    /// Manual update check. Nothing here runs at startup: the user opens this window from
    /// Help → Update, and only then does the app contact the release server.
    /// </summary>
    public partial class UpdateWindow : Window
    {
        private readonly UpdateService _service = new UpdateService();
        private CancellationTokenSource? _cts;
        private UpdateCheckResult? _check;
        private bool _busy;
        private bool _staged;
        private string _workRoot = "";

        public UpdateWindow()
        {
            InitializeComponent();
            ServerUrlBox.Text = UpdateSettings.LoadServerUrl();
            CurrentVersionText.Text = UpdateService.CurrentVersion();
            Closed += (s, e) => _cts?.Cancel();
        }

        // ----------------------------------------------------------------
        // Small UI helpers
        // ----------------------------------------------------------------

        private void Log(string message)
        {
            LogBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}");
            LogBox.ScrollToEnd();
        }

        private void SetStatus(string text) => StatusText.Text = text;
        private void SetDetail(string text) => DetailText.Text = text;

        private void SetBusy(bool busy, bool canCancel = false)
        {
            _busy = busy;
            CheckButton.IsEnabled = !busy;
            DownloadButton.IsEnabled = !busy && _check != null && _check.HasUpdate && !_staged;
            ApplyButton.IsEnabled = !busy && _staged;
            CancelButton.IsEnabled = busy && canCancel;
        }

        private static string FormatBytes(long bytes)
        {
            if (bytes < 0) bytes = 0;
            if (bytes < 1024) return $"{bytes} B";
            double kb = bytes / 1024.0;
            if (kb < 1024) return $"{kb:0.0} KB";
            double mb = kb / 1024.0;
            if (mb < 1024) return $"{mb:0.0} MB";
            return $"{mb / 1024.0:0.00} GB";
        }

        private static string FormatSpeed(double bytesPerSecond)
        {
            return bytesPerSecond <= 0 ? "—" : $"{FormatBytes((long)bytesPerSecond)}/s";
        }

        private static void TryDelete(string directory)
        {
            try
            {
                if (Directory.Exists(directory)) Directory.Delete(directory, true);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Update] Failed to clean staging: {ex.Message}");
            }
        }

        // ----------------------------------------------------------------
        // Actions
        // ----------------------------------------------------------------

        private void DefaultUrl_Click(object sender, RoutedEventArgs e)
        {
            ServerUrlBox.Text = UpdateService.DefaultServerUrl;
        }

        private async void Check_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;

            string typed = ServerUrlBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(typed))
            {
                SetStatus("Enter the update server address first.");
                return;
            }

            string serverUrl = UpdateService.NormalizeServerUrl(typed);
            ServerUrlBox.Text = serverUrl;
            UpdateSettings.SaveServerUrl(serverUrl);

            _cts?.Dispose();
            _cts = new CancellationTokenSource();
            _check = null;
            _staged = false;
            ProgressBar.Value = 0;
            RemoteVersionText.Text = "—";
            SetDetail("");

            // Decide where staging/backup/log live before doing any work, so a read-only
            // install location fails immediately with a clear message.
            try
            {
                _workRoot = UpdateService.ResolveWorkRoot(AppContext.BaseDirectory);
                Log($"Working folder: {_workRoot}");
            }
            catch (Exception ex)
            {
                SetStatus("No writable location for update files.");
                SetDetail(ex.Message);
                Log($"ERROR: {ex.Message}");
                return;
            }

            SetBusy(true, canCancel: true);

            try
            {
                SetStatus("Contacting the update server…");
                SetDetail(serverUrl);
                Log($"Contacting {serverUrl}");

                UpdateManifest manifest;
                try
                {
                    manifest = await _service.FetchManifestAsync(serverUrl, _cts.Token);
                }
                catch (Exception ex)
                {
                    SetStatus("Server unreachable, or the manifest could not be read.");
                    SetDetail(ex.Message);
                    Log($"ERROR: {ex.Message}");
                    return;
                }

                RemoteVersionText.Text = manifest.Version;
                SetStatus("Server reached.");
                Log($"Server reached. Latest published version: {manifest.Version} " +
                    $"({manifest.Files.Count} file(s) in the manifest).");

                SetStatus("Fetching the latest file list…");
                if (!string.IsNullOrWhiteSpace(manifest.Notes)) Log($"Release notes: {manifest.Notes}");

                SetStatus("Comparing files…");
                var pending = await _service.CompareAsync(
                    manifest, AppContext.BaseDirectory,
                    new Progress<string>(SetStatus),
                    new Progress<double>(v => ProgressBar.Value = v),
                    _cts.Token);

                long totalBytes = 0;
                foreach (var file in pending) totalBytes += file.Size;

                _check = new UpdateCheckResult
                {
                    CurrentVersion = UpdateService.CurrentVersion(),
                    Manifest = manifest,
                    FilesToDownload = pending,
                    TotalBytes = totalBytes
                };
                // The scan is done; the bar switches back to representing the download.
                ProgressBar.Value = 0;

                if (!_check.HasUpdate)
                {
                    SetStatus($"You are on the latest version ({manifest.Version}).");
                    SetDetail("");
                    Log("All files match the published release. Nothing to download.");
                    return;
                }

                SetStatus($"Update available: {_check.CurrentVersion} → {manifest.Version}");
                SetDetail($"{pending.Count} file(s) to download · {FormatBytes(totalBytes)}");
                Log($"{pending.Count} file(s) differ · {FormatBytes(totalBytes)} total");

                int shown = 0;
                foreach (var file in pending)
                {
                    if (shown++ >= 15)
                    {
                        Log($"  … and {pending.Count - 15} more.");
                        break;
                    }
                    Log($"  · {file.Path}  ({FormatBytes(file.Size)})");
                }
            }
            catch (OperationCanceledException)
            {
                bool userCancelled = _cts?.IsCancellationRequested == true;
                SetStatus(userCancelled ? "Cancelled." : "The request timed out.");
                SetDetail("");
                Log(userCancelled ? "Cancelled by the user." : "The request timed out.");
                ProgressBar.Value = 0;
            }
            catch (Exception ex)
            {
                SetStatus("Update failed.");
                SetDetail(ex.Message);
                Log($"ERROR: {ex.Message}");
            }
            finally
            {
                SetBusy(false);
            }
        }

        private async void Download_Click(object sender, RoutedEventArgs e)
        {
            if (_busy || _check == null || !_check.HasUpdate) return;

            string serverUrl = UpdateService.NormalizeServerUrl(ServerUrlBox.Text);
            string version = _check.Manifest.Version;
            string staging = UpdateService.StagingDirectory(_workRoot, version);

            _cts?.Dispose();
            _cts = new CancellationTokenSource();
            SetBusy(true, canCancel: true);
            ProgressBar.Value = 0;

            try
            {
                SetStatus("Downloading update…");
                Log($"Downloading {_check.FilesToDownload.Count} file(s) into {staging}");

                var progress = new Progress<UpdateDownloadProgress>(p =>
                {
                    ProgressBar.Value = p.Percent;
                    SetStatus($"Downloading update… {p.Percent:0}%");
                    SetDetail($"{p.FileIndex}/{p.FileCount} · {p.FileName} · " +
                              $"{FormatBytes(p.BytesReceived)} / {FormatBytes(p.TotalBytes)} · " +
                              $"{FormatSpeed(p.BytesPerSecond)}");
                });

                await _service.DownloadAsync(
                    serverUrl, version, _check.FilesToDownload, staging, progress, _cts.Token);

                SetStatus("Verifying downloaded files…");
                Log("Download finished. Verifying checksums…");
                await _service.VerifyAsync(
                    _check.FilesToDownload, staging, new Progress<string>(SetDetail), _cts.Token);

                ProgressBar.Value = 100;
                _staged = true;
                SetStatus("Update downloaded and verified.");
                SetDetail($"Staged in {staging}");
                Log("All staged files match the published checksums.");
                Log("Click Apply & restart to install the update.");
            }
            catch (OperationCanceledException)
            {
                bool userCancelled = _cts?.IsCancellationRequested == true;
                SetStatus(userCancelled ? "Cancelled." : "The download timed out.");
                SetDetail("");
                Log(userCancelled
                    ? "Cancelled by the user. Partial files were removed."
                    : "The download timed out. Partial files were removed.");
                ProgressBar.Value = 0;
                TryDelete(staging);
            }
            catch (Exception ex)
            {
                SetStatus("Update failed.");
                SetDetail(ex.Message);
                Log($"ERROR: {ex.Message}");
                TryDelete(staging);
            }
            finally
            {
                SetBusy(false);
            }
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            _cts?.Cancel();
        }

        /// <summary>
        /// Hands the staged files to the standalone updater. The updater waits for this process
        /// to exit, swaps the files and starts QuickAI again.
        /// </summary>
        private void Apply_Click(object sender, RoutedEventArgs e)
        {
            if (_busy || !_staged || _check == null) return;

            string staging = UpdateService.StagingDirectory(_workRoot, _check.Manifest.Version);
            try
            {
                SetStatus("Applying the update…");
                Log("Writing the apply plan and starting QuickAI.Updater.exe.");

                UpdateService.WriteApplyPlan(staging, _check.Manifest.Version, _check.FilesToDownload);
                UpdateService.LaunchUpdater(staging, _workRoot, AppContext.BaseDirectory);

                ApplyButton.IsEnabled = false;
                CheckButton.IsEnabled = false;
                DownloadButton.IsEnabled = false;
                SetDetail("QuickAI will close now and restart itself once the files are replaced.");
                Log("Updater started. Closing the application so its files can be replaced.");

                if (Application.Current.MainWindow is MainWindow main) main.ExitForUpdate();
                else Application.Current.Shutdown();
            }
            catch (Exception ex)
            {
                SetStatus("Update failed.");
                SetDetail(ex.Message);
                Log($"ERROR: {ex.Message}");
            }
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            _cts?.Cancel();
            Close();
        }
    }
}
