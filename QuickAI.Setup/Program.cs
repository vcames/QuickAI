using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace QuickAI.Setup;

internal enum Mode { Install, Maintenance, Uninstall }

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetHighDpiMode(HighDpiMode.SystemAware);
        bool forceUninstall = args.Any(a => a.Equals("/uninstall", StringComparison.OrdinalIgnoreCase));
        Application.Run(new SetupForm(forceUninstall));
    }
}

internal sealed class SetupForm : Form
{
    private const string RegMeta = @"Software\QuickAI";
    private const string RegUninstall = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\QuickAI";

    // User data preserved on uninstall unless the wipe box is ticked.
    private static readonly string[] Keep = { "appsettings.json", "data", "Chatlogs", "Notes" };

    private static string AppVersion =>
        Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "3.38.2";

    private static string DefaultRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "QuickAI");

    private Mode _mode;
    private string _root;
    private bool _busy;

    private readonly Label _title = new(), _info = new(), _status = new(), _pathLabel = new();
    private readonly TextBox _path = new(), _log = new();
    private readonly Button _browse = new(), _primary = new(), _secondary = new(), _cancel = new();
    private readonly CheckBox _desktop = new(), _startMenu = new(), _wipe = new();
    private readonly ProgressBar _bar = new();

    public SetupForm(bool forceUninstall)
    {
        Text = "QuickAI Setup";
        ClientSize = new Size(640, 520);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 9F);
        try { Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath); } catch { }

        _title.SetBounds(20, 16, 600, 28);
        _title.Font = new Font("Segoe UI", 14F, FontStyle.Bold);
        _title.ForeColor = Color.FromArgb(30, 64, 175);

        _info.SetBounds(20, 48, 600, 42);
        _info.ForeColor = Color.FromArgb(60, 60, 60);

        _pathLabel.SetBounds(20, 96, 600, 18);
        _pathLabel.Text = "Install location:";

        _path.SetBounds(20, 116, 500, 24);
        _browse.SetBounds(528, 115, 92, 26);
        _browse.Text = "Browse...";
        _browse.Click += (_, _) => BrowseFolder();

        _desktop.SetBounds(20, 150, 600, 20);
        _desktop.Text = "Create a desktop shortcut";
        _desktop.Checked = true;

        _startMenu.SetBounds(20, 172, 600, 20);
        _startMenu.Text = "Create Start Menu shortcuts (application and user manual)";
        _startMenu.Checked = true;

        _wipe.SetBounds(20, 148, 600, 46);
        _wipe.Text = "Also delete ALL user data (settings, chat history, token statistics, " +
                     "knowledge base). This cannot be undone.";
        _wipe.ForeColor = Color.FromArgb(150, 30, 30);

        _bar.SetBounds(20, 208, 600, 18);
        _status.SetBounds(20, 232, 600, 18);
        _status.ForeColor = Color.FromArgb(80, 80, 80);
        _status.Text = "Ready.";

        _log.SetBounds(20, 256, 600, 190);
        _log.Multiline = true;
        _log.ReadOnly = true;
        _log.ScrollBars = ScrollBars.Vertical;
        _log.BackColor = Color.FromArgb(250, 250, 250);
        _log.Font = new Font("Consolas", 8.5F);

        _primary.SetBounds(300, 464, 100, 30);
        _primary.Click += async (_, _) => await RunPrimary();
        _secondary.SetBounds(408, 464, 100, 30);
        _secondary.Click += async (_, _) => await RunUninstall();
        _cancel.SetBounds(516, 464, 104, 30);
        _cancel.Text = "Cancel";
        _cancel.Click += (_, _) => { if (!_busy) Close(); };

        Controls.AddRange(new Control[]
        {
            _title, _info, _pathLabel, _path, _browse, _desktop, _startMenu, _wipe,
            _bar, _status, _log, _primary, _secondary, _cancel
        });

        string existing = ReadReg(RegMeta, "InstallRoot");
        if (forceUninstall)
        {
            _mode = Mode.Uninstall;
            _root = !string.IsNullOrEmpty(existing) ? existing : DefaultRoot;
        }
        else if (!string.IsNullOrEmpty(existing) && Directory.Exists(existing))
        {
            _mode = Mode.Maintenance;
            _root = existing;
        }
        else
        {
            _mode = Mode.Install;
            _root = DefaultRoot;
        }
        ConfigureUi();
    }

    private void ConfigureUi()
    {
        bool install = _mode == Mode.Install;
        bool maint = _mode == Mode.Maintenance;

        _pathLabel.Visible = _path.Visible = _browse.Visible = install;
        _desktop.Visible = _startMenu.Visible = install;
        _wipe.Visible = !install;
        _secondary.Visible = maint;
        _path.Text = _root;

        if (install)
        {
            _title.Text = $"Install QuickAI {AppVersion}";
            _info.Text = "QuickAI installs for the current Windows user only. " +
                         "No administrator rights are required.";
            _primary.Text = "Install";
            _wipe.Text = "Also delete ALL user data (settings, chat history, token statistics, " +
                         "knowledge base). This cannot be undone.";
        }
        else if (maint)
        {
            _title.Text = "QuickAI Maintenance";
            _info.Text = $"QuickAI is already installed at:\r\n{_root}";
            _primary.Text = "Repair";
            _secondary.Text = "Uninstall";
            _wipe.Text = "When uninstalling, also delete ALL user data (settings, chat history, " +
                         "statistics, knowledge base). This cannot be undone.";
        }
        else
        {
            _title.Text = "Uninstall QuickAI";
            _info.Text = "QuickAI will be removed. Your settings, chat history and statistics " +
                         "are kept by default.";
            _primary.Text = "Uninstall";
        }
    }

    private void BrowseFolder()
    {
        using var dlg = new FolderBrowserDialog
        {
            Description = "Choose the QuickAI install folder",
            SelectedPath = _path.Text,
            UseDescriptionForTitle = true
        };
        if (dlg.ShowDialog(this) == DialogResult.OK)
            _path.Text = Path.Combine(dlg.SelectedPath, "QuickAI");
    }

    private async Task RunPrimary()
    {
        if (_busy) return;
        if (_mode == Mode.Uninstall) { await RunUninstall(); return; }

        string root = _mode == Mode.Install ? _path.Text.Trim() : _root;
        if (string.IsNullOrWhiteSpace(root))
        {
            Warn("Please choose an install location.");
            return;
        }
        if (_mode == Mode.Install &&
            MessageBox.Show(this, $"Install QuickAI {AppVersion} to:\r\n\r\n{root}\r\n\r\nContinue?",
                "Confirm", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
            return;

        await RunWork(() => DoInstall(root, _desktop.Checked, _startMenu.Checked),
            _mode == Mode.Install ? "Installation" : "Repair");
    }

    private async Task RunUninstall()
    {
        if (_busy) return;
        bool wipe = _wipe.Checked;
        string msg = wipe
            ? "This will remove QuickAI AND permanently delete all user data:\r\n\r\n" +
              "  - settings and API keys\r\n  - chat history\r\n  - token statistics\r\n  - knowledge base\r\n\r\n" +
              "This cannot be undone. Continue?"
            : "Remove QuickAI but keep your settings, chat history, statistics and knowledge base?";
        if (MessageBox.Show(this, msg, "Confirm Uninstall",
                MessageBoxButtons.OKCancel,
                wipe ? MessageBoxIcon.Warning : MessageBoxIcon.Question) != DialogResult.OK)
            return;

        await RunWork(() => DoUninstall(_root, wipe), "Uninstall");
    }

    private async Task RunWork(Action work, string label)
    {
        _busy = true;
        _primary.Enabled = _secondary.Enabled = _browse.Enabled = false;
        _desktop.Enabled = _startMenu.Enabled = _wipe.Enabled = _path.Enabled = false;
        _cancel.Enabled = false;
        _bar.Value = 0;
        _log.Clear();
        Log($"{label} started.");

        var progress = new Progress<(int pct, string text)>(p =>
        {
            _bar.Value = Math.Clamp(p.pct, 0, 100);
            _status.Text = p.text;
        });

        try
        {
            await Task.Run(() => work());
            _bar.Value = 100;
            _status.Text = $"{label} complete.";
            Log($"{label} complete.");

            if (_mode == Mode.Uninstall || (_mode == Mode.Maintenance && label == "Uninstall"))
            {
                MessageBox.Show(this, "QuickAI has been removed.", "Done",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                Close();
                return;
            }

            var launch = MessageBox.Show(this,
                $"{label} complete. Launch QuickAI now?", "Done",
                MessageBoxButtons.YesNo, MessageBoxIcon.Information);
            if (launch == DialogResult.Yes)
            {
                string exe = Path.Combine(_mode == Mode.Install ? _path.Text.Trim() : _root,
                                          "releases", "QuickAI.exe");
                if (File.Exists(exe))
                    Process.Start(new ProcessStartInfo(exe)
                    { WorkingDirectory = Path.GetDirectoryName(exe), UseShellExecute = true });
            }
            Close();
        }
        catch (Exception ex)
        {
            _status.Text = "Failed.";
            Log("ERROR: " + ex.Message);
            MessageBox.Show(this, $"{label} failed:\r\n\r\n{ex.Message}", "Error",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            _cancel.Enabled = true;
            _primary.Enabled = _secondary.Enabled = true;
        }
        finally
        {
            _busy = false;
            _primary.Enabled = _secondary.Enabled = _browse.Enabled = true;
            _desktop.Enabled = _startMenu.Enabled = _wipe.Enabled = _path.Enabled = true;
            _cancel.Enabled = true;
        }
    }

    // ---------------- install / repair ----------------
    private void DoInstall(string root, bool desktop, bool startMenu)
    {
        string releases = Path.Combine(root, "releases");
        Directory.CreateDirectory(releases);
        Report(2, "Closing running instances...");
        KillApp();

        ExtractPayload(releases);

        Report(88, "Registering installation...");
        string self = Path.Combine(root, "QuickAI.Setup.exe");
        string src = Environment.ProcessPath;
        if (!string.IsNullOrEmpty(src) &&
            !string.Equals(src, self, StringComparison.OrdinalIgnoreCase))
            File.Copy(src, self, true);

        string exe = Path.Combine(releases, "QuickAI.exe");
        string pdf = Path.Combine(releases, "QuickAI.Manual.pdf");

        if (desktop)
        {
            Report(91, "Creating desktop shortcut...");
            string lnk = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "QuickAI.lnk");
            MakeShortcut(lnk, exe, releases, exe + ",0", "QuickAI");
        }
        if (startMenu)
        {
            Report(94, "Creating Start Menu shortcuts...");
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Programs), "QuickAI");
            Directory.CreateDirectory(dir);
            MakeShortcut(Path.Combine(dir, "QuickAI.lnk"), exe, releases, exe + ",0", "QuickAI");
            if (File.Exists(pdf))
                MakeShortcut(Path.Combine(dir, "QuickAI User Manual.lnk"), pdf, releases, "",
                             "QuickAI User Manual");
        }

        WriteRegistry(root, exe);
        Report(100, "Done.");
    }

    private void ExtractPayload(string target)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip")
            ?? throw new Exception("Embedded payload.zip not found. Rebuild the installer.");
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);

        var files = zip.Entries.Where(e => !string.IsNullOrEmpty(e.Name)).ToList();
        string fullTarget = Path.GetFullPath(target);
        int total = files.Count, done = 0, skipped = 0;

        foreach (var entry in files)
        {
            string rel = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
            string dest = Path.GetFullPath(Path.Combine(target, rel));
            if (!dest.StartsWith(fullTarget, StringComparison.OrdinalIgnoreCase))
                throw new Exception("Unsafe path in payload: " + entry.FullName);

            Directory.CreateDirectory(Path.GetDirectoryName(dest));

            // Never overwrite the user's configuration.
            if (string.Equals(entry.FullName, "appsettings.json", StringComparison.OrdinalIgnoreCase)
                && File.Exists(dest))
            {
                skipped++;
            }
            else
            {
                ExtractWithRetry(entry, dest);
            }

            done++;
            int pct = 5 + (int)(done * 80L / total);
            Report(pct, $"Extracting {done}/{total}: {entry.FullName}");
            if (done % 40 == 0) Log($"{done}/{total} files extracted.");
        }
        Log($"Extraction finished: {done} files, {skipped} preserved.");
    }

    private static void ExtractWithRetry(ZipArchiveEntry entry, string dest)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                entry.ExtractToFile(dest, true);
                return;
            }
            catch (IOException) when (attempt < 4)
            {
                Thread.Sleep(500);
            }
        }
    }

    // ---------------- uninstall ----------------
    private void DoUninstall(string root, bool wipe)
    {
        Report(2, "Closing running instances...");
        KillApp();

        Report(10, "Removing shortcuts...");
        TryDeleteFile(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "QuickAI.lnk"));
        TryDeleteDir(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Programs), "QuickAI"));

        Report(18, "Removing registry entries...");
        TryDeleteKey(RegUninstall);
        TryDeleteKey(RegMeta);

        string releases = Path.Combine(root, "releases");
        string self = Path.Combine(root, "QuickAI.Setup.exe");

        if (wipe)
        {
            Report(30, "Deleting all files including user data...");
            if (Directory.Exists(root))
            {
                foreach (var d in Directory.GetDirectories(root)) TryDeleteDir(d);
                foreach (var f in Directory.GetFiles(root))
                    if (!string.Equals(f, self, StringComparison.OrdinalIgnoreCase))
                        TryDeleteFile(f);
            }
        }
        else
        {
            Report(30, "Removing program files, keeping user data...");
            if (Directory.Exists(releases))
            {
                foreach (var d in Directory.GetDirectories(releases))
                    if (!IsKept(Path.GetFileName(d))) TryDeleteDir(d);
                foreach (var f in Directory.GetFiles(releases))
                    if (!IsKept(Path.GetFileName(f))) TryDeleteFile(f);
            }
            TryDeleteDir(Path.Combine(root, "QuickAIUpdate"));
            Log("Preserved: appsettings.json, data, Chatlogs, Notes.");
        }

        Report(90, "Scheduling final cleanup...");
        ScheduleSelfCleanup(root, wipe, self);
        Report(100, "Done.");
    }

    private static bool IsKept(string name) =>
        Keep.Any(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase));

    // The running exe cannot delete itself; hand it to a detached shell.
    private static void ScheduleSelfCleanup(string root, bool wipe, string self)
    {
        var cmd = new StringBuilder("/c ping 127.0.0.1 -n 3 >nul & ");
        cmd.Append(wipe ? $"rmdir /s /q \"{root}\"" : $"del /f /q \"{self}\"");
        try
        {
            Process.Start(new ProcessStartInfo("cmd.exe", cmd.ToString())
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Hidden
            });
        }
        catch { }
    }

    private static void KillApp()
    {
        foreach (var name in new[] { "QuickAI", "QuickAI.Updater" })
            foreach (var p in Process.GetProcessesByName(name))
                try { p.Kill(true); p.WaitForExit(5000); } catch { }
        Thread.Sleep(400);
    }

    // ---------------- shortcuts ----------------
    private static void MakeShortcut(string lnk, string target, string workDir,
                                     string icon, string description)
    {
        Type shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType == null) throw new Exception("WScript.Shell is unavailable.");
        object shell = Activator.CreateInstance(shellType);
        object link = null;
        try
        {
            link = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod,
                                          null, shell, new object[] { lnk });
            Type lt = link.GetType();
            void Set(string prop, string val) =>
                lt.InvokeMember(prop, BindingFlags.SetProperty, null, link, new object[] { val });

            Set("TargetPath", target);
            Set("WorkingDirectory", workDir);
            Set("Description", description);
            if (!string.IsNullOrEmpty(icon)) Set("IconLocation", icon);
            lt.InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
        }
        finally
        {
            if (link != null) Marshal.ReleaseComObject(link);
            Marshal.ReleaseComObject(shell);
        }
    }

    // ---------------- registry ----------------
    private static void WriteRegistry(string root, string exe)
    {
        using (var k = Registry.CurrentUser.CreateSubKey(RegMeta))
        {
            k.SetValue("InstallRoot", root);
            k.SetValue("Version", AppVersion);
        }
        using (var k = Registry.CurrentUser.CreateSubKey(RegUninstall))
        {
            k.SetValue("DisplayName", "QuickAI");
            k.SetValue("DisplayVersion", AppVersion);
            k.SetValue("Publisher", "QuickAI");
            k.SetValue("DisplayIcon", exe + ",0");
            k.SetValue("InstallLocation", root);
            string self = Path.Combine(root, "QuickAI.Setup.exe");
            k.SetValue("UninstallString", $"\"{self}\" /uninstall");
            k.SetValue("NoModify", 1, RegistryValueKind.DWord);
            k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }
    }

    private static string ReadReg(string path, string name)
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(path);
            return k?.GetValue(name) as string;
        }
        catch { return null; }
    }

    private static void TryDeleteKey(string path)
    {
        try { Registry.CurrentUser.DeleteSubKeyTree(path, false); } catch { }
    }

    // ---------------- helpers ----------------
    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private static void TryDeleteDir(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, true); } catch { }
    }

    private void Report(int pct, string text) => Log($"[{pct,3}%] {text}");

    private void Log(string text)
    {
        if (IsDisposed) return;
        if (InvokeRequired) { BeginInvoke(new Action<string>(Log), text); return; }
        _log.AppendText($"[{DateTime.Now:HH:mm:ss}] {text}\r\n");
        _status.Text = text;
    }

    private void Warn(string msg) =>
        MessageBox.Show(this, msg, "QuickAI Setup", MessageBoxButtons.OK, MessageBoxIcon.Warning);
}