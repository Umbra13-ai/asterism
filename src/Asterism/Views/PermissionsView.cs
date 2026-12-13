using System.Windows;
using System.Windows.Controls;
using Asterism.Core;
using TextBox = System.Windows.Controls.TextBox;

namespace Asterism;

/// <summary>
/// The Permissions page: the local API and MCP connector addresses, and one row per agent with its key, when it last
/// connected, its access level, which doors its key opens (MCP, API) and whether its schedules need the owner's OK.
/// Keys are kept only as a fingerprint, so a key is shown once, when it is made.
/// </summary>
public sealed class PermissionsView : UserControl
{
    private IHubShell _shell = null!;
    private string _filter = "all";
    private string _signature = "";
    private readonly StackPanel _servers = new();
    private readonly WrapPanel _chips = new();
    private readonly StackPanel _table = new();

    public void Init(IHubShell shell)
    {
        _shell = shell;
        var note = Kit.Text("🔒 Keys are secrets. Asterism keeps only a fingerprint; a key is shown once, when you make it.", 11.5, "Text3Brush");
        Content = Kit.Page(Kit.Col(
            Kit.PageHeader("Permissions", "Connection addresses, agent keys, and what each agent may do.",
                Kit.Btn("Connector settings…", () => _shell.ShowSettings("integrations")),
                Kit.Btn("+ Give an agent access", () => GiveAccess(null), "BtnPrimary")),
            _servers,
            Kit.Col(_chips, note.Margin(2, 6, 0, 0)).Margin(0, 0, 0, 12),
            _table));
    }

    public void Refresh() => Refresh(false);

    private void Refresh(bool force)
    {
        if (_shell is null) return;
        var cfg = _shell.Engine.Config.Data;
        var s = cfg.Settings;
        var seen = string.Join(",", cfg.Recipients.Select(r => _shell.Engine.LastConnected(r.Name)?.ToString("F0") ?? ""));
        var sig = _shell.Engine.Config.Revision + "|" + _shell.Schedules.Revision + "|" + _filter + "|" + seen + "|" + Math.Floor(TimeHelper.UnixNow() / 60);
        if (!force && sig == _signature) return;
        _signature = sig;

        _servers.Children.Clear();
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 14) };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var api = ServerCard("Local API", s.ApiEnabled, $"http://127.0.0.1:{s.ApiPort}", "Agents with API access send their key as 'Authorization: Bearer <key>'. Docs: /api/docs");
        var mcp = ServerCard("MCP Connector", s.ConnectorEnabled, SettingsView.ConnectorAddress(s), "Streamable HTTP. Agents send their key as 'Authorization: Bearer <key>'.");
        Grid.SetColumn(mcp, 2);
        grid.Children.Add(api);
        grid.Children.Add(mcp);
        _servers.Children.Add(grid);

        bool HasKey(RecipientConfig r) => r.Connector.KeyHash.Length > 0 && r.Connector.Enabled;
        int nAll = cfg.Recipients.Count, nKey = cfg.Recipients.Count(HasKey), nFull = cfg.Recipients.Count(r => HasKey(r) && r.Connector.FullControl);
        int nOk = cfg.Recipients.Count(r => HasKey(r) && r.Connector.NeedsScheduleOk(s));
        _chips.Children.Clear();
        _chips.Children.Add(Kit.Chip($"All agents ({nAll})", "permFilter", _filter == "all", () => { _filter = "all"; Refresh(true); }));
        _chips.Children.Add(Kit.Chip($"With a key ({nKey})", "permFilter", _filter == "key", () => { _filter = "key"; Refresh(true); }));
        _chips.Children.Add(Kit.Chip($"Full control ({nFull})", "permFilter", _filter == "full", () => { _filter = "full"; Refresh(true); }));
        _chips.Children.Add(Kit.Chip($"Schedules need OK ({nOk})", "permFilter", _filter == "ok", () => { _filter = "ok"; Refresh(true); }));

        var rows = cfg.Recipients.Where(r => _filter switch
        {
            "key" => HasKey(r),
            "full" => HasKey(r) && r.Connector.FullControl,
            "ok" => HasKey(r) && r.Connector.NeedsScheduleOk(s),
            _ => true
        }).OrderByDescending(HasKey).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();

        _table.Children.Clear();
        var table = new StackPanel();
        table.Children.Add(TableRow(Kit.Text("AGENT", 10.5, "Text3Brush", true), Kit.Text("KEY & LAST CONNECTED", 10.5, "Text3Brush", true),
            Kit.Text("ACCESS", 10.5, "Text3Brush", true), Kit.Text("WHAT IT MAY DO", 10.5, "Text3Brush", true),
            Kit.Text("NEEDS OK", 10.5, "Text3Brush", true).Tip("Scheduled wakes this agent makes wait for your OK"), header: true));
        foreach (var r in rows) table.Children.Add(AgentRow(cfg, r));
        if (rows.Count == 0) table.Children.Add(Kit.Desc("No agents match this filter.").Margin(16, 12, 16, 12));
        _table.Children.Add(new Border { Child = table, Padding = new Thickness(0) }.Styled("Card"));
    }

    private Border ServerCard(string name, bool on, string address, string how)
    {
        var dot = new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, Margin = new Thickness(0, 0, 8, 0) }
            .Brush(System.Windows.Shapes.Shape.FillProperty, on ? "GreenBrush" : "Text3Brush");
        var left = Kit.Col(
            Kit.Row(dot, Kit.Text(name, 13.5, bold: true), Kit.Pill(on ? "On" : "Off", on ? "green" : "").Margin(8, 0, 0, 0)),
            Kit.Mono(address, 12, "Text2Brush").Margin(16, 4, 0, 0),
            Kit.Text(how, 11, "Text3Brush", wrap: true).Margin(16, 2, 0, 0));
        var right = on
            ? Kit.Btn("Copy", () => _shell.CopyToClipboard(address, $"{name} address copied."))
            : Kit.Btn("Turn on…", () => _shell.ShowSettings("integrations"));
        right.VerticalAlignment = VerticalAlignment.Center;
        right.Margin = new Thickness(12, 0, 0, 0);
        return Kit.Card(Kit.Split(left, right), 0);
    }

    private static Grid TableRow(UIElement agent, UIElement key, UIElement access, UIElement can, UIElement ok, bool header = false)
    {
        var g = new Grid { Margin = new Thickness(16, header ? 12 : 10, 16, header ? 10 : 10) };
        foreach (var w in new[] { 1.3, 2.1, 1.1, 2.1, 0.8 }) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w, GridUnitType.Star) });
        var cells = new[] { agent, key, access, can, ok };
        for (int i = 0; i < cells.Length; i++)
        {
            if (cells[i] is FrameworkElement fe) { fe.VerticalAlignment = VerticalAlignment.Center; if (i < 4) fe.Margin = new Thickness(0, 0, 10, 0); }
            Grid.SetColumn(cells[i], i);
            g.Children.Add(cells[i]);
        }
        return g;
    }

    private UIElement AgentRow(HubConfig cfg, RecipientConfig r)
    {
        var s = cfg.Settings;
        var c = r.Connector;
        bool hasKey = c.KeyHash.Length > 0;
        bool on = hasKey && c.Enabled;
        var doors = on ? string.Join(" + ", new[] { c.UseMcp ? "MCP" : null, c.UseApi ? "API" : null }.Where(x => x is not null)) : "";

        var avatar = new PlatformAvatar { Provider = r.Provider, Size = 26, Margin = new Thickness(0, 0, 10, 0) };
        var nameCol = Kit.Col(Kit.Text(r.Name, 12.5, bold: true), Kit.Text(r.Provider, 11, "Text3Brush"));
        if (doors.Length > 0) nameCol.Children.Add(Kit.Text("via " + doors, 11, "Text3Brush"));
        var agent = Kit.Row(avatar, nameCol);
        agent.Cursor = System.Windows.Input.Cursors.Hand;
        agent.ToolTip = $"{r.Name} · {r.Provider}. Click to open.";
        agent.MouseLeftButtonUp += (_, _) => _shell.OpenRecipient(r.Id);

        UIElement key;
        if (!hasKey)
            key = Kit.Row(Kit.Pill("No key"), Kit.Btn("Give access…", () => GiveAccess(r.Name)));
        else
        {
            var last = _shell.Engine.LastConnected(r.Name);
            key = Kit.Col(
                Kit.Mono("ast_…" + c.KeyHint, 12, "Text2Brush", false),
                Kit.Text(last is { } t ? "Last connected " + Kit.Relative(t, TimeHelper.UnixNow()) : "Not connected yet", 11, "Text3Brush"),
                Kit.Row(
                    Kit.Btn("Replace", () => Replace(r), tip: "Make a new key. The old one stops working at once."),
                    Kit.Btn("Doors", () => GiveAccess(r.Name, keepKey: true), tip: "Choose MCP, API or both for this key"),
                    Kit.Btn("Remove", () => RemoveKey(r), "BtnSmGhost")).Margin(0, 4, 0, 0));
        }

        var level = !on ? "off" : c.FullControl ? "full" : "limited";
        UIElement access = Kit.Pick([("off", "Off"), ("limited", "Limited"), ("full", "Full control")], level, v => SetLevel(r, v), 118);

        var can = new WrapPanel();
        if (!on) can.Children.Add(Kit.Text("Can't connect to Asterism (still gets alerts as usual).", 11.5, "Text3Brush", wrap: true));
        else if (c.FullControl)
        {
            can.Children.Add(Kit.Pill("Post notes"));
            can.Children.Add(Kit.Pill("Manage all agents & groups", "accent"));
            can.Children.Add(Kit.Pill("Schedules for anyone or groups", "accent"));
        }
        else
        {
            can.Children.Add(Kit.Pill("Post notes"));
            can.Children.Add(Kit.Pill("Own settings"));
            int waiting = _shell.Schedules.Waiting.Count(x => x.MadeBy.Equals(r.Name, StringComparison.OrdinalIgnoreCase));
            can.Children.Add(Kit.Pill(waiting > 0 ? $"Own schedules ({waiting} waiting)" : "Own schedules", waiting > 0 ? "amber" : "accent"));
        }

        UIElement ok = on
            ? Kit.Switch(c.NeedsScheduleOk(s), v => _shell.UpdateConfig(h => h.Recipients.First(x => x.Id == r.Id).Connector.SchedulesNeedOk = v),
                "On: schedules this agent makes or changes wait for your OK before they run.")
            : Kit.Text("—", 12, "Text3Brush");

        var row = TableRow(agent, key, access, can, ok);
        var wrap = new Border { Child = row, BorderThickness = new Thickness(0, 1, 0, 0) }.Brush(Border.BorderBrushProperty, "LineBrush");
        return wrap;
    }

    private void SetLevel(RecipientConfig r, string level)
    {
        if (level != "off" && r.Connector.KeyHash.Length == 0)
        {
            GiveAccess(r.Name, fullControl: level == "full");
            Refresh(true);
            return;
        }
        _shell.UpdateConfig(h =>
        {
            var c = h.Recipients.First(x => x.Id == r.Id).Connector;
            c.Enabled = level != "off";
            c.FullControl = level == "full";
        });
        _shell.ShowToast(level switch { "off" => $"{r.Name} can no longer connect.", "full" => $"{r.Name} has full control.", _ => $"{r.Name} has limited access." });
        Refresh(true);
    }

    /// <summary>The MCP client settings an agent pastes in: the connector address and its key as a header.</summary>
    internal static string McpSettingsJson(string mcpUrl, string key) =>
        "{\n  \"mcpServers\": {\n    \"asterism\": {\n      \"type\": \"http\",\n      \"url\": \"" + mcpUrl + "\",\n      \"headers\": { \"Authorization\": \"Bearer " + key + "\" }\n    }\n  }\n}";

    internal static Button TopAligned(Button b)
    {
        b.VerticalAlignment = VerticalAlignment.Top;
        return b;
    }

    private void RemoveKey(RecipientConfig r)
    {
        if (System.Windows.MessageBox.Show(_shell.Window, $"Remove {r.Name}'s key? It stops working at once. {r.Name} still gets alerts as usual.",
                "Remove key", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _shell.UpdateConfig(h =>
        {
            var c = h.Recipients.First(x => x.Id == r.Id).Connector;
            c.KeyHash = "";
            c.KeyHint = "";
            c.Enabled = false;
        });
        Refresh(true);
    }

    private void Replace(RecipientConfig r)
    {
        if (System.Windows.MessageBox.Show(_shell.Window, $"Make a new key for {r.Name}? The old key stops working at once.",
                "Replace key", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        GiveAccess(r.Name, newKeyNow: true);
    }

    public void GiveAccess(string? agent, bool keepKey = false, bool? fullControl = null, bool newKeyNow = false)
    {
        var w = new GiveAccessWindow(_shell, agent, keepKey, fullControl, newKeyNow) { Owner = _shell.Window };
        w.ShowDialog();
        Refresh(true);
    }
}

/// <summary>
/// Give an agent access: pick the agent, the doors its key opens (MCP, API or both) and its access level, make the
/// key, then copy it or a ready-to-paste MCP setting or API example. The key is shown only in this window.
/// </summary>
public sealed class GiveAccessWindow : Window
{
    private readonly IHubShell _shell;
    private string _agent;
    private string _doors;
    private bool _full;
    private bool _needOk;
    private bool _okTouched;
    private CheckBox _okBox = null!;
    private readonly bool _keepKey;
    private string? _key;
    private readonly ContentControl _body = new();

    public GiveAccessWindow(IHubShell shell, string? agent, bool keepKey, bool? fullControl, bool newKeyNow)
    {
        _shell = shell;
        var cfg = shell.Engine.Config.Data;
        var r = cfg.Recipients.FirstOrDefault(x => x.Name == agent) ?? cfg.Recipients.FirstOrDefault(x => x.Connector.KeyHash.Length == 0) ?? cfg.Recipients.FirstOrDefault();
        _agent = r?.Name ?? "";
        var c = r?.Connector ?? new ConnectorAccess();
        _doors = c.UseMcp && c.UseApi ? "both" : c.UseApi ? "api" : "mcp";
        _full = fullControl ?? c.FullControl;
        _needOk = c.NeedsScheduleOk(cfg.Settings);
        _keepKey = keepKey && c.KeyHash.Length > 0;

        Title = _keepKey ? "Change access" : "Give an agent access";
        Width = 640;
        SizeToContent = SizeToContent.Height;
        MaxHeight = 760;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        SetResourceReference(BackgroundProperty, "CanvasBrush");
        SetResourceReference(ForegroundProperty, "TextBrush");
        FontFamily = (System.Windows.Media.FontFamily)FindResource("SansFont");
        FontSize = 13;
        SourceInitialized += (_, _) => ThemeHelper.ApplyTitleBarTheme(this);
        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = new Border { Padding = new Thickness(24, 20, 24, 20), Child = _body } };
        if (newKeyNow) MakeKey(); else ShowForm();
    }

    private void ShowForm()
    {
        var cfg = _shell.Engine.Config.Data;
        var form = new StackPanel();
        form.Children.Add(Kit.PageHeader(Title, "The agent connects with its own key. You can change or remove access at any time on the Permissions page."));
        form.Children.Add(Kit.Label("Agent"));
        if (_keepKey) form.Children.Add(Kit.Text(_agent, 13, bold: true));
        else form.Children.Add(Kit.Row(Kit.Pick(cfg.Recipients.Select(x => (x.Name, x.Name)).ToList(), _agent, v => _agent = v, 200)));
        form.Children.Add(Kit.Label("Connects through").Margin(0, 14, 0, 5));
        form.Children.Add(Kit.Row(
            Kit.Seg("MCP connector", "doors", _doors == "mcp", () => _doors = "mcp"),
            Kit.Seg("Local API", "doors", _doors == "api", () => _doors = "api"),
            Kit.Seg("Both", "doors", _doors == "both", () => _doors = "both")));
        form.Children.Add(Kit.Desc("MCP suits agents whose app connects to MCP servers (Claude Code, Codex and others). The local API suits scripts and agents that make HTTP requests."));
        form.Children.Add(Kit.Label("Access").Margin(0, 14, 0, 5));
        // Until the owner ticks or clears it, the approval box follows the Settings default for the chosen level.
        var settings = _shell.Engine.Config.Data.Settings;
        _okBox = new CheckBox { Content = "Schedules this agent makes or changes wait for my OK", IsChecked = _needOk, Margin = new Thickness(0, 12, 0, 0) };
        _okBox.Click += (_, _) => { _needOk = _okBox.IsChecked == true; _okTouched = true; };
        void Level(bool full)
        {
            _full = full;
            if (_okTouched) return;
            _needOk = ConnectorAccess.DefaultNeedsScheduleOk(settings, full);
            _okBox.IsChecked = _needOk;
        }
        form.Children.Add(Kit.Row(
            Kit.Seg("Limited", "level", !_full, () => Level(false)),
            Kit.Seg("Full control", "level", _full, () => Level(true))));
        form.Children.Add(Kit.Desc("Limited: read and post notes in its folders, post to any agent or group, change its own quiet hours, batching and on/off, and make scheduled wakes for itself. " +
                                   "Full control: everything the local API can do, including other agents, groups, settings and schedules for anyone. Neither can change keys or access."));
        form.Children.Add(_okBox);

        var go = Kit.Btn(_keepKey ? "Save" : "Make key", () => { if (_keepKey) SaveOnly(); else MakeKey(); }, "BtnPrimary");
        go.IsDefault = true;
        var cancel = Kit.Btn("Cancel", Close, "BtnGhost");
        cancel.IsCancel = true;
        form.Children.Add(Kit.Split(new Border(), Kit.Row(cancel, go)).Margin(0, 18, 0, 0));
        _body.Content = form;
    }

    private void Apply(ConnectorAccess c)
    {
        c.Enabled = true;
        c.FullControl = _full;
        c.UseMcp = _doors is "mcp" or "both";
        c.UseApi = _doors is "api" or "both";
        // Matching the Settings default for its level, it stays unset, so changing that default changes this agent too.
        c.SchedulesNeedOk = _needOk == ConnectorAccess.DefaultNeedsScheduleOk(_shell.Engine.Config.Data.Settings, _full) ? null : _needOk;
    }

    private void SaveOnly()
    {
        if (_shell.UpdateConfig(h => Apply(h.Recipients.First(x => x.Name == _agent).Connector)))
        {
            _shell.ShowToast($"{_agent}'s access saved.");
            Close();
        }
    }

    private void MakeKey()
    {
        if (_agent.Length == 0) return;
        var (key, hash, hint) = ConnectorKeys.Create();
        bool fromForm = _body.Content is not null;
        if (!_shell.UpdateConfig(h =>
            {
                var c = h.Recipients.First(x => x.Name == _agent).Connector;
                c.KeyHash = hash;
                c.KeyHint = hint;
                if (fromForm) Apply(c); else c.Enabled = true;
            })) return;
        _key = key;
        ShowKey();
    }

    private void ShowKey()
    {
        var cfg = _shell.Engine.Config.Data;
        var s = cfg.Settings;
        var c = cfg.Recipients.First(x => x.Name == _agent).Connector;
        var key = _key!;
        var mcpUrl = SettingsView.ConnectorAddress(s);
        var apiUrl = $"http://127.0.0.1:{s.ApiPort}";
        var mcpJson = PermissionsView.McpSettingsJson(mcpUrl, key);
        var apiExample = $"curl -H \"Authorization: Bearer {key}\" {apiUrl}/api/me";

        var p = new StackPanel();
        p.Children.Add(Kit.PageHeader($"Key for {_agent}", "Shown only now. Copy it and give it to the agent; Asterism keeps only a fingerprint."));
        var box = new TextBox { Text = key, IsReadOnly = true }.Styled("MonoBox");
        p.Children.Add(Kit.Split(box, Kit.Btn("Copy key", () => _shell.CopyToClipboard(key, "Key copied."), "BtnSmPrimary").Margin(8, 0, 0, 0)));
        if (c.UseMcp)
        {
            p.Children.Add(Kit.Label("MCP client settings").Margin(0, 16, 0, 5));
            p.Children.Add(Kit.Desc($"For apps that take an MCP server address and a header. Apps that take only an address can use {mcpUrl}/<key>."));
            p.Children.Add(Kit.Split(Kit.Mono(mcpJson.Replace(key, "ast_••••••"), 11.5, "Text2Brush"),
                PermissionsView.TopAligned(Kit.Btn("Copy", () => _shell.CopyToClipboard(mcpJson, "MCP settings copied (with the key).")))).Margin(0, 6, 0, 0));
            if (!s.ConnectorEnabled) p.Children.Add(Kit.Text("The MCP connector is off. Turn it on in Settings → Integrations.", 12, "AmberBrush", wrap: true).Margin(0, 6, 0, 0));
        }
        if (c.UseApi)
        {
            p.Children.Add(Kit.Label("Local API example").Margin(0, 16, 0, 5));
            p.Children.Add(Kit.Split(Kit.Mono(apiExample.Replace(key, "ast_••••••"), 11.5, "Text2Brush"),
                PermissionsView.TopAligned(Kit.Btn("Copy", () => _shell.CopyToClipboard(apiExample, "API example copied (with the key).")))).Margin(0, 6, 0, 0));
            p.Children.Add(Kit.Desc($"Every endpoint is described at {apiUrl}/api/docs."));
            if (!s.ApiEnabled) p.Children.Add(Kit.Text("The local API is off. Turn it on in Settings → Integrations.", 12, "AmberBrush", wrap: true).Margin(0, 6, 0, 0));
        }
        var done = Kit.Btn("Done", Close, "BtnPrimary");
        done.IsDefault = true;
        p.Children.Add(Kit.Split(new Border(), done).Margin(0, 18, 0, 0));
        _body.Content = p;
    }
}
