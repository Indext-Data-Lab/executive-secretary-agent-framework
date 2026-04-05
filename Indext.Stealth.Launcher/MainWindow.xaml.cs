using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Navigation;
using System.Windows.Threading;
using WpfColor = System.Windows.Media.Color;
using WpfBrush = System.Windows.Media.SolidColorBrush;
using WinForms = System.Windows.Forms;

namespace Indext.Stealth.Launcher;

public partial class MainWindow : Window
{
    // Wizard steps — no Anthropic step in flow (it lives in Settings)
    private enum WizardStep { Intro, DockerSetup, Tunnel, Telegram, Export, Dashboard }

    private readonly ServerConfig _config;
    private readonly InputSimulator _actor;
    private CommandServer? _server;
    private CancellationTokenSource? _serverCts;
    private Process? _tunnelProcess;
    private bool _agentRunning;
    private DateTime _agentStartedAt;
    private DispatcherTimer? _uptimeTimer;

    // Tunnel config panel selection state
    private bool _tunnelCfgCloudflared = true;

    // Step 1 selection flag
    private bool _step1Done;

    /// <summary>Suppress tab SelectionChanged logic while initializing dashboard controls.</summary>
    private bool _dashboardTabInit;

    private WizardStep _currentStep = WizardStep.Intro;

    // Request log (last 100)
    private readonly ObservableCollection<string> _requestLog = new();

    // ── Tray icon ──
    private WinForms.NotifyIcon? _trayIcon;
    private bool _realClose = false;

    // ── Edge status timer (1 s) ──
    private DispatcherTimer? _edgeTimer;

    // ── Global hotkey (Ctrl+Shift+Q = stop agent) ──
    private const int HotkeyId        = 9001;
    private const int MOD_CONTROL      = 0x0002;
    private const int MOD_SHIFT        = 0x0004;
    private const int VK_Q             = 0x51;
    private const int WM_HOTKEY        = 0x0312;

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hWnd, int id, int fsModifiers, int vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    public MainWindow()
    {
        InitializeComponent();
        _config = ServerConfig.Load();
        _actor  = new InputSimulator();

        RequestLogList.ItemsSource = _requestLog;
        _requestLog.CollectionChanged += (_, _) =>
            LogPlaceholder.Visibility = _requestLog.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        // Dashboard prompts + tab
        _dashboardTabInit = true;
        PromptBrowserBox.Text   = _config.MyPrompt ?? "";
        PromptIndeedBox.Text    = _config.PromptIndeed ?? "";
        PromptLinkedinBox.Text  = _config.PromptLinkedin ?? "";
        DashboardTabControl.SelectedIndex = DashboardTabToIndex(_config.DashboardTab);
        _dashboardTabInit = false;
        UpdatePromptSaveButtonState();

        // Pre-fill from saved config
        if (!string.IsNullOrWhiteSpace(_config.TelegramBotToken))
            TelegramBotTokenBox.Password = _config.TelegramBotToken;
        if (!string.IsNullOrWhiteSpace(_config.TelegramUsername))
            TelegramUsernameBox.Text = _config.TelegramUsername;
        if (!string.IsNullOrWhiteSpace(_config.TelegramChatId))
        {
            TelegramChatIdBox.Text = _config.TelegramChatId;
            TelegramValidatedBadge.Visibility = Visibility.Visible;
        }
        if (!string.IsNullOrWhiteSpace(_config.DockerContainerName))
            DockerContainerNameBox.Text = _config.DockerContainerName;

        AppLogger.Info($"=== Launcher started (mode={_config.N8nMode}, port={_config.ListenPort}) ===");

        if (!IsFirstRun())
            GoToStep(WizardStep.Dashboard);
        else
            GoToStep(WizardStep.Intro);

        Loaded += MainWindow_Loaded;
        Closed += MainWindow_Closed;
    }

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);
        RegisterHotKey(hwnd, HotkeyId, MOD_CONTROL | MOD_SHIFT, VK_Q);
        SetupTrayIcon();
        SetupEdgeTimer();
    }

    private void MainWindow_Closed(object? sender, EventArgs e)
    {
        UnregisterHotKey(new WindowInteropHelper(this).Handle, HotkeyId);
        _edgeTimer?.Stop();
        _trayIcon?.Dispose();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!_realClose)
        {
            e.Cancel = true;
            Hide();
        }
        base.OnClosing(e);
    }

    private void SetupTrayIcon()
    {
        try
        {
            System.Drawing.Icon? icon = null;
            string exePath = Environment.ProcessPath ?? "";
            if (File.Exists(exePath))
                icon = System.Drawing.Icon.ExtractAssociatedIcon(exePath);

            _trayIcon = new WinForms.NotifyIcon
            {
                Icon    = icon ?? System.Drawing.SystemIcons.Application,
                Text    = "Indext Stealth Launcher",
                Visible = true
            };

            var menu = new WinForms.ContextMenuStrip();
            menu.Items.Add("Open", null, (_, _) => { Show(); WindowState = WindowState.Normal; Activate(); });
            menu.Items.Add(new WinForms.ToolStripSeparator());
            menu.Items.Add("Exit", null, (_, _) => { _realClose = true; Close(); });
            _trayIcon.ContextMenuStrip = menu;
            _trayIcon.Click += (_, _) => { Show(); WindowState = WindowState.Normal; Activate(); };
        }
        catch { /* tray is optional — don't crash if icon unavailable */ }
    }

    private void SetupEdgeTimer()
    {
        _edgeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _edgeTimer.Tick += (_, _) =>
        {
            if (_currentStep != WizardStep.Dashboard) return;
            bool edgeUp = Process.GetProcessesByName("msedge").Length > 0;
            EdgeStatusText.Text         = edgeUp ? "🟢  Edge: running" : "🔴  Edge: not running";
            EdgeStatusText.Foreground   = edgeUp ? _greenFg : _redFg;
            EdgeStatusBorder.Background = edgeUp ? _greenBg : _redBg;
        };
        _edgeTimer.Start();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY && wParam.ToInt32() == HotkeyId)
        {
            // Ctrl+Shift+Q pressed — stop agent if running
            if (_agentRunning)
                Dispatcher.InvokeAsync(async () =>
                {
                    AppLogger.Info("Agent stopped via hotkey (Ctrl+Shift+Q).");
                    StopUptimeTimer();
                    await StopAllAsync();
                    StartStopBtn.Content  = "▶  Start Agent";
                    StartStopBtn.Style    = (Style)Resources["BlueBtn"];
                    AgentRunningText.Text = "Stopped";
                    UptimeText.Visibility = Visibility.Collapsed;
                    _agentRunning = false;
                    UpdateStatusCards();
                });
            handled = true;
        }
        return IntPtr.Zero;
    }

    private bool IsFirstRun() => string.IsNullOrWhiteSpace(_config.N8nMode);

    // ──────────────────────────────────────────────
    // Navigation helpers
    // ──────────────────────────────────────────────

    private void HideAllPanels()
    {
        Step1Intro.Visibility        = Visibility.Collapsed;
        Step1bDocker.Visibility      = Visibility.Collapsed;
        Step2Tunnel.Visibility       = Visibility.Collapsed;
        Step4Telegram.Visibility     = Visibility.Collapsed;
        Step5Export.Visibility       = Visibility.Collapsed;
        DashboardSection.Visibility  = Visibility.Collapsed;
        SettingsPanel.Visibility     = Visibility.Collapsed;
        TunnelConfigPanel.Visibility = Visibility.Collapsed;
    }

    private void GoToStep(WizardStep step)
    {
        _currentStep = step;
        HideAllPanels();

        bool isDash  = step == WizardStep.Dashboard;
        bool isIntro = step == WizardStep.Intro;

        GearButton.Visibility = isDash ? Visibility.Visible : Visibility.Collapsed;
        BackButton.Visibility = isDash || isIntro ? Visibility.Collapsed : Visibility.Visible;
        BackButton.IsEnabled  = !isDash && !isIntro;
        NextButton.Visibility = isDash ? Visibility.Collapsed : Visibility.Visible;
        NextButton.Content    = step == WizardStep.Export ? "Finish →" : "Next →";

        switch (step)
        {
            case WizardStep.Intro:
                Step1Intro.Visibility = Visibility.Visible;
                LocalDockerButton.IsEnabled = true;
                RemoteCloudButton.IsEnabled = true;
                NextButton.IsEnabled = _step1Done;
                StepSubtitleText.Text = "Step 1 — Choose how you run n8n";
                break;

            case WizardStep.DockerSetup:
                Step1bDocker.Visibility = Visibility.Visible;
                NextButton.IsEnabled = true;
                StepSubtitleText.Text = "Step 2 — Local Docker n8n setup";
                break;

            case WizardStep.Tunnel:
                Step2Tunnel.Visibility = Visibility.Visible;
                NextButton.IsEnabled = true;
                StepSubtitleText.Text = "Step 2 — Remote access setup";
                break;

            case WizardStep.Telegram:
                Step4Telegram.Visibility = Visibility.Visible;
                NextButton.IsEnabled = true;  // optional
                StepSubtitleText.Text = "Step 3 — Connect Telegram bot (optional)";
                break;

            case WizardStep.Export:
                Step5Export.Visibility = Visibility.Visible;
                NextButton.IsEnabled = true;
                StepSubtitleText.Text = "Step 4 — Download workflow";
                break;

            case WizardStep.Dashboard:
                DashboardSection.Visibility = Visibility.Visible;
                StepSubtitleText.Text = "Monitor status, prompts, and request log";
                UpdateStatusCards();
                break;
        }
    }

    private void BackButton_Click(object sender, RoutedEventArgs e)
    {
        var prev = _currentStep switch
        {
            WizardStep.DockerSetup => WizardStep.Intro,
            WizardStep.Tunnel      => WizardStep.Intro,
            WizardStep.Telegram    => _config.N8nMode == "remote" ? WizardStep.Tunnel : WizardStep.DockerSetup,
            WizardStep.Export      => WizardStep.Telegram,
            _                      => WizardStep.Intro
        };
        GoToStep(prev);
    }

    private async void NextButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentStep == WizardStep.Tunnel)
        {
            await ConnectTunnelAsync();
            return;
        }
        if (_currentStep == WizardStep.Export)
        {
            GoToStep(WizardStep.Dashboard);
            return;
        }

        WizardStep next = _currentStep switch
        {
            WizardStep.Intro       => _config.N8nMode == "remote" ? WizardStep.Tunnel : WizardStep.DockerSetup,
            WizardStep.DockerSetup => WizardStep.Telegram,
            WizardStep.Telegram    => WizardStep.Export,
            _                      => WizardStep.Dashboard
        };
        GoToStep(next);
    }

    // ──────────────────────────────────────────────
    // Step 1 — Mode
    // ──────────────────────────────────────────────

    private void LocalDockerButton_Click(object sender, RoutedEventArgs e)
    {
        _config.N8nMode    = "local";
        _config.TunnelType = "none";
        _config.TunnelUrl  = $"http://host.docker.internal:{_config.ListenPort}";
        _config.Save();
        LocalDockerButton.Style = (Style)Resources["CardChoiceBtnSelected"];
        RemoteCloudButton.Style = (Style)Resources["CardChoiceBtn"];
        _step1Done = true;
        NextButton.IsEnabled = true;
        Step1HintText.Text = "Local mode selected. Click Next to configure Docker n8n.";
    }

    private void RemoteCloudButton_Click(object sender, RoutedEventArgs e)
    {
        _config.N8nMode = "remote";
        _config.Save();
        RemoteCloudButton.Style = (Style)Resources["CardChoiceBtnSelected"];
        LocalDockerButton.Style = (Style)Resources["CardChoiceBtn"];
        _step1Done = true;
        NextButton.IsEnabled = true;
        Step1HintText.Text = "Remote mode selected. Click Next to set up tunnel.";
    }

    // ──────────────────────────────────────────────
    // Step 1b — Docker setup
    // ──────────────────────────────────────────────

    private async void DockerAutoSetup_Click(object sender, RoutedEventArgs e)
    {
        string container = DockerContainerNameBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(container)) container = "n8n";
        _config.DockerContainerName = container;
        _config.Save();

        DockerStatusText.Text = "Checking Docker…";
        using var cts = new CancellationTokenSource();
        if (!await IsDockerAvailableAsync(cts.Token))
        {
            DockerStatusText.Text = "❌ Docker not found. Install Docker Desktop:\nhttps://www.docker.com/products/docker-desktop/";
            return;
        }
        DockerStatusText.Text = "✔ Docker running. Checking container…";
        await RemoveContainerIfExistsAsync(container, cts.Token);

        bool imageExists = await IsDockerImagePulledAsync("n8nio/n8n", cts.Token);
        if (!imageExists)
        {
            DockerStatusText.Text = "Pulling n8nio/n8n image (first run, may take a minute)…";
            if (!await RunDockerCommandAsync(new[] { "pull", "n8nio/n8n" }, cts.Token))
            {
                DockerStatusText.Text = "❌ Failed to pull n8n image. Check internet connection.";
                return;
            }
        }

        DockerStatusText.Text = "Starting n8n container…";
        if (!await RunDockerCommandAsync(BuildDockerRunArgs(string.Empty, container), cts.Token))
        {
            DockerStatusText.Text = "❌ Failed to start container. Try the manual command below.";
            return;
        }

        DockerStatusText.Text = "Waiting for n8n…";
        bool ready = await WaitForN8nReadyAsync(cts.Token);
        DockerStatusText.Text = ready
            ? "✔ n8n is ready! Open: http://localhost:5678"
            : "n8n may still be starting. Open http://localhost:5678 in a few seconds.";
    }

    private void DockerShowCmd_Click(object sender, RoutedEventArgs e)
    {
        string container = DockerContainerNameBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(container)) container = "n8n";
        DockerCmdText.Text = BuildDockerRunCommand(string.Empty, container);
        DockerCmdBorder.Visibility = Visibility.Visible;
    }

    private void CopyDockerCmd_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(DockerCmdText.Text))
            System.Windows.Clipboard.SetText(DockerCmdText.Text);
    }

    // ──────────────────────────────────────────────
    // Step 2 — Tunnel cards
    // ──────────────────────────────────────────────

    private void TunnelCard_Cloudflared(object sender, RoutedEventArgs e)
    {
        _tunnelCfgCloudflared = true;
        CloudflaredCardBtn.Style   = (Style)Resources["CardChoiceBtnSelected"];
        NgrokCardBtn.Style         = (Style)Resources["CardChoiceBtn"];
        NgrokTokenPanel.Visibility = Visibility.Collapsed;
    }

    private void TunnelCard_Ngrok(object sender, RoutedEventArgs e)
    {
        _tunnelCfgCloudflared = false;
        NgrokCardBtn.Style         = (Style)Resources["CardChoiceBtnSelected"];
        CloudflaredCardBtn.Style   = (Style)Resources["CardChoiceBtn"];
        NgrokTokenPanel.Visibility = Visibility.Visible;
    }

    private async Task ConnectTunnelAsync()
    {
        NextButton.IsEnabled = false;
        TunnelConnectStatus.Text = "Connecting…";
        int port = _config.ListenPort;
        string? url;

        if (_tunnelCfgCloudflared)
        {
            _config.TunnelType = "cloudflared";
            _config.NgrokToken = null;
            url = await StartCloudflaredGetUrlAsync(port, TunnelConnectStatus);
        }
        else
        {
            _config.TunnelType = "ngrok";
            _config.NgrokToken = NgrokTokenBox.Text.Trim();
            url = await StartNgrokGetUrlAsync(port, TunnelConnectStatus);
        }

        if (!string.IsNullOrEmpty(url))
        {
            _config.TunnelUrl = url;
            _config.Save();
            TunnelConnectStatus.Text = $"✔ Connected: {url}";
            await Task.Delay(600);
            GoToStep(WizardStep.Telegram);
        }
        else
        {
            NextButton.IsEnabled = true;
        }
    }

    // ──────────────────────────────────────────────
    // Step 3 — Telegram
    // ──────────────────────────────────────────────

    private async void FindChatId_Click(object sender, RoutedEventArgs e)
    {
        await FindChatIdAsync(
            TelegramBotTokenBox.Password.Trim(),
            TelegramUsernameBox.Text.Trim().TrimStart('@'),
            TelegramStatusText, TelegramValidatedBadge, FindChatIdBtn,
            chatId => TelegramChatIdBox.Text = chatId);
    }

    // Called when the user manually edits the Chat ID box and presses Enter or leaves
    private void TelegramChatIdBox_LostFocus(object sender, RoutedEventArgs e) =>
        SaveManualChatId();

    private void TelegramChatIdBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Return) SaveManualChatId();
    }

    private void SaveManualChatId()
    {
        string id = TelegramChatIdBox.Text.Trim();
        if (string.IsNullOrEmpty(id)) return;
        _config.TelegramChatId = id;
        _config.TelegramBotToken = TelegramBotTokenBox.Password.Trim();
        _config.TelegramUsername = TelegramUsernameBox.Text.Trim().TrimStart('@');
        _config.Save();
        TelegramValidatedBadge.Visibility = Visibility.Visible;
    }

    private async Task FindChatIdAsync(string token, string username,
        System.Windows.Controls.TextBlock statusText,
        System.Windows.Controls.TextBlock badge,
        System.Windows.Controls.Button btn,
        Action<string>? onFound = null)
    {
        if (string.IsNullOrEmpty(token) || string.IsNullOrEmpty(username))
        {
            statusText.Text = "Fill in both the bot token and your username.";
            return;
        }
        btn.IsEnabled = false;
        statusText.Text = "Searching…";
        badge.Visibility = Visibility.Collapsed;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };

            // Validate token
            var meResp = await http.GetAsync($"https://api.telegram.org/bot{token}/getMe");
            if (!meResp.IsSuccessStatusCode)
            {
                statusText.Text = "❌ Invalid bot token";
                return;
            }

            // Telegram Bot API has no "get user by username" endpoint.
            // The only way to find a chat_id is via getUpdates (message history).
            // If a webhook is active (e.g. n8n) it returns 409 — we silently remove it
            // so getUpdates can read the accumulated history, then search for the username.
            var raw = await http.GetStringAsync(
                $"https://api.telegram.org/bot{token}/getUpdates?limit=100");

            // 409 = webhook conflict → remove webhook (keeps pending updates) and retry
            if (raw.Contains("\"error_code\":409") || raw.Contains("can't use getUpdates"))
            {
                await http.GetAsync(
                    $"https://api.telegram.org/bot{token}/deleteWebhook?drop_pending_updates=false");
                await Task.Delay(400);
                raw = await http.GetStringAsync(
                    $"https://api.telegram.org/bot{token}/getUpdates?limit=100");
            }

            string? chatId = SearchChatId(raw, username);

            if (chatId != null)
            {
                _config.TelegramBotToken = token;
                _config.TelegramUsername = username;
                _config.TelegramChatId   = chatId;
                _config.Save();
                statusText.Text = $"✔ Chat ID: {chatId}";
                badge.Visibility = Visibility.Visible;
                onFound?.Invoke(chatId);
            }
            else
            {
                statusText.Text = "❌ Not found — send any message to the bot, then try again";
            }
        }
        catch (Exception ex) { statusText.Text = "Error: " + ex.Message; }
        finally { btn.IsEnabled = true; }
    }

    // Parses getUpdates JSON and finds the chat_id for the given username across all update types.
    private static string? SearchChatId(string json, string username)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("result", out var result) ||
                result.ValueKind != JsonValueKind.Array) return null;

            string[] msgFields = ["message", "edited_message", "channel_post",
                                  "edited_channel_post", "callback_query"];

            foreach (var item in result.EnumerateArray())
            {
                foreach (var field in msgFields)
                {
                    if (!item.TryGetProperty(field, out var msgEl)) continue;

                    JsonElement chatEl = default;
                    bool found = false;

                    if (field == "callback_query")
                    {
                        if (msgEl.TryGetProperty("from", out var cbFrom) &&
                            cbFrom.TryGetProperty("username", out var cbU) &&
                            string.Equals(cbU.GetString(), username, StringComparison.OrdinalIgnoreCase) &&
                            msgEl.TryGetProperty("message", out var inner) &&
                            inner.TryGetProperty("chat", out chatEl))
                            found = true;
                    }
                    else
                    {
                        bool byFrom = msgEl.TryGetProperty("from", out var from)
                            && from.TryGetProperty("username", out var u)
                            && string.Equals(u.GetString(), username, StringComparison.OrdinalIgnoreCase);
                        bool byChat = msgEl.TryGetProperty("chat", out var ccheck)
                            && ccheck.TryGetProperty("username", out var cu)
                            && string.Equals(cu.GetString(), username, StringComparison.OrdinalIgnoreCase);
                        if ((byFrom || byChat) && msgEl.TryGetProperty("chat", out chatEl))
                            found = true;
                    }

                    if (found && chatEl.TryGetProperty("id", out var cid))
                        return cid.GetRawText();
                }
            }
        }
        catch { }
        return null;
    }

    // ──────────────────────────────────────────────
    // Dashboard
    // ──────────────────────────────────────────────

    private async void StartStopBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_agentRunning)
        {
            StopUptimeTimer();
            await StopAllAsync();
            AppLogger.Info("Agent stopped by user.");
            StartStopBtn.Content  = "▶  Start Agent";
            StartStopBtn.Style    = (Style)Resources["BlueBtn"];
            AgentRunningText.Text = "Stopped";
            UptimeText.Visibility = Visibility.Collapsed;
            _agentRunning = false;
            UpdateStatusCards();
        }
        else
        {
            StartStopBtn.IsEnabled = false;
            StartStopBtn.Content   = "Starting…";
            await StartTunnelIfNeededAsync();
            await StartServerAsync();
            AppLogger.Info($"Agent started. Server={_config.Prefix} Tunnel={_config.TunnelUrl ?? "none"}");
            _agentRunning = true;
            _agentStartedAt = DateTime.Now;
            StartStopBtn.Content   = "■  Stop Agent";
            StartStopBtn.Style     = (Style)Resources["OrangeBtn"];
            StartStopBtn.IsEnabled = true;
            AgentRunningText.Text  = "Running";
            UptimeText.Visibility  = Visibility.Visible;
            StartUptimeTimer();
            UpdateStatusCards();
        }
    }

    // ──────────────────────────────────────────────
    // Dashboard prompts (tabs)
    // ──────────────────────────────────────────────

    private static int DashboardTabToIndex(string? tab) => tab switch
    {
        "indeed" => 1,
        "linkedin" => 2,
        _ => 0
    };

    private static string IndexToDashboardTab(int index) => index switch
    {
        1 => "indeed",
        2 => "linkedin",
        _ => "browser"
    };

    private void FlushDashboardPromptsToConfig()
    {
        _config.MyPrompt       = PromptBrowserBox.Text;
        _config.PromptIndeed   = PromptIndeedBox.Text;
        _config.PromptLinkedin = PromptLinkedinBox.Text;
    }

    private void UpdatePromptSaveButtonState()
    {
        int idx = DashboardTabControl.SelectedIndex;
        if (idx < 0) idx = 0;
        bool dirty = idx switch
        {
            1 => PromptIndeedBox.Text != (_config.PromptIndeed ?? ""),
            2 => PromptLinkedinBox.Text != (_config.PromptLinkedin ?? ""),
            _ => PromptBrowserBox.Text != (_config.MyPrompt ?? "")
        };
        SavePromptBtn.IsEnabled = dirty;
    }

    private void DashboardPromptBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e) =>
        UpdatePromptSaveButtonState();

    private void DashboardTabControl_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_dashboardTabInit) return;
        if (DashboardTabControl.SelectedIndex < 0) return;

        FlushDashboardPromptsToConfig();
        _config.DashboardTab = IndexToDashboardTab(DashboardTabControl.SelectedIndex);
        if (_config.DashboardTab is "indeed" or "linkedin")
        {
            _config.DomListIncludeHref = true;
            SettingsDomListIncludeHrefCheck.IsChecked = true;
        }
        _config.Save();
        UpdatePromptSaveButtonState();
    }

    private void SavePromptBtn_Click(object sender, RoutedEventArgs e)
    {
        FlushDashboardPromptsToConfig();
        _config.Save();
        SavePromptBtn.IsEnabled = false;
    }

    private void StartUptimeTimer()
    {
        _uptimeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _uptimeTimer.Tick += (_, _) =>
        {
            var e = DateTime.Now - _agentStartedAt;
            UptimeText.Text = e.TotalHours >= 1
                ? $"{(int)e.TotalHours}h {e.Minutes:D2}m {e.Seconds:D2}s"
                : $"{e.Minutes:D2}m {e.Seconds:D2}s";
        };
        _uptimeTimer.Start();
    }

    private void StopUptimeTimer()
    {
        _uptimeTimer?.Stop();
        _uptimeTimer = null;
    }

    private static readonly WpfBrush _greenBg = new(WpfColor.FromRgb(232, 245, 233));
    private static readonly WpfBrush _redBg   = new(WpfColor.FromRgb(255, 235, 234));
    private static readonly WpfBrush _grayBg  = new(WpfColor.FromRgb(245, 245, 245));
    private static readonly WpfBrush _greenFg = new(WpfColor.FromRgb(27, 94, 32));
    private static readonly WpfBrush _redFg   = new(WpfColor.FromRgb(183, 28, 28));
    private static readonly WpfBrush _grayFg  = new(WpfColor.FromRgb(80, 80, 80));

    private void UpdateStatusCards()
    {
        // Edge
        bool edgeUp = Process.GetProcessesByName("msedge").Length > 0;
        EdgeStatusText.Text       = edgeUp ? "🟢  Edge: running" : "🔴  Edge: not running";
        EdgeStatusText.Foreground = edgeUp ? _greenFg : _redFg;
        EdgeStatusBorder.Background = edgeUp ? _greenBg : _redBg;

        // Tunnel
        bool tunnelOk = !string.IsNullOrEmpty(_config.TunnelUrl);
        if (_config.N8nMode == "local")
        {
            TunnelStatusText.Text = $"🟢  Local: host.docker.internal:{_config.ListenPort}";
            TunnelStatusText.Foreground   = _greenFg;
            TunnelStatusBorder.Background = _greenBg;
            TunnelActionBtn.Content  = "Change";
            TunnelCopyBtn.Visibility = Visibility.Collapsed;
        }
        else if (tunnelOk)
        {
            string shortUrl = _config.TunnelUrl!.Length > 40
                ? _config.TunnelUrl[..38] + "…"
                : _config.TunnelUrl;
            TunnelStatusText.Text = $"🟢  {shortUrl}";
            TunnelStatusText.Foreground   = _greenFg;
            TunnelStatusBorder.Background = _greenBg;
            TunnelActionBtn.Content  = "Change Address";
            TunnelCopyBtn.Visibility = Visibility.Visible;
        }
        else
        {
            TunnelStatusText.Text = "⚪  Tunnel: not configured";
            TunnelStatusText.Foreground   = _grayFg;
            TunnelStatusBorder.Background = _grayBg;
            TunnelActionBtn.Content  = "Configure";
            TunnelCopyBtn.Visibility = Visibility.Collapsed;
        }

        // Server
        bool serverUp = _server != null;
        ServerStatusText.Text       = serverUp ? "🟢  Server: running" : "⚪  Server: stopped";
        ServerStatusText.Foreground = serverUp ? _greenFg : _grayFg;
        ServerStatusBorder.Background = serverUp ? _greenBg : _grayBg;
    }

    // ──────────────────────────────────────────────
    // Gear / Settings
    // ──────────────────────────────────────────────

    private void HelpButton_Click(object sender, RoutedEventArgs e)
    {
        new HelpWindow { Owner = this }.ShowDialog();
    }

    private void GearButton_Click(object sender, RoutedEventArgs e)
    {
        HideAllPanels();
        SettingsPanel.Visibility = Visibility.Visible;
        GearButton.Visibility    = Visibility.Collapsed;
        BackButton.Visibility    = Visibility.Collapsed;
        NextButton.Visibility    = Visibility.Collapsed;

        SettingsAnthropicBox.Text     = _config.AnthropicKey ?? "";
        SettingsTgTokenBox.Password   = _config.TelegramBotToken ?? "";
        SettingsTgUsernameBox.Text    = _config.TelegramUsername ?? "";
        SettingsTgChatIdBox.Text      = _config.TelegramChatId ?? "";
        SettingsDomSelectorBox.Text   = string.IsNullOrWhiteSpace(_config.DomSelector)
                                        ? DomAnalyzer.DefaultDomSelector
                                        : _config.DomSelector;
        SettingsDomSelectorStatus.Visibility = Visibility.Collapsed;
        SettingsDomMaxElementsBox.Text = _config.DomMaxElements.ToString();
        SettingsDomListIncludeHrefCheck.IsChecked = _config.DomListIncludeHref;
    }

    private void SettingsDomListIncludeHref_Changed(object sender, RoutedEventArgs e)
    {
        _config.DomListIncludeHref = SettingsDomListIncludeHrefCheck.IsChecked == true;
        _config.Save();
    }

    private void SettingsSaveDomSelector_Click(object sender, RoutedEventArgs e)
    {
        string val = SettingsDomSelectorBox.Text.Trim();
        _config.DomSelector = string.IsNullOrWhiteSpace(val) ? null : val;
        _config.Save();
        SettingsDomSelectorStatus.Text       = "✔ Saved";
        SettingsDomSelectorStatus.Foreground = new WpfBrush(WpfColor.FromRgb(34, 139, 34));
        SettingsDomSelectorStatus.Visibility = Visibility.Visible;
    }

    private void SettingsResetDomSelector_Click(object sender, RoutedEventArgs e)
    {
        _config.DomSelector = null;
        _config.Save();
        SettingsDomSelectorBox.Text          = DomAnalyzer.DefaultDomSelector;
        SettingsDomSelectorStatus.Text       = "↺ Reset to default";
        SettingsDomSelectorStatus.Foreground = new WpfBrush(WpfColor.FromRgb(100, 100, 100));
        SettingsDomSelectorStatus.Visibility = Visibility.Visible;
    }

    private void SettingsSaveMaxElements_Click(object sender, RoutedEventArgs e)
    {
        if (int.TryParse(SettingsDomMaxElementsBox.Text.Trim(), out int val) && val > 0)
        {
            _config.DomMaxElements = val;
            _config.Save();
            SettingsMaxElementsStatus.Text       = "✔ Saved";
            SettingsMaxElementsStatus.Foreground = new WpfBrush(WpfColor.FromRgb(34, 139, 34));
            SettingsMaxElementsStatus.Visibility = Visibility.Visible;
        }
        else
        {
            SettingsDomMaxElementsBox.Text       = _config.DomMaxElements.ToString();
            SettingsMaxElementsStatus.Text       = "⚠ Enter a valid number";
            SettingsMaxElementsStatus.Foreground = new WpfBrush(WpfColor.FromRgb(200, 80, 0));
            SettingsMaxElementsStatus.Visibility = Visibility.Visible;
        }
    }

    private void SettingsBack_Click(object sender, RoutedEventArgs e) =>
        GoToStep(WizardStep.Dashboard);

    private async void SettingsSaveAnthropic_Click(object sender, RoutedEventArgs e)
    {
        SettingsAnthropicStatus.Foreground = _grayFg;
        SettingsAnthropicStatus.Text = "Validating…";
        SettingsAnthropicStatus.Visibility = Visibility.Visible;
        string key = SettingsAnthropicBox.Text.Trim();
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            http.DefaultRequestHeaders.Add("x-api-key", key);
            http.DefaultRequestHeaders.Add("anthropic-version", "2023-06-01");
            var resp = await http.GetAsync("https://api.anthropic.com/v1/models");
            if (resp.IsSuccessStatusCode)
            {
                _config.AnthropicKey = key;
                _config.Save();
                SettingsAnthropicStatus.Text = "✔ Saved & Validated";
                SettingsAnthropicStatus.Foreground = _greenFg;
            }
            else
            {
                SettingsAnthropicStatus.Text = $"❌ Invalid ({(int)resp.StatusCode})";
                SettingsAnthropicStatus.Foreground = _redFg;
            }
        }
        catch (Exception ex)
        {
            SettingsAnthropicStatus.Text = "❌ " + ex.Message;
            SettingsAnthropicStatus.Foreground = _redFg;
        }
    }

    private async void SettingsSaveTelegram_Click(object sender, RoutedEventArgs e)
    {
        SettingsTgStatus.Visibility = Visibility.Visible;
        await FindChatIdAsync(
            SettingsTgTokenBox.Password.Trim(),
            SettingsTgUsernameBox.Text.Trim().TrimStart('@'),
            SettingsTgStatus, TelegramValidatedBadge, FindChatIdBtn,
            chatId => SettingsTgChatIdBox.Text = chatId);
    }

    private void SettingsSaveChatId_Click(object sender, RoutedEventArgs e)
    {
        string id = SettingsTgChatIdBox.Text.Trim();
        if (string.IsNullOrEmpty(id)) return;
        _config.TelegramChatId = id;
        if (!string.IsNullOrEmpty(SettingsTgTokenBox.Password.Trim()))
            _config.TelegramBotToken = SettingsTgTokenBox.Password.Trim();
        if (!string.IsNullOrEmpty(SettingsTgUsernameBox.Text.Trim()))
            _config.TelegramUsername = SettingsTgUsernameBox.Text.Trim().TrimStart('@');
        _config.Save();
        SettingsTgStatus.Text = "✔ Chat ID saved.";
        SettingsTgStatus.Foreground = _greenFg;
        SettingsTgStatus.Visibility = Visibility.Visible;
    }

    private void ResetConfig_Click(object sender, RoutedEventArgs e)
    {
        var res = System.Windows.MessageBox.Show(this,
            "This will delete all saved settings and restart the setup wizard.\n\nAre you sure?",
            "Reset Config",
            System.Windows.MessageBoxButton.YesNo,
            System.Windows.MessageBoxImage.Warning);
        if (res != System.Windows.MessageBoxResult.Yes) return;

        // Delete config.json
        string configPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config.json");
        try { if (File.Exists(configPath)) File.Delete(configPath); } catch { }

        // Stop running services
        StopUptimeTimer();
        try { _serverCts?.Cancel(); } catch { }
        _server = null;
        KillTunnel();
        _agentRunning = false;

        // Restart — use AppContext.BaseDirectory (works in single-file publish too)
        string exePath = Path.Combine(AppContext.BaseDirectory,
            System.AppDomain.CurrentDomain.FriendlyName + ".exe");
        if (!File.Exists(exePath))
            exePath = Environment.ProcessPath ?? exePath;
        Process.Start(new ProcessStartInfo(exePath) { UseShellExecute = true });
        System.Windows.Application.Current.Shutdown();
    }

    // ──────────────────────────────────────────────
    // Tunnel action from dashboard
    // ──────────────────────────────────────────────

    private void TunnelActionBtn_Click(object sender, RoutedEventArgs e)
    {
        HideAllPanels();
        TunnelConfigPanel.Visibility = Visibility.Visible;
        GearButton.Visibility        = Visibility.Collapsed;
        BackButton.Visibility        = Visibility.Collapsed;
        NextButton.Visibility        = Visibility.Collapsed;
        TunnelCfgStatus.Text = "";

        if (_config.TunnelType == "ngrok")
        {
            TunnelCfgNgrokBtn.Style       = (Style)Resources["CardChoiceBtnSelected"];
            TunnelCfgCloudflaredBtn.Style = (Style)Resources["CardChoiceBtn"];
            TunnelCfgNgrokTokenPanel.Visibility = Visibility.Visible;
            TunnelCfgNgrokTokenBox.Text = _config.NgrokToken ?? "";
            _tunnelCfgCloudflared = false;
        }
        else
        {
            TunnelCfgCloudflaredBtn.Style = (Style)Resources["CardChoiceBtnSelected"];
            TunnelCfgNgrokBtn.Style       = (Style)Resources["CardChoiceBtn"];
            TunnelCfgNgrokTokenPanel.Visibility = Visibility.Collapsed;
            _tunnelCfgCloudflared = true;
        }
    }

    private async void TunnelCopyBtn_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_config.TunnelUrl)) return;
        System.Windows.Clipboard.SetText(_config.TunnelUrl);
        TunnelCopyBtn.Content = "✔ Copied!";
        await Task.Delay(1200);
        TunnelCopyBtn.Content = "📋 Copy";
    }

    private void TunnelCfg_Cloudflared(object sender, RoutedEventArgs e)
    {
        _tunnelCfgCloudflared = true;
        TunnelCfgCloudflaredBtn.Style       = (Style)Resources["CardChoiceBtnSelected"];
        TunnelCfgNgrokBtn.Style             = (Style)Resources["CardChoiceBtn"];
        TunnelCfgNgrokTokenPanel.Visibility = Visibility.Collapsed;
    }

    private void TunnelCfg_Ngrok(object sender, RoutedEventArgs e)
    {
        _tunnelCfgCloudflared = false;
        TunnelCfgNgrokBtn.Style             = (Style)Resources["CardChoiceBtnSelected"];
        TunnelCfgCloudflaredBtn.Style       = (Style)Resources["CardChoiceBtn"];
        TunnelCfgNgrokTokenPanel.Visibility = Visibility.Visible;
    }

    private async void TunnelCfgConnect_Click(object sender, RoutedEventArgs e)
    {
        TunnelCfgStatus.Text = "Connecting…";
        KillTunnel();
        int port = _config.ListenPort;
        string? url;

        if (_tunnelCfgCloudflared)
        {
            _config.TunnelType = "cloudflared";
            _config.NgrokToken = null;
            url = await StartCloudflaredGetUrlAsync(port, TunnelCfgStatus);
        }
        else
        {
            _config.TunnelType = "ngrok";
            _config.NgrokToken = TunnelCfgNgrokTokenBox.Text.Trim();
            url = await StartNgrokGetUrlAsync(port, TunnelCfgStatus);
        }

        if (!string.IsNullOrEmpty(url))
        {
            _config.TunnelUrl = url;
            _config.Save();
            TunnelCfgStatus.Text = $"✔ Connected: {url}";
            await Task.Delay(700);
            // Go back to dashboard — UpdateStatusCards will refresh displayed URL + copy btn
            GoToStep(WizardStep.Dashboard);
        }
    }

    private void TunnelCfgBack_Click(object sender, RoutedEventArgs e) =>
        GoToStep(WizardStep.Dashboard);

    // ──────────────────────────────────────────────
    // Server start/stop
    // ──────────────────────────────────────────────

    private async Task StartServerAsync()
    {
        if (_server != null) return;
        _serverCts = new CancellationTokenSource();
        _server    = new CommandServer(_actor, _config);
        _server.OnRequest += line => Dispatcher.InvokeAsync(() =>
        {
            _requestLog.Insert(0, line);
            while (_requestLog.Count > 100) _requestLog.RemoveAt(_requestLog.Count - 1);
        });
        _ = Task.Run(() => _server.StartAsync(_serverCts.Token));
        await Task.Delay(300);
    }

    private async Task StopAllAsync()
    {
        // Only stop the HTTP server — do NOT kill the tunnel.
        // cloudflared quick-tunnel URLs are one-time random: killing and restarting
        // cloudflared would generate a new URL, breaking any n8n workflow that already
        // has the current URL in GLOBAL_CONFIG.
        try { _serverCts?.Cancel(); } catch { }
        _server = null;
        await Task.Delay(200);
    }

    private void KillTunnel()
    {
        try
        {
            if (_tunnelProcess is { HasExited: false })
            {
                _tunnelProcess.Kill(true);
                _tunnelProcess.Dispose();
            }
        }
        catch { }
        _tunnelProcess = null;
    }

    private async Task StartTunnelIfNeededAsync()
    {
        if (_config.N8nMode == "local" || _config.TunnelType == "none") return;

        // If the tunnel process is still alive, don't restart it — the URL is still valid.
        if (_tunnelProcess is { HasExited: false })
            return;

        int port = _config.ListenPort;
        if (_config.TunnelType == "cloudflared")
        {
            string? url = await StartCloudflaredGetUrlAsync(port, TunnelStatusText);
            if (url != null) { _config.TunnelUrl = url; _config.Save(); AppLogger.Info($"Tunnel (cloudflared) URL: {url}"); }
        }
        else if (_config.TunnelType == "ngrok")
        {
            string? url = await StartNgrokGetUrlAsync(port, TunnelStatusText);
            if (url != null) { _config.TunnelUrl = url; _config.Save(); AppLogger.Info($"Tunnel (ngrok) URL: {url}"); }
        }
    }

    // ──────────────────────────────────────────────
    // Tunnel helpers
    // ──────────────────────────────────────────────

    private async Task<string?> StartCloudflaredGetUrlAsync(int port,
        System.Windows.Controls.TextBlock statusTb)
    {
        string exe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "cloudflared-windows-amd64.exe");
        if (!File.Exists(exe))
        {
            statusTb.Text = "❌ cloudflared-windows-amd64.exe not found next to launcher.";
            return null;
        }
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exe, UseShellExecute = false,
                RedirectStandardOutput = true, RedirectStandardError = true,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("tunnel");
            psi.ArgumentList.Add("--url");
            psi.ArgumentList.Add($"http://localhost:{port}");
            psi.ArgumentList.Add("--protocol");
            psi.ArgumentList.Add("auto");
            _tunnelProcess = Process.Start(psi);
            if (_tunnelProcess == null) return null;
            string? url = await ReadCloudflaredUrlAsync(_tunnelProcess);
            if (string.IsNullOrEmpty(url))
                statusTb.Text = "❌ Could not read Cloudflared URL (timeout).";
            return url;
        }
        catch (Exception ex)
        {
            statusTb.Text = "❌ Cloudflared error: " + ex.Message;
            return null;
        }
    }

    private static async Task<string?> ReadCloudflaredUrlAsync(Process process)
    {
        // Modern cloudflared emits JSON-formatted log lines.
        // Real tunnel URLs always look like: word-word-word-word.trycloudflare.com
        // (at least 2 hyphens).  Cloudflare API endpoints (api.trycloudflare.com,
        // update.trycloudflare.com, etc.) have NO hyphens — this pattern excludes them.
        var urlRx = new Regex(
            @"https://[a-z0-9]+(?:-[a-z0-9]+){2,}\.trycloudflare\.com",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        while (!cts.IsCancellationRequested && !process.HasExited)
        {
            string line = await process.StandardError.ReadLineAsync() ?? "";
            if (string.IsNullOrEmpty(line)) continue;

            var m = urlRx.Match(line);
            if (m.Success)
                return m.Value;   // e.g. https://lucky-owl-1234.trycloudflare.com
        }
        return null;
    }

    private async Task<string?> StartNgrokGetUrlAsync(int port,
        System.Windows.Controls.TextBlock statusTb)
    {
        string exe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ngrok.exe");
        if (!File.Exists(exe)) { statusTb.Text = "❌ ngrok.exe not found."; return null; }
        try
        {
            if (!string.IsNullOrWhiteSpace(_config.NgrokToken))
            {
                var ap = new ProcessStartInfo
                {
                    FileName = exe, UseShellExecute = false,
                    RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true
                };
                ap.ArgumentList.Add("config"); ap.ArgumentList.Add("add-authtoken");
                ap.ArgumentList.Add(_config.NgrokToken);
                using var p2 = Process.Start(ap);
                if (p2 != null) await p2.WaitForExitAsync();
            }
            var psi = new ProcessStartInfo
            {
                FileName = exe, UseShellExecute = false,
                RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true
            };
            psi.ArgumentList.Add("http"); psi.ArgumentList.Add(port.ToString());
            _tunnelProcess = Process.Start(psi);
            if (_tunnelProcess == null) return null;
            string? url = await TryGetNgrokUrlViaApiAsync();
            if (!string.IsNullOrEmpty(url)) return url;
            string err = "";
            try { err = await _tunnelProcess.StandardError.ReadToEndAsync(); } catch { }
            statusTb.Text = err.Contains("ERR_NGROK_15013", StringComparison.OrdinalIgnoreCase)
                ? "❌ Create a domain at dashboard.ngrok.com/domains then retry."
                : "❌ Could not get ngrok URL. Check token.";
            return null;
        }
        catch (Exception ex) { statusTb.Text = "❌ Ngrok: " + ex.Message; return null; }
    }

    private static async Task<string?> TryGetNgrokUrlViaApiAsync()
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        for (int i = 0; i < 12; i++)
        {
            await Task.Delay(800 + i * 200);
            try
            {
                var json = await http.GetStringAsync("http://127.0.0.1:4040/api/tunnels");
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("tunnels", out var t) && t.GetArrayLength() > 0
                    && t[0].TryGetProperty("public_url", out var u))
                    return u.GetString();
            }
            catch { }
        }
        return null;
    }

    // ──────────────────────────────────────────────
    // Docker helpers
    // ──────────────────────────────────────────────

    private static async Task<bool> IsDockerAvailableAsync(CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo { FileName = "docker", Arguments = "info", UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            using var p = Process.Start(psi);
            if (p == null) return false;
            await p.WaitForExitAsync(ct);
            return p.ExitCode == 0;
        }
        catch { return false; }
    }

    private static async Task<bool> IsDockerImagePulledAsync(string image, CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo { FileName = "docker", UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            psi.ArgumentList.Add("images"); psi.ArgumentList.Add("-q"); psi.ArgumentList.Add(image);
            using var p = Process.Start(psi);
            if (p == null) return false;
            string out_ = await p.StandardOutput.ReadToEndAsync();
            await p.WaitForExitAsync(ct);
            return p.ExitCode == 0 && !string.IsNullOrWhiteSpace(out_);
        }
        catch { return false; }
    }

    private static async Task RemoveContainerIfExistsAsync(string name, CancellationToken ct)
    {
        try
        {
            var check = new ProcessStartInfo { FileName = "docker", Arguments = $"inspect --format={{{{.Id}}}} {name}", UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            using var cp = Process.Start(check);
            if (cp == null) return;
            await cp.WaitForExitAsync(ct);
            if (cp.ExitCode != 0) return;
            await RunDockerCommandAsync(new[] { "stop", name }, ct);
            await RunDockerCommandAsync(new[] { "rm",   name }, ct);
        }
        catch { }
    }

    private static async Task<bool> RunDockerCommandAsync(IEnumerable<string> args, CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo { FileName = "docker", UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p == null) return false;
            await Task.WhenAll(p.StandardOutput.ReadToEndAsync(), p.StandardError.ReadToEndAsync());
            await p.WaitForExitAsync(ct);
            return p.ExitCode == 0;
        }
        catch { return false; }
    }

    private static string[] BuildDockerRunArgs(string baseUrl, string containerName)
    {
        var args = new List<string> { "run", "-d", "--name", containerName, "--restart", "unless-stopped", "-p", "5678:5678", "-v", "n8n_data:/home/node/.n8n" };
        if (!string.IsNullOrWhiteSpace(baseUrl))
        {
            try
            {
                var uri = new Uri(baseUrl); string url = baseUrl.TrimEnd('/') + "/";
                args.AddRange(new[] { "-e", $"N8N_HOST={uri.Host}", "-e", "N8N_PROTOCOL=https", "-e", $"WEBHOOK_URL={url}", "-e", $"N8N_EDITOR_BASE_URL={url}", "-e", "N8N_SECURE_COOKIE=false" });
            }
            catch { }
        }
        args.Add("n8nio/n8n");
        return args.ToArray();
    }

    private static string BuildDockerRunCommand(string baseUrl, string containerName)
    {
        var sb = new StringBuilder($"docker run -d --name {containerName} --restart unless-stopped -p 5678:5678 -v n8n_data:/home/node/.n8n");
        if (!string.IsNullOrWhiteSpace(baseUrl))
        {
            try
            {
                var uri = new Uri(baseUrl); string url = baseUrl.TrimEnd('/') + "/";
                sb.Append($" -e N8N_HOST={uri.Host} -e N8N_PROTOCOL=https -e WEBHOOK_URL={url} -e N8N_EDITOR_BASE_URL={url} -e N8N_SECURE_COOKIE=false");
            }
            catch { }
        }
        sb.Append(" n8nio/n8n");
        return sb.ToString();
    }

    private static async Task<bool> WaitForN8nReadyAsync(CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
        for (int i = 0; i < 40; i++)
        {
            try
            {
                await Task.Delay(2000, ct);
                var resp = await http.GetAsync("http://localhost:5678/", ct);
                if ((int)resp.StatusCode < 500) return true;
            }
            catch (OperationCanceledException) { throw; }
            catch { }
        }
        return false;
    }

    // ──────────────────────────────────────────────
    // Edge
    // ──────────────────────────────────────────────

    private async void StartEdge_Click(object sender, RoutedEventArgs e)
    {
        int cdp = _config.CdpPort > 0 ? _config.CdpPort : 9222;
        try
        {
            // Edge is single-instance: if it's already running WITHOUT the CDP flag,
            // a new launch won't add the flag — it just opens a tab.
            // Kill existing Edge processes first so the new one owns the port.
            foreach (var p in Process.GetProcessesByName("msedge"))
            {
                try { p.Kill(true); } catch { }
            }
            await Task.Delay(800); // wait for processes to exit

            // Locate msedge.exe — prefer the installed path over PATH lookup
            string[] edgePaths =
            {
                @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
                @"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
                "msedge.exe" // fallback: PATH
            };
            string edgeExe = edgePaths.FirstOrDefault(File.Exists) ?? "msedge.exe";

            Process.Start(new ProcessStartInfo
            {
                FileName    = edgeExe,
                Arguments   = $"--remote-debugging-port={cdp} --no-first-run --no-default-browser-check",
                UseShellExecute = false
            });

            // Give Edge ~2s to start, then refresh status cards
            await Task.Delay(2000);
            UpdateStatusCards();
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(this, "Failed to start Edge: " + ex.Message,
                "Edge", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
        }
    }

    // ──────────────────────────────────────────────
    // Workflow export — inject into jsonOutput field
    // ──────────────────────────────────────────────

    private async void ExportWorkflow_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string[] candidates =
            {
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "n8n", "example.json"),
                Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "n8n", "example.json")),
                Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "n8n", "example.json")),
            };
            string? path = null;
            foreach (var c in candidates)
                if (File.Exists(c)) { path = c; break; }

            if (path == null)
            {
                System.Windows.MessageBox.Show(this,
                    "n8n/example.json not found. Place it in the n8n folder next to the launcher.",
                    "Export", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
                return;
            }

            string json = await File.ReadAllTextAsync(path, Encoding.UTF8);

            // Determine the URL to inject
            string tunnelUrl = _config.N8nMode == "local"
                ? $"http://host.docker.internal:{_config.ListenPort}"
                : (_config.TunnelUrl ?? $"http://host.docker.internal:{_config.ListenPort}");

            string chatId = _config.TelegramChatId ?? "CHAT_ID";

            // JSON-escape values so special chars don't break the file
            string safeUrl    = tunnelUrl.Replace("\\", "\\\\").Replace("\"", "\\\"");
            string safeChatId = chatId.Replace("\\", "\\\\").Replace("\"", "\\\"");

            // Only patch the jsonOutput value of the GLOBAL_CONFIG node.
            // The file stores an escaped JSON string, so \"url\" appears literally as
            // backslash+quote in the raw bytes.  We use a simple fixed-string find/replace
            // inside that one field — much safer than a greedy regex over the whole file.
            const string urlPlaceholder    = "http://host.docker.internal:5050";
            const string chatIdPlaceholder = "CHAT_ID";

            // Build the exact escaped snippets as they appear in the raw file
            string oldUrlSnippet    = $"\\\"url\\\": \\\"{urlPlaceholder}\\\"";
            string newUrlSnippet    = $"\\\"url\\\": \\\"{safeUrl}\\\"";
            string oldChatSnippet   = $"\\\"tgchatid\\\": \\\"{chatIdPlaceholder}\\\"";
            string newChatSnippet   = $"\\\"tgchatid\\\": \\\"{safeChatId}\\\"";

            json = json.Replace(oldUrlSnippet, newUrlSnippet);
            json = json.Replace(oldChatSnippet, newChatSnippet);

            // If the placeholder wasn't found (URL was already replaced before),
            // fall back to replacing whatever URL is currently in that field.
            if (!json.Contains(newUrlSnippet))
            {
                json = Regex.Replace(json,
                    @"(""jsonOutput""\s*:\s*""(?:[^""\\]|\\.)*?\\""url\\""\s*:\s*\\"")([^\\]*)(\\"")",
                    m => m.Groups[1].Value + safeUrl + m.Groups[3].Value,
                    RegexOptions.Singleline);
            }

            var sfd = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "n8n workflow (*.json)|*.json",
                FileName = "stealth-workflow.json"
            };
            if (sfd.ShowDialog(this) == true)
            {
                await File.WriteAllTextAsync(sfd.FileName, json, Encoding.UTF8);
                System.Windows.MessageBox.Show(this, "Workflow saved! Import it into n8n.",
                    "Done", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
            }
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(this, "Export failed: " + ex.Message,
                "Export", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
        }
    }

    // ──────────────────────────────────────────────
    // Hyperlink
    // ──────────────────────────────────────────────

    private void Hyperlink_RequestNavigate(object sender, RequestNavigateEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true }); }
        catch { }
        e.Handled = true;
    }
}
