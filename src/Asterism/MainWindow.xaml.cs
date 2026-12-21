using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Forms;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Asterism.Core;

namespace Asterism;

public partial class MainWindow : Window, IHubShell
{
    private readonly AsterismEngine _engine;
    private readonly LocalApiServer? _apiServer;
    private readonly McpConnectorServer? _connector;
    /// <summary>The MCP connector, for the Settings page's status line; null when the API could not be set up.</summary>
    public McpConnectorServer? Connector => _connector;
    private readonly DispatcherTimer _refreshTimer;
    private readonly DispatcherTimer _updateTimer;
    private UpdateState _updateState;
    private UpdateInfo? _latestRelease;
    private bool _updateBusy;
    private readonly DispatcherTimer _toastTimer;
    private readonly NotifyIcon _trayIcon;
    private readonly ToolStripMenuItem _trayInboxItem;
    private OwnerInboxWindow? _ownerInbox;
    private string _lastPopupKind = "";
    private readonly ToolStripMenuItem _trayPauseItem;

    private HubStatusSnapshot _snapshot = new();
    private string _currentView = "dashboard";
    private string _lastTrayColor = "";
    private string _appliedTheme = "";
    private Icon? _currentTrayDrawingIcon;
    private bool _reallyQuitting;

    public AsterismEngine Engine => _engine;
    private ScheduleSnapshot? _schedules;
    public ScheduleSnapshot Schedules => _schedules = _engine.Schedules.ReadSnapshot(_schedules);
    public Window Window => this;
    public HubStatusSnapshot Snapshot => _snapshot;

    public MainWindow(AsterismEngine engine, bool startInTray)
    {
        InitializeComponent();
        _engine = engine;
        TxtVersion.Text = "v" + AppInfo.Version;
        TxtVersion.ToolTip = $"Asterism {AppInfo.Version}. Help → About shows the details; Settings → Check for updates looks for a newer one.";
        try
        {
            _apiServer = new LocalApiServer(_engine);
            _connector = new McpConnectorServer(_engine, _apiServer, AppInfo.Version);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _engine.LogLine("ERROR", $"Local HTTP API is unavailable: its token file could not be created ({ex.GetType().Name}).");
        }
        _engine.OnNotificationEvent += HandleEngineNotification;

        SourceInitialized += (_, _) =>
        {
            ThemeHelper.ApplyTitleBarTheme(this);
            ThemeHelper.ApplyRoundedCorners(this);
        };
        StateChanged += OnWindowStateChanged;

        // Native Windows system tray icon
        var menu = new ContextMenuStrip();
        menu.Items.Add("Open", null, (_, _) => Dispatcher.Invoke(RestoreFromTray));
        _trayInboxItem = new ToolStripMenuItem("Your inbox", null, (_, _) => Dispatcher.Invoke(ShowOwnerInbox));
        menu.Items.Add(_trayInboxItem);
        _trayPauseItem = new ToolStripMenuItem("Pause alerts", null, (_, _) => Dispatcher.Invoke(TogglePause));
        menu.Items.Add(_trayPauseItem);
        menu.Items.Add("Settings", null, (_, _) => Dispatcher.Invoke(() => { RestoreFromTray(); Navigate("settings"); }));
        menu.Items.Add("Open log", null, (_, _) => Dispatcher.Invoke(OpenLog));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Help", null, (_, _) => Dispatcher.Invoke(ShowHelp));
        menu.Items.Add("About Asterism", null, (_, _) => Dispatcher.Invoke(ShowAbout));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Quit", null, (_, _) => Dispatcher.Invoke(ConfirmQuit));

        _currentTrayDrawingIcon = TrayIconFactory.CreateStatusIcon("green");
        _trayIcon = new NotifyIcon
        {
            Icon = _currentTrayDrawingIcon,
            Text = "Asterism: starting...",
            ContextMenuStrip = menu,
            Visible = true
        };
        _trayIcon.DoubleClick += (_, _) => Dispatcher.Invoke(RestoreFromTray);
        _trayIcon.BalloonTipClicked += (_, _) => Dispatcher.Invoke(() =>
        {
            if (_lastPopupKind == "owner") { ShowOwnerInbox(); return; }
            RestoreFromTray();
            Navigate("dashboard");
        });

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.6) };
        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); AnimateToast(false); };

        ViewDashboard.Init(this);
        ViewRecipients.Init(this);
        ViewGroups.Init(this);
        ViewActivity.Init(this);
        ViewSettings.Init(this);
        ViewSchedules.Init(this);
        ViewInbox.Init(this);
        ViewPermissions.Init(this);

        SyncApiServer();
        _engine.Start();

        _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _refreshTimer.Tick += (_, _) => RefreshView();
        _refreshTimer.Start();

        // Update check: a minute after start, then whenever a day has passed since the last one.
        _updateState = UpdateState.Load(_engine.DataDir);
        _updateTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _updateTimer.Tick += (_, _) =>
        {
            _updateTimer.Interval = TimeSpan.FromMinutes(30);
            if (_engine.Config.Data.Settings.CheckForUpdates
                && TimeHelper.UnixNow() - _updateState.LastCheck >= Updates.CheckEverySeconds)
                _ = CheckForUpdatesAsync(manual: false);
        };
        _updateTimer.Start();

        RefreshView();

        if (startInTray)
            Hide();
    }

    // ----- Window frame ----------------------------------------------------------------------

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized && _engine.Config.Data.Settings.MinimizeToTray)
        {
            HideToTray();
            return;
        }

        // A maximized window that draws its own frame extends past the screen by the resize border: pad it back in.
        if (WindowState == WindowState.Maximized)
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            double x = (GetSystemMetrics(32) + GetSystemMetrics(92)) / dpi.DpiScaleX; // SM_CXSIZEFRAME + SM_CXPADDEDBORDER
            double y = (GetSystemMetrics(33) + GetSystemMetrics(92)) / dpi.DpiScaleY; // SM_CYSIZEFRAME + SM_CXPADDEDBORDER
            Root.Margin = new Thickness(x, y, x, y);
            BtnMaximize.Content = "❐";
            BtnMaximize.ToolTip = "Restore";
        }
        else
        {
            Root.Margin = new Thickness(0);
            BtnMaximize.Content = "□";
            BtnMaximize.ToolTip = "Maximize";
        }
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximizeClick(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnCloseClick(object sender, RoutedEventArgs e) => HideToTray();

    public void RestoreFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
        RefreshView();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_reallyQuitting)
        {
            e.Cancel = true;
            HideToTray();
            return;
        }
        _refreshTimer.Stop();
        _engine.OnNotificationEvent -= HandleEngineNotification;
        _ownerInbox?.Close();
        _connector?.Dispose();
        _apiServer?.Dispose();
        _trayIcon.Visible = false;
        _trayIcon.Dispose();
        _currentTrayDrawingIcon?.Dispose();
        base.OnClosing(e);
    }

    private void HideToTray()
    {
        Hide();
        if (!_engine.Config.Data.Settings.ShownTrayHint)
        {
            var res = _engine.Config.Update(c => c.Settings.ShownTrayHint = true);
            if (!res.Ok) _engine.LogLine("WARN", $"Could not save the tray hint setting: {res.Error}");
            ShowDesktopPopup("Asterism", "Asterism is still running in the tray.", ToolTipIcon.Info);
        }
    }

    private void ShowDesktopPopup(string title, string message, ToolTipIcon icon)
    {
        try
        {
            _trayIcon.ShowBalloonTip(4000, title, message, icon);
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException)
        {
            // The tray icon is already gone (closing).
        }
    }

    /// <summary>Opens the owner's inbox panel, or brings it forward when it is open.</summary>
    public void ShowOwnerInbox()
    {
        if (_ownerInbox is null || !_ownerInbox.IsLoaded)
        {
            _ownerInbox = new OwnerInboxWindow(_engine);
            _ownerInbox.Closed += (_, _) => _ownerInbox = null;
            _ownerInbox.Show();
        }
        else
        {
            if (_ownerInbox.WindowState == WindowState.Minimized) _ownerInbox.WindowState = WindowState.Normal;
            _ownerInbox.Rebuild(force: true);
        }
        _ownerInbox.Activate();
    }

    private void HandleEngineNotification(string kind, string summary)
    {
        if (kind == "owner")
        {
            // New items in the owner's inbox: the engine already applied the inbox's own notification and quiet-hours settings.
            Dispatcher.BeginInvoke(() => { _lastPopupKind = kind; ShowDesktopPopup("Asterism — For you", summary, ToolTipIcon.Info); });
            return;
        }
        var mode = (_engine.Config.Data.Settings.PopupMode ?? "failures").ToLowerInvariant();
        if (mode == "off") return;
        if (mode == "failures" && kind is not ("failure" or "warning")) return;

        var (title, icon) = kind switch
        {
            "failure" => ("Asterism — Delivery Failed", ToolTipIcon.Error),
            "warning" => ("Asterism — Check your agent apps", ToolTipIcon.Warning),
            _ => ("Asterism", ToolTipIcon.Info)
        };
        Dispatcher.BeginInvoke(() => { _lastPopupKind = kind; ShowDesktopPopup(title, summary, icon); });
    }

    /// <summary>The name of a recipient with unsaved changes, if any.</summary>
    public string? UnsavedRecipientName => ViewRecipients.UnsavedRecipientName;

    /// <summary>Starts a new copy of Asterism and quits this one (after a restore is staged).</summary>
    public void RestartForRestore()
    {
        bool isDefaultData = Path.GetFullPath(_engine.DataDir).TrimEnd('\\').Equals(Path.GetFullPath(TimeHelper.DefaultDataDir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        try { Program.RestartApp(_engine.DataDir, isDefaultData); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            _engine.LogLine("WARN", $"Asterism couldn't restart itself to apply the restore ({ex.Message}); it's applied the next time Asterism starts.");
            ShowToast("Couldn't restart Asterism. Quit and start it again to finish the restore.", error: true);
            return;
        }
        _reallyQuitting = true;
        Close();
        System.Windows.Application.Current.Shutdown();
    }

    private void ConfirmQuit()
    {
        RestoreFromTray();
        var question = ViewRecipients.UnsavedRecipientName is { } unsaved
            ? $"Changes to {unsaved} are not saved and will be lost.\n\nStop sending alerts and quit?"
            : "Stop sending alerts?";
        var answer = System.Windows.MessageBox.Show(this, question, "Quit Asterism", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;

        _reallyQuitting = true;
        Close();
        System.Windows.Application.Current.Shutdown();
    }

    // ----- Refresh ----------------------------------------------------------------------------

    /// <summary>Runs on every refresh, so turning the API on or off or changing its port works however the settings were changed.</summary>
    private void SyncApiServer()
    {
        var s = _engine.Config.Data.Settings;
        _apiServer?.Sync(s.ApiEnabled, s.ApiPort);
        _connector?.Sync(s.ConnectorEnabled, s.ConnectorPort);
    }

    public void RefreshNow() => RefreshView();

    private void RefreshView()
    {
        SyncApiServer();
        var snap = _engine.GetStatusSnapshot();
        _snapshot = snap;
        var settings = _engine.Config.Data.Settings;

        // Theme setting changed (in Settings or through the API).
        if (settings.Theme != _appliedTheme)
        {
            _appliedTheme = settings.Theme;
            ThemeHelper.ApplyTheme(System.Windows.Application.Current.Resources, settings.Theme);
        }

        // Sidebar status
        SidebarDot.State = snap.Color switch { "red" => "attention", "yellow" => "paused", _ => "running" };
        TxtSidebarState.Text = snap.StateWord switch
        {
            "paused, attention needed" => "Paused · attention needed",
            var w when w.Length > 0 => char.ToUpperInvariant(w[0]) + w[1..],
            _ => "Running"
        };
        BtnPause.Content = snap.Paused ? "▶ Resume Alerts" : "⏸ Pause Alerts";
        BtnPause.Style = (Style)FindResource(snap.Paused ? "BtnAmber" : "Btn");
        BtnPause.ToolTip = snap.Paused
            ? "Alerts are paused: folders are still watched and new files wait in the queue."
            : "Pause alerts. Folders are still watched; new files wait until you resume.";
        _trayPauseItem.Text = snap.Paused ? "Resume alerts" : "Pause alerts";
        SwLimits.IsChecked = settings.WakeGuardsEnabled;
        TxtLimits.Text = settings.WakeGuardsEnabled ? "On" : "Off: no limits";
        LimitsChip.SetResourceReference(Border.BorderBrushProperty, settings.WakeGuardsEnabled ? "LineBrush" : "AmberBrush");
        LimitsChip.ToolTip = settings.WakeGuardsEnabled
            ? "Wake limits are on: Asterism holds alerts when agents keep replying to each other or wake too often (see Wake Guards in Settings). Switch off for a busy brainstorm."
            : "Wake limits are off: no alert is held for loops or wake counts. Switch back on when the brainstorm is over.";

        if (_apiServer?.IsRunning == true)
        {
            TxtApiAddress.Text = $"127.0.0.1:{_apiServer.Port}";
            ApiDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "GreenBrush");
            ApiChip.ToolTip = CopyConnectionsTip;
        }
        else if (settings.ApiEnabled)
        {
            TxtApiAddress.Text = "API not running";
            ApiDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "RedBrush");
            ApiChip.ToolTip = "The local API is turned on but could not start (see the log). Click for Settings, Integrations.";
        }
        else
        {
            TxtApiAddress.Text = "API off";
            ApiDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Text3Brush");
            ApiChip.ToolTip = "The local HTTP API is off. Click for Settings, Integrations.";
        }

        if (Connector?.IsRunning == true)
        {
            TxtMcpAddress.Text = $"127.0.0.1:{settings.ConnectorPort}";
            McpDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "GreenBrush");
        }
        else if (settings.ConnectorEnabled)
        {
            TxtMcpAddress.Text = "Connector not running";
            McpDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "RedBrush");
        }
        else
        {
            TxtMcpAddress.Text = "Connector off";
            McpDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Text3Brush");
        }
        if (ConnectionInfoText() is not null)
            ApiChip.ToolTip = CopyConnectionsTip;
        ApiChip.ToolTip += " The MCP line shows the connector agents use to reach Asterism.";

        var recipients = _engine.Config.Data.Recipients;
        TxtNavRecCount.Text = $"{recipients.Count(r => r.Enabled)}/{recipients.Count}";
        TxtNavGroupCount.Text = _engine.Config.Data.Groups.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var dayAgo = TimeHelper.UnixNow() - 86400;
        var failed = snap.RecentAlerts.Count(a => a.Time >= dayAgo && (a.Blocked || a.AnyFailed));
        TxtNavActCount.Text = failed.ToString(System.Globalization.CultureInfo.InvariantCulture);
        NavActBadge.Visibility = failed > 0 ? Visibility.Visible : Visibility.Collapsed;
        var waiting = Schedules.Waiting.Count;
        TxtNavSchedCount.Text = waiting.ToString(System.Globalization.CultureInfo.InvariantCulture);
        NavSchedBadge.Visibility = waiting > 0 ? Visibility.Visible : Visibility.Collapsed;
        var keys = recipients.Count(r => r.Connector.Enabled && r.Connector.KeyHash.Length > 0);
        TxtNavKeyCount.Text = keys == 1 ? "1 key" : $"{keys} keys";

        var ownerCount = _engine.OwnerOpenCount();
        TxtNavInboxCount.Text = ownerCount.ToString(System.Globalization.CultureInfo.InvariantCulture);
        NavInboxBadge.Visibility = ownerCount > 0 ? Visibility.Visible : Visibility.Collapsed;

        // Tray
        _trayInboxItem.Text = ownerCount > 0 ? $"Your inbox ({ownerCount})" : "Your inbox";
        _trayInboxItem.Font = new System.Drawing.Font(_trayInboxItem.Font, ownerCount > 0 ? System.Drawing.FontStyle.Bold : System.Drawing.FontStyle.Regular);
        var fullTip = ownerCount > 0 ? $"{ownerCount} for you · {snap.Tooltip}" : snap.Tooltip;
        var tip = fullTip.Length > 63 ? fullTip[..60] + "..." : fullTip;
        _trayIcon.Text = tip;
        var trayKey = snap.Color + (ownerCount > 0 ? "+inbox" : "");
        if (trayKey != _lastTrayColor)
        {
            var nextIcon = TrayIconFactory.CreateStatusIcon(snap.Color, ownerCount > 0);
            var old = _currentTrayDrawingIcon;
            _trayIcon.Icon = nextIcon;
            _currentTrayDrawingIcon = nextIcon;
            old?.Dispose();
            _lastTrayColor = trayKey;
        }

        if (!IsVisible) return;
        switch (_currentView)
        {
            case "dashboard": ViewDashboard.Refresh(); break;
            case "recipients": ViewRecipients.Refresh(); break;
            case "groups": ViewGroups.Refresh(); break;
            case "activity": ViewActivity.Refresh(); break;
            case "settings": ViewSettings.Refresh(); break;
            case "schedules": ViewSchedules.Refresh(); break;
            case "inbox": ViewInbox.Refresh(); break;
            case "permissions": ViewPermissions.Refresh(); break;
        }
    }

    // ----- Navigation -------------------------------------------------------------------------

    private void OnNavChecked(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.RadioButton { Tag: string view }) return;
        if (ViewDashboard is null) return; // still loading the window
        if (_currentView == "recipients" && view != "recipients" && !ViewRecipients.CanLeave())
        {
            NavRecipients.IsChecked = true; // stay on the agent with unsaved changes
            return;
        }
        _currentView = view;
        ViewDashboard.Visibility = view == "dashboard" ? Visibility.Visible : Visibility.Collapsed;
        ViewRecipients.Visibility = view == "recipients" ? Visibility.Visible : Visibility.Collapsed;
        ViewGroups.Visibility = view == "groups" ? Visibility.Visible : Visibility.Collapsed;
        ViewActivity.Visibility = view == "activity" ? Visibility.Visible : Visibility.Collapsed;
        ViewSettings.Visibility = view == "settings" ? Visibility.Visible : Visibility.Collapsed;
        ViewSchedules.Visibility = view == "schedules" ? Visibility.Visible : Visibility.Collapsed;
        ViewInbox.Visibility = view == "inbox" ? Visibility.Visible : Visibility.Collapsed;
        ViewPermissions.Visibility = view == "permissions" ? Visibility.Visible : Visibility.Collapsed;
        RefreshView();
    }

    public void Navigate(string view)
    {
        // "groups" and "folders" open the Folders & Groups page at that tab.
        if (view is "groups" or "folders") ViewGroups.ShowTab(view);
        var target = view switch
        {
            "recipients" => NavRecipients,
            "groups" or "folders" => NavGroups,
            "activity" => NavActivity,
            "settings" => NavSettings,
            "schedules" => NavSchedules,
            "inbox" => NavInbox,
            "permissions" => NavPermissions,
            _ => NavDashboard
        };
        if (target.IsChecked == true) RefreshView();
        else target.IsChecked = true;
    }

    public void OpenRecipient(string recipientId)
    {
        Navigate("recipients");
        ViewRecipients.Select(recipientId);
    }

    public void OpenGroup(string groupId)
    {
        Navigate("groups");
        ViewGroups.Select(groupId);
    }

    public void NewSchedule(string? target, bool isGroup)
    {
        var w = new ScheduleEditorWindow(_engine, null, target, isGroup) { Owner = this };
        if (w.ShowDialog() == true) { ShowToast("Scheduled wake saved."); RefreshView(); }
    }

    public void EditSchedule(ScheduleConfig schedule)
    {
        var w = new ScheduleEditorWindow(_engine, schedule) { Owner = this };
        if (w.ShowDialog() == true) { ShowToast("Changes saved."); RefreshView(); }
    }

    public void GiveAccess(string? agent) => ViewPermissions.GiveAccess(agent);

    public void ShowSettings(string section)
    {
        Navigate("settings");
        ViewSettings.ShowSection(section);
    }

    public void ShowActivity(string alertId)
    {
        Navigate("activity");
        ViewActivity.Expand(alertId);
    }


    private void OnTogglePauseClick(object sender, RoutedEventArgs e) => TogglePause();

    private void OnLimitsClick(object sender, RoutedEventArgs e) => SetWakeLimits(SwLimits.IsChecked == true);

    public void SetWakeLimits(bool on)
    {
        var res = _engine.SetWakeGuards(on);
        if (!res.Ok) ShowToast($"Could not change wake limits: {res.Error}", error: true);
        else ShowToast(on ? "Wake limits on" : "Wake limits off: every alert goes out");
        RefreshView();
    }

    public void TogglePause()
    {
        var pause = !_engine.Config.Data.Settings.Paused;
        var res = _engine.SetPaused(pause);
        if (!res.Ok) ShowToast($"Could not change pause: {res.Error}", error: true);
        else ShowToast(pause ? "Alerts paused (still watching folders)" : "Alerts resumed");
        RefreshView();
    }

    private void OnApiChipClick(object sender, MouseButtonEventArgs e)
    {
        var text = ConnectionInfoText();
        if (text is null) ShowSettings("integrations");
        else CopyToClipboard(text, "Copied the connection details for agents");
    }

    private const string CopyConnectionsTip =
        "Click to copy the connection details for agents (every connection that is running, no keys). Right-click for Permissions.";

    private void OnApiChipRightClick(object sender, MouseButtonEventArgs e)
    {
        Navigate("permissions");
        e.Handled = true;
    }

    /// <summary>
    /// Connection details an agent needs, for every connection that is running, so the agent can pick one.
    /// Holds no keys or tokens. Null when neither connection is running.
    /// </summary>
    private string? ConnectionInfoText()
    {
        var lines = new List<string>();
        if (_apiServer?.IsRunning == true)
            lines.Add($"- Local HTTP API: http://127.0.0.1:{_apiServer.Port} . How to use it: http://127.0.0.1:{_apiServer.Port}/api/docs . " +
                      "Send your own agent key as 'Authorization: Bearer <key>' (the owner gives keys with API access on the Permissions page).");
        if (Connector?.IsRunning == true)
            lines.Add($"- MCP connector: http://127.0.0.1:{Connector.Port}/mcp (streamable HTTP). " +
                      "Send your connector key as 'Authorization: Bearer <key>'. Each agent has its own key; ask the owner for yours.");
        if (lines.Count == 0) return null;
        return "Asterism connections on this PC (use whichever suits you best):" + Environment.NewLine + string.Join(Environment.NewLine, lines);
    }

    // ----- Shared actions ---------------------------------------------------------------------

    public bool UpdateConfig(Action<HubConfig> change)
    {
        var res = _engine.Config.Update(change);
        if (!res.Ok) ShowToast(res.Error, error: true);
        return res.Ok;
    }

    public void OpenLog()
    {
        var logPath = Path.Combine(_engine.DataDir, HubLog.LogFileName);
        try
        {
            if (!File.Exists(logPath)) File.WriteAllText(logPath, "");
            Process.Start(new ProcessStartInfo(logPath) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
        {
            ShowToast($"Could not open the log: {ex.Message}", error: true);
        }
    }

    // ----- Updates --------------------------------------------------------------------------------

    public UpdateInfo? AvailableUpdate =>
        _latestRelease is { } u && Updates.IsNewer(u.Version, AppInfo.Version) && u.Version != _updateState.SkippedVersion ? u : null;

    public string? UpdateProgress { get; private set; }

    public string UpdateStatus => _updateBusy ? "Checking…"
        : _updateState.LastCheck <= 0 ? "Not checked yet."
        : $"Last checked {TimeHelper.FormatShortTime(_updateState.LastCheck)}: {_updateState.LastResult}";

    public void CheckForUpdatesNow() => _ = CheckForUpdatesAsync(manual: true);

    private async Task CheckForUpdatesAsync(bool manual)
    {
        if (_updateBusy) return;
        _updateBusy = true;
        RefreshNow();
        try
        {
            using var http = Updates.CreateClient(AppInfo.Version);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var latest = await Updates.FetchLatestAsync(http, cts.Token);
            _latestRelease = latest;
            _updateState.LastCheck = TimeHelper.UnixNow();
            bool newer = latest is not null && Updates.IsNewer(latest.Version, AppInfo.Version);
            _updateState.LastResult = newer ? $"Asterism {latest!.Version} is available." : $"up to date ({AppInfo.Version}).";
            if (newer && manual && latest!.Version == _updateState.SkippedVersion)
                _updateState.SkippedVersion = ""; // asking again un-skips it
            if (newer && AvailableUpdate is { } u && u.Version != _updateState.NotifiedVersion)
            {
                _updateState.NotifiedVersion = u.Version;
                _engine.LogLine("INFO", $"Asterism {u.Version} is available (this is {AppInfo.Version}).");
                // The Now page banner is the only place an update shows (no desktop notification).
                if (manual) ShowToast($"Asterism {u.Version} is available: update from the banner on the Now page");
            }
            else if (manual) ShowToast(newer ? $"Asterism {latest!.Version} is available" : $"Asterism is up to date ({AppInfo.Version})");
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or IOException)
        {
            _updateState.LastCheck = TimeHelper.UnixNow();
            _updateState.LastResult = "couldn't reach GitHub.";
            if (manual) ShowToast("Couldn't check for updates: GitHub couldn't be reached", error: true);
            else _engine.LogLine("WARN", $"Update check failed ({ex.GetType().Name}).");
        }
        finally
        {
            _updateState.Save(_engine.DataDir);
            _updateBusy = false;
            RefreshNow();
        }
    }

    public void SkipUpdate()
    {
        if (AvailableUpdate is not { } u) return;
        _updateState.SkippedVersion = u.Version;
        _updateState.Save(_engine.DataDir);
        ShowToast($"Skipped {u.Version}. Check now in Settings brings it back.");
        RefreshNow();
    }

    public async void InstallUpdate()
    {
        if (AvailableUpdate is not { } u || _updateBusy) return;
        var unsaved = ViewRecipients.UnsavedRecipientName is { } n ? $"\n\nChanges to {n} are not saved and will be lost." : "";
        var answer = System.Windows.MessageBox.Show(this,
            $"Download Asterism {u.Version} from GitHub and install it?\n\nAsterism closes while the installer runs, then starts again. Windows will ask for permission to install.{unsaved}",
            "Update Asterism", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;

        _updateBusy = true;
        UpdateProgress = $"Downloading Asterism {u.Version}…";
        RefreshNow();
        string path;
        try
        {
            using var http = Updates.CreateClient(AppInfo.Version);
            int lastShown = -1;
            var progress = new Progress<double>(f =>
            {
                int pct = (int)(f * 100);
                if (pct / 5 == lastShown / 5) return; // every 5% is plenty
                lastShown = pct;
                UpdateProgress = $"Downloading Asterism {u.Version}… {pct}%";
                RefreshNow();
            });
            path = await Updates.DownloadAsync(http, u, Path.Combine(_engine.DataDir, "updates"), CancellationToken.None, progress);
            UpdateProgress = $"Installing Asterism {u.Version}…";
            RefreshNow();
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            _updateBusy = false;
            UpdateProgress = null;
            RefreshNow();
            _engine.LogLine("ERROR", $"Update download failed: {ex.Message}");
            ShowToast(ex is InvalidDataException ? "The download didn't match the release's checksum, so it was deleted" : "Couldn't download the update", error: true);
            return;
        }

        _engine.LogLine("INFO", $"Installing Asterism {u.Version} (SHA-256 checked); Asterism closes and starts again afterwards.");
        // The lock is kept until the installer has really started (Windows' permission prompt accepted). A refused
        // prompt leaves this copy running and still the only one for its data folder. Once it has started, the lock
        // is released at once, so the installer's own "is Asterism running?" check sees it gone.
        try
        {
            Process.Start(new ProcessStartInfo(path, "/SILENT /NORESTART") { UseShellExecute = true });
            Program.ReleaseInstanceLock();
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            _updateBusy = false;
            UpdateProgress = null;
            RefreshNow();
            _engine.LogLine("WARN", $"The update installer didn't start ({ex.Message}).");
            ShowToast("The installer didn't start (permission refused?). Asterism keeps running; restart it to update later.", error: true);
            return;
        }
        _reallyQuitting = true;
        Close();
        System.Windows.Application.Current.Shutdown();
    }

    public void CopyToClipboard(string text, string toast)
    {
        try
        {
            System.Windows.Clipboard.SetText(text);
            ShowToast(toast);
        }
        catch (ExternalException)
        {
            ShowToast("The clipboard is busy; try again.", error: true);
        }
    }

    private RecipientConfig? FindRecipient(string id) => _engine.Config.Data.Recipients.FirstOrDefault(r => r.Id == id);

    /// <summary>Checks a new recipient name: allowed characters and not already used.</summary>
    private bool CheckNewName(string name, string title, string? selfId = null)
    {
        string? problem = null;
        if (!ConfigStore.IsValidRecipientName(name, out var reason)) problem = reason;
        else if (_engine.Config.Data.Recipients.Any(r => r.Id != selfId && r.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            problem = $"An agent named '{name}' already exists.";
        if (problem is null) return true;
        System.Windows.MessageBox.Show(this, problem, title, MessageBoxButton.OK, MessageBoxImage.Warning);
        return false;
    }

    public void AddRecipient()
    {
        var w = new AddAgentWindow(this) { Owner = this };
        if (w.ShowDialog() != true || w.AddedId is not { } id) return;
        ShowToast($"Added agent '{FindRecipient(id)?.Name}'");
        OpenRecipient(id);
    }

    public void ToggleRecipientEnabled(string recipientId)
    {
        var rec = FindRecipient(recipientId);
        if (rec is null) return;
        bool enable = !rec.Enabled;
        if (UpdateConfig(c => c.Recipients.First(r => r.Id == recipientId).Enabled = enable))
        {
            _engine.LogLine("INFO", enable ? $"Agent '{rec.Name}' enabled." : $"Agent '{rec.Name}' disabled.");
            ShowToast(enable ? $"{rec.Name} enabled — alerts resumed" : $"{rec.Name} disabled — no alerts until enabled again");
        }
        RefreshView();
    }

    public void DuplicateRecipient(string recipientId)
    {
        var src = FindRecipient(recipientId);
        if (src is null) return;
        var newName = InputDialogs.AskText(this, "Duplicate Agent", "Name for the duplicate agent:", $"{src.Name} Copy");
        if (string.IsNullOrWhiteSpace(newName)) return;
        var clean = newName.Trim();
        if (!CheckNewName(clean, "Duplicate Agent")) return;

        // The copy keeps the folders and options but starts turned off, with nothing that would reach the original's session or inbox.
        var clone = ConfigStore.CloneRecipient(src);
        clone.Id = ConfigStore.NewId();
        clone.Name = clean;
        clone.DisplayNames = [clean];
        clone.Enabled = false;
        clone.Delivery.SessionWake.Enabled = false;
        clone.Delivery.SessionWake.Target = "";
        clone.Delivery.SessionWake.Note = "";
        clone.Delivery.SessionWake.BackupEmailOnFailure = false;
        clone.Delivery.Email.Enabled = false;
        clone.Delivery.Email.Address = "";
        clone.Delivery.BoxFile.Folder = "";
        clone.Connector = new ConnectorAccess(); // a copy never shares the original's key or access
        clone.Heartbeat = new HeartbeatConfig
        {
            Enabled = false,
            Path = ConfigStore.DefaultHeartbeatPath(clean, _engine.Config.Data.Settings.HeartbeatsRoot),
            StaleSeconds = src.Heartbeat.StaleSeconds
        };
        if (!UpdateConfig(c => c.Recipients.Add(clone))) return;
        _engine.LogLine("INFO", $"Agent '{src.Name}' duplicated as '{clean}' (turned off).");
        ShowToast($"Duplicated '{src.Name}' as '{clean}' (starts disabled, with no session or email)");
        OpenRecipient(clone.Id);
    }

    public void RenameRecipient(string recipientId)
    {
        var rec = FindRecipient(recipientId);
        if (rec is null) return;
        var newName = InputDialogs.AskText(this, "Rename Agent", "Enter a new name:", rec.Name);
        if (string.IsNullOrWhiteSpace(newName)) return;
        var clean = newName.Trim();
        if (clean == rec.Name) return;
        if (!CheckNewName(clean, "Rename Agent", rec.Id)) return;
        var oldName = rec.Name;
        if (!UpdateConfig(c =>
        {
            var target = c.Recipients.First(r => r.Id == recipientId);
            target.Name = clean;
            target.DisplayNames = target.DisplayNames.Where(d => !d.Equals(oldName, StringComparison.OrdinalIgnoreCase))
                .Prepend(clean).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        })) return;
        _engine.SyncRecipientNames(); // carries history, queue and rate limits to the new name
        _engine.LogLine("INFO", $"Agent '{oldName}' renamed to '{clean}'.");
        ShowToast($"Renamed '{oldName}' to '{clean}'");
        RefreshView();
    }

    public void DeleteRecipient(string recipientId)
    {
        var rec = FindRecipient(recipientId);
        if (rec is null) return;
        var confirm = System.Windows.MessageBox.Show(this, $"Delete agent '{rec.Name}'?", "Delete Agent", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;
        if (!UpdateConfig(c => c.Recipients.RemoveAll(r => r.Id == recipientId))) return;
        _engine.LogLine("INFO", $"Agent '{rec.Name}' deleted.");
        ShowToast($"Deleted '{rec.Name}'");
        RefreshView();
    }

    /// <summary>Sends a harmless test through the recipient's session wake, or its email when the wake is not used.</summary>
    public async void SendTestAlert(string recipientId)
    {
        var rec = FindRecipient(recipientId);
        if (rec is null) return;
        var target = ConfigStore.CloneRecipient(rec);
        DeliveryResult res;
        string what;
        if (Platforms.SupportsSession(target.Provider) && target.Delivery.SessionWake.Enabled)
        {
            what = "Test wake";
            ShowToast($"Sending a test wake to {target.Name}…");
            res = await Task.Run(() => _engine.TestWake(target));
        }
        else if (target.Delivery.Email.Enabled)
        {
            what = "Test email";
            ShowToast($"Sending a test email to {target.Name}…");
            res = await Task.Run(() => _engine.TestEmail(target));
        }
        else
        {
            ShowToast($"{target.Name} has no delivery method turned on.", error: true);
            return;
        }
        ShowToast($"{what} → {target.Name}: {res.Status}. {res.Detail}", error: !res.Ok);
        RefreshView();
    }

    public async void SendWelcomeNote(string recipientId)
    {
        var rec = FindRecipient(recipientId);
        if (rec is null) return;
        var cfg = _engine.Config.CloneData(); // a copy: the note is written off the UI thread while settings may change
        var agent = ConfigStore.CloneRecipient(rec);
        var connections = ConnectionInfoText();
        try
        {
            var path = await Task.Run(() => GuidedSetup.WriteWelcomeNoteFor(cfg, agent, TimeHelper.NowEastern(), connections, GoogleDriveResolver.ResolveDrivePath));
            _engine.LogLine("INFO", $"Welcome note written for '{agent.Name}': {path}");
            if (FindRecipient(recipientId)?.WelcomePending == true)
                _engine.Config.Update(c => { if (c.Recipients.FirstOrDefault(r => r.Id == recipientId) is { } r) r.WelcomePending = false; });
            ShowToast(Snapshot.Paused
                ? $"Welcome note written for {agent.Name}. Alerts are paused, so it goes out when you resume."
                : $"Welcome note sent to {agent.Name}. Its alert also tests that {agent.Name} can be reached.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            ShowToast($"Couldn't write the welcome note for {agent.Name}: {ex.Message}", error: true);
        }
        RefreshView();
    }

    public void ShowRecipientMenu(string recipientId, FrameworkElement placementTarget, bool atMouse)
    {
        var rec = FindRecipient(recipientId);
        if (rec is null) return;
        var menu = new System.Windows.Controls.ContextMenu
        {
            PlacementTarget = placementTarget,
            Placement = atMouse ? System.Windows.Controls.Primitives.PlacementMode.MousePoint : System.Windows.Controls.Primitives.PlacementMode.Bottom
        };
        void Add(string header, Action action, bool danger = false)
        {
            var item = new System.Windows.Controls.MenuItem { Header = header, Tag = danger ? "danger" : null };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        Add("Edit settings", () => OpenRecipient(recipientId));
        Add("Send test alert", () => SendTestAlert(recipientId));
        Add("Send welcome note", () => SendWelcomeNote(recipientId));
        menu.Items.Add(new Separator());
        Add(rec.Enabled ? "Disable" : "Enable", () => ToggleRecipientEnabled(recipientId));
        Add("Duplicate…", () => DuplicateRecipient(recipientId));
        Add("Rename…", () => RenameRecipient(recipientId));
        menu.Items.Add(new Separator());
        Add("Delete", () => DeleteRecipient(recipientId), danger: true);
        menu.IsOpen = true;
    }

    // ----- Toast ------------------------------------------------------------------------------

    public void ShowToast(string message) => ShowToast(message, error: false);

    private void ShowToast(string message, bool error)
    {
        TxtToast.Text = message;
        Toast.SetResourceReference(BorderBrushProperty, error ? "RedLineBrush" : "AccentLineBrush");
        _toastTimer.Stop();
        _toastTimer.Interval = TimeSpan.FromSeconds(error ? 6 : 2.6);
        AnimateToast(true);
        _toastTimer.Start();
    }

    private void AnimateToast(bool show)
    {
        var duration = new Duration(TimeSpan.FromMilliseconds(200));
        Toast.BeginAnimation(OpacityProperty, new DoubleAnimation(show ? 1 : 0, duration));
        ToastShift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(show ? 0 : 10, duration));
    }

    // ----- Session picker drawer --------------------------------------------------------------

    private TaskCompletionSource<DiscoveredSession?>? _pickTask;
    private List<DiscoveredSession> _drawerSessions = [];
    private string _drawerKind = "";
    private string _drawerLabel = "";
    private List<(string Label, string Path)> _drawerPinned = [];
    private int _drawerGeneration;

    public Task<DiscoveredSession?> PickSessionAsync(string kind, string platformLabel, List<(string Label, string Path)> pinned)
    {
        _pickTask?.TrySetResult(null);
        _pickTask = new TaskCompletionSource<DiscoveredSession?>();
        _drawerKind = kind;
        _drawerLabel = platformLabel;
        _drawerPinned = pinned;
        TxtDrawerTitle.Text = $"Select {platformLabel} Session";
        TxtDrawerSearch.Text = "";
        ChkDrawerOlder.IsChecked = false;
        _drawerSessions = [];
        DrawerList.ItemsSource = null;
        DrawerOverlay.Visibility = Visibility.Visible;
        LoadDrawerSessions();
        return _pickTask.Task;
    }

    /// <summary>Reads the session lists off the window thread so large transcripts never freeze the window.</summary>
    private async void LoadDrawerSessions()
    {
        int generation = ++_drawerGeneration;
        TxtDrawerCount.Text = $"Looking for {_drawerLabel} sessions…";
        var kind = _drawerKind;
        var pinned = _drawerPinned;
        var found = await Task.Run(() => SessionDiscovery.Discover(kind, maxResults: 120, pinned));
        if (generation != _drawerGeneration || DrawerOverlay.Visibility != Visibility.Visible) return;
        _drawerSessions = found;
        ApplyDrawerFilter();
    }

    private void ApplyDrawerFilter()
    {
        var q = TxtDrawerSearch.Text.Trim();
        bool showOlder = ChkDrawerOlder.IsChecked == true;
        var filtered = _drawerSessions
            .Where(s => showOlder || !s.IsOlderThanDays(7))
            .Where(s => q.Length == 0
                || s.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                || s.Id.Contains(q, StringComparison.OrdinalIgnoreCase)
                || s.Status.Contains(q, StringComparison.OrdinalIgnoreCase)
                || s.Folder.Contains(q, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(s => s.IsRunning)
            .Select(s => new SessionVm { Session = s })
            .ToList();
        DrawerList.ItemsSource = filtered;
        int hiddenOld = showOlder ? 0 : _drawerSessions.Count(s => s.IsOlderThanDays(7));
        TxtDrawerCount.Text = filtered.Count == 0
            ? $"No matching {_drawerLabel} sessions found."
            : hiddenOld > 0 ? $"{filtered.Count} sessions ({hiddenOld} older than 7 days hidden)" : $"{filtered.Count} sessions";
    }

    private void CloseDrawer(DiscoveredSession? picked)
    {
        DrawerOverlay.Visibility = Visibility.Collapsed;
        _drawerGeneration++;
        var task = _pickTask;
        _pickTask = null;
        task?.TrySetResult(picked);
    }

    private void OnSessionOptionClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: SessionVm vm }) CloseDrawer(vm.Session);
    }

    private void OnDrawerBackdropClick(object sender, MouseButtonEventArgs e) => CloseDrawer(null);
    private void OnDrawerPanelMouseDown(object sender, MouseButtonEventArgs e) => e.Handled = true;
    private void OnDrawerCloseClick(object sender, RoutedEventArgs e) => CloseDrawer(null);
    private void OnDrawerRefreshClick(object sender, RoutedEventArgs e) => LoadDrawerSessions();
    private void OnDrawerSearchChanged(object sender, TextChangedEventArgs e) => ApplyDrawerFilter();
    private void OnDrawerFilterChanged(object sender, RoutedEventArgs e) => ApplyDrawerFilter();

    // ----- Help and About ------------------------------------------------------------------------

    private HelpWindow? _helpWindow;
    private AboutWindow? _aboutWindow;

    private void OnHelpMenuClick(object sender, RoutedEventArgs e)
    {
        var menu = new System.Windows.Controls.ContextMenu { PlacementTarget = BtnHelp, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        var help = new System.Windows.Controls.MenuItem { Header = "Help", InputGestureText = "F1" };
        help.Click += (_, _) => ShowHelp();
        var about = new System.Windows.Controls.MenuItem { Header = "About Asterism" };
        about.Click += (_, _) => ShowAbout();
        var setup = new System.Windows.Controls.MenuItem { Header = "Run guided setup…" };
        setup.Click += (_, _) => ShowGuidedSetup();
        menu.Items.Add(help);
        menu.Items.Add(setup);
        menu.Items.Add(about);
        menu.IsOpen = true;
    }

    private SetupWindow? _setupWindow;

    /// <summary>Opens the guided setup (one copy at a time). It adds to the current settings; nothing is removed.</summary>
    public void ShowGuidedSetup()
    {
        if (_setupWindow is { IsLoaded: true }) { Bring(_setupWindow); return; }
        RestoreFromTray();
        _setupWindow = new SetupWindow(this);
        _setupWindow.Closed += (_, _) => { _setupWindow = null; RefreshNow(); };
        Place(_setupWindow);
        _setupWindow.Show();
    }

    /// <summary>A first start: no agents, no folders and the setup never finished or skipped.</summary>
    public bool NeedsGuidedSetup()
    {
        var c = _engine.Config.Data;
        return !c.Settings.GuidedSetupDone && c.Recipients.Count == 0 && c.Settings.WatchFolders.Count == 0 && c.Groups.Count == 0;
    }

    /// <summary>Opens Help, or brings the open one forward: only one copy at a time.</summary>
    public void ShowHelp()
    {
        if (_helpWindow is { IsLoaded: true }) { Bring(_helpWindow); return; }
        _helpWindow = new HelpWindow(_engine);
        _helpWindow.Closed += (_, _) => _helpWindow = null;
        Place(_helpWindow);
        _helpWindow.Show();
    }

    /// <summary>Opens About, centered on the main window (or the screen when the window is hidden): one copy at a time.</summary>
    public void ShowAbout()
    {
        if (_aboutWindow is { IsLoaded: true }) { Bring(_aboutWindow); return; }
        _aboutWindow = new AboutWindow();
        _aboutWindow.Closed += (_, _) => _aboutWindow = null;
        Place(_aboutWindow);
        _aboutWindow.Show();
    }

    private void Place(Window w)
    {
        if (IsVisible && WindowState != WindowState.Minimized)
        {
            w.Owner = this;
            w.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else
        {
            w.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
    }

    private static void Bring(Window w)
    {
        if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
        w.Activate();
    }

    protected override void OnPreviewKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.F1)
        {
            ShowHelp();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && DrawerOverlay.Visibility == Visibility.Visible)
        {
            CloseDrawer(null);
            e.Handled = true;
        }
        base.OnPreviewKeyDown(e);
    }
}
