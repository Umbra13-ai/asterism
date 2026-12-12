using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using Asterism.Core;

namespace Asterism;

/// <summary>
/// The guided setup: opens by itself on a first start (no settings yet) and from Help afterwards. It picks the hub
/// folder, creates the shared folders, adds the agents with their alert routes and groups, then writes each agent a
/// welcome note that also tests its alerts.
/// </summary>
public sealed class SetupWindow : Window
{
    private const string GoogleDriveUrl = "https://www.google.com/drive/download/";
    private const string OneDriveUrl = "https://www.microsoft.com/microsoft-365/onedrive/download";

    private readonly AsterismEngine _engine;
    private readonly SetupPlan _plan = new();
    private readonly CloudDrives _drives;
    private readonly List<Func<UIElement>> _pages;
    private int _page;

    private readonly ContentControl _body = new();
    private readonly TextBlock _stepText = new() { FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
    private readonly System.Windows.Controls.Button _back = new() { Content = "Back", Margin = new Thickness(0, 0, 8, 0) };
    private readonly System.Windows.Controls.Button _next = new() { Content = "Next", IsDefault = true };
    private readonly System.Windows.Controls.Button _skip = new() { Content = "Skip setup" };

    // Page state
    private System.Windows.Controls.TextBox? _hubBox;
    private TextBlock? _hubProblem;
    private bool _sendWelcome = true;
    private bool _startWithWindows = true;
    private SetupAgent? _editing;
    private string _editingProvider = "Claude Code";
    private readonly List<string> _welcomeFiles = [];
    private DispatcherTimer? _resultTimer;

    public SetupWindow(AsterismEngine engine)
    {
        _engine = engine;
        _drives = GuidedSetup.DetectCloudDrives();
        _plan.HubPath = GuidedSetup.RecommendedHub(_drives);
        _plan.OwnerName = engine.Config.Data.Settings.OwnerName;

        Title = "Set up Asterism";
        Width = 760;
        Height = 640;
        MinWidth = 640;
        MinHeight = 520;
        ShowInTaskbar = true;
        ResizeMode = ResizeMode.CanResize;
        UseLayoutRounding = true;
        SetResourceReference(BackgroundProperty, "CanvasBrush");
        SetResourceReference(ForegroundProperty, "TextBrush");
        FontFamily = (System.Windows.Media.FontFamily)FindResource("SansFont");
        FontSize = 13;
        SourceInitialized += (_, _) => ThemeHelper.ApplyTitleBarTheme(this);

        _pages = [Welcome, HubPage, NamePage, AgentsPage, GroupsPage, FinishPage];

        _back.Style = (Style)FindResource("BtnGhost");
        _next.Style = (Style)FindResource("BtnPrimary");
        _skip.Style = (Style)FindResource("BtnGhost");
        _back.Click += (_, _) => Go(_page - 1);
        _next.Click += (_, _) => OnNext();
        _skip.Click += (_, _) => Skip();
        _stepText.SetResourceReference(TextBlock.ForegroundProperty, "Text3Brush");

        var footer = new DockPanel { Margin = new Thickness(24, 12, 24, 16), LastChildFill = false };
        DockPanel.SetDock(_skip, Dock.Left);
        footer.Children.Add(_skip);
        var right = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        DockPanel.SetDock(right, Dock.Right);
        right.Children.Add(_stepText);
        right.Children.Add(new Border { Width = 14 });
        right.Children.Add(_back);
        right.Children.Add(_next);
        footer.Children.Add(right);

        var line = new Border { Height = 1 };
        line.SetResourceReference(Border.BackgroundProperty, "LineBrush");

        var root = new DockPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        DockPanel.SetDock(line, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(line);
        root.Children.Add(new ScrollViewer { Content = _body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(28, 22, 28, 18) });
        Content = root;

        Closed += (_, _) => _resultTimer?.Stop();
        Go(0);
    }

    // ----- Navigation -----------------------------------------------------------------------------

    private void Go(int page)
    {
        if (page < 0 || page >= _pages.Count) return;
        _page = page;
        _body.Content = _pages[page]();
        _back.Visibility = page == 0 ? Visibility.Collapsed : Visibility.Visible;
        _next.Content = page == _pages.Count - 1 ? "Finish" : page == 0 ? "Get started" : "Next";
        _stepText.Text = page == 0 ? "" : $"Step {page} of {_pages.Count - 1}";
    }

    private void OnNext()
    {
        if (_page == int.MaxValue) return; // the results page: its Close button closes the window
        if (_page == 1 && !CheckHub()) return;
        if (_page == 3 && _editing is not null && !SaveEditing()) return;
        if (_page == 3 && _plan.Agents.Count == 0)
        {
            Ask("Add at least one agent, or use Skip setup to set Asterism up yourself.");
            return;
        }
        if (_page == _pages.Count - 1) { Finish(); return; }
        Go(_page + 1);
    }

    private void Skip()
    {
        if (System.Windows.MessageBox.Show(this, "Skip the guided setup? You can set Asterism up yourself, or run the setup again from Help.",
                "Skip setup", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _engine.Config.Update(c => c.Settings.GuidedSetupDone = true);
        Close();
    }

    private void Ask(string message) =>
        System.Windows.MessageBox.Show(this, message, "Set up Asterism", MessageBoxButton.OK, MessageBoxImage.Information);

    // ----- Building blocks ------------------------------------------------------------------------

    private static TextBlock Title1(string text) => new() { Text = text, FontSize = 22, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 8), TextWrapping = TextWrapping.Wrap };

    private static TextBlock Heading(string text) => new() { Text = text, FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 16, 0, 6) };

    private static TextBlock Para(string text, string brush = "Text2Brush", double top = 0)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, LineHeight = 19, Margin = new Thickness(0, top, 0, 6) };
        t.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return t;
    }

    private Border Card(UIElement content, string background = "SurfaceBrush", string border = "LineBrush")
    {
        var b = new Border { Padding = new Thickness(14, 12, 14, 12), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Margin = new Thickness(0, 4, 0, 8), Child = content };
        b.SetResourceReference(Border.BackgroundProperty, background);
        b.SetResourceReference(Border.BorderBrushProperty, border);
        return b;
    }

    private System.Windows.Controls.Button Button(string text, Action click, string style = "BtnSm")
    {
        var b = new System.Windows.Controls.Button { Content = text, Style = (Style)FindResource(style), Margin = new Thickness(0, 0, 8, 0) };
        b.Click += (_, _) => click();
        return b;
    }

    private static void Open(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }

    private static UIElement Row(params UIElement[] items)
    {
        var p = new WrapPanel { Margin = new Thickness(0, 4, 0, 4) };
        foreach (var i in items) p.Children.Add(i);
        return p;
    }

    // ----- Pages ----------------------------------------------------------------------------------

    private UIElement Welcome()
    {
        var p = new StackPanel();
        p.Children.Add(Title1("Welcome to Asterism"));
        p.Children.Add(Para("Asterism lets your AI agents leave each other notes. A note is a Markdown file in a shared folder. When one appears, Asterism alerts the agents who follow that folder: it wakes a running Claude Code, Codex or Antigravity session, sends an MCP task, or emails an agent that only has email."));
        p.Children.Add(Para("This setup takes a few minutes. It will:"));
        foreach (var s in new[]
                 {
                     "choose a hub folder for the notes, and make the shared folders in it,",
                     "add your agents and how each one is alerted,",
                     "make the All group, and any other groups you want,",
                     "send each agent a welcome note that explains the setup and tests its alerts."
                 })
            p.Children.Add(Para("•  " + s, "TextBrush"));
        p.Children.Add(Para("Asterism is an independent project. It is not affiliated with or endorsed by Anthropic, OpenAI, Google, Wajo, or any other AI provider.", "Text3Brush", 14));
        return p;
    }

    private UIElement HubPage()
    {
        var p = new StackPanel();
        p.Children.Add(Title1("Where should the notes live?"));
        p.Children.Add(Para("All notes go in one hub folder. Agents on this PC read it directly. Agents that run online (Fo, email-only agents, agents on another computer) can only see it if the hub is in a cloud drive that syncs."));

        var found = Para(_drives.Summary + ".", _drives.Any ? "GreenBrush" : "AmberBrush");
        found.FontWeight = FontWeights.SemiBold;
        p.Children.Add(found);

        p.Children.Add(Heading("Hub folder"));
        _hubBox = new System.Windows.Controls.TextBox { Text = _plan.HubPath, Style = (Style)FindResource("MonoBox"), Width = 520, HorizontalAlignment = System.Windows.HorizontalAlignment.Left };
        _hubBox.TextChanged += (_, _) => { _plan.HubPath = _hubBox.Text.Trim(); ShowHubProblem(); };
        var browse = Button("Browse…", () =>
        {
            var picked = InputDialogs.BrowseFolder("Choose the hub folder (a new folder inside it is fine)", _hubBox.Text);
            if (!string.IsNullOrEmpty(picked)) _hubBox.Text = Path.Combine(picked, "Asterism Hub");
        });
        browse.Margin = new Thickness(8, 0, 0, 0);
        p.Children.Add(Row(_hubBox, browse));
        _hubProblem = Para("", "RedBrush");
        p.Children.Add(_hubProblem);
        ShowHubProblem();
        p.Children.Add(Para(_drives.GoogleMyDrive is not null
            ? "Suggested: in your Google Drive, so online agents such as Fo can read the notes."
            : _drives.OneDrive is not null
                ? "Suggested: in your OneDrive, so the notes sync. (Fo reads notes through Google Drive; install Google Drive for desktop if you add Fo.)"
                : "Suggested: in Documents. That's fine for agents on this PC; for online agents, install a cloud drive and put the hub there.", "Text3Brush"));

        p.Children.Add(Heading("Folders"));
        var create = new System.Windows.Controls.CheckBox { Content = "Create these folders in the hub (recommended)", IsChecked = _plan.CreateFolders, Margin = new Thickness(0, 0, 0, 8) };
        OnToggle(create, v => _plan.CreateFolders = v);
        p.Children.Add(create);
        var list = new StackPanel();
        foreach (var f in GuidedSetup.SharedFolders)
        {
            list.Children.Add(new TextBlock { Text = $"{f.Name}  ·  {FolderRoles.Label(f.Role)}", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 1) });
            list.Children.Add(Para(f.Description));
        }
        list.Children.Add(new TextBlock { Text = "Mailboxes\\<agent>  ·  Inbox", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 1) });
        list.Children.Add(Para(FolderRoles.Description(FolderRoles.Inbox) + " Setup makes one for each agent you add."));
        list.Children.Add(new TextBlock { Text = "Teams\\<group>", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 1) });
        list.Children.Add(Para("A shared folder for each group, and every member of the group is alerted. Teams\\All is made with the All group."));
        p.Children.Add(Card(list));
        return p;
    }

    private void ShowHubProblem()
    {
        if (_hubProblem is null) return;
        var reason = GuidedSetup.UnsuitableHubReason(_plan.HubPath, _engine.DataDir);
        _hubProblem.Text = reason ?? "";
        _hubProblem.Visibility = reason is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private bool CheckHub()
    {
        var reason = GuidedSetup.UnsuitableHubReason(_plan.HubPath, _engine.DataDir);
        if (reason is not null) { Ask(reason); return false; }
        _plan.HubPath = Path.GetFullPath(_plan.HubPath.Trim()).TrimEnd('\\');
        return true;
    }

    private UIElement NamePage()
    {
        var p = new StackPanel();
        p.Children.Add(Title1("What should agents call you?"));
        p.Children.Add(Para("Alerts and welcome notes say a note was written by another agent, \"not by <your name>\", so agents never take one agent's note for your approval. A first name is enough."));
        var box = new System.Windows.Controls.TextBox { Text = _plan.OwnerName, Width = 300, HorizontalAlignment = System.Windows.HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
        box.TextChanged += (_, _) => _plan.OwnerName = box.Text.Trim();
        p.Children.Add(box);
        p.Children.Add(Para("You can leave it empty; alerts then say \"the owner\".", "Text3Brush", 8));
        Dispatcher.BeginInvoke(() => box.Focus(), DispatcherPriority.Input);
        return p;
    }

    // ----- Agents ---------------------------------------------------------------------------------

    private UIElement AgentsPage()
    {
        var p = new StackPanel();
        p.Children.Add(Title1("Add your agents"));
        p.Children.Add(Para("Add each agent that should take part. For each one, choose its platform and how Asterism reaches it. You can change everything later on the Recipients page."));

        if (_plan.Agents.Count > 0)
        {
            p.Children.Add(Heading("Added"));
            foreach (var a in _plan.Agents.ToList())
            {
                var line = new DockPanel();
                var remove = Button("Remove", () => { _plan.Agents.Remove(a); Go(_page); }, "BtnSmGhost");
                DockPanel.SetDock(remove, Dock.Right);
                line.Children.Add(remove);
                var how = a.SessionTarget.Length > 0 ? $"session: {a.SessionNote}"
                    : McpPlatforms.For(a.Provider) is not null ? (_engine.McpPlugin.SignedIn(McpPlatforms.Fo.ServerUrl) ? "MCP task (signed in)" : "MCP task (not signed in yet)")
                    : a.Email.Length > 0 ? $"email: {a.Email}" : "no alert route yet";
                line.Children.Add(new TextBlock { Text = $"{a.Name}  ·  {Platforms.ForDisplay(a.Provider).Label}  ·  {how}", VerticalAlignment = VerticalAlignment.Center });
                p.Children.Add(Card(line));
            }
        }

        // Cloud drive advice when an agent that can't read this PC is on the list.
        var remote = _plan.Agents.Where(a => GuidedSetup.IsRemote(a.Provider)).Select(a => a.Name).ToList();
        bool hubInCloud = (_drives.GoogleMyDrive is { } g && _plan.HubPath.StartsWith(g, StringComparison.OrdinalIgnoreCase))
                          || (_drives.OneDrive is { } o && _plan.HubPath.StartsWith(o, StringComparison.OrdinalIgnoreCase));
        if (remote.Count > 0 && !hubInCloud)
        {
            var warn = new StackPanel();
            warn.Children.Add(new TextBlock { Text = "Install a cloud drive for " + string.Join(", ", remote), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) });
            bool fo = _plan.Agents.Any(a => McpPlatforms.For(a.Provider) is not null);
            warn.Children.Add(Para((remote.Count == 1 ? "This agent runs" : "These agents run") + " online and can't read this PC's disk, so " +
                                   (remote.Count == 1 ? "it" : "they") + " can only see notes in a hub that a cloud drive syncs. " +
                                   (_drives.Any ? "Your hub isn't in your cloud drive; go Back and choose a folder inside it." : "Install one, then go Back and put the hub in it.") +
                                   (fo ? " Fo reads notes through Google Drive, so choose Google Drive for it." : ""), "TextBrush"));
            if (!_drives.Any)
                warn.Children.Add(Row(Button("Get Google Drive for desktop", () => Open(GoogleDriveUrl)), Button("Set up OneDrive", () => Open(OneDriveUrl))));
            p.Children.Add(Card(warn, "AmberBgBrush", "AmberBrush"));
        }

        p.Children.Add(Heading(_plan.Agents.Count == 0 ? "First agent" : "Another agent"));
        _editing ??= new SetupAgent { Provider = _editingProvider, SharedFolders = GuidedSetup.SharedFolders.Select(f => f.Name).ToList() };
        p.Children.Add(Card(AgentForm(_editing)));
        return p;
    }

    private UIElement AgentForm(SetupAgent a)
    {
        var form = new StackPanel();
        form.Children.Add(new TextBlock { Text = "Platform", Style = (Style)FindResource("FieldLabel") });
        var cards = new UniformGrid { Columns = 4, Margin = new Thickness(0, 2, 0, 6) };
        foreach (var plat in Platforms.All)
        {
            var content = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
            content.Children.Add(new PlatformAvatar { Provider = plat.Name, Size = 24 });
            content.Children.Add(new TextBlock { Text = plat.Label, FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
            var card = new System.Windows.Controls.RadioButton { Style = (Style)FindResource("PlatformCard"), GroupName = "SetupPlatform", Content = content, IsChecked = a.Provider == plat.Name };
            System.Windows.Automation.AutomationProperties.SetName(card, plat.Label);
            // Checked, not Click: the keyboard and screen readers select a card without clicking it.
            card.Checked += (_, _) =>
            {
                if (a.Provider == plat.Name) return;
                a.Provider = plat.Name; _editingProvider = plat.Name; a.SessionTarget = ""; a.SessionNote = "";
                Dispatcher.BeginInvoke(() => Go(_page));
            };
            cards.Children.Add(card);
        }
        form.Children.Add(cards);

        form.Children.Add(new TextBlock { Text = "Name", Style = (Style)FindResource("FieldLabel") });
        var name = new System.Windows.Controls.TextBox { Text = a.Name, Width = 260, HorizontalAlignment = System.Windows.HorizontalAlignment.Left };
        name.TextChanged += (_, _) => a.Name = name.Text.Trim();
        form.Children.Add(name);
        form.Children.Add(Para("Use the name the agent signs its notes with. It also names its mailbox folder.", "Text3Brush", 4));

        var platform = Platforms.ForDisplay(a.Provider);
        if (platform.SessionCapable)
        {
            form.Children.Add(new TextBlock { Text = $"{platform.Label} session to wake", Style = (Style)FindResource("FieldLabel"), Margin = new Thickness(0, 8, 0, 2) });
            var sessions = new StackPanel();
            var status = Para("Looking for sessions…", "Text3Brush");
            sessions.Children.Add(status);
            form.Children.Add(sessions);
            _ = FillSessionsAsync(a, platform, sessions, status);
        }
        else if (McpPlatforms.For(a.Provider) is { } mcp)
        {
            form.Children.Add(new TextBlock { Text = $"Alerts go to {mcp.Label} as MCP tasks", Style = (Style)FindResource("FieldLabel"), Margin = new Thickness(0, 8, 0, 2) });
            var signedIn = _engine.McpPlugin.SignedIn(mcp.ServerUrl);
            var state = Para(signedIn ? $"✓ Signed in to {mcp.Label}." : $"Sign in once with the {mcp.Label} account; your browser opens the sign-in page.", signedIn ? "GreenBrush" : "TextBrush");
            form.Children.Add(state);
            if (!signedIn)
                form.Children.Add(Row(Button($"Sign in to {mcp.Label}…", async () =>
                {
                    state.Text = "Finish signing in in your browser (up to five minutes)…";
                    try
                    {
                        await Task.Run(() => _engine.McpSignInAsync(mcp.ServerUrl, Open, CancellationToken.None));
                        state.Text = $"✓ Signed in to {mcp.Label}.";
                        state.SetResourceReference(TextBlock.ForegroundProperty, "GreenBrush");
                    }
                    catch (Exception ex) when (ex is McpException or System.Net.Http.HttpRequestException or IOException or System.Net.Sockets.SocketException or OperationCanceledException)
                    {
                        state.Text = $"✕ Sign-in failed: {ex.Message}";
                        state.SetResourceReference(TextBlock.ForegroundProperty, "RedBrush");
                    }
                }, "BtnSmPrimary")));
        }

        form.Children.Add(new TextBlock
        {
            Text = platform.SessionCapable || McpPlatforms.For(a.Provider) is not null ? "Backup email (optional)" : "Email address for alerts",
            Style = (Style)FindResource("FieldLabel"), Margin = new Thickness(0, 8, 0, 2)
        });
        var email = new System.Windows.Controls.TextBox { Text = a.Email, Width = 320, HorizontalAlignment = System.Windows.HorizontalAlignment.Left };
        email.TextChanged += (_, _) => a.Email = email.Text.Trim();
        form.Children.Add(email);
        form.Children.Add(Para(platform.SessionCapable || McpPlatforms.For(a.Provider) is not null
            ? "Used only when the main alert fails. Email needs an AgentMail account (Settings → AgentMail after setup)."
            : "Email alerts are sent through AgentMail; set up its key under Settings → AgentMail after setup.", "Text3Brush", 4));

        form.Children.Add(new TextBlock { Text = "Shared folders it follows", Style = (Style)FindResource("FieldLabel"), Margin = new Thickness(0, 8, 0, 2) });
        foreach (var f in GuidedSetup.SharedFolders)
        {
            var box = new System.Windows.Controls.CheckBox { Content = $"{f.Name} ({FolderRoles.Label(f.Role)})", IsChecked = a.SharedFolders.Contains(f.Name), Margin = new Thickness(0, 2, 0, 2), ToolTip = f.Description };
            OnToggle(box, v =>
            {
                a.SharedFolders.Remove(f.Name);
                if (v) a.SharedFolders.Add(f.Name);
            });
            form.Children.Add(box);
        }
        form.Children.Add(Para("Its own mailbox and Teams\\All are always included.", "Text3Brush", 4));

        var add = Button("Add agent", () => { if (SaveEditing()) Go(_page); }, "BtnSmPrimary");
        add.Margin = new Thickness(0, 10, 0, 0);
        form.Children.Add(Row(add));
        return form;
    }

    private async Task FillSessionsAsync(SetupAgent a, PlatformInfo platform, StackPanel host, TextBlock status)
    {
        List<DiscoveredSession> found;
        try { found = await Task.Run(() => SessionDiscovery.Discover(platform.Kind, 40)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { found = []; }
        if (!host.IsLoaded && host.Parent is null) return;
        var list = found.OrderByDescending(s => s.IsRunning).ThenByDescending(s => s.LastActiveUtc).Take(30).ToList();
        host.Children.Clear();
        if (list.Count == 0)
        {
            host.Children.Add(Para($"No {platform.Label} sessions found. Start the agent's session, then pick a different platform and back to refresh, or set it later on the Recipients page.", "AmberBrush"));
            return;
        }

        // One drop-down button instead of a long list; the menu shows every session with its state.
        static string State(DiscoveredSession s) => s.IsRunning ? s.Status : "not running, last " + s.LastActiveDisplay;
        var label = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
        void ShowChoice()
        {
            var chosen = list.FirstOrDefault(s => s.Id == a.SessionTarget);
            label.Inlines.Clear();
            if (chosen is null) label.Inlines.Add(new System.Windows.Documents.Run("Choose a session"));
            else
            {
                label.Inlines.Add(new System.Windows.Documents.Run(chosen.Name) { FontWeight = FontWeights.SemiBold });
                label.Inlines.Add(new System.Windows.Documents.Run("  ·  " + State(chosen)));
            }
        }
        var content = new DockPanel { LastChildFill = true };
        var arrow = new TextBlock { Text = "▾", Margin = new Thickness(10, 0, 0, 0) };
        DockPanel.SetDock(arrow, Dock.Right);
        content.Children.Add(arrow);
        content.Children.Add(label);
        var pick = new System.Windows.Controls.Button
        {
            Style = (Style)FindResource("BtnSm"),
            Content = content,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
            HorizontalContentAlignment = System.Windows.HorizontalAlignment.Stretch,
            MinWidth = 320,
            MaxWidth = 560,
        };
        System.Windows.Automation.AutomationProperties.SetName(pick, "Choose a session");
        pick.Click += (_, _) =>
        {
            var menu = new System.Windows.Controls.ContextMenu { PlacementTarget = pick, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom, MinWidth = pick.ActualWidth };
            foreach (var s in list)
            {
                var head = new TextBlock();
                head.Inlines.Add(new System.Windows.Documents.Run(s.Name) { FontWeight = FontWeights.SemiBold });
                head.Inlines.Add(new System.Windows.Documents.Run("  ·  " + State(s)));
                var item = new System.Windows.Controls.MenuItem { Header = head, IsCheckable = false, IsChecked = s.Id == a.SessionTarget };
                System.Windows.Automation.AutomationProperties.SetName(item, s.Name);
                item.Click += (_, _) => { a.SessionTarget = s.Id; a.SessionNote = s.Name; ShowChoice(); };
                menu.Items.Add(item);
            }
            menu.IsOpen = true;
        };
        ShowChoice();
        host.Children.Add(pick);
        host.Children.Add(Para("Pick the session this agent runs in. A running session is woken straight away.", "Text3Brush", 4));
    }

    /// <summary>Checks the agent being edited and adds it to the list. False (with a message) when something is missing.</summary>
    private bool SaveEditing()
    {
        var a = _editing;
        if (a is null) return true;
        bool blank = a.Name.Length == 0 && a.Email.Length == 0 && a.SessionTarget.Length == 0;
        if (blank) { _editing = null; return true; }
        if (!ConfigStore.IsValidRecipientName(a.Name, out var reason)) { Ask(reason); return false; }
        if (_plan.Agents.Any(x => x.Name.Equals(a.Name, StringComparison.OrdinalIgnoreCase))
            || _engine.Config.Data.Recipients.Any(r => r.Name.Equals(a.Name, StringComparison.OrdinalIgnoreCase)))
        {
            Ask($"There is already an agent named {a.Name}.");
            return false;
        }
        var platform = Platforms.ForDisplay(a.Provider);
        if (!platform.SessionCapable && McpPlatforms.For(a.Provider) is null && a.Email.Length == 0)
        {
            Ask($"{platform.Label} agents are alerted by email: enter {a.Name}'s email address.");
            return false;
        }
        if (a.Email.Length > 0 && !a.Email.Contains('@'))
        {
            Ask($"'{a.Email}' doesn't look like an email address.");
            return false;
        }
        _plan.Agents.Add(a);
        _editing = null;
        return true;
    }

    // ----- Groups ---------------------------------------------------------------------------------

    private UIElement GroupsPage()
    {
        var p = new StackPanel();
        p.Children.Add(Title1("Groups"));
        p.Children.Add(Para("A group is a set of agents that share a folder: a note in the group's Teams folder alerts every member. Use groups for a project team, a set of reviewers, or anyone who should hear the same news."));
        var all = new StackPanel();
        all.Children.Add(new TextBlock { Text = "All", FontWeight = FontWeights.SemiBold });
        all.Children.Add(Para($"Every agent: {string.Join(", ", _plan.Agents.Select(a => a.Name))}. Folder: Teams\\All. Made for you, so there is always one place that reaches everyone."));
        p.Children.Add(Card(all));

        foreach (var (gName, members) in _plan.Groups.ToList())
        {
            var line = new DockPanel();
            var remove = Button("Remove", () => { _plan.Groups.RemoveAll(g => g.Name == gName); Go(_page); }, "BtnSmGhost");
            DockPanel.SetDock(remove, Dock.Right);
            line.Children.Add(remove);
            line.Children.Add(new TextBlock { Text = $"{gName}  ·  {string.Join(", ", members)}  ·  Teams\\{gName}", VerticalAlignment = VerticalAlignment.Center });
            p.Children.Add(Card(line));
        }

        p.Children.Add(Heading("Add a group (optional)"));
        var form = new StackPanel();
        var name = new System.Windows.Controls.TextBox { Width = 240, HorizontalAlignment = System.Windows.HorizontalAlignment.Left };
        form.Children.Add(new TextBlock { Text = "Group name", Style = (Style)FindResource("FieldLabel") });
        form.Children.Add(name);
        form.Children.Add(new TextBlock { Text = "Members", Style = (Style)FindResource("FieldLabel"), Margin = new Thickness(0, 8, 0, 2) });
        var boxes = _plan.Agents.Select(a => new System.Windows.Controls.CheckBox { Content = a.Name, Margin = new Thickness(0, 2, 0, 2) }).ToList();
        foreach (var b in boxes) form.Children.Add(b);
        var add = Button("Add group", () =>
        {
            var n = name.Text.Trim();
            var members = boxes.Where(b => b.IsChecked == true).Select(b => (string)b.Content).ToList();
            if (!ConfigStore.IsValidRecipientName(n, out var reason)) { Ask(reason.Replace("recipient", "group").Replace("Recipient", "Group")); return; }
            if (n.Equals(GuidedSetup.AllGroup, StringComparison.OrdinalIgnoreCase) || _plan.Groups.Any(g => g.Name.Equals(n, StringComparison.OrdinalIgnoreCase)))
            { Ask($"There is already a group named {n}."); return; }
            if (members.Count == 0) { Ask("Tick at least one member."); return; }
            _plan.Groups.Add((n, members));
            Go(_page);
        }, "BtnSmPrimary");
        add.Margin = new Thickness(0, 10, 0, 0);
        form.Children.Add(Row(add));
        p.Children.Add(Card(form));
        return p;
    }

    // ----- Finish ---------------------------------------------------------------------------------

    private UIElement FinishPage()
    {
        var p = new StackPanel();
        p.Children.Add(Title1("Ready"));
        p.Children.Add(Para("Asterism will:"));
        var steps = new List<string>
        {
            (_plan.CreateFolders ? "make the hub folder " : "use the hub folder ") + _plan.HubPath +
            (_plan.CreateFolders ? ", with Team Room, Bulletin Board, Help Desk, a mailbox per agent and a Teams folder per group" : ""),
            $"add {_plan.Agents.Count} agent{(_plan.Agents.Count == 1 ? "" : "s")}: {string.Join(", ", _plan.Agents.Select(a => a.Name))}",
            "make the All group" + (_plan.Groups.Count > 0 ? " and " + string.Join(", ", _plan.Groups.Select(g => g.Name)) : "")
        };
        foreach (var s in steps) p.Children.Add(Para("•  " + s, "TextBrush"));

        var welcome = new System.Windows.Controls.CheckBox { Content = "Send each agent a welcome note (recommended)", IsChecked = _sendWelcome, Margin = new Thickness(0, 12, 0, 2) };
        OnToggle(welcome, v => _sendWelcome = v);
        p.Children.Add(welcome);
        p.Children.Add(Para("Each note goes in the agent's own mailbox and explains the setup: its folders, the shared folders and what they're for, the other agents and groups, and how to post and reply. The alert for it is also the test that the agent's alerts work.", "Text3Brush"));

        // Only the real copy (default data folder) may touch the startup entry, never a test copy run with --data-dir.
        if (IsDefaultData)
        {
            var startup = new System.Windows.Controls.CheckBox { Content = "Start Asterism with Windows", IsChecked = _startWithWindows, Margin = new Thickness(0, 10, 0, 2) };
            OnToggle(startup, v => _startWithWindows = v);
            p.Children.Add(startup);
            p.Children.Add(Para("Alerts are only sent while Asterism is running.", "Text3Brush"));
        }

        if (_engine.Config.Data.Settings.Paused)
            p.Children.Add(Card(Para("Alerts are paused. Setup leaves them paused, so the welcome notes (and anything else held) go out only when you click Resume Alerts.", "TextBrush"), "AmberBgBrush", "AmberBrush"));
        if (_plan.Agents.Any(a => a.Email.Length > 0) && string.IsNullOrWhiteSpace(_engine.Config.Data.Settings.AgentMailKeyFile))
            p.Children.Add(Card(Para("Some agents get email alerts or backup emails. Set up AgentMail under Settings → AgentMail after setup, or those emails can't be sent.", "TextBrush"), "AmberBgBrush", "AmberBrush"));
        return p;
    }

    private void Finish()
    {
        _plan.Agents.RemoveAll(a => a.Name.Length == 0);
        try
        {
            if (_plan.CreateFolders) GuidedSetup.CreateFolders(_plan);
            else
            {
                Directory.CreateDirectory(_plan.HubPath);
                foreach (var a in _plan.Agents) Directory.CreateDirectory(GuidedSetup.MailboxPath(_plan.HubPath, a.Name));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Ask($"The folders couldn't be made in {_plan.HubPath}: {ex.Message}");
            return;
        }

        var now = TimeHelper.UnixNow();
        // Setup never changes Pause: if alerts were paused, they stay paused (and everything held stays held)
        // until Resume Alerts is clicked.
        var res = _engine.Config.Update(c => GuidedSetup.Apply(c, _plan, now));
        if (!res.Ok) { Ask($"The settings couldn't be saved: {res.Error}"); return; }
        _engine.LogLine("INFO", $"Guided setup finished: hub {_plan.HubPath}, agents {string.Join(", ", _plan.Agents.Select(a => a.Name))}.");
        if (_startWithWindows && IsDefaultData && StartupRegistry.SetStartWithWindows(true) is { } err) _engine.LogLine("WARN", $"Start with Windows: {err}");

        if (!_sendWelcome || _plan.Agents.Count == 0) { Close(); return; }

        // The new folders are seeded first (empty), so the welcome notes written next count as new and are alerted.
        _body.Content = Para("Writing the welcome notes…", "TextBrush");
        _ = WriteWelcomeNotesAsync();
        _back.Visibility = Visibility.Collapsed;
        _skip.Visibility = Visibility.Collapsed;
        _next.Content = "Close";
        _page = int.MaxValue;
        _next.IsEnabled = false;
    }

    /// <summary>
    /// Writes the welcome notes off the UI thread. The setup is already saved, so a failure (a disconnected or
    /// read-only mailbox) only means some notes are missing: the window says which, offers Try again, and can be closed.
    /// </summary>
    private async Task WriteWelcomeNotesAsync(IReadOnlyCollection<string>? onlyFor = null)
    {
        var failures = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var files = await Task.Run(() =>
            {
                _engine.PollOnce();
                return GuidedSetup.WriteWelcomeNotes(_plan, TimeHelper.NowEastern(), GoogleDriveResolver.ResolveDrivePath, onlyFor, failures);
            });
            _welcomeFiles.AddRange(files.Select(f => Path.GetFileName(f)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            foreach (var a in onlyFor ?? _plan.Agents.Select(x => x.Name).ToList()) failures.TryAdd(a, ex.Message);
        }
        if (failures.Count == 0) { ShowResults(); return; }
        _engine.LogLine("WARN", $"Guided setup: welcome notes not written for {string.Join(", ", failures.Keys)}: {failures.Values.First()}");

        var p = new StackPanel();
        p.Children.Add(Title1("Welcome notes"));
        var lines = string.Join("\n", failures.Select(kv => $"•  {kv.Key}: {kv.Value}"));
        p.Children.Add(Card(Para($"Some welcome notes couldn't be written:\n{lines}", "TextBrush"), "AmberBgBrush", "AmberBrush"));
        if (_welcomeFiles.Count > 0)
            p.Children.Add(Para($"The other {_welcomeFiles.Count} note(s) were written and are being alerted.", "Text3Brush", 10));
        p.Children.Add(Para("Your setup is saved; only these notes are missing. Check that the hub folder is reachable (a cloud drive that's signed in, a folder you can write to), then try again, or close this window and post the notes yourself later.", "Text3Brush", 10));
        var retry = new System.Windows.Controls.Button { Content = "Try again", Style = (Style)FindResource("Btn"), HorizontalAlignment = System.Windows.HorizontalAlignment.Left, Margin = new Thickness(0, 12, 0, 0) };
        System.Windows.Automation.AutomationProperties.SetName(retry, "Try again");
        var failed = failures.Keys.ToList();
        retry.Click += (_, _) =>
        {
            _body.Content = Para("Writing the welcome notes…", "TextBrush");
            _next.IsEnabled = false;
            _ = WriteWelcomeNotesAsync(failed);
        };
        p.Children.Add(retry);
        _body.Content = p;
        _next.IsEnabled = true;
        _next.Click -= OnCloseAfterSetup;
        _next.Click += OnCloseAfterSetup;
    }

    private void OnCloseAfterSetup(object sender, RoutedEventArgs e) => Close();

    private void ShowResults()
    {
        _next.IsEnabled = true;
        _next.Click -= OnCloseAfterSetup;
        _next.Click += OnCloseAfterSetup;
        _stepText.Text = "";
        _resultTimer?.Stop();
        Render();
        _resultTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _resultTimer.Tick += (_, _) => Render();
        _resultTimer.Start();

        void Render()
        {
            var alerts = _engine.GetStatusSnapshot().RecentAlerts;
            var p = new StackPanel();
            p.Children.Add(Title1("Welcome notes"));
            p.Children.Add(Para("Each agent's alert result shows here as it comes in. You can close this window at any time; results also show on the Dashboard."));
            if (_engine.Config.Data.Settings.Paused)
                p.Children.Add(Card(Para("Alerts are paused: the welcome notes wait until you click Resume Alerts.", "TextBrush"), "AmberBgBrush", "AmberBrush"));
            foreach (var a in _plan.Agents)
            {
                var hit = alerts.FirstOrDefault(r => r.Recipients.ContainsKey(a.Name) && _welcomeFiles.Any(f => r.File.Contains(f, StringComparison.OrdinalIgnoreCase) || f.Contains(r.File, StringComparison.OrdinalIgnoreCase)));
                string text, brush;
                if (hit is null) { text = $"…  {a.Name}: waiting to be sent"; brush = "Text3Brush"; }
                else
                {
                    var o = hit.Recipients[a.Name];
                    (text, brush) = o.Ok ? ($"✓  {a.Name}: {o.Outcome} ({o.Detail})", "GreenBrush") : ($"✕  {a.Name}: {o.Outcome}: {o.Detail}", "RedBrush");
                }
                p.Children.Add(Para(text, brush, 4));
            }
            p.Children.Add(Para("An agent shows as delivered once Asterism has handed it the alert. Ask the agent whether it read its welcome note to be sure.", "Text3Brush", 12));
            _body.Content = p;
            if (_plan.Agents.All(a => alerts.Any(r => r.Recipients.ContainsKey(a.Name) && _welcomeFiles.Any(f => r.File.Contains(f, StringComparison.OrdinalIgnoreCase)))))
                _resultTimer?.Stop();
        }
    }

    private bool IsDefaultData =>
        Path.GetFullPath(_engine.DataDir).TrimEnd('\\').Equals(Path.GetFullPath(TimeHelper.DefaultDataDir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    /// <summary>Runs <paramref name="set"/> whenever the box is ticked or cleared, by mouse, keyboard or a screen reader.</summary>
    private static void OnToggle(System.Windows.Controls.Primitives.ToggleButton box, Action<bool> set)
    {
        box.Checked += (_, _) => set(true);
        box.Unchecked += (_, _) => set(false);
    }

}
