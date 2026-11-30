using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using System.Threading.Tasks; 
using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Net.WebSockets;
using Microsoft.Extensions.Configuration;
using Microsoft.Web.WebView2.Core;
using QuickAI.Services;
using WinForms = System.Windows.Forms;
using System.Threading;
using System.Security.Cryptography;
using System.Windows.Shell;
using System.Windows.Media.Effects;
using System.Net.Http;   
namespace QuickAI
{
    public partial class MainWindow : Window
    {
        // Shared onboarding content rendered in the embedded chat view.
        private const string WelcomeMarkdownText = @"# 🚀 Welcome to Quick AI v3.38.1!

It looks like you haven't configured any AI models yet. Don't worry, it only takes a minute to get started! ✨

### 🛠️ Quick Start Guide:
1. ⚙️ **Configure Models**: Click the **❓ Help** button in the top-right corner, then select **Config** to set up your model parameters (API Key, URL, etc.).
2. 🧠 **Unlock RAG, Agent & Web Search**: In the same **Help -> Config** menu, we highly recommend enabling the **RAG (Memory)**, **Agent**, and **Web Search** features for a smarter, real-time, and more powerful experience.
3. 🎭 **Meet Your Avatar**: Click the **👁 Toggle Response Panel** button to expand the AI response area. Then, click the **👁️ Avatar** button to summon your digital human! *(Pro tip: Click on the digital human for more interactive tips!)*
4. 🎉 **You're All Set!**: Once configured, enjoy the seamless AI experience. There are plenty of hidden features waiting for you to discover!

> 💡 **Need help?** Check the **Help** window for detailed documentation and troubleshooting tips.
> 🔄 **Want a fresh start?** Click **💾 Save** -> **New Session** to clear the current chat. For a complete factory reset (clears all models, RAG, and settings), click **❓ Help** -> **Reset**.";        
        // Configuration models used to build chat and realtime services.
        public class ModelConfig
        {
            public string DisplayName { get; set; } = "";
            public string ModelId { get; set; } = "";
            public string Provider { get; set; } = "Ollama";
            public string ApiUrl { get; set; } = "";
            public string BearerToken { get; set; } = "";
            public string Type { get; set; } = "mix"; 
            public RealtimeConfigModel? RealtimeConfig { get; set; }
            
            // 🌟 Core Addition: Extensible web search configuration
            public SearchConfigModel? SearchConfig { get; set; }
        }

        public class RealtimeConfigModel
        {
            public string Voice { get; set; } = "longanqian";
            public string InputAudioFormat { get; set; } = "pcm16";
            public string OutputAudioFormat { get; set; } = "pcm16";
            public string VadType { get; set; } = "server_vad";
            public double VadThreshold { get; set; } = 0.8;
            public int VadSilenceDurationMs { get; set; } = 2500;
            public string? TranscriptionModel { get; set; } 
        }

        // 🌟 New Model: Decoupled search configuration for horizontal scalability
        public class SearchConfigModel
        {
            public bool EnableSearch { get; set; } = false;
            public string SearchProvider { get; set; } = "DeepSeek"; // e.g., "DeepSeek", "Tavily", "Bing"
            public string SearchApiUrl { get; set; } = ""; 
            public string SearchApiKey { get; set; } = "";
        }
        // Runtime state for models, sessions, window modes, and media services.
        private Dictionary<string, (string ModelId, OllamaService Service, string ApiUrl, string BearerToken, string Provider, RealtimeConfigModel? RealtimeConfig, SearchConfigModel? SearchConfig)> _modelServices = new();
        private Dictionary<string, string> _modelTypes = new(); 
        private string _workDir;
        private List<ChatMessage> _messages = new();
        private string? _currentSessionFile = null;
        private bool _isStreaming = false;
        private WinForms.NotifyIcon? _notifyIcon;
        private WinForms.ContextMenuStrip? _trayMenu;
        private MiniIconAnimator? _miniAnimator;
        private bool _isForceClosing = false;
        private bool _isMiniMode = false;
        private double _savedLeft = 0, _savedTop = 0, _savedWidth = 0, _savedHeight = 0;
        private bool _hasBeenDragged = false;
        private double _miniLeft = 0, _miniTop = 0;
        private DispatcherTimer? _deactivateTimer;
        private string? _attachedImageBase64 = null;
        private CancellationTokenSource? _cts;
        private Brush? _miniSavedRootBackground;
        private Thickness _miniSavedRootBorderThickness;
        private const double MiniSize = 64;
        private System.Windows.Threading.DispatcherTimer? _miniAnimTimer;
        private bool _isAnimating;
        private bool _animatingToMini;
        private double _animFromL, _animFromT, _animFromW, _animFromH;
        private double _animToL,   _animToT,   _animToW,   _animToH;
        private DateTime _animStart;
        private const int MiniAnimMs = 180;
        private bool _isDetached = false;
        private Window? _detachedWindow = null;
        private bool _isWebViewDark = false;
        private ClientWebSocket? _realtimeWs;
        private string _currentVoiceUserText = "";
        private string _currentVoiceAiText = "";
        private bool _isUserStopping = false; 
        private enum MicState { Idle, Recording, Muted }
        private MicState _micState = MicState.Idle;
        private DispatcherTimer _clickTimer;
        private bool _isDoubleClickPending = false;
        private TtsService? _ttsService;
        private RagService? _ragService;
        private Microsoft.Extensions.Configuration.IConfiguration _appConfig;
        private DispatcherTimer _ttsClickTimer;
        private bool _ttsDoubleClickPending = false;
        private Services.Agent.SecurityManager _securityManager;
        private Services.Agent.InProcessMcpServer _mcpServer;
        private string _agentTargetPath = ""; 
        private readonly Dictionary<string, TaskCompletionSource<bool>> _pendingShellRequests = new();
        private string _currentSessionId = ""; // Unique identifier for the current session lifecycle

        // Initialize application configuration, services, and startup UI state.
        public MainWindow()
        {
            InitializeComponent();
            _miniAnimator = new MiniIconAnimator(
            glow:   MiniGlow,
            scale:  MiniScale,
            rotate: MiniRotate,
            canAnimate: () => _isMiniMode && !_isAnimating);
            
            _clickTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _clickTimer.Tick += (s, e) => {
                _clickTimer.Stop();
                if (!_isDoubleClickPending) {
                    HandleMicSingleClick();
                }
                _isDoubleClickPending = false;
            };
            var cfg = new ConfigurationBuilder().SetBasePath(AppContext.BaseDirectory)
                        .AddJsonFile("appsettings.json", optional: false, reloadOnChange: true).Build();
            var wd = cfg["App:WorkDir"] ?? "Chatlogs";
            _workDir = Path.IsPathRooted(wd) ? wd : Path.Combine(AppContext.BaseDirectory, wd);
            Directory.CreateDirectory(_workDir);
            var modelsConfig = new List<ModelConfig>();
            var modelsSection = cfg.GetSection("Models");
            foreach (var section in modelsSection.GetChildren())
            {
                var rtSection = section.GetSection("RealtimeConfig");
                var rtConfig = new RealtimeConfigModel
                {
                    Voice = rtSection["Voice"] ?? "longanqian",
                    InputAudioFormat = rtSection["InputAudioFormat"] ?? "pcm16",
                    OutputAudioFormat = rtSection["OutputAudioFormat"] ?? "pcm16",
                    VadType = rtSection["VadType"] ?? "server_vad",
                    VadThreshold = double.TryParse(rtSection["VadThreshold"], out var vt) ? vt : 0.8,
                    VadSilenceDurationMs = int.TryParse(rtSection["VadSilenceDurationMs"], out var vs) ? vs : 2500,
                    TranscriptionModel = rtSection["TranscriptionModel"] 
                };
                modelsConfig.Add(new ModelConfig
                {
                    DisplayName = section["DisplayName"] ?? "",
                    ModelId = section["ModelId"] ?? "",
                    Provider = section["Provider"] ?? "Ollama",
                    ApiUrl = section["ApiUrl"] ?? "",
                    BearerToken = section["BearerToken"] ?? "",
                    Type = section["Type"] ?? "mix",
                    RealtimeConfig = rtConfig
                });
            }
            foreach (var mc in modelsConfig)
            {
                if (string.IsNullOrEmpty(mc.DisplayName) || string.IsNullOrEmpty(mc.ModelId)) continue;

                string rawToken = mc.BearerToken;
                string decryptedToken = DecryptToken(rawToken);
                string finalToken = string.IsNullOrEmpty(decryptedToken) ? rawToken : decryptedToken;

                if (mc.SearchConfig != null)
                {
                    string rawSearchKey = mc.SearchConfig.SearchApiKey ?? "";
                    string decryptedSearchKey = DecryptToken(rawSearchKey);
                    mc.SearchConfig.SearchApiKey = string.IsNullOrEmpty(decryptedSearchKey) ? rawSearchKey : decryptedSearchKey;
                }

                var service = new OllamaService(mc.ApiUrl, finalToken, mc.Provider);
                
                _modelServices[mc.DisplayName] = (
                    ModelId: mc.ModelId, 
                    Service: service, 
                    ApiUrl: mc.ApiUrl, 
                    BearerToken: finalToken, 
                    Provider: mc.Provider, 
                    RealtimeConfig: mc.RealtimeConfig, 
                    SearchConfig: mc.SearchConfig
                );
                _modelTypes[mc.DisplayName] = mc.Type;
            }
            if (_modelServices.Count > 0)
            {
                ModelTriggerText.Text = _modelServices.Keys.First();
            }
            SendBtn.Click += SendBtn_Click;
            InputBox.KeyDown += InputBox_KeyDown;
            ToggleResponseBtn.Click += (s, e) => ToggleResponsePanel();
            ScreenshotBtn.Click += ScreenshotBtn_Click;
            SelectBtn.Click += SelectBtn_Click;
            HistoryBtn.Click += HistoryBtn_Click;
            SaveNewBtn.Click += SaveNewBtn_Click;
            HelpBtn.Click += (s, e) => ShowHelpMessage();
            DetachBtn.Click += DetachBtn_Click;
            MicBtn.PreviewMouseLeftButtonDown += MicBtn_PreviewMouseLeftButtonDown;
            VoiceModeToggleBtn.Click += (s, e) => ToggleDigitalHuman();
            VoiceModeToggleBtn.Content = "👁️ Avatar";
            VoiceModeToggleBtn.ToolTip = "Toggle Digital Human";
            ChatWebView.WebMessageReceived += ChatWebView_WebMessageReceived;
            InitializeTrayIcon();
            StopBtn.Click += StopBtn_Click;
            _deactivateTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            _deactivateTimer.Tick += DeactivateTimer_Tick;
            this.Deactivated += (s, e) => { if (!_isMiniMode && !_isForceClosing && IsVisible) { _deactivateTimer.Stop(); _deactivateTimer.Start(); } };
            this.Activated += (s, e) => _deactivateTimer.Stop();
            UpdateUIByModelType();
            _ttsService = new TtsService(cfg);
            _ttsService.StateChanged += TtsService_StateChanged;
            _ttsService.AudioReady += TtsService_AudioReady;
            _appConfig = cfg;
            _ragService = new RagService(cfg);
            _ttsClickTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _ttsClickTimer.Tick += (s, e) => {
                _ttsClickTimer.Stop();
                if (!_ttsDoubleClickPending) _ = HandleTtsSingleClickAsync();
                _ttsDoubleClickPending = false;
            };
            TtsBtn.PreviewMouseLeftButtonDown += TtsBtn_PreviewMouseLeftButtonDown;
            InitializeWebViewAsync();
            this.PreviewMouseDown += (s, e) =>
            {
                if (ModelPopup.IsOpen)
                {
                    var source = e.OriginalSource as System.Windows.DependencyObject;
                    bool isInside = false;
                    while (source != null)
                    {
                        if (source == ModelPopup.Child || source == ModelTrigger)
                        {
                            isInside = true;
                            break;
                        }
                        source = System.Windows.Media.VisualTreeHelper.GetParent(source);
                    }
                    if (!isInside)
                    {
                        ModelPopup.IsOpen = false;
                    }
                }
            };
            _securityManager = new Services.Agent.SecurityManager(cfg);
            _mcpServer = new Services.Agent.InProcessMcpServer(_securityManager, async (cmd) => await RequestShellConfirmationAsync(cmd));
        }
        // Embedded WebView initialization and host-to-page setup.
        private async void InitializeWebViewAsync()
        {
            try
            {
                string cacheDir = Path.Combine(AppContext.BaseDirectory, "WebView2Cache");
                var env = await CoreWebView2Environment.CreateAsync(null, cacheDir);
                await ChatWebView.EnsureCoreWebView2Async(env);
                ChatWebView.CoreWebView2.SetVirtualHostNameToFolderMapping(
                    "app.local", 
                    AppContext.BaseDirectory, 
                    CoreWebView2HostResourceAccessKind.Allow
                );
                ChatWebView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
                ChatWebView.CoreWebView2.NewWindowRequested += (sender, args) =>
                {
                    args.Handled = true; 
                    OpenUrlInDefaultBrowser(args.Uri);
                };
                ChatWebView.CoreWebView2.NavigationStarting += (sender, args) =>
                {
                    if ((args.Uri.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || 
                         args.Uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) &&
                        !args.Uri.Contains("app.local"))
                    {
                        args.Cancel = true; 
                        OpenUrlInDefaultBrowser(args.Uri);
                    }
                };
                ChatWebView.Source = new Uri("https://app.local/index.html");
                ChatWebView.CoreWebView2.NavigationCompleted += async (s, args) => 
                {
                    ApplyWebViewTheme(); 
                    if (_modelServices.Count == 0)
                    {
                        try
                        {
                            string safeMarkdown = JsonSerializer.Serialize(WelcomeMarkdownText)!.Replace("<", "\\u003c").Replace(">", "\\u003e");
                            await ChatWebView.CoreWebView2.ExecuteScriptAsync($"renderWelcomeGuidance({safeMarkdown})");
                        }
                        catch (Exception ex)
                        {
                            Console.WriteLine($"[Welcome Guidance] Failed to render: {ex.Message}");
                        }
                    }
                };
            }
            catch (Exception ex)
            {
                CustomMessageBox.Show(this, $"WebView2 initialization failed:\n{ex.Message}", "Error", MessageBoxType.Error);
            }
        }
        private void OpenUrlInDefaultBrowser(string url)
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = url,
                    UseShellExecute = true 
                });
            }
            catch {  }
        }
        // Window chrome, tray integration, and compact-mode lifecycle.
        private void FakeTitleBar_MouseLeftButtonDown(object s, MouseButtonEventArgs e) { if (e.ClickCount == 1) DragMove(); }
        private void CustomCloseBtn_Click(object s, RoutedEventArgs e)
        {
            Hide();
            if (_notifyIcon != null) { _notifyIcon.Visible = true; _notifyIcon.ShowBalloonTip(2000, "Quick AI", "Minimized to tray. Double-click to restore.", WinForms.ToolTipIcon.Info); }
        }
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        private void DeactivateTimer_Tick(object? s, EventArgs e)
        {
            _deactivateTimer!.Stop();
            if (_isMiniMode || _isForceClosing || !IsVisible || IsActive) return;
            if (ResponseBorder.Visibility == Visibility.Visible) return;
            foreach (Window w in Application.Current.Windows) if (w != this && w.IsVisible && w.Owner == this) return;
            var fg = GetForegroundWindow();
            if (fg != IntPtr.Zero) { GetWindowThreadProcessId(fg, out uint p); if (p == (uint)System.Diagnostics.Process.GetCurrentProcess().Id) return; }
            EnterMiniMode();
        }
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter,
            int X, int Y, int cx, int cy, uint uFlags);
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_SHOWWINDOW = 0x0040;
        private void SetWindowRect(double left, double top, double width, double height)
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;

            var source = PresentationSource.FromVisual(this);
            double dpiX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            double dpiY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

            int physW = (int)Math.Round(width  * dpiX);
            int physH = (int)Math.Round(height * dpiY);
            int physRight  = (int)Math.Round((left + width)  * dpiX);
            int physBottom = (int)Math.Round((top  + height) * dpiY);
            int physL = physRight  - physW;
            int physT = physBottom - physH;

            SetWindowPos(hwnd, IntPtr.Zero, physL, physT, physW, physH,
                SWP_NOZORDER | SWP_NOACTIVATE | SWP_SHOWWINDOW);
        }
        private static double EaseOutCubic(double t) => 1 - Math.Pow(1 - t, 3);
        private void StartMiniAnimation(bool toMini)
        {
            _animFromL = Left;
            _animFromT = Top;
            _animFromW = Width;
            _animFromH = Height;

            var source = PresentationSource.FromVisual(this);
            double dpiX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            double dpiY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

            if (toMini)
            {
                _animToW = MiniSize;
                _animToH = MiniSize;

                double targetRight = _savedLeft + _savedWidth;
                _animToL = (Math.Round(targetRight * dpiX) - Math.Round(MiniSize * dpiX)) / dpiX;
                _animToT = _savedTop;
            }
            else
            {
                _animToW = _savedWidth;
                _animToH = _savedHeight;

                if (_hasBeenDragged)
                {
                    _animToL = _miniLeft + MiniSize - _savedWidth;
                    _animToT = _miniTop;
                }
                else
                {
                    _animToL = _savedLeft;
                    _animToT = _savedTop;
                }

                int physX = (int)Math.Round(_miniLeft * dpiX);
                int physY = (int)Math.Round(_miniTop  * dpiY);
                var screen = System.Windows.Forms.Screen.FromPoint(
                    new System.Drawing.Point(physX, physY));
                var waPhys = screen.WorkingArea;

                double waLeft   = waPhys.Left   / dpiX;
                double waTop    = waPhys.Top    / dpiY;
                double waRight  = waPhys.Right  / dpiX;
                double waBottom = waPhys.Bottom / dpiY;

                if (_animToL < waLeft) _animToL = waLeft;
                if (_animToT < waTop)  _animToT = waTop;
                if (_animToL + _savedWidth  > waRight)  _animToL = waRight  - _savedWidth;
                if (_animToT + _savedHeight > waBottom) _animToT = waBottom - _savedHeight;
            }
            _animatingToMini = toMini;
            _animStart = DateTime.UtcNow;
            _isAnimating = true;

            _miniAnimTimer ??= new System.Windows.Threading.DispatcherTimer(
                System.Windows.Threading.DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromMilliseconds(15)
            };
            _miniAnimTimer.Stop();
            _miniAnimTimer.Tick -= MiniAnimTimer_Tick;
            _miniAnimTimer.Tick += MiniAnimTimer_Tick;
            _miniAnimTimer.Start();
        }
        private void MiniAnimTimer_Tick(object? s, EventArgs e)
        {
            if (!_isAnimating)
                {
                    _miniAnimTimer?.Stop();
                    return;
                }
            double elapsed = (DateTime.UtcNow - _animStart).TotalMilliseconds;
            double t = Math.Min(1.0, elapsed / MiniAnimMs);
            double k = EaseOutCubic(t);

            double l  = _animFromL + (_animToL - _animFromL) * k;
            double tp = _animFromT + (_animToT - _animFromT) * k;
            double w  = _animFromW + (_animToW - _animFromW) * k;
            double h  = _animFromH + (_animToH - _animFromH) * k;

            SetWindowRect(l, tp, w, h);

            if (t >= 1.0)
            {
                _miniAnimTimer!.Stop();
                _isAnimating = false;
                OnMiniAnimationCompleted();
            }
        }
        private void OnMiniAnimationCompleted()
        {
            if (_animatingToMini)
            {
                RootBorder.Background = Brushes.Transparent;
                RootBorder.BorderThickness = new Thickness(0);
                MiniIconGrid.BeginAnimation(UIElement.OpacityProperty, null);
                MiniIconGrid.Opacity = 1;
                _miniLeft = Left;
                _miniTop  = Top;
                _hasBeenDragged = false;
                if (MiniIconGrid.IsMouseOver)
                    _miniAnimator?.StartSpin();
                else
                    _miniAnimator?.Start();
            }
            else
            {
                RootBorder.Background = _miniSavedRootBackground;
                RootBorder.BorderThickness = _miniSavedRootBorderThickness;
                _miniAnimator?.Stop();
                _deactivateTimer?.Stop();
                Activate();
            }
        }
        private void EnterMiniMode()
        {
            if (_isMiniMode || _isAnimating) return;
            _miniAnimator?.Stop();
            _isMiniMode = true;
            ModelPopup.IsOpen = false;
            _savedLeft   = Left;
            _savedTop    = Top;
            _savedWidth  = Width;
            _savedHeight = Height;
            _miniSavedRootBackground      = RootBorder.Background;
            _miniSavedRootBorderThickness = RootBorder.BorderThickness;
            RootBorder.Background      = Brushes.Transparent;
            RootBorder.BorderThickness = new Thickness(0);
            var fold = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(160))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
            };
            var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(160));
            fade.Completed += (_, __) =>
            {
                if (_isMiniMode) { FakeTitleBar.Visibility = Visibility.Collapsed; MainContentGrid.Visibility = Visibility.Collapsed; }
            };
            ContentFoldScale.BeginAnimation(ScaleTransform.ScaleYProperty, fold);
            MainContentGrid.BeginAnimation(UIElement.OpacityProperty, fade);
            FakeTitleBar.BeginAnimation(UIElement.OpacityProperty, fade);
            var titleFold = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(160))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
            };
            TitleFoldScale.BeginAnimation(ScaleTransform.ScaleYProperty, titleFold);
            MiniIconGrid.Visibility = Visibility.Visible;
            MiniIconGrid.BeginAnimation(UIElement.OpacityProperty, null);
            MiniIconGrid.Opacity = 0;
            ApplyTopmostState();
            var fadeIn = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160))
            {
                BeginTime = TimeSpan.FromMilliseconds(80),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            MiniIconGrid.BeginAnimation(UIElement.OpacityProperty, fadeIn);
            StartMiniAnimation(toMini: true);
        }
        private void ExitMiniMode()
        {
            if (!_isMiniMode) return;
                if (_isAnimating)
                {
                    if (_animatingToMini)
                    {
                        _miniAnimTimer?.Stop();
                        _isAnimating = false;
                        _hasBeenDragged = false;
                    }
                    else
                    {
                        return;
                    }
                }
            _isMiniMode = false;
            _miniAnimator?.Stop();
            MiniIconGrid.BeginAnimation(UIElement.OpacityProperty, null);
            MiniIconGrid.Opacity = 1;
            ApplyTopmostState();
            FakeTitleBar.BeginAnimation(UIElement.OpacityProperty, null);
            MainContentGrid.BeginAnimation(UIElement.OpacityProperty, null);
            FakeTitleBar.Opacity    = 1;
            MainContentGrid.Opacity = 1;
            FakeTitleBar.Visibility    = Visibility.Visible;
            MainContentGrid.Visibility = Visibility.Visible;
            MainContentGrid.Margin     = new Thickness(0, 28, 0, 0);
            MiniIconGrid.Visibility    = Visibility.Collapsed;
            ContentFoldScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            ContentFoldScale.ScaleY = 1;
            TitleFoldScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            TitleFoldScale.ScaleY = 1;
            StartMiniAnimation(toMini: false);
        }
        private Point _miniDragStartScreen;
        private Point _miniDragStartWindowPos;
        private bool  _miniIsDragging;
        private void MiniIcon_MouseLeftButtonDown(object s, MouseButtonEventArgs e)
        {
            _miniIsDragging         = false;
            if (_isAnimating) return;
            _miniDragStartScreen    = this.PointToScreen(e.GetPosition(this));
            _miniDragStartWindowPos = new Point(Left, Top);
            MiniIconGrid.CaptureMouse();
            e.Handled = true;
        }
        private void MiniIconGrid_MouseMove(object s, MouseEventArgs e)
        {
            if (_isAnimating) return;
            if (!MiniIconGrid.IsMouseCaptured) return;
            if (e.LeftButton != MouseButtonState.Pressed) return;
            var screen = this.PointToScreen(e.GetPosition(this));
            var source = PresentationSource.FromVisual(this);
            var m = source?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
            var dx = (screen.X - _miniDragStartScreen.X) * m.M11;
            var dy = (screen.Y - _miniDragStartScreen.Y) * m.M22;
            if (!_miniIsDragging && (Math.Abs(dx) > 3 || Math.Abs(dy) > 3))
                _miniIsDragging = true;

            if (_miniIsDragging)
            {
                Left = _miniDragStartWindowPos.X + dx;
                Top  = _miniDragStartWindowPos.Y + dy;
            }
        }
        private void MiniIconGrid_MouseLeftButtonUp(object s, MouseButtonEventArgs e)
        {
            if (MiniIconGrid.IsMouseCaptured) MiniIconGrid.ReleaseMouseCapture();

            if (!_miniIsDragging)
            {
                ExitMiniMode();
            }
            else
            {
                _hasBeenDragged = true;
                _miniLeft = Left;
                _miniTop  = Top;
            }
            _miniIsDragging = false;
            e.Handled = true;
        }
        private void MiniIconGrid_MouseEnter(object s, MouseEventArgs e)
        {
            _miniAnimator?.StartSpin();
        }
        private void MiniIconGrid_MouseLeave(object s, MouseEventArgs e)
        {
         _miniAnimator?.StopSpin();
        }
        private void MiniIconGrid_MouseRightButtonUp(object s, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (_trayMenu == null) return;
            if (MiniIconGrid.IsMouseCaptured) MiniIconGrid.ReleaseMouseCapture();
            _miniIsDragging = false;
            var pt = System.Windows.Forms.Cursor.Position;
            _trayMenu.Show(pt);
        }
        private void InitializeTrayIcon()
        {
            _notifyIcon = new WinForms.NotifyIcon { Visible = false, Text = "Quick AI" };
            try
            {
                var si = Application.GetResourceStream(new Uri("pack://application:,,,/icon.ico"));
                if (si?.Stream != null) _notifyIcon.Icon = new System.Drawing.Icon(si.Stream);
                else { var p = Path.Combine(AppContext.BaseDirectory, "icon.ico"); if (File.Exists(p)) _notifyIcon.Icon = new System.Drawing.Icon(p); }
            }
            catch { }
            _notifyIcon.DoubleClick += (s, e) => RestoreWindow();
            var menu = QuickAIMenuFactory.Create(
                onShow: () => RestoreWindow(),
                onHelp: () => ShowHelpMessage(),
                onExit: () => { _isForceClosing = true; Close(); });
            _trayMenu = menu;
            _notifyIcon.ContextMenuStrip = menu;
        }
        private void ShowHelpMessage()
        {
            var helpWin = new HelpWindow { Owner = this };
            helpWin.HelpText.Text = "Quick AI - Help & Tips\n\n" +
                "1. Working Directory: \n   Configured via the \"WorkDir\" field in appsettings.json. Supports relative paths (e.g., \"Chatlogs\") or absolute paths using forward slashes.\n\n" +
                "2. Switching Providers: \n   Change the \"Provider\" value in appsettings.json to \"Ollama\" (local), \"DashScope\" (Alibaba), or \"Volcengine\". Update \"ApiUrl\" and \"BearerToken\" accordingly, then restart.\n\n" +
                "3. Auto-Minimize Strategy: \n   The window shrinks to a floating icon ONLY when the AI response area is collapsed AND the window loses focus.\n\n" +
                "4. Avatar Keyboard Shortcuts: \n   Press Shift + Hands & Legs to move | Left Click to Drag | Right Click to Rotate | Ctrl + Scroll to Zoom\n\n" +
                "5. Single Instance Only: \n   Multiple instances are prohibited. Attempting to launch while running will trigger a warning. Check the system tray to restore the window.\n\n"+
                "6. Useful Tips: \n   ♈♉♊♋♌♍♎♏♐♒♓⛎⚕️♻️⚜️❌️✔️\n   Use these symbols in your AI model names.\n\n" +
                "7. Resetting the App: \n   To reset all configurations, click Help -> Reset. This will clear all models, RAG, and settings.\n\n" +
                "8. RAG (Memory) & Agent Features: \n   Enable these in Help -> Config for enhanced AI capabilities.\n\n" +
                "9. Web Search Integration: \n   Configure in Help -> Config to allow the AI to perform real-time web searches.\n\n" +
                "10. Feedback & Support: \n   For issues or suggestions, please contact us at support@quickai.com." +
                 "\n\nThank you for using Quick AI! Dev.Suan v3.38.1";
                if (helpWin.ShowDialog() == true)
                {
                    ReloadConfiguration();
                }
        }
        private void RestoreWindow() { if (_isMiniMode) ExitMiniMode(); Show(); WindowState = WindowState.Normal; Activate(); }
        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            if (_isForceClosing) { _notifyIcon?.Dispose(); base.OnClosing(e); return; }
            e.Cancel = true; Hide();
            if (_notifyIcon != null) { _notifyIcon.Visible = true; _notifyIcon.ShowBalloonTip(2000, "Quick AI", "Minimized to tray. Double-click to restore.", WinForms.ToolTipIcon.Info); }
        }
        private void ToggleResponsePanel()
        {
            if (ResponseBorder.Visibility == Visibility.Visible) { ResponseBorder.Visibility = Visibility.Collapsed; Height = 110; ToggleResponseBtn.Content = "👁"; }
            else { ResponseBorder.Visibility = Visibility.Visible; Height = 380; ToggleResponseBtn.Content = "🙈"; }
            ApplyTopmostState();
        }
        private void ApplyTopmostState()
        {
            if (_isMiniMode)
            {
                this.Topmost = true; 
            }
            else if (!_isDetached && ResponseBorder.Visibility == Visibility.Visible)
            {
                this.Topmost = true; 
            }
            else
            {
                this.Topmost = false; 
            }
        }
        // Model capability checks and model-picker UI.
        private bool CheckModelPermission(string buttonName)
        {
            var selectedDisplayName = ModelTriggerText.Text;
            var currentType = _modelTypes.TryGetValue(selectedDisplayName, out var t) ? t : "mix";
            bool isAudio = currentType == "audio";
            bool hasVision = currentType == "vl" || currentType == "mix";
            bool isAgentCapable = currentType == "mix"; 
            if (buttonName == "Screenshot" && !hasVision) return false;
            if (buttonName == "Select" && !isAgentCapable) return false; 
            if (buttonName == "Mic" && !isAudio) return false;
            return true;
        }
        private void UpdateUIByModelType()
        {
            // 🌟 Null-safety fix: Ensure selectedDisplayName is never null
            var selectedDisplayName = ModelTriggerText.Text ?? "Select Model";
            
            // 🌟 Null-safety fix: Ensure currentType is explicitly non-nullable
            var currentType = (_modelTypes.TryGetValue(selectedDisplayName, out var t) ? t : null) ?? "mix";
            
            if (_modelServices.TryGetValue(selectedDisplayName, out var modelInfo))
            {
                // 🌟 Null-safety fix: Extract to local variable to help compiler track null state
                var searchConfig = modelInfo.SearchConfig;
                
                bool isSearchEnabled = searchConfig != null && 
                                       searchConfig.EnableSearch && 
                                       !string.IsNullOrWhiteSpace(searchConfig.SearchApiKey);
                
                string searchStatus = (isSearchEnabled && searchConfig != null) 
                    ? $"Enabled ({searchConfig.SearchProvider ?? "Unknown"})" 
                    : "Disabled (Configure in Help -> Config)";
                
                ModelTrigger.ToolTip = $"Model: {modelInfo.ModelId}\nProvider: {modelInfo.Provider}\nType: {currentType.ToUpper()}\nWeb Search: {searchStatus}";

                // 🌟 Core Addition: Dynamically update the Agent's available tools based on the current model's search config
                _mcpServer?.UpdateSearchConfig(searchConfig);
            }

            bool isAudioCapable = currentType == "audio" || currentType == "agi";
            bool hasVision = currentType == "vl" || currentType == "mix" || currentType == "agi";
            bool isAudioOnly = currentType == "audio"; 
            bool isAgentCapable = currentType == "mix"; 

            if (!isAudioCapable && _micState != MicState.Idle)
            {
                ForceStopVoiceChat();
            }

            if (hasVision)
            {
                ScreenshotBtn.IsEnabled = true;
                ToolTipService.SetShowOnDisabled(ScreenshotBtn, false);
                ScreenshotBtn.ToolTip = "Screenshot";
            }
            else
            {
                ScreenshotBtn.IsEnabled = false;
                ToolTipService.SetShowOnDisabled(ScreenshotBtn, true);
                ScreenshotBtn.ToolTip = "Current model does not support screenshots";
            }

            if (isAudioCapable)
            {
                MicBtn.IsEnabled = true;
                ToolTipService.SetShowOnDisabled(MicBtn, false);
                switch (_micState)
                {
                    case MicState.Recording:
                        MicBtn.ToolTip = "Click to mute (block noise), Double-click to stop";
                        break;
                    case MicState.Muted:
                        MicBtn.ToolTip = "Click to unmute, Double-click to stop";
                        break;
                    case MicState.Idle:
                    default:
                        MicBtn.ToolTip = "Click to start voice chat";
                        break;
                }
            }
            else
            {
                MicBtn.IsEnabled = false;
                ToolTipService.SetShowOnDisabled(MicBtn, true);
                MicBtn.ToolTip = "Current model does not support voice chat";
            }

            if (isAgentCapable)
            {
                SelectBtn.IsEnabled = true;
                ToolTipService.SetShowOnDisabled(SelectBtn, false);
                if (!string.IsNullOrEmpty(_agentTargetPath))
                {
                    SelectBtn.Content = "❌";
                    SelectBtn.ToolTip = "Clear Agent Target and resume normal chat";
                    SelectBtn.Background = new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44)); 
                }
                else
                {
                    SelectBtn.Content = "📂";
                    SelectBtn.ToolTip = "Select Target for AI Agent";
                    SelectBtn.Background = new SolidColorBrush(Color.FromRgb(0x06, 0xB6, 0xD4)); 
                }
            }
            else
            {
                SelectBtn.IsEnabled = false;
                ToolTipService.SetShowOnDisabled(SelectBtn, true);
                SelectBtn.ToolTip = "Agent features require a 'mix' model";
                SelectBtn.Content = "📂"; 
                if (!string.IsNullOrEmpty(_agentTargetPath))
                {
                    ClearAgentTarget();
                }
            }

            if (_micState == MicState.Idle)
            {
                InputBox.IsReadOnly = isAudioOnly; 
                if (!isAudioOnly)
                {
                    InputBox.Background = Brushes.White;
                    InputBox.Foreground = Brushes.Black;
                    InputBox.FontStyle = FontStyles.Normal;
                }
            }
            SendBtn.IsEnabled = true; 
        }
        private const double RadiusX = 120; 
        private const double RadiusY = 90;  
        private int _radialStartIndex = 0;
        private bool _isUpdating = false; 
        private void ModelTrigger_Click(object sender, MouseButtonEventArgs e)
        {
            if (_modelServices.Count == 0) return;
            var currentModelName = ModelTriggerText.Text;
            if (_modelServices.TryGetValue(currentModelName, out var modelInfo))
            {
                var currentType = _modelTypes.TryGetValue(currentModelName, out var t) ? t : "mix";
                ModelTrigger.ToolTip = $"Model: {modelInfo.ModelId}\nProvider: {modelInfo.Provider}\nType: {currentType.ToUpper()}";
            }
            ModelPopup.IsOpen = !ModelPopup.IsOpen;
            if (ModelPopup.IsOpen)
            {
                _radialStartIndex = 0;
                RenderRadialMenuItems();
            }
        }
        private void RenderRadialMenuItems()
        {
            ModelItemsContainer.Children.Clear();
            var models = _modelServices.Keys.ToList();
            int totalModels = models.Count;
            double[] customAngles = { 0, 33, 90, 147, 180, 213, 270, 327 }; 
            var pastelColors = new[]
            {
                (bg: "#DBEAFE", hover: "#BFDBFE", border: "#93C5FD"),
                (bg: "#E0E7FF", hover: "#C7D2FE", border: "#A5B4FC"),
                (bg: "#F3E8FF", hover: "#E9D5FF", border: "#D8B4FE"),
                (bg: "#FCE7F3", hover: "#FBCFE8", border: "#F9A8D4"),
                (bg: "#FFE4E6", hover: "#FECDD3", border: "#FDA4AF"),
                (bg: "#FFEDD5", hover: "#FED7AA", border: "#FDBA74"),
                (bg: "#FEF3C7", hover: "#FDE68A", border: "#FCD34D"),
                (bg: "#D1FAE5", hover: "#A7F3D0", border: "#6EE7B7")
            };
            for (int i = 0; i < 8; i++)
            {
                int modelIndex = (_radialStartIndex + i) % totalModels;
                string modelName = models[modelIndex];
                double angleDeg = customAngles[i];
                double angleRad = angleDeg * (Math.PI / 180.0);
                double x = 180 + 117 * Math.Cos(angleRad) - 55; 
                double y = 100 + 81 * Math.Sin(angleRad) - 12; 
                var colors = pastelColors[(_radialStartIndex + i) % 8];
                var border = new Border
                {
                    Width = 110, 
                    Height = 24, 
                    Background = (SolidColorBrush)new BrushConverter().ConvertFromString(colors.bg)!,
                    BorderBrush = (SolidColorBrush)new BrushConverter().ConvertFromString(colors.border)!,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Cursor = Cursors.Hand
                };
                border.MouseEnter += (s, e) => border.Background = (SolidColorBrush)new BrushConverter().ConvertFromString(colors.hover)!;
                border.MouseLeave += (s, e) => border.Background = (SolidColorBrush)new BrushConverter().ConvertFromString(colors.bg)!;
                border.MouseLeftButtonDown += (s, e) =>
                {
                    ModelTriggerText.Text = modelName;
                    ModelPopup.IsOpen = false;
                    UpdateUIByModelType();
                };
                border.PreviewMouseWheel += Border_PreviewMouseWheel;
                string icon = "🤖"; 
                string text = modelName;
                if (!string.IsNullOrEmpty(modelName))
                {
                    if (char.IsSurrogatePair(modelName, 0))
                    {
                        icon = modelName.Substring(0, 2);
                        text = modelName.Substring(2).TrimStart();
                    }
                    else if (char.GetUnicodeCategory(modelName[0]) == System.Globalization.UnicodeCategory.OtherSymbol || 
                             char.GetUnicodeCategory(modelName[0]) == System.Globalization.UnicodeCategory.ModifierSymbol)
                    {
                        icon = modelName.Substring(0, 1);
                        text = modelName.Substring(1).TrimStart();
                    }
                }
                var contentPanel = new StackPanel 
                { 
                    Orientation = Orientation.Horizontal, 
                    HorizontalAlignment = HorizontalAlignment.Center, 
                    VerticalAlignment = VerticalAlignment.Center 
                };
                var iconText = new TextBlock
                {
                    Text = icon,
                    FontSize = 12,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 4, 0)
                };
                var nameText = new TextBlock
                {
                    Text = string.IsNullOrEmpty(text) ? modelName : text, 
                    FontSize = 11,
                    FontWeight = FontWeights.Normal,
                    Foreground = new SolidColorBrush(Color.FromRgb(55, 65, 81)),
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = 86 
                };
                contentPanel.Children.Add(iconText);
                contentPanel.Children.Add(nameText);
                border.Child = contentPanel;
                Canvas.SetLeft(border, x);
                Canvas.SetTop(border, y);
                ModelItemsContainer.Children.Add(border);
            }
        }
        private void ClosePopup_Click(object sender, MouseButtonEventArgs e)
        {
            ModelPopup.IsOpen = false;
            e.Handled = true;
        }
        private void Border_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (_isUpdating || _modelServices.Count <= 1) return; 
            e.Handled = true;
            _isUpdating = true;
            int totalModels = _modelServices.Keys.Count;
            int direction = e.Delta > 0 ? -1 : 1;
            _radialStartIndex = (_radialStartIndex + direction + totalModels) % totalModels;
            RenderRadialMenuItems();
            Task.Delay(50).ContinueWith(_ => 
            {
                _isUpdating = false;
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }
        // Chat input, request execution, and response streaming.
        private async void SendBtn_Click(object s, RoutedEventArgs e)
        {
            if (InputBox.IsReadOnly) return; 
            
            var q = InputBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(q) || _isStreaming) return;
            
            if (q.StartsWith("/"))
            {
                InputBox.Text = "";
                StatusText.Text = $"Command: {q}";
                if (ChatWebView.CoreWebView2 != null)
                {
                    string safeCmd = JsonSerializer.Serialize(q)!;
                    await ChatWebView.CoreWebView2.ExecuteScriptAsync($"executeVRMCommand({safeCmd})");
                }
                return;
            }
            
            if (ChatWebView.CoreWebView2 == null)
            {
                int retry = 0;
                while (ChatWebView.CoreWebView2 == null && retry < 50)
                {
                    await Task.Delay(100);
                    retry++;
                }
                if (ChatWebView.CoreWebView2 == null)
                {
                    StatusText.Text = "Error: WebView2 not ready";
                    return;
                }
            }
            
            CharCountText.Visibility = Visibility.Visible;
            _isStreaming = true; 
            SendBtn.Visibility = Visibility.Collapsed; 
            StopBtn.Visibility = Visibility.Visible;   
            StatusText.Text = "Thinking...";
            _cts = new CancellationTokenSource(); 
            
            string displayQ = q;
            if (!string.IsNullOrEmpty(_attachedImageBase64))
            {
                displayQ = $"[📷 Image Attached]\n\n{q}";
            }
            
            _messages.Add(new ChatMessage { role = "user", content = displayQ });
            InputBox.Text = "";
            if (!_isDetached && ResponseBorder.Visibility != Visibility.Visible) ToggleResponsePanel();
            await ChatWebView.CoreWebView2.ExecuteScriptAsync($"addUserMessage({JsonSerializer.Serialize(displayQ)})");
            
            var selectedDisplayName = ModelTriggerText.Text;
            if (!_modelServices.TryGetValue(selectedDisplayName, out var modelInfo)) 
            {
                StatusText.Text = "Error: Model config not found";
                _isStreaming = false; 
                SendBtn.Visibility = Visibility.Visible; 
                StopBtn.Visibility = Visibility.Collapsed;
                return;
            }
            
            var actualModelId = modelInfo.ModelId;      
            var currentService = modelInfo.Service;
            
            string ragContext = "";
            bool isRagEnabled = bool.TryParse(_appConfig["App:Rag:Enabled"], out var enabled) && enabled;
            List<(string content, string fileName, DateTime lastWrite)> ragReferences = new();
            
            string lowerQ = q.Trim().ToLower();
            bool isSimpleGreeting = System.Text.RegularExpressions.Regex.IsMatch(lowerQ, @"^(hi|hello|hey|yo|sup)\s*\.?$");
            bool isMetadataQuery = lowerQ.Contains("多少") || lowerQ.Contains("几个") || lowerQ.Contains("列表") || lowerQ.Contains("list") || lowerQ.Contains("how many") || lowerQ.Contains("count");
            
            Console.WriteLine($"[RAG Debug] Query: \"{q}\" | Length: {q.Trim().Length} | Enabled: {isRagEnabled} | isSimpleGreeting: {isSimpleGreeting}");
            
            if (isRagEnabled && _ragService != null && !isSimpleGreeting && !isMetadataQuery && q.Trim().Length > 10)
            {
                try
                {
                    var relevantChunks = await _ragService.SearchWithMetadataAsync(q);
                    Console.WriteLine($"[RAG Debug] Found {relevantChunks.Count} chunks");
                    if (relevantChunks.Count > 0)
                    {
                        int maxRagChars = 1500;
                        int currentRagChars = 0;
                        var sb = new StringBuilder("\n\n--- Relevant History Reference ---\n");
                        foreach (var chunk in relevantChunks)
                        {
                            if (currentRagChars >= maxRagChars) 
                            {
                                Console.WriteLine("[RAG Debug] RAG context limit reached, truncating.");
                                break; 
                            }
                            string safeChunk = chunk.content.Length > 300 ? chunk.content.Substring(0, 300) + "..." : chunk.content;
                            sb.AppendLine($"[Reference: {chunk.fileName}]\n{safeChunk}\n");
                            currentRagChars += safeChunk.Length;
                            string summary = safeChunk.Length > 200 ? safeChunk.Substring(0, 200) + "..." : safeChunk;
                            ragReferences.Add((summary, chunk.fileName, chunk.lastWrite));
                        }
                        ragContext = sb.ToString();
                    }
                }
                catch (Exception ex) { Console.WriteLine($"[RAG] Search failed: {ex.Message}"); }
            }
            
            var apiMessages = new List<ChatMessage>();
            
            // 🌟 Core Fix: Enforce convergence and prevent endless tool looping
            apiMessages.Add(new ChatMessage { 
                role = "system", 
                content = "CRITICAL RULES FOR AGENT:\n" +
                          "1. EFFICIENCY: When asked for news or real-time info, use 'web_search' with a SINGLE, broad, aggregated query (e.g., 'today's top 10 news in [City]').\n" +
                          "2. STOP CONDITION: You are STRICTLY FORBIDDEN from calling 'web_search' more than 2 times. After gathering sufficient data, you MUST stop calling tools and immediately generate the final summarized response.\n" +
                          "3. DATE VALIDATION: Strictly verify the date of search results. Discard any news that is not from today. Do not hallucinate or present old news as current.\n" +
                          "4. NO SCRAPING: NEVER use 'execute_powershell' for web scraping or fetching web pages."
            });

            if (!string.IsNullOrEmpty(_agentTargetPath))
            {
                apiMessages.Add(new ChatMessage { 
                    role = "system", 
                    content = $"[Agent Context] Target file: {_agentTargetPath}. CRITICAL RULE: If you need to modify this file, follow these steps:\n" +
                             "1. Call 'read_file' with 'full_content': true to get the complete content.\n" +
                             "2. Modify the content as requested.\n" +
                             "3. Call 'write_file' to save the changes.\n" +
                             "4. Call 'open_file' to let the user open the modified file.\n" +
                             "DO NOT just output the file path or pretend to read it in plain text. You MUST use the tools." 
                });
            }
            if (!string.IsNullOrEmpty(ragContext))
            {
                apiMessages.Add(new ChatMessage { role = "system", content = ragContext });
            }
            
            // Context window protection mechanism to prevent token explosion
            const int MAX_CONTEXT_ROUNDS = 3; 
            const int MAX_TOTAL_CHARS = 8000; 
            
            int historyCount = Math.Max(0, _messages.Count - 1);
            var historyMessages = _messages.TakeLast(Math.Min(historyCount, MAX_CONTEXT_ROUNDS * 2)).ToList();
            int currentHistoryChars = 0;
            var safeHistoryMessages = new List<ChatMessage>();
            
            for (int i = historyMessages.Count - 1; i >= 0; i--)
            {
                var msg = historyMessages[i];
                string contentToAppend = msg.content?.ToString() ?? "";
                if (contentToAppend.Length > 2000)
                {
                    contentToAppend = contentToAppend.Substring(0, 1000) + "\n\n... [Content truncated to save tokens] ...\n\n" + contentToAppend.Substring(contentToAppend.Length - 1000);
                }
                if (currentHistoryChars + contentToAppend.Length > MAX_TOTAL_CHARS)
                {
                    Console.WriteLine($"[Context] History limit reached ({MAX_TOTAL_CHARS} chars). Truncating older messages.");
                    break; 
                }
                safeHistoryMessages.Insert(0, new ChatMessage { role = msg.role, content = contentToAppend });
                currentHistoryChars += contentToAppend.Length;
            }
            apiMessages.AddRange(safeHistoryMessages);
            
            if (!string.IsNullOrEmpty(_attachedImageBase64))
            {
                apiMessages.Add(new ChatMessage 
                { 
                    role = "user", 
                    content = new object[]
                    {
                        new { type = "text", text = q },
                        new { type = "image_url", image_url = new { url = _attachedImageBase64 } }
                    }
                });
                _attachedImageBase64 = null; 
                UpdateScreenshotButtonState(); 
            }
            else
            {
                apiMessages.Add(new ChatMessage { role = "user", content = displayQ });
            }
            
            // Token accounting now comes from the provider; see StreamCompletionIntoUiAsync.
            BeginTurnTracking();
            int turnIndex = _messages.Count(m => m.role == "assistant") + 1;
            var toolDurations = new Dictionary<string, long>();
            
            // Run tool-enabled turns, falling back to plain chat when tools are unsupported.
            try
            {
                // Create the answer bubble before the request so the caret is visible immediately.
                await ExecJsAsync("startAiMessage()");
                int toolCallCount = 0;
                const int MAX_TOOL_CALLS = 5;
                string finalAnswer = "";
                bool toolsSupported = true; 
                
                while (toolCallCount < MAX_TOOL_CALLS)
                {
                    StatusText.Text = toolCallCount > 0 ? $"Agent Thinking... (Tool Call {toolCallCount})" : "Thinking...";
                    if (toolCallCount > 0)
                    {
                        // addAgentThinkingStep appends to the transcript, so it must run BEFORE the
                        // bubble that will hold this round's answer, otherwise it renders below it.
                        await ChatWebView.CoreWebView2.ExecuteScriptAsync($"addAgentThinkingStep('step_thinking_{toolCallCount}', 'thinking', 'Analyzing and planning...', '')");
                        await ExecJsAsync("startAiMessage()");
                    }
                    
                    ChatResponseWithTools response;
                    try
                    {
                        response = await StreamCompletionIntoUiAsync(currentService, actualModelId, apiMessages, toolsSupported ? _mcpServer.GetToolDefinitions() : null, _cts.Token);
                    }
                    catch (HttpRequestException ex) when (ex.Message.Contains("400") && toolsSupported)
                    {
                        Console.WriteLine($"[Agent] Model {actualModelId} doesn't support tools, falling back to normal chat mode.");
                        toolsSupported = false;
                        var fallbackMessages = apiMessages.Where(m => m.role != "system" || !(m.content is string str && str.Contains("Agent Context"))).ToList();
                        fallbackMessages.Insert(0, new ChatMessage { 
                            role = "system", 
                            content = "You are a helpful assistant. Please answer the user's question directly in natural language. Do NOT output any JSON or tool call formats." 
                        });
                        var fallbackResult = await StreamCompletionIntoUiAsync(currentService, actualModelId, fallbackMessages, null, _cts.Token);
                        var normalResponse = new StringBuilder(fallbackResult.Content);
                        if (!string.IsNullOrEmpty(_agentTargetPath))
                        {
                            finalAnswer = $"⚠️ **Model Limitation**\n\nThe current model (`{actualModelId}`) does not support advanced Agent tool calling. I can only respond based on my general knowledge, but **I cannot directly read or modify files**.\n\nTo perform file operations, please switch to a model that supports Function Calling (e.g., `qwen3.8-max`).\n\n---\n{normalResponse.ToString().Trim()}";
                        }
                        else
                        {
                            finalAnswer = normalResponse.ToString();
                        }
                        break; 
                    }
                    
                    if (response.ToolCalls != null && response.ToolCalls.Count > 0)
                    {
                        toolCallCount++;
                        var assistantMsg = new ChatMessage 
                        { 
                            role = "assistant", 
                            content = response.Content ?? "",
                            tool_calls = response.ToolCalls
                        };
                        apiMessages.Add(assistantMsg);
                        
                        foreach (var toolCall in response.ToolCalls)
                        {
                            await ChatWebView.CoreWebView2.ExecuteScriptAsync($"addAgentThinkingStep('step_exec_{toolCallCount}_{toolCall.Id}', 'executing', `Executing tool: <code>{toolCall.Function.Name}</code>...`, '{toolCall.Function.Name}')");
                            var toolWatch = Stopwatch.StartNew();
                            var execResult = await _mcpServer.ExecuteToolAsync(toolCall.Function.Name, ParseToolArguments(toolCall.Function.Arguments));
                            toolWatch.Stop();
                            toolDurations[toolCall.Id] = toolWatch.ElapsedMilliseconds;
                            string tName = execResult.toolName;
                            string? tResult = execResult.result;
                            string? tError = execResult.error;
                            
                            var toolMsg = new ChatMessage 
                            { 
                                role = "tool", 
                                name = tName,
                                content = (tError ?? tResult) ?? "",
                                tool_call_id = toolCall.Id
                            };
                            apiMessages.Add(toolMsg);
                            
                            string safeResult = JsonSerializer.Serialize(tError ?? tResult ?? "")!.Replace("<", "\\u003c").Replace(">", "\\u003e");
                            await ChatWebView.CoreWebView2.ExecuteScriptAsync($"addAgentThinkingStep('step_done_{toolCallCount}_{toolCall.Id}', 'done', `Tool <code>{tName}</code> executed. Result: {safeResult}`, '{tName}')");
                        }
                        continue; 
                    }
                    
                    finalAnswer = response.Content;
                    // Drop the "analyzing" row once this round turned out to be the final answer.
                    if (toolCallCount > 0)
                        await ExecJsAsync($"removeAgentStep('step_thinking_{toolCallCount}')");
                    break; 
                }
                
                if (toolCallCount >= MAX_TOOL_CALLS)
                {
                    finalAnswer += "\n\n[Warning] Agent reached maximum tool call limit.";
                }
                
                var answer = string.IsNullOrEmpty(finalAnswer) ? "[Warning] AI returned no content" : finalAnswer;
                
                if (answer.Contains("[判定]") || answer.Contains("[分类]") || answer.Contains("[规则]") || answer.Contains("content_filter"))
                {
                    answer = "⚠️ **Content Moderation Triggered**\n\n" +
                             "Sorry, your request or the target file's content triggered the model provider's safety filters, causing the response to be truncated or blocked.\n\n" +
                             "**Suggestions:**\n" +
                             "1. Try simplifying your prompt.\n" +
                             "2. If the file contains sensitive keywords (e.g., specific IT security terms), consider desensitizing it locally first.\n" +
                             "3. Click the 💾 button to start a **New Session** to clear any polluted context.";
                }
                
                // Render and persist the final answer together with retrieval and token metadata.
                string? currentRefsJson = null;
                if (ragReferences.Count > 0)
                {
                    currentRefsJson = JsonSerializer.Serialize(ragReferences.Select(r => new 
                    { 
                        content = r.content, 
                        fileName = r.fileName, 
                        date = r.lastWrite.ToString("yyyy-MM-dd HH:mm") 
                    }));
                }
                
                _messages.Add(new ChatMessage { 
                    role = "assistant", 
                    content = answer,
                    RagRefsJson = currentRefsJson 
                });
                
                StatusText.Text = "Generating...";
                string safeAnswer = JsonSerializer.Serialize(answer)!.Replace("<", "\\u003c").Replace(">", "\\u003e");
                // Replace whatever was streamed with the authoritative final text so that
                // post-processing (moderation rewrite, tool limit warning) is what gets shown.
                await ExecJsAsync($"setCurrentAiText({safeAnswer})");

                int usageInputTokens = _usageFromApi ? _usageIn : EstimateTokens(apiMessages);
                int usageOutputTokens = _usageFromApi ? _usageOut : EstimateTokens(answer);
                int usageTotalTokens = usageInputTokens + usageOutputTokens;
                double usageCost = _priceService.CalculateCost(actualModelId, usageInputTokens, usageOutputTokens);
                string tokenStatsJson = JsonSerializer.Serialize(new {
                    input = usageInputTokens,
                    output = usageOutputTokens,
                    total = usageTotalTokens,
                    cost = Math.Round(usageCost, 6),
                    currency = _priceService.Currency,
                    priceKnown = _priceService.HasPrice(actualModelId),
                    source = _usageFromApi ? "api" : "estimated"
                });
                _pendingToolTrace = BuildTurnTrace(apiMessages, turnIndex, toolDurations, actualModelId);
                string? toolTraceJson = ToolTraceService.ToUiJson(_pendingToolTrace);
                string ragJsParam = string.IsNullOrEmpty(currentRefsJson) ? "null" : currentRefsJson.Replace("<", "\\u003c").Replace(">", "\\u003e");
                StatusText.Text = "Done"; 
                
                // Core fix: Use the unique _currentSessionId to ensure all tokens generated during this session are grouped together accurately
                string modelName = string.IsNullOrEmpty(modelInfo.ModelId) ? selectedDisplayName : modelInfo.ModelId;
                if (string.IsNullOrEmpty(modelName)) modelName = "unknown";

                string sessionId = _currentSessionId;
                string sessionName = string.IsNullOrEmpty(_currentSessionFile) 
                    ? "Unsaved Session" 
                    : Path.GetFileNameWithoutExtension(_currentSessionFile);

                _ = Task.Run(async () => 
                {
                    try 
                    {
                        var tokenService = new QuickAI.Services.TokenUsageService(_workDir);
                        await tokenService.RecordUsageAsync(sessionId, sessionName, modelName, usageInputTokens, usageOutputTokens, usageTotalTokens, _usageCached, _usageFromApi ? "api" : "estimated");
                        tokenService.Dispose();
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[TokenUsage] Failed to record usage: {ex.Message}");
                    }
                });
                
                SaveToDisk(q, answer, currentRefsJson);
                string safeModelName = JsonSerializer.Serialize(modelName);
                string traceJsParam = EscapeForScript(toolTraceJson);
                await ChatWebView.CoreWebView2.ExecuteScriptAsync($"finishAiMessage({ragJsParam}, {tokenStatsJson}, {safeModelName}, {traceJsParam})");
            }
            catch (OperationCanceledException)
            {
                StatusText.Text = "Stopped";
                await ChatWebView.CoreWebView2.ExecuteScriptAsync("finishAiMessage(null, null)");
            }
            catch (Exception ex)
            {
                string jsonError = JsonSerializer.Serialize($"\n\n> ⚠️ {ex.Message}")!;
                string safeError = jsonError.Replace("<", "\\u003c").Replace(">", "\\u003e");
                await ExecJsAsync($"appendAiTextStream({safeError})");
                await ChatWebView.CoreWebView2.ExecuteScriptAsync("finishAiMessage(null, null)");
                StatusText.Text = "Failed";
            }
            finally 
            { 
                _isStreaming = false; 
                SendBtn.Visibility = Visibility.Visible; 
                StopBtn.Visibility = Visibility.Collapsed; 
            }
        }
        private void StopBtn_Click(object s, RoutedEventArgs e)
        {
            _cts?.Cancel();
        }
        private void InputBox_KeyDown(object s, KeyEventArgs e)
        { if (e.Key == Key.Enter && !e.KeyboardDevice.Modifiers.HasFlag(ModifierKeys.Shift)) { e.Handled = true; SendBtn_Click(this, new RoutedEventArgs()); } }
        private void InputBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            int count = InputBox.Text.Length;
            CharCountText.Text = count > 0 ? $"{count} chars" : "0 chars";
        }
        // Agent target selection, file metadata, and shell confirmation.
        private async void SelectBtn_Click(object s, RoutedEventArgs e)
        {
            if (!CheckModelPermission("Select")) return;
            if (_securityManager == null) return;
            if (!string.IsNullOrEmpty(_agentTargetPath))
            {
                ClearAgentTarget();
                return;
            }
            var allowedDirs = _securityManager.AllowedDirectories;
            if (allowedDirs == null || allowedDirs.Count == 0)
            {
                CustomMessageBox.Show(this, "No allowed directories configured.\nPlease set up Agent Permissions first.", "Warning", MessageBoxType.Warning);
                return;
            }
            var selector = new FileSelectorWindow(allowedDirs.ToArray()) { Owner = this };
            if (selector.ShowDialog() == true && !string.IsNullOrEmpty(selector.SelectedPath))
            {
                if (!_securityManager.IsPathAllowed(selector.SelectedPath))
                {
                    CustomMessageBox.Show(this, "Access Denied: This path is outside the allowed directories.", "Security Warning", MessageBoxType.Warning);
                    return;
                }
                _agentTargetPath = selector.SelectedPath;
                var fileInfo = new FileInfo(_agentTargetPath);
                long fileSize = fileInfo.Length;
                int lineCount = 0;
                int charCount = 0;
                int estimatedTokens = -1; 
                bool isText = IsTextFileExtension(fileInfo.Extension);
                if (isText && fileSize <= 10 * 1024 * 1024) 
                {
                    try 
                    {
                        using (var reader = new StreamReader(_agentTargetPath)) 
                        {
                            string? line;
                            while ((line = await reader.ReadLineAsync()) != null) 
                            {
                                lineCount++;
                                charCount += line.Length;
                            }
                        }
                        estimatedTokens = (int)(charCount * 0.8); 
                    } 
                    catch {  }
                }
                string displayPath = _agentTargetPath;
                foreach (var allowed in allowedDirs)
                {
                    if (_agentTargetPath.StartsWith(allowed, StringComparison.OrdinalIgnoreCase))
                    {
                        displayPath = _agentTargetPath.Substring(allowed.Length).TrimStart('\\', '/');
                        if (string.IsNullOrEmpty(displayPath)) displayPath = "/"; 
                        break;
                    }
                }
                string sizeStr = FormatFileSize(fileSize);
                string tokenInfo = estimatedTokens >= 0 ? $"~{estimatedTokens}" : "N/A (Binary/Large)";
                string warning = "";
                if (estimatedTokens > 10000) 
                    warning = "<br><span style='color:#EF4444; font-weight:bold;'> ⚠️ File is large. Suggest AI to preview first to save Tokens.</span>";
                else if (estimatedTokens >= 0) 
                    warning = "<br><span style='color:#10B981;'> ✅ Size is moderate, safe for AI to read fully.</span>";
                string htmlMsg = $"✅ <b>Target Selected</b><br>" +
                                 $"📄 <b>Path:</b> {displayPath}<br>" +
                                 $"📦 <b>Size:</b> {sizeStr} | 📝 <b>Lines:</b> {lineCount} | 🔤 <b>Chars:</b> {charCount}<br>" +
                                 $"🧮 <b>Est. Tokens:</b> {tokenInfo} {warning}";
                StatusText.Text = $"🎯 Agent Target: {displayPath} ({tokenInfo} tokens)";
                Console.WriteLine($"[Agent] Target selected: {_agentTargetPath} | Size: {sizeStr} | Est. Tokens: {tokenInfo}");
                UpdateUIByModelType();
                if (ChatWebView.CoreWebView2 != null)
                {
                    try
                    {
                        string safeHtml = System.Text.Json.JsonSerializer.Serialize(htmlMsg);
                        var result = await ChatWebView.CoreWebView2.ExecuteScriptAsync($"addSystemMessage({safeHtml})");
                        Console.WriteLine($"[Agent] JS execution result: {result}");
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[Agent] Failed to execute JS: {ex.Message}");
                    }
                }
                else
                {
                    Console.WriteLine("[Agent] CoreWebView2 is null, cannot notify frontend.");
                }
                string aiConstraint = estimatedTokens > 5000 
                    ? "CRITICAL COST-SAVING RULE: This file is large (>5000 tokens). DO NOT call 'read_file' with 'full_content': true immediately. First call 'read_file' to get a preview. Only read the full content if the user explicitly asks for a full summary or full modification."
                    : "You may read the full content if needed to perform modifications.";
                _messages.Add(new ChatMessage { 
                    role = "system", 
                    content = $"[Agent Context] Target file: {_agentTargetPath}. Size: {sizeStr}, Lines: {lineCount}, Chars: {charCount}, Est. Tokens: {tokenInfo}. {aiConstraint}\n" +
                             "If you need to modify this file, follow these steps:\n" +
                             "1. Call 'read_file' to get content.\n" +
                             "2. Modify the content as requested.\n" +
                             "3. Call 'write_file' to save the changes.\n" +
                             "DO NOT just output the file path. You MUST use the tools." 
                });
            }
        }
        private bool IsTextFileExtension(string ext)
        {
            if (string.IsNullOrEmpty(ext)) return false;
            var textExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) 
            { 
                ".txt", ".md", ".cs", ".py", ".js", ".ts", ".html", ".css", ".json", ".xml", ".yaml", ".yml", 
                ".java", ".c", ".cpp", ".h", ".go", ".rs", ".rb", ".php", ".sh", ".bat", ".ps1", ".sql", 
                ".log", ".ini", ".cfg", ".conf", ".env", ".gitignore", ".dockerfile", ".toml"
            };
            return textExts.Contains(ext);
        }
        private async void ClearAgentTarget()
        {
            string clearedPath = _agentTargetPath;
            _agentTargetPath = ""; 
            Console.WriteLine($"[Agent] Target cleared: {clearedPath}");
            StatusText.Text = "Ready";
            UpdateUIByModelType();
            if (ChatWebView.CoreWebView2 != null)
            {
                string htmlMsg = "🔄 <b>Agent Target Cleared</b><br>Resumed normal chat mode. No file operations will be performed.";
                string safeHtml = System.Text.Json.JsonSerializer.Serialize(htmlMsg);
                await ChatWebView.CoreWebView2.ExecuteScriptAsync($"addSystemMessage({safeHtml})");
            }
            _messages.RemoveAll(m => m.role == "system" && m.content is string str && str.Contains("[Agent Context]"));
        }
        private string FormatFileSize(long bytes)
        {
            if (bytes < 1024) return $"{bytes} B";
            if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
            return $"{bytes / (1024.0 * 1024.0):F2} MB";
        }
        private async Task<bool> RequestShellConfirmationAsync(string command)
        {
            var requestId = Guid.NewGuid().ToString();
            var tcs = new TaskCompletionSource<bool>();
            _pendingShellRequests[requestId] = tcs;
            var msg = new { type = "shell_confirmation_request", requestId = requestId, command = command };
            var jsonMsg = System.Text.Json.JsonSerializer.Serialize(msg);
            await ChatWebView.CoreWebView2.ExecuteScriptAsync($"window.handleShellConfirmationRequest({jsonMsg})");
            using var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(60));
            try
            {
                return await tcs.Task.WaitAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                _pendingShellRequests.Remove(requestId);
                return false;
            }
        }
        // Screenshot capture and attached-image button state.
        private void ScreenshotBtn_Click(object s, RoutedEventArgs e)
        {
            if (!CheckModelPermission("Screenshot")) return;
            if (!string.IsNullOrEmpty(_attachedImageBase64))
            {
                _attachedImageBase64 = null;
                UpdateScreenshotButtonState(); 
                if (InputBox.Text.Contains("[📷 Screenshot Attached]") || InputBox.Text.Contains("[📷 Image Attached:"))
                {
                    var lines = InputBox.Text.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None);
                    var cleanedLines = lines.Where(l => !l.Trim().StartsWith("[")).ToList();
                    InputBox.Text = string.Join("\n", cleanedLines).Trim();
                }
                return;
            }
            EnterMiniMode();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            timer.Tick += (sender, args) =>
            {
                timer.Stop();
                var screenshotWin = new ScreenshotWindow((base64Image) =>
                {
                    if (!string.IsNullOrEmpty(base64Image))
                    {
                        _attachedImageBase64 = base64Image;
                        var appendText = "[📷 Screenshot Attached]";
                        InputBox.Text = string.IsNullOrWhiteSpace(InputBox.Text) ? appendText : $"{InputBox.Text}\n\n{appendText}";
                        StatusText.Text = "Screenshot captured";
                        UpdateScreenshotButtonState();
                    }
                    ExitMiniMode();
                });
                screenshotWin.ShowDialog();
            };
            timer.Start();
        }
        private void UpdateScreenshotButtonState()
        {
            if (!string.IsNullOrEmpty(_attachedImageBase64))
            {
                ScreenshotBtn.Content = "🗑️";
                ScreenshotBtn.ToolTip = "Remove Image";
                ScreenshotBtn.Background = new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44));
            }
            else
            {
                ScreenshotBtn.Content = "📷";
                ScreenshotBtn.ToolTip = "Screenshot";
                ScreenshotBtn.Background = new SolidColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B));
            }
        }
        // Session loading, rendering, persistence, and reset operations.
        private void HistoryBtn_Click(object s, RoutedEventArgs e) 
        {
            var hw = new HistoryWindow(this);
            hw.ShowDialog();
        }
        // Parse a saved transcript and restore its messages and RAG references.
        public async void LoadSession(string path)
        {
            var fileInfo = new FileInfo(path);
            const long MAX_FILE_SIZE = 10 * 1024 * 1024; 
            if (fileInfo.Length > MAX_FILE_SIZE)
            {
                CustomMessageBox.Show(this, $"File too large ({fileInfo.Length / 1024 / 1024} MB).\nSystem limit is 10MB for MD files. Please simplify and try again.", "Read Rejected", MessageBoxType.Warning);
                return;
            }
            _messages.Clear();
            string currentRole = "";
            var currentContent = new System.Text.StringBuilder();
            try
            {
                using (var reader = new System.IO.StreamReader(path, Encoding.UTF8))
                {
                    string? line;
                    while ((line = await reader.ReadLineAsync()) != null)
                    {
                        if (line == "[USER]")
                        {
                            if (!string.IsNullOrEmpty(currentRole)) AddParsedMessage(currentRole, currentContent.ToString());
                            currentRole = "user";
                            currentContent.Clear();
                        }
                        else if (line == "[AI]")
                        {
                            if (!string.IsNullOrEmpty(currentRole)) AddParsedMessage(currentRole, currentContent.ToString());
                            currentRole = "assistant";
                            currentContent.Clear();
                        }
                        else if (line == "[/USER]" || line == "[/AI]")
                        {
                            if (!string.IsNullOrEmpty(currentRole))
                            {
                                AddParsedMessage(currentRole, currentContent.ToString());
                                currentRole = "";
                                currentContent.Clear();
                            }
                        }
                        else
                        {
                            if (currentContent.Length > 0 || !string.IsNullOrWhiteSpace(line))
                                currentContent.AppendLine(line);
                        }
                    }
                    if (!string.IsNullOrEmpty(currentRole)) AddParsedMessage(currentRole, currentContent.ToString());
                }
                // Rejoin the sidecar: the Nth assistant block of the session maps to turn N.
                var tracesByTurn = ToolTraceService.LoadByTurn(path);
                if (tracesByTurn.Count > 0)
                {
                    int assistantOrdinal = 0;
                    foreach (var message in _messages)
                    {
                        if (message.role != "assistant") continue;
                        assistantOrdinal++;
                        if (tracesByTurn.TryGetValue(assistantOrdinal, out var turnEntries))
                        {
                            string uiJson = ToolTraceService.ToUiJson(turnEntries);
                            if (uiJson != "null") message.ToolTraceJson = uiJson;
                        }
                    }
                    Console.WriteLine($"[ToolTrace] Loaded {tracesByTurn.Count} traced turn(s) for {Path.GetFileName(path)}");
                }
                else
                {
                    Console.WriteLine($"[ToolTrace] No sidecar records for {Path.GetFileName(path)} ({ToolTraceService.GetSidecarPath(path)})");
                }
                var lastUserMsg = _messages.LastOrDefault(m => m.role == "user");
                InputBox.Text = (lastUserMsg?.content?.ToString() ?? string.Empty)!;
                _currentSessionFile = path;
                StatusText.Text = $"Loaded: {Path.GetFileName(path)} ({_messages.Count} msgs)";
                Title = $"Quick AI - {Path.GetFileName(path)}";
                if (!_isDetached && ResponseBorder.Visibility != Visibility.Visible) ToggleResponsePanel();
                await RenderHistoryToWebView();
                if (_ragService != null && !string.IsNullOrEmpty(path))
                {
                    _ = Task.Run(async () => 
                    {
                        try 
                        { 
                            if (!_ragService.IsFileIndexed(path))
                            {
                                await _ragService.IndexFileAsync(path);
            }
                        } 
                        catch (Exception ex) 
                        { 
                            Console.WriteLine($"[RAG] Indexing failed: {ex.Message}"); 
                        }
                    });
                }
            }
            catch (Exception ex)
            {
                CustomMessageBox.Show(this, $"Failed to load session: {ex.Message}", "Error", MessageBoxType.Error);
            }
        }
        private void AddParsedMessage(string role, string rawContent)
        {
            string content = rawContent.Trim();
            string? refsJson = null;
            string? modelName = null;
            var match = Regex.Match(content, @"\[RAG_REFS\]\s*(.*?)\s*\[/RAG_REFS\]", RegexOptions.Singleline);
            if (match.Success)
            {
                refsJson = match.Groups[1].Value.Trim();
                content = Regex.Replace(content, @"\s*\[RAG_REFS\]\s*.*?\s*\[/RAG_REFS\]", "", RegexOptions.Singleline).Trim();
            }
            var modelMatch = Regex.Match(content, @"\[MODEL_INFO\](.*?)\[/MODEL_INFO\]", RegexOptions.Singleline);
            if (modelMatch.Success)
            {
                modelName = modelMatch.Groups[1].Value.Trim();
                content = Regex.Replace(content, @"\s*\[MODEL_INFO\].*?\[/MODEL_INFO\]", "", RegexOptions.Singleline).Trim();
            }
            _messages.Add(new ChatMessage { role = role, content = content, RagRefsJson = refsJson, ModelName = modelName });
        }
        // Render history in bounded batches to keep the UI responsive.
        private async Task RenderHistoryToWebView()
        {
            if (ChatWebView.CoreWebView2 == null) return;
            await ChatWebView.CoreWebView2.ExecuteScriptAsync("startRenderingHistory()");
            await ChatWebView.CoreWebView2.ExecuteScriptAsync("clearChat()");
            const int CHUNK_SIZE = 20;
            for (int i = 0; i < _messages.Count; i += CHUNK_SIZE)
            {
                var chunk = _messages.Skip(i).Take(CHUNK_SIZE);
                foreach (var msg in chunk)
                {
                    string safeContent = (msg.content?.ToString() ?? string.Empty)!;
                    if (safeContent.Length > 50000)
                    {
                        safeContent = safeContent.Substring(0, 50000) + "\n\n--- [content too long, truncated for performance] ---";
                    }
                    if (msg.role == "user")
                    {
                        string jsonUser = JsonSerializer.Serialize(safeContent)!;
                        string safeUser = jsonUser.Replace("<", "\\u003c").Replace(">", "\\u003e");
                        await ChatWebView.CoreWebView2.ExecuteScriptAsync($"addUserMessage({safeUser})");
                    }
                    else
                    {
                        await ChatWebView.CoreWebView2.ExecuteScriptAsync("startAiMessage()");
                        string jsonAi = JsonSerializer.Serialize(safeContent)!;
                        string safeAi = jsonAi.Replace("<", "\\u003c").Replace(">", "\\u003e");
                        await ChatWebView.CoreWebView2.ExecuteScriptAsync($"appendAiText({safeAi}, true)");
                        string refsParam = "null";
                        if (!string.IsNullOrEmpty(msg.RagRefsJson))
                        {
                            refsParam = msg.RagRefsJson.Replace("<", "\\u003c").Replace(">", "\\u003e");
                        }
                        string modelParam = string.IsNullOrEmpty(msg.ModelName) ? "null" : JsonSerializer.Serialize(msg.ModelName);
                        string traceParam = string.IsNullOrEmpty(msg.ToolTraceJson) ? "null" : EscapeForScript(msg.ToolTraceJson);
                        await ChatWebView.CoreWebView2.ExecuteScriptAsync($"finishAiMessage({refsParam}, null, {modelParam}, {traceParam})");
                    }
                }
                await Task.Delay(10); 
            }
            await ChatWebView.CoreWebView2.ExecuteScriptAsync("finishRenderingHistory()");
        }
        private async void SaveNewBtn_Click(object s, RoutedEventArgs e)
        {
            string defName = string.IsNullOrEmpty(_currentSessionFile) 
                ? $"Session_{DateTime.Now:yyyyMMdd_HHmmss}" 
                : Path.GetFileNameWithoutExtension(_currentSessionFile);
            while (true)
            {
                var saveWin = new SaveSessionWindow(_workDir, defName) { Owner = this };
                if (saveWin.ShowDialog() != true)
                {
                    return; 
                }
                string? targetPath = saveWin.Tag as string;
                if (targetPath == "__NEW_SESSION__")
                {
                    await ClearCurrentSessionAsync();
                    return; 
                }
                if (!string.IsNullOrEmpty(targetPath))
                {
                    string fullWorkDir = Path.GetFullPath(_workDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                    string fullTargetPath = Path.GetFullPath(targetPath);
                    if (!fullTargetPath.StartsWith(fullWorkDir, StringComparison.OrdinalIgnoreCase))
                    {
                        CustomMessageBox.Show(this, "For security, sessions can only be saved within the Chatlogs directory.", "Save Restricted", MessageBoxType.Warning);
                        defName = Path.GetFileNameWithoutExtension(targetPath); 
                        continue; 
                    }
                    if (File.Exists(targetPath))
                    {
                        var confirm = CustomMessageBox.Show(this, 
                            $"A session named '{Path.GetFileName(targetPath)}' already exists.\n\nDo you want to overwrite it?", 
                            "File Exists", 
                            MessageBoxType.Confirm);
                        if (confirm != true) 
                        {
                            defName = Path.GetFileNameWithoutExtension(targetPath);
                            continue; 
                        }
                    }
                    try
                    {
                        if (!string.IsNullOrEmpty(_currentSessionFile) && _currentSessionFile != targetPath)
                        {
                            string previousSessionPath = _currentSessionFile!;
                            File.Move(_currentSessionFile, targetPath, true);
                            // Keep the tool sidecar travelling with its session file.
                            ToolTraceService.MoveSidecar(previousSessionPath, targetPath);
                        }
                        else if (string.IsNullOrEmpty(_currentSessionFile))
                        {
                            var sb = new StringBuilder();
                            if (_messages.Count > 0)
                            {
                                foreach (var m in _messages) 
                                { 
                                   var tag = m.role == "user" ? "USER" : "AI"; 
                                    string refsBlock = "";
                                    string modelInfoBlock = "";
    
                                    if (m.role == "assistant") 
                                    {
                                        if (!string.IsNullOrEmpty(m.RagRefsJson))
                                        {
                                            refsBlock = $"\n[RAG_REFS]\n{m.RagRefsJson}\n[/RAG_REFS]";
                                        }
                                        string modelName = "unknown";
                                        var selectedDisplayName = ModelTriggerText.Text;
                                        if (_modelServices.TryGetValue(selectedDisplayName, out var modelInfo))
                                        {
                                            modelName = modelInfo.ModelId;
                                        }
                                        modelInfoBlock = $"\n[MODEL_INFO]{modelName}[/MODEL_INFO]";
                                    }
                                    sb.AppendLine($"[{tag}]\n{m.content}{refsBlock}{modelInfoBlock}\n[/{tag}]\n"); 
                                }
                            }
                            File.WriteAllText(targetPath, sb.ToString(), Encoding.UTF8);
                        }
                        _currentSessionFile = targetPath;
                        Title = $"Quick AI - {Path.GetFileName(_currentSessionFile)}";
                        if (_messages.Count == 0)
                        {
                            StatusText.Text = "Ready"; 
                            return; 
                        }
                        break; 
                    }
                    catch (Exception ex)
                    {
                        CustomMessageBox.Show(this, $"Failed to save session: {ex.Message}", "Error", MessageBoxType.Error);
                        defName = Path.GetFileNameWithoutExtension(targetPath);
                        continue; 
                    }
                }
            }
            await ClearCurrentSessionAsync(); 
        }
        public async Task ClearCurrentSessionAsync()
        {
            _messages.Clear(); 
            _currentSessionFile = null; 
            
            // Generate a unique session ID based on the current timestamp whenever a new session starts
            _currentSessionId = "Session_" + DateTime.Now.ToString("yyyyMMdd_HHmmss");
            
            InputBox.Text = ""; 
            if (ChatWebView.CoreWebView2 != null)
            {
                await ChatWebView.CoreWebView2.ExecuteScriptAsync("clearChat()");
            }
            StatusText.Text = "Ready"; 
            Title = "Quick AI - New Session";
            if (!_isDetached && ResponseBorder.Visibility == Visibility.Visible) 
            {
                ToggleResponsePanel();
            }
        }

        public async Task ResetSessionAsync()
        {
            if (_messages.Count > 0)
            {
                string targetPath = string.IsNullOrEmpty(_currentSessionFile) 
                    ? Path.Combine(_workDir, $"Session_{DateTime.Now:yyyyMMdd_HHmmss}.md") 
                    : _currentSessionFile;
                
                var sb = new StringBuilder();
                foreach (var m in _messages) 
                { 
                    var tag = m.role == "user" ? "USER" : "AI"; 
                    string refsBlock = "";
                    string modelInfoBlock = "";
    
                    if (m.role == "assistant") 
                    {
                        if (!string.IsNullOrEmpty(m.RagRefsJson))
                        {
                            refsBlock = $"\n[RAG_REFS]\n{m.RagRefsJson}\n[/RAG_REFS]";
                        }
                        string modelName = "unknown";
                        var selectedDisplayName = ModelTriggerText.Text;
                        if (_modelServices.TryGetValue(selectedDisplayName, out var modelInfo))
                        {
                            modelName = modelInfo.ModelId;
                        }
                        modelInfoBlock = $"\n[MODEL_INFO]{modelName}[/MODEL_INFO]";
                    }
                    sb.AppendLine($"[{tag}]\n{m.content}{refsBlock}{modelInfoBlock}\n[/{tag}]\n"); 
                }
                
                try
                {
                    File.WriteAllText(targetPath, sb.ToString(), Encoding.UTF8);
                    _currentSessionFile = targetPath;
                    Title = $"Quick AI - {Path.GetFileName(_currentSessionFile)}";
                }
                catch (Exception ex)
                {
                    CustomMessageBox.Show(this, $"Failed to auto-save session: {ex.Message}", "Error", MessageBoxType.Error);
                    return; 
                }
            }
            await ClearCurrentSessionAsync();
        }
        public async Task ResetToDefaultAsync()
        {
            var confirm = CustomMessageBox.Show(this, 
                "⚠️ FACTORY RESET WARNING ⚠️\n\n" +
                "This will permanently delete:\n" +
                "• All Model Configurations\n" +
                "• All RAG (Memory) Database entries\n" +
                "• All Token Usage Statistics\n" +
                "• Current Chat Session\n\n" +
                "The appsettings.json will be restored to its default state.\n\n" +
                "Are you sure you want to proceed? This action CANNOT be undone.",
                "Confirm Factory Reset", 
                MessageBoxType.Confirm);
            if (confirm != true) return; 
            try
            {
                if (_isStreaming) _cts?.Cancel();
                if (_micState != MicState.Idle) ForceStopVoiceChat();
                await ClearCurrentSessionAsync();
                string configPath = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
                string defaultConfig = @"{
  ""App"": {
    ""WorkDir"": ""Chatlogs"",
    ""Theme"": ""Light"",
    ""Tts"": {
      ""ApiUrl"": ""http://127.0.0.1:8000/tts/stream"",
      ""UseStream"": true,
      ""Voice"": ""zf_002"",
      ""Speed"": 1.0,
      ""BearerToken"": """"
    },
    ""Rag"": {
      ""Enabled"": true,
      ""EmbeddingApiUrl"": ""http://127.0.0.1:8000/embeddings"",
      ""EmbeddingApiKey"": """",
      ""KnowledgeBaseDir"": ""Notes"",
      ""TopK"": 3,
      ""ChunkRounds"": 5
    },
    ""AgentPermissions"": {
      ""AllowedDirectories"": [ ""D:\\\\Work\\\\QuickAI_Docs"", ""C:\\\\Projects\\\\MyApp"" ],
      ""AllowFileModification"": true,
      ""AllowShellExecution"": false
    }
  },
  ""Models"": []
}";
                File.WriteAllText(configPath, defaultConfig, Encoding.UTF8);
                string dataDir = Path.Combine(AppContext.BaseDirectory, "data");
                if (Directory.Exists(dataDir))
                {
                    var tokenDb = Path.Combine(dataDir, "token_usage.db");
                    if (File.Exists(tokenDb)) 
                    {
                        File.Delete(tokenDb);
                        Console.WriteLine("[Reset] Token database deleted.");
                    }
                }
                if (_ragService != null)
                {
                    _ragService.ResetDatabase();
                }
                ReloadConfiguration();
                if (_modelServices.Count == 0)
                {
                    if (ResponseBorder.Visibility != Visibility.Visible)
                    {
                        ToggleResponsePanel();
                    }
                    if (ChatWebView.CoreWebView2 != null)
                    {
                        try
                        {
                            string safeMarkdown = JsonSerializer.Serialize(WelcomeMarkdownText)!.Replace("<", "\\u003c").Replace(">", "\\u003e");
                            await ChatWebView.CoreWebView2.ExecuteScriptAsync($"renderWelcomeGuidance({safeMarkdown})");
                        }
                        catch (Exception ex)
                        {
                            Console.WriteLine($"[Welcome Guidance] Failed to render: {ex.Message}");
                        }
                    }
                }
                CustomMessageBox.Show(this, "Factory reset completed successfully.\nThe application has been restored to its initial state.", "Success", MessageBoxType.Info);
            }
            catch (Exception ex)
            {
                CustomMessageBox.Show(this, $"Failed to perform factory reset: {ex.Message}", "Error", MessageBoxType.Error);
            }
        }
        public async Task ShowWelcomeGuideAsync()
        {
            await ResetSessionAsync();
            if (ResponseBorder.Visibility != Visibility.Visible)
            {
                ToggleResponsePanel(); 
            }
            if (ChatWebView.CoreWebView2 != null)
            {
                try
                {
                    string safeMarkdown = JsonSerializer.Serialize(WelcomeMarkdownText)!.Replace("<", "\\u003c").Replace(">", "\\u003e");
                    await ChatWebView.CoreWebView2.ExecuteScriptAsync($"renderWelcomeGuidance({safeMarkdown})");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[Welcome Guidance] Failed to render: {ex.Message}");
                }
            }
        }
        private void SaveToDisk(string q, string a, string? ragRefsJson = null)
        {
            string refsBlock = "";
            if (!string.IsNullOrEmpty(ragRefsJson) && ragRefsJson != "null")
            {
                refsBlock = $"\n[RAG_REFS]\n{ragRefsJson}\n[/RAG_REFS]";
            }
            var selectedDisplayName = ModelTriggerText.Text;
            string modelName = "unknown";
            if (_modelServices.TryGetValue(selectedDisplayName, out var modelInfo))
            {
                modelName = modelInfo.ModelId;
            }
            var entry = $"[USER]\n{q}\n[/USER]\n\n[AI]\n{a}{refsBlock}\n[MODEL_INFO]{modelName}[/MODEL_INFO]\n[/AI]";
            if (!string.IsNullOrEmpty(_currentSessionFile)) File.AppendAllText(_currentSessionFile, "\n\n" + entry, Encoding.UTF8);
            else
            {
                _currentSessionFile = Path.Combine(_workDir, DateTime.Now.ToString("yyyyMMddHHmmss") + ".md");
                File.WriteAllText(_currentSessionFile, entry, Encoding.UTF8);
                Title = $"Quick AI - {Path.GetFileName(_currentSessionFile)}";
            }
            // Tool calls and results live in a sidecar beside the session file so the markdown
            // stays small and keeps indexing cleanly into RAG.
            if (_pendingToolTrace != null && _pendingToolTrace.Count > 0)
            {
                // Number the turn from the markdown itself, so the sidecar can never drift from
                // the file it describes even if the in-memory message list was rewritten in between.
                int turnInFile = ToolTraceService.CountTurns(_currentSessionFile);
                foreach (var traceEntry in _pendingToolTrace) traceEntry.Turn = turnInFile;
                ToolTraceService.AppendTurn(_currentSessionFile, _pendingToolTrace);
                _pendingToolTrace = null;
            }
            if (_ragService != null && !string.IsNullOrEmpty(_currentSessionFile))
            {
                var fileToIndex = _currentSessionFile; 
                _ = Task.Run(async () => 
                {
                    try 
                    { 
                        await _ragService.IndexFileAsync(fileToIndex); 
                    } 
                    catch (Exception ex) 
                    { 
                        Console.WriteLine($"[RAG] Indexing failed: {ex.Message}"); 
                    }
                });
            }
        }
        // Realtime voice controls, connection lifecycle, and audio handling.
        private void MicBtn_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2)
            {
                _isDoubleClickPending = true;
                _clickTimer.Stop();
                HandleMicDoubleClick();
                e.Handled = true; 
            }
            else
            {
                _isDoubleClickPending = false;
                _clickTimer.Start();
            }
        }
        // 🌟 2. Handle single click: Cycle through Idle, Recording, Muted
        private async void HandleMicSingleClick()
        {
            if (!CheckModelPermission("Mic")) return;
            if (_micState == MicState.Idle)
            {
                _micState = MicState.Recording;
                _isUserStopping = false;
                _currentVoiceUserText = "";
                _currentVoiceAiText = "";
                MicBtn.Content = "🎙️"; 
                MicBtn.ToolTip = "Click to mute (block noise), Double-click to stop";
                MicBtn.Background = new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44));
                if (!_isDetached && ResponseBorder.Visibility != Visibility.Visible) ToggleResponsePanel();
                SetInputBoxTranscriptMode(true);
                await ChatWebView.CoreWebView2.ExecuteScriptAsync("startVoiceChat()");
                await ConnectRealtimeApi();
            }
            else if (_micState == MicState.Recording)
            {
                _micState = MicState.Muted;
                MicBtn.Content = "🔇"; 
                MicBtn.ToolTip = "Click to unmute, Double-click to stop";
                MicBtn.Background = new SolidColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B));
                await ChatWebView.CoreWebView2.ExecuteScriptAsync("pauseVoiceChat()");
                Application.Current.Dispatcher.Invoke(() => {
                    InputBox.Text = "🔇 Muted. Click mic to resume.";
                });
                if (_realtimeWs != null && _realtimeWs.State == WebSocketState.Open)
                {
                    var commitMsg = System.Text.Encoding.UTF8.GetBytes("{\"type\": \"input_audio_buffer.commit\"}");
                    await _realtimeWs.SendAsync(new ArraySegment<byte>(commitMsg), WebSocketMessageType.Text, true, CancellationToken.None);
                }
            }
            else if (_micState == MicState.Muted)
            {
                _micState = MicState.Recording;
                MicBtn.Content = "🎙️";
                MicBtn.ToolTip = "Click to mute (block noise), Double-click to stop";
                MicBtn.Background = new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44));
                SetInputBoxTranscriptMode(true);
                await ChatWebView.CoreWebView2.ExecuteScriptAsync("resumeVoiceChat()");
            }
        }
        // 🌟 3. Handle double click: Force stop current conversation
        private async void HandleMicDoubleClick()
        {
            if (_micState == MicState.Recording || _micState == MicState.Muted)
            {
                _micState = MicState.Idle;
                _isUserStopping = true; 
                ResetMicButton();
                SetInputBoxTranscriptMode(false);
                await ChatWebView.CoreWebView2.ExecuteScriptAsync("stopVoiceChat()");
                if (_realtimeWs != null && _realtimeWs.State == WebSocketState.Open)
                {
                    var endMsg = System.Text.Encoding.UTF8.GetBytes("{\"type\": \"input_audio_buffer.commit\"}");
                    await _realtimeWs.SendAsync(new ArraySegment<byte>(endMsg), WebSocketMessageType.Text, true, CancellationToken.None);
                    await _realtimeWs.CloseAsync(WebSocketCloseStatus.NormalClosure, "User double-clicked to stop", CancellationToken.None);
                }
            }
        }
        // WebView message bridge and digital-human parameter updates.
        private async void ToggleDigitalHuman()
        {
            await ChatWebView.CoreWebView2.ExecuteScriptAsync("toggleDigitalHuman()");
        }
        // Route page events for files, shell approval, voice, TTS, and avatar controls.
        private void ChatWebView_WebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            try
            {
                var json = e.WebMessageAsJson;
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.TryGetProperty("type", out var typeProp))
                {
                    var messageType = typeProp.GetString();
                    if (messageType == "open_file_request" && root.TryGetProperty("path", out var pathProp))
                    {
                        var filePath = pathProp.GetString();
                        if (!string.IsNullOrEmpty(filePath))
                        {
                            Application.Current.Dispatcher.BeginInvoke(new Action(() => {
                                try
                                {
                                    Process.Start(new ProcessStartInfo
                                    {
                                        FileName = filePath,
                                        UseShellExecute = true
                                    });
                                    StatusText.Text = $"Opened: {Path.GetFileName(filePath)}";
                                }
                                catch (Exception ex)
                                {
                                    CustomMessageBox.Show(this, $"Failed to open file: {ex.Message}", "Error", MessageBoxType.Error);
                                }
                            }));
                        }
                        return;
                    }
                    if (messageType == "shell_confirmation_response")
                    {
                        var reqId = root.GetProperty("requestId").GetString();
                        var allowed = root.GetProperty("allowed").GetBoolean();
                        if (!string.IsNullOrEmpty(reqId) && _pendingShellRequests.TryGetValue(reqId, out var tcs))
                        {
                            tcs.TrySetResult(allowed);
                            _pendingShellRequests.Remove(reqId);
                        }
                        return;
                    }
                    if (messageType == "update_vrm_params" && root.TryGetProperty("data", out var vrmDataProp))
                    {
                        string vrmDataJson = vrmDataProp.GetRawText();
                        Application.Current.Dispatcher.BeginInvoke(new Action(() => {
                            UpdateVRMParamsInHtml(vrmDataJson); 
                        }));
                        return;
                    }
                    if (messageType == "transcript_update" && root.TryGetProperty("text", out var textProp))
                    {
                        var text = textProp.GetString() ?? "";
                        Application.Current.Dispatcher.BeginInvoke(new Action(() => {
                            if (_micState == MicState.Recording || _micState == MicState.Muted)
                            {
                                InputBox.Text = text;
                                InputBox.CaretIndex = InputBox.Text.Length;
                            }
                        }));
                    }
                    else if (messageType == "user_transcript" && root.TryGetProperty("text", out var userTextProp))
                    {
                        _currentVoiceUserText = userTextProp.GetString() ?? "";
                    }
                    else if (messageType == "audio_chunk")
                    {
                        if (root.TryGetProperty("data", out var audioDataProp))
                        {
                            if (_realtimeWs != null && _realtimeWs.State == WebSocketState.Open)
                            {
                                var msg = new { type = "input_audio_buffer.append", audio = audioDataProp.GetString() };
                                var bytes = System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(msg));
                                _ = _realtimeWs.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, CancellationToken.None);
                            }
                        }
                    }
                    else if (messageType == "tts_request" && root.TryGetProperty("text", out var ttsText))
                    {
                        var text = ttsText.GetString() ?? "";
                        if (!string.IsNullOrWhiteSpace(text))
                        {
                            _ = _ttsService?.SpeakAsync(text);
                        }
                    }
                    else if (messageType == "tts_playback_finished")
                    {
                        string? sessionId = null;
                        if (root.TryGetProperty("sessionId", out var sidProp))
                            sessionId = sidProp.GetString();
                        _ttsService?.NotifyPlaybackFinished(sessionId);
                    }
                }
            }
            catch { }
        }
        private void UpdateVRMParamsInHtml(string vrmDataJson)
        {
            try
            {
                using var doc = JsonDocument.Parse(vrmDataJson);
                var data = doc.RootElement;
                var htmlPath = Path.Combine(AppContext.BaseDirectory, "index.html");
                if (!File.Exists(htmlPath))
                {
                    CustomMessageBox.Show(this, "index.html does not exist.", "Error", MessageBoxType.Error);
                    return;
                }
                var htmlContent = File.ReadAllText(htmlPath);
                var cp = data.GetProperty("cameraPosition");
                var ct = data.GetProperty("cameraTarget");
                var rp = data.GetProperty("rootPosition");
                var rr = data.GetProperty("rootRotation");
                var frameCameraPattern = @"function frameCamera\(\) \{[\s\S]*?engine\.root\.position\.set\([^)]+\);[\s\S]*?engine\.root\.rotation\.set\([^)]+\);[\s\S]*?cameraTarget\.set\([^)]+\);[\s\S]*?camera\.position\.set\([^)]+\);";
                var frameCameraReplacement = $@"function frameCamera() {{
        if (!engine.vrm || !engine.root) return;
        engine.root.position.set({rp.GetProperty("x").GetDouble()}, {rp.GetProperty("y").GetDouble()}, {rp.GetProperty("z").GetDouble()});
        engine.root.rotation.set({rr.GetProperty("x").GetDouble()}, {rr.GetProperty("y").GetDouble()}, {rr.GetProperty("z").GetDouble()});
        cameraTarget.set({ct.GetProperty("x").GetDouble()}, {ct.GetProperty("y").GetDouble()}, {ct.GetProperty("z").GetDouble()});
        camera.position.set({cp.GetProperty("x").GetDouble()}, {cp.GetProperty("y").GetDouble()}, {cp.GetProperty("z").GetDouble()});";
                htmlContent = System.Text.RegularExpressions.Regex.Replace(htmlContent, frameCameraPattern, frameCameraReplacement);
                var resetViewPattern = @"engine\.resetView = \(\) => \{[\s\S]*?engine\.root\.position\.set\([^)]+\);[\s\S]*?engine\.root\.rotation\.set\([^)]+\);[\s\S]*?cameraTarget\.set\([^)]+\);[\s\S]*?camera\.position\.set\([^)]+\);";
                var resetViewReplacement = $@"engine.resetView = () => {{
                if (engine.root) {{ 
                    engine.root.position.set({rp.GetProperty("x").GetDouble()}, {rp.GetProperty("y").GetDouble()}, {rp.GetProperty("z").GetDouble()});
                    engine.root.rotation.set({rr.GetProperty("x").GetDouble()}, {rr.GetProperty("y").GetDouble()}, {rr.GetProperty("z").GetDouble()});
                }}
                cameraTarget.set({ct.GetProperty("x").GetDouble()}, {ct.GetProperty("y").GetDouble()}, {ct.GetProperty("z").GetDouble()});
                camera.position.set({cp.GetProperty("x").GetDouble()}, {cp.GetProperty("y").GetDouble()}, {cp.GetProperty("z").GetDouble()});";
                htmlContent = System.Text.RegularExpressions.Regex.Replace(htmlContent, resetViewPattern, resetViewReplacement);
                File.WriteAllText(htmlPath, htmlContent);
                CustomMessageBox.Show(this, "✅ VRM parameters updated successfully.\nPlease refresh the page to see the changes.", "Success", MessageBoxType.Info); 
            }
            catch (Exception ex)
            {
                CustomMessageBox.Show(this, $"Failed to update parameters: {ex.Message}", "Error", MessageBoxType.Error);
            }
        }
        // Realtime API connection and session configuration.
        private async Task ConnectRealtimeApi()
        {
            try
            {
                StatusText.Text = "Connecting Realtime...";
                var selectedDisplayName = ModelTriggerText.Text;
                if (!_modelServices.TryGetValue(selectedDisplayName, out var modelInfo)) 
                {
                    CustomMessageBox.Show(this, $"Model configuration for '{selectedDisplayName}' not found.", "Configuration Error", MessageBoxType.Warning);
                    ResetMicButton();
                    return;
                }
                var apiKey = modelInfo.BearerToken;
                if (string.IsNullOrWhiteSpace(apiKey))
                {
                    CustomMessageBox.Show(this, "BearerToken (API Key) is empty.\nPlease check your appsettings.json.", "Configuration Error", MessageBoxType.Warning);
                    ResetMicButton();
                    return;
                }
                var uriString = string.IsNullOrWhiteSpace(modelInfo.ApiUrl) 
                    ? "wss://dashscope.aliyuncs.com/api-ws/v1/realtime" 
                    : modelInfo.ApiUrl;
                if (!string.IsNullOrEmpty(modelInfo.ModelId) && !uriString.Contains("model=") && !uriString.Contains("openai"))
                {
                    uriString += (uriString.Contains("?") ? "&" : "?") + $"model={modelInfo.ModelId}";
                }
                var uri = new Uri(uriString);
                _realtimeWs = new ClientWebSocket();
                _realtimeWs.Options.SetRequestHeader("Authorization", $"Bearer {apiKey}");
                await _realtimeWs.ConnectAsync(uri, CancellationToken.None);
                var rtConfig = modelInfo.RealtimeConfig ?? new RealtimeConfigModel();
                var transcriptionModel = string.IsNullOrWhiteSpace(rtConfig.TranscriptionModel) 
                    ? "qwen3-asr-flash-realtime" 
                    : rtConfig.TranscriptionModel;
                var sessionConfig = new {
                    type = "session.update",
                    session = new {
                        modalities = new[] { "text", "audio" },
                        voice = rtConfig.Voice,
                        input_audio_format = rtConfig.InputAudioFormat,
                        output_audio_format = rtConfig.OutputAudioFormat,
                        turn_detection = new {
                            type = rtConfig.VadType,
                            threshold = rtConfig.VadThreshold,
                            silence_duration_ms = rtConfig.VadSilenceDurationMs
                        },
                        input_audio_transcription = new { model = transcriptionModel }
                    }
                };
                var configBytes = System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(sessionConfig));
                await _realtimeWs.SendAsync(new ArraySegment<byte>(configBytes), WebSocketMessageType.Text, true, CancellationToken.None);
                StatusText.Text = "Realtime Connected";
                _ = ReceiveRealtimeAudio();
            }
            catch (WebSocketException wsEx)
            {
                Console.WriteLine($"[Realtime] WebSocket connection failed: {wsEx.Message}");
                CustomMessageBox.Show(this, "Failed to connect to Realtime API.\n\nPossible reasons:\n1. Invalid API Key\n2. Incorrect API URL\n3. Network firewall blocking WebSocket (wss://)\n\nPlease check your configuration.", "Connection Error", MessageBoxType.Error);
                ResetMicButton();
            }
            catch (HttpRequestException httpEx)
            {
                Console.WriteLine($"[Realtime] HTTP connection failed: {httpEx.Message}");
                CustomMessageBox.Show(this, $"API Request Failed.\n\nDetails: {httpEx.Message}\n\nPlease verify your Model ID and API Key.", "Connection Error", MessageBoxType.Error);
                ResetMicButton();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Realtime] Connection failed: {ex.Message}");
                CustomMessageBox.Show(this, $"An unexpected error occurred while connecting:\n\n{ex.Message}\n\nPlease check your network and configuration.", "Connection Error", MessageBoxType.Error);
                ResetMicButton();
            }
        }
        private void ResetMicButton()
        {
            _micState = MicState.Idle; 
            MicBtn.Content = "🎤";
            MicBtn.ToolTip = "Click to start voice chat"; 
            MicBtn.Background = new SolidColorBrush(Color.FromRgb(0x10, 0xB9, 0x81));
            StatusText.Text = "Ready";
            SetInputBoxTranscriptMode(false);
            _ = ChatWebView.CoreWebView2?.ExecuteScriptAsync("stopVoiceChat()");
        }
        private async void ForceStopVoiceChat()
        {
            _micState = MicState.Idle;
            _isUserStopping = true;
            ResetMicButton();
            SetInputBoxTranscriptMode(false);
            if (ChatWebView.CoreWebView2 != null)
            {
                _ = ChatWebView.CoreWebView2.ExecuteScriptAsync("stopVoiceChat()");
            }
            if (_realtimeWs != null && _realtimeWs.State == WebSocketState.Open)
            {
                try
                {
                    await _realtimeWs.CloseAsync(WebSocketCloseStatus.NormalClosure, "Model switched", CancellationToken.None);
                }
                catch {  }
            }
            _realtimeWs = null;
        }
        private void HandleConnectionLost(string reason = "Connection lost")
        {
            Application.Current.Dispatcher.Invoke(() => {
                if (_micState != MicState.Idle)
                {
                    _micState = MicState.Idle;
                    _isUserStopping = false;
                    MicBtn.Content = "🎤";
                    MicBtn.ToolTip = "Click to start voice chat";
                    MicBtn.Background = new SolidColorBrush(Color.FromRgb(0x10, 0xB9, 0x81));
                    SetInputBoxTranscriptMode(false);
                    if (ChatWebView.CoreWebView2 != null)
                    {
                        _ = ChatWebView.CoreWebView2.ExecuteScriptAsync("stopVoiceChat()");
                    }
                    StatusText.Text = $"{reason}. Click mic to restart.";
                }
                if (_realtimeWs != null)
                {
                    try { _realtimeWs.Dispose(); } catch { }
                    _realtimeWs = null;
                }
            });
        }
        private void SetInputBoxTranscriptMode(bool isRecording)
        {
            Application.Current.Dispatcher.Invoke(() => {
                if (isRecording)
                {
                    InputBox.IsReadOnly = true;
                    InputBox.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F0F9FF"));
                    InputBox.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#0369A1"));
                    InputBox.FontStyle = FontStyles.Italic;
                    InputBox.Text = "🎙️ Listening...";
                }
                else
                {
                    InputBox.IsReadOnly = false;
                    InputBox.Background = Brushes.White;
                    InputBox.Foreground = Brushes.Black;
                    InputBox.FontStyle = FontStyles.Normal;
                    InputBox.Text = ""; 
                }
            });
        }
        private async Task ReceiveRealtimeAudio()
        {
            var buffer = new byte[8192];
            while (_realtimeWs != null && _realtimeWs.State == WebSocketState.Open)
            {
                var messageBytes = new List<byte>();
                WebSocketReceiveResult result;
                try
                {
                    do
                    {
                        result = await _realtimeWs.ReceiveAsync(new ArraySegment<byte>(buffer), CancellationToken.None);
                        if (result.MessageType == WebSocketMessageType.Close) 
                        {
                            HandleConnectionLost("Session ended");
                            return;
                        }
                        messageBytes.AddRange(buffer.Take(result.Count));
                    } while (!result.EndOfMessage);
                    if (result.MessageType == WebSocketMessageType.Text)
                    {
                        var message = System.Text.Encoding.UTF8.GetString(messageBytes.ToArray());
                        using var jsonDoc = JsonDocument.Parse(message);
                        var root = jsonDoc.RootElement;
                        if (root.TryGetProperty("type", out var typeProp))
                        {
                            var eventType = typeProp.GetString();
                            if (eventType == "input_audio_buffer.speech_started")
                            {
                                _ = ChatWebView.CoreWebView2.ExecuteScriptAsync("startNewUserMessage()");
                                _ = ChatWebView.CoreWebView2.ExecuteScriptAsync("resetTranscriptBox()");
                            }
                            else if (eventType == "conversation.item.input_audio_transcription.delta")
                            {
                                if (root.TryGetProperty("delta", out var deltaProp))
                                {
                                    var deltaText = deltaProp.GetString() ?? "";
                                    string safeText = JsonSerializer.Serialize(deltaText)!;
                                    _ = ChatWebView.CoreWebView2.ExecuteScriptAsync($"appendLastUserMessage({safeText})");
                                    _ = ChatWebView.CoreWebView2.ExecuteScriptAsync($"appendTranscriptBox({safeText})");
                                }
                            }
                            else if (eventType == "conversation.item.input_audio_transcription.completed")
                            {
                                if (root.TryGetProperty("transcript", out var transcriptProp))
                                {
                                    _currentVoiceUserText = transcriptProp.GetString() ?? "";
                                    string safeText = JsonSerializer.Serialize(_currentVoiceUserText);
                                    _ = ChatWebView.CoreWebView2.ExecuteScriptAsync($"updateLastUserMessage({safeText})");
                                    _ = ChatWebView.CoreWebView2.ExecuteScriptAsync($"updateTranscript({safeText})");
                                }
                            }
                            else if (eventType == "response.audio_transcript.delta" || eventType == "response.text.delta")
                            {
                                if (root.TryGetProperty("delta", out var deltaProp))
                                {
                                    var deltaText = deltaProp.GetString() ?? "";
                                    _currentVoiceAiText += deltaText;
                                    string safeChunk = JsonSerializer.Serialize(deltaText)!.Replace("<", "\\u003c").Replace(">", "\\u003e");
                                    _ = ChatWebView.CoreWebView2.ExecuteScriptAsync($"appendAiText({safeChunk})");
                                    string safeAiText = _currentVoiceAiText.Replace("'", "\\'").Replace("\n", "\\n");
                                    _ = ChatWebView.CoreWebView2.ExecuteScriptAsync($"analyzeEmotion('{safeAiText}')");
                                }
                            }
                            else if (eventType == "response.audio.delta")
                            {
                                if (root.TryGetProperty("delta", out var deltaProp))
                                {
                                    var audioBase64 = deltaProp.GetString();
                                    if (!string.IsNullOrEmpty(audioBase64))
                                    {
                                        string jsCall = $"playAiAudioChunk('{audioBase64.Replace("'", "\\'")}')";
                                        _ = ChatWebView.CoreWebView2.ExecuteScriptAsync(jsCall);
                                    }
                                }
                            }
                            else if (eventType == "response.done")
                            {
                                _ = ChatWebView.CoreWebView2.ExecuteScriptAsync("finishAiMessage()");
                                if (!string.IsNullOrWhiteSpace(_currentVoiceUserText) || !string.IsNullOrWhiteSpace(_currentVoiceAiText))
                                {
                                    SaveVoiceChatToDisk(_currentVoiceUserText, _currentVoiceAiText);
                                    _currentVoiceUserText = "";
                                    _currentVoiceAiText = "";
                                }
                                if (_isUserStopping)
                                {
                                    Application.Current.Dispatcher.Invoke(() => { ResetMicButton(); });
                                    if (_realtimeWs != null && _realtimeWs.State == WebSocketState.Open)
                                    {
                                        await _realtimeWs.CloseAsync(WebSocketCloseStatus.NormalClosure, "User stopped", CancellationToken.None);
                                    }
                                }
                            }
                        }
                    }
                }
                catch (Exception)
                {
                    HandleConnectionLost("Connection lost");
                }
            }
        }
        // Persist completed realtime voice conversations as regular sessions.
        private void SaveVoiceChatToDisk(string userText, string aiText)
        {
            var uText = string.IsNullOrWhiteSpace(userText) ? "..." : userText;
            var aText = string.IsNullOrWhiteSpace(aiText) ? "..." : aiText;

            var selectedDisplayName = ModelTriggerText.Text;
            string modelName = "unknown";
            if (_modelServices.TryGetValue(selectedDisplayName, out var modelInfo))
            {
                modelName = modelInfo.ModelId;
            }

            var entry = $"[USER] (Voice)\n{uText}\n[/USER]\n\n[AI] (Voice)\n{aText}\n[MODEL_INFO]{modelName}[/MODEL_INFO]\n[/AI]";
    
            if (!string.IsNullOrEmpty(_currentSessionFile)) 
            {
                File.AppendAllText(_currentSessionFile, "\n\n" + entry, Encoding.UTF8);
            }
            else
            {
                _currentSessionFile = Path.Combine(_workDir, DateTime.Now.ToString("yyyyMMddHHmmss") + "_voice.md");
                File.WriteAllText(_currentSessionFile, entry, Encoding.UTF8);
                Title = $"Quick AI - {Path.GetFileName(_currentSessionFile)}";
            }
        }
        // Embedded view theme and detachable response-window management.
        private void WebViewThemeBtn_Click(object sender, RoutedEventArgs e)
        {
            Console.WriteLine("[Theme] Button clicked! Current state: " + _isWebViewDark);
            _isWebViewDark = !_isWebViewDark;
            ApplyWebViewTheme();
            WebViewThemeBtn.Content = _isWebViewDark ? "☀️ Light" : "🌙 Dark";
        }
        private void ApplyWebViewTheme()
        {
            if (ChatWebView.CoreWebView2 == null) 
            {
                Console.WriteLine("[Theme] CoreWebView2 is null!");
                return;
            }
            string js = _isWebViewDark 
                ? "document.body.classList.add('dark-theme');" 
                : "document.body.classList.remove('dark-theme');";
            _ = ChatWebView.CoreWebView2.ExecuteScriptAsync(js);
            Console.WriteLine("[Theme] JS executed: " + js);
        }
        private void DetachBtn_Click(object sender, RoutedEventArgs e)
        {
            if (!_isDetached)
            {
                DetachResponse();
            }
            else
            {
                _detachedWindow?.Close();
            }
            e.Handled = true;
        }
        private void DetachResponse()
        {
            ToggleResponseBtn.IsEnabled = false;
            this.Height = 110;
            ToggleResponseBtn.Content = "👁"; 
            MainContentGrid.Children.Remove(ResponseBorder);
            _detachedWindow = new Window
            {
                Title = "Quick AI - Response",
                Width = 600,
                Height = 500,
                MinWidth = 400,
                MinHeight = 300,
                WindowStyle = WindowStyle.SingleBorderWindow,
                ResizeMode = ResizeMode.CanResize,
                ShowInTaskbar = true,
                Topmost = false
            };
            ResponseBorder.Visibility = Visibility.Visible;
            _detachedWindow.Content = ResponseBorder;
            _detachedWindow.Closing += DetachedWindow_Closing;
            _detachedWindow.Show();
            _isDetached = true;
            DetachBtn.Content = "⬇ Dock";
            DetachBtn.ToolTip = "Dock response area back to main window";
            ApplyTopmostState();
        }
        private void AttachResponse()
        {
            if (_detachedWindow == null) return;
            _detachedWindow.Closing -= DetachedWindow_Closing;
            _detachedWindow.Content = null;
            _detachedWindow.Close();
            _detachedWindow = null;
            this.Height = 380;
            ToggleResponseBtn.Content = "🙈";
            ResponseBorder.Visibility = Visibility.Visible;
            Grid.SetRow(ResponseBorder, 1);
            MainContentGrid.Children.Add(ResponseBorder);
            _isDetached = false;
            DetachBtn.Content = "↗ Detach";
            DetachBtn.ToolTip = "Detach response area to a new window";
            ToggleResponseBtn.IsEnabled = true;
            ApplyTopmostState();
        }
        private void DetachedWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
        {
            if (_detachedWindow != null)
            {
                _detachedWindow.Closing -= DetachedWindow_Closing;
                _detachedWindow.Content = null;
                this.Height = 380;
                ToggleResponseBtn.Content = "🙈";
                ResponseBorder.Visibility = Visibility.Visible;
                Grid.SetRow(ResponseBorder, 1);
                MainContentGrid.Children.Add(ResponseBorder);
                _isDetached = false;
                DetachBtn.Content = "↗ Detach";
                DetachBtn.ToolTip = "Detach response area to a new window";
                ToggleResponseBtn.IsEnabled = true;
                _detachedWindow = null;
                ApplyTopmostState();
            }
        }
        protected override void OnClosed(EventArgs e)
        {
            base.OnClosed(e);
            if (_detachedWindow != null)
            {
                _detachedWindow.Closing -= DetachedWindow_Closing;
                _detachedWindow.Close();
            }
        }
        // Text-to-speech service events and playback controls.
        private void TtsService_StateChanged(TtsState state)
        {
            Dispatcher.Invoke(() =>
            {
                switch (state)
                {
                    case TtsState.Idle:
                        TtsBtn.Content = "🔈 Read";
                        TtsBtn.ToolTip = "Read selected text";
                        break;
                    case TtsState.Speaking:
                        TtsBtn.Content = "🔕 Mute";
                        TtsBtn.ToolTip = "Click to mute, Double-click to stop";
                        break;
                    case TtsState.Paused:
                        TtsBtn.Content = "⏹ Stop";
                        TtsBtn.ToolTip = "Click or Double-click to stop";
                        break;
                }
            });
        }
        private async Task TtsService_AudioReady(string message)
        {
            if (ChatWebView.CoreWebView2 == null) return;
            string safeArg = System.Text.Json.JsonSerializer.Serialize(message);
            await ChatWebView.CoreWebView2.ExecuteScriptAsync($"handleTtsControl({safeArg})");
        }
        private void TtsBtn_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2)
            {
                _ttsDoubleClickPending = true;
                _ttsClickTimer.Stop();
                _ = _ttsService?.StopAsync();
                e.Handled = true;
            }
            else
            {
                _ttsDoubleClickPending = false;
                _ttsClickTimer.Start();
            }
        }
        private async Task HandleTtsSingleClickAsync()
        {
            if (_ttsService == null || ChatWebView.CoreWebView2 == null) return;
            if (_ttsService.IsSpeaking)
            {
                _ttsService.Pause();
                await ChatWebView.CoreWebView2.ExecuteScriptAsync("handleTtsControl('__PAUSE__')");
            }
            else if (_ttsService.IsPaused)
            {
                await _ttsService.StopAsync();
            }
            else
            {
                var result = await ChatWebView.CoreWebView2.ExecuteScriptAsync(
                    "(function(){ var s = window.getSelection(); return s ? s.toString() : ''; })()");
                var selectedText = System.Text.Json.JsonSerializer.Deserialize<string>(result)?.Trim();
                if (string.IsNullOrEmpty(selectedText)) return;
                await _ttsService.SpeakAsync(selectedText);
            }
        }
        // Reload application configuration and rebuild dependent services.
        private void ReloadConfiguration()
        {
            try
            {
                if (_isStreaming)
                {
                    _cts?.Cancel();
                }
                if (_micState != MicState.Idle)
                {
                    ForceStopVoiceChat();
                }

                var cfg = new ConfigurationBuilder()
                    .SetBasePath(AppContext.BaseDirectory)
                    .AddJsonFile("appsettings.json", optional: false, reloadOnChange: false)
                    .Build();

                var wd = cfg["App:WorkDir"] ?? "Chatlogs";
                _workDir = Path.IsPathRooted(wd) ? wd : Path.Combine(AppContext.BaseDirectory, wd);
                Directory.CreateDirectory(_workDir);

                var theme = cfg["App:Theme"] ?? "Light";
                _isWebViewDark = theme == "Dark";
                ApplyWebViewTheme();

                if (_ttsService != null)
                {
                    _ttsService.StateChanged -= TtsService_StateChanged;
                    _ttsService.AudioReady -= TtsService_AudioReady;
                    _ttsService.Dispose();
                }
                _ttsService = new TtsService(cfg);
                _ttsService.StateChanged += TtsService_StateChanged;
                _ttsService.AudioReady += TtsService_AudioReady;

                _ragService?.Dispose();
                _ragService = new RagService(cfg);
                _appConfig = cfg;

                _modelServices.Clear();
                _modelTypes.Clear();

                var modelsSection = cfg.GetSection("Models");
                foreach (var section in modelsSection.GetChildren())
                {
                    var rtSection = section.GetSection("RealtimeConfig");
                    var rtConfig = new RealtimeConfigModel
                    {
                        Voice = rtSection["Voice"] ?? "longanqian",
                        InputAudioFormat = rtSection["InputAudioFormat"] ?? "pcm16",
                        OutputAudioFormat = rtSection["OutputAudioFormat"] ?? "pcm16",
                        VadType = rtSection["VadType"] ?? "server_vad",
                        VadThreshold = double.TryParse(rtSection["VadThreshold"], out var vt) ? vt : 0.8,
                        VadSilenceDurationMs = int.TryParse(rtSection["VadSilenceDurationMs"], out var vs) ? vs : 2500,
                        TranscriptionModel = rtSection["TranscriptionModel"]
                    };

                    var mc = new ModelConfig
                    {
                        DisplayName = section["DisplayName"] ?? "",
                        ModelId = section["ModelId"] ?? "",
                        Provider = section["Provider"] ?? "Ollama",
                        ApiUrl = section["ApiUrl"] ?? "",
                        BearerToken = section["BearerToken"] ?? "",
                        Type = section["Type"] ?? "mix",
                        RealtimeConfig = rtConfig
                    };

                    // 🌟 Core Addition: Parse and Decrypt SearchConfig for each model during reload
                    var searchSection = section.GetSection("SearchConfig");
                    if (searchSection.Exists())
                    {
                        string rawSearchKey = searchSection["SearchApiKey"] ?? "";
                        string decryptedSearchKey = DecryptToken(rawSearchKey);
                        string finalSearchKey = string.IsNullOrEmpty(decryptedSearchKey) ? rawSearchKey : decryptedSearchKey;

                        mc.SearchConfig = new SearchConfigModel
                        {
                            EnableSearch = bool.TryParse(searchSection["EnableSearch"], out var es) && es,
                            SearchProvider = searchSection["SearchProvider"] ?? "DeepSeek",
                            SearchApiUrl = searchSection["SearchApiUrl"] ?? "", 
                            SearchApiKey = finalSearchKey
                        };
                    }

                    if (string.IsNullOrEmpty(mc.DisplayName) || string.IsNullOrEmpty(mc.ModelId)) continue;

                    string rawToken = mc.BearerToken;
                    string decryptedToken = DecryptToken(rawToken);
                    string finalToken = string.IsNullOrEmpty(decryptedToken) ? rawToken : decryptedToken;

                    var service = new OllamaService(mc.ApiUrl, finalToken, mc.Provider);
                    
                    // 🌟 Core Addition: Include SearchConfig in the dictionary tuple
                    _modelServices[mc.DisplayName] = (mc.ModelId, service, mc.ApiUrl, finalToken, mc.Provider, mc.RealtimeConfig, mc.SearchConfig);
                    _modelTypes[mc.DisplayName] = mc.Type;
                }

                if (_modelServices.Count > 0)
                {
                    ModelTriggerText.Text = _modelServices.Keys.First();
                }
                else
                {
                    ModelTriggerText.Text = "Select Model"; 
                }

                UpdateUIByModelType();
                Console.WriteLine("[Config] Configuration reloaded successfully.");
            }
            catch (Exception ex)
            {
                CustomMessageBox.Show(this, $"Failed to reload configuration:\n{ex.Message}", "Error", MessageBoxType.Error);
            }
        }
        // Token decryption and public session/Agent integration points.
        private string DecryptToken(string encryptedBase64)
        {
            if (string.IsNullOrEmpty(encryptedBase64)) return "";
            try
            {
                byte[] encryptedBytes = Convert.FromBase64String(encryptedBase64);
                byte[] plainBytes = ProtectedData.Unprotect(encryptedBytes, null, DataProtectionScope.CurrentUser);
                return System.Text.Encoding.UTF8.GetString(plainBytes);
            }
            catch
            {
                return ""; 
            }
        }
        public string WorkDir => _workDir;
        public string? CurrentSessionFile => _currentSessionFile;
        /// <summary>
        /// Closes the application immediately, bypassing the tray/minimise behaviour, so the
        /// updater can replace the program files.
        /// </summary>
        public void ExitForUpdate()
        {
            _isForceClosing = true;
            Close();
        }
        public void SetCurrentSessionFile(string path)
        {
            _currentSessionFile = path;
            Title = $"Quick AI - {Path.GetFileName(path)}";
        }
        public void ReloadAgentConfiguration()
        {
            var cfg = new ConfigurationBuilder()
                .SetBasePath(AppContext.BaseDirectory)
                .AddJsonFile("appsettings.json", optional: false, reloadOnChange: false)
                .Build();
            _securityManager = new Services.Agent.SecurityManager(cfg);
            _mcpServer = new Services.Agent.InProcessMcpServer(_securityManager, async (cmd) => await RequestShellConfirmationAsync(cmd));
            StatusText.Text = "Agent permissions updated.";
        }
    } 
    // Small reusable modal prompt used by the desktop UI.
    public class SimpleInputBox
    {
        public static string? Show(string prompt, string title, string def, Window? owner = null)
        {
            var w = new Window 
            { 
                Title = title, 
                Width = 320, 
                Height = 150, 
                ResizeMode = ResizeMode.NoResize,
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent
            };
            if (owner != null) 
            { 
                w.Owner = owner; 
                w.WindowStartupLocation = WindowStartupLocation.CenterOwner; 
            }
            else 
            {
                w.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }
            var mainBorder = new Border
            {
                Background = Brushes.White, 
                CornerRadius = new CornerRadius(12), 
                Effect = new DropShadowEffect 
                { 
                    Color = Colors.Black, Opacity = 0.2, BlurRadius = 15, ShadowDepth = 0 
                }
            };
            var g = new Grid { Margin = new Thickness(20) }; 
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var tb = new TextBlock { Text = prompt, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10), FontSize = 13, Foreground = Brushes.DarkGray }; 
            Grid.SetRow(tb, 0); g.Children.Add(tb);
            var tx = new TextBox { Text = def, FontSize = 13, Padding = new Thickness(5) }; 
            Grid.SetRow(tx, 1); g.Children.Add(tx);
            var sp = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 15, 0, 0) };
            var ok = new Button { Content = "OK", Width = 70, Height = 28, Margin = new Thickness(0, 0, 10, 0), IsDefault = true, FontSize = 13, Background = new SolidColorBrush(Color.FromRgb(0x10, 0xB9, 0x81)), Foreground = Brushes.White, BorderThickness = new Thickness(0) };
            var no = new Button { Content = "Cancel", Width = 70, Height = 28, IsCancel = true, FontSize = 13, Background = new SolidColorBrush(Color.FromRgb(0xE5, 0xE7, 0xEB)), Foreground = Brushes.DarkGray, BorderThickness = new Thickness(0) };
            string? r = null; 
            ok.Click += (s, e) => { r = tx.Text; w.DialogResult = true; };
            sp.Children.Add(ok); sp.Children.Add(no); 
            Grid.SetRow(sp, 2); g.Children.Add(sp);
            mainBorder.Child = g;
            g.MouseLeftButtonDown += (s, e) => { if (e.LeftButton == MouseButtonState.Pressed) w.DragMove(); };
            w.Content = mainBorder;
            return w.ShowDialog() == true ? r : null;
        }
    }
}