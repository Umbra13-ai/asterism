using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Asterism.Core;

namespace Asterism;

/// <summary>
/// The guided setup: opens by itself on a first start (no settings yet) and from Help afterwards. A step rail on the
/// left shows where you are and what each finished step chose. The steps: welcome, hub folder and your name, agents,
/// groups, review. Finishing makes the folders, saves everything, shows any new connector keys once, and writes each
/// agent a welcome note that also tests its alerts.
/// </summary>
public sealed class SetupWindow : Window
{
    private const string GoogleDriveUrl = "https://www.google.com/drive/download/";
    private const string OneDriveUrl = "https://www.microsoft.com/microsoft-365/onedrive/download";
    private const int InboxStep = 4;
    private const int ReviewStep = 5;

    private static readonly string[] StepNames = ["Welcome", "Hub & your name", "Agents", "Groups", "Your inbox", "Review"];

    private readonly IHubShell _shell;
    private readonly SetupPlan _plan = new();
    private readonly CloudDrives _drives;
    private readonly Func<UIElement>[] _pages;
    private int _page;
    private int _furthest;
    private bool _done;

    private readonly ContentControl _body = new();
    private readonly StackPanel _rail = new();
    private readonly TextBlock _stepText = new() { FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _back = new() { Content = "Back", Margin = new Thickness(0, 0, 8, 0) };
    private readonly Button _next = new() { Content = "Next", IsDefault = true };
    private readonly Button _skip = new() { Content = "Skip setup" };

    // Hub page
    private TextBox? _hubBox;
    private TextBlock? _hubProblem;

    // Agents page: the form edits a copy; saving puts it in the list (new) or back in its place (edit).
    private SetupAgent? _editing;
    private int _editingIndex = -1;
    // The name setup filled in from a chosen session, and for which draft: picking another session replaces it,
    // but never a name the user typed.
    private (SetupAgent? For, string Name) _autoName;
    private string _lastProvider = "Claude Code";

    // Groups page: the add-group form keeps its draft while the page redraws.
    private string _groupName = "";
    private readonly HashSet<string> _groupMembers = new(StringComparer.OrdinalIgnoreCase);
    private bool _groupEmailNow;

    // Your inbox
    private string _holdText = "30";

    // Review and results
    private bool _sendWelcome = true;
    private bool _startWithWindows = true;
    private readonly List<string> _welcomeFiles = [];
    private readonly Dictionary<string, string> _noteFailures = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _newKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _keysCopied = new(StringComparer.OrdinalIgnoreCase);
    private StackPanel? _deliveryRows;
    private DispatcherTimer? _resultTimer;
    private bool _closed;

    private AsterismEngine Engine => _shell.Engine;

    public SetupWindow(IHubShell shell)
    {
        _shell = shell;
        _drives = GuidedSetup.DetectCloudDrives();
        _plan.HubPath = GuidedSetup.RecommendedHub(_drives);
        _plan.OwnerName = Engine.Config.Data.Settings.OwnerName;
        var oi = Engine.Config.Data.Settings.OwnerInbox;
        if (oi.Enabled) { _plan.OwnerHoldMinutes = oi.HoldMinutes; _plan.OwnerNotify = oi.Notify; }
        _holdText = _plan.OwnerHoldMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture);

        Title = "Set up Asterism";
        // Tall enough to show a whole agent form, down to its Add agent button, without scrolling; never taller
        // or wider than the screen's free area (the page scrolls on small screens).
        var work = SystemParameters.WorkArea;
        MinWidth = Math.Min(900, work.Width);
        MinHeight = Math.Min(600, work.Height);
        Width = Math.Max(MinWidth, Math.Min(1060, work.Width - 40));
        Height = Math.Max(MinHeight, Math.Min(880, work.Height - 40));
        // Centred on a small main window, the taller window could start above or below the screen: pull it back in.
        Loaded += (_, _) =>
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            var px = System.Windows.Forms.Screen.FromHandle(hwnd).WorkingArea;
            if (PresentationSource.FromVisual(this)?.CompositionTarget is not { } target) return;
            var area = new Rect(target.TransformFromDevice.Transform(new Point(px.Left, px.Top)),
                                target.TransformFromDevice.Transform(new Point(px.Right, px.Bottom)));
            Top = Math.Max(area.Top, Math.Min(Top, area.Bottom - ActualHeight));
            Left = Math.Max(area.Left, Math.Min(Left, area.Right - ActualWidth));
        };
        ShowInTaskbar = true;
        ResizeMode = ResizeMode.CanResize;
        UseLayoutRounding = true;
        SetResourceReference(BackgroundProperty, "CanvasBrush");
        SetResourceReference(ForegroundProperty, "TextBrush");
        FontFamily = (System.Windows.Media.FontFamily)FindResource("SansFont");
        FontSize = 13;
        SourceInitialized += (_, _) => ThemeHelper.ApplyTitleBarTheme(this);

        _pages = [WelcomePage, HubPage, AgentsPage, GroupsPage, InboxPage, ReviewPage];

        _back.Style = (Style)FindResource("BtnGhost");
        _next.Style = (Style)FindResource("BtnPrimary");
        _skip.Style = (Style)FindResource("BtnGhost");
        _back.Click += (_, _) => Go(_page - 1);
        _next.Click += (_, _) => OnNext();
        _skip.Click += (_, _) => Skip();
        _stepText.SetResourceReference(TextBlock.ForegroundProperty, "Text3Brush");

        var footer = new DockPanel { Margin = new Thickness(24, 12, 24, 14), LastChildFill = false };
        DockPanel.SetDock(_skip, Dock.Left);
        footer.Children.Add(_skip);
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(right, Dock.Right);
        right.Children.Add(_stepText);
        right.Children.Add(new Border { Width = 14 });
        right.Children.Add(_back);
        right.Children.Add(_next);
        footer.Children.Add(right);

        var line = new Border { Height = 1 };
        line.SetResourceReference(Border.BackgroundProperty, "LineBrush");

        // The step rail, like the main window's sidebar.
        var railFoot = Kit.Text("Everything here can be changed later in Asterism.", 11.5, "Text3Brush", wrap: true).Margin(6, 12, 6, 0);
        var railDock = new DockPanel();
        DockPanel.SetDock(railFoot, Dock.Bottom);
        railDock.Children.Add(railFoot);
        railDock.Children.Add(_rail);
        var rail = new Border { Width = 214, BorderThickness = new Thickness(0, 0, 1, 0), Padding = new Thickness(12, 18, 12, 16), Child = railDock };
        rail.SetResourceReference(Border.BackgroundProperty, "SidebarBrush");
        rail.SetResourceReference(Border.BorderBrushProperty, "LineBrush");

        var main = new DockPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        DockPanel.SetDock(line, Dock.Bottom);
        main.Children.Add(footer);
        main.Children.Add(line);
        main.Children.Add(new ScrollViewer { Content = _body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(28, 22, 28, 18) });

        var root = new DockPanel();
        DockPanel.SetDock(rail, Dock.Left);
        root.Children.Add(rail);
        root.Children.Add(main);
        Content = root;

        Closing += OnClosing;
        Closed += (_, _) =>
        {
            _closed = true;
            _resultTimer?.Stop();
            _newKeys.Clear();
        };
        Go(0);
    }

    // ----- Navigation -----------------------------------------------------------------------------

    private void Go(int page)
    {
        if (_done || page < 0 || page >= _pages.Length) return;
        _page = page;
        _furthest = Math.Max(_furthest, page);
        _body.Content = _pages[page]();
        _back.Visibility = page == 0 ? Visibility.Collapsed : Visibility.Visible;
        _stepText.Text = $"Step {page + 1} of {_pages.Length}";
        SetNextText();
        RenderRail();
    }

    private void SetNextText() =>
        _next.Content = _page == 0 ? "Get started"
            : _page == ReviewStep ? (_sendWelcome && _plan.Agents.Count > 0 ? "Finish & Send Tests" : "Finish")
            : "Next";

    /// <summary>Checks the page being left when moving forward. False (with a message) when something must be fixed first.</summary>
    private bool LeavePage()
    {
        switch (_page)
        {
            case 1:
                return CheckHub();
            case 2:
                if (_editing is not null && !SaveEditing()) return false;
                if (_plan.Agents.Count == 0)
                {
                    Ask("Add at least one agent, or use Skip setup to set Asterism up yourself.");
                    return false;
                }
                return true;
            case 3:
                return _groupName.Trim().Length == 0 || AddGroup();
            case InboxStep:
                return !_plan.OwnerInbox || CheckHold();
            default:
                return true;
        }
    }

    private void OnNext()
    {
        if (_done) { Close(); return; }
        if (!LeavePage()) return;
        if (_page == ReviewStep) { Finish(); return; }
        Go(_page + 1);
    }

    /// <summary>A click on the step rail: back is always fine, forward only to steps already reached.</summary>
    private void JumpTo(int step)
    {
        if (_done || step == _page || step > _furthest) return;
        if (step > _page && !LeavePage()) return;
        Go(step);
    }

    private void Skip()
    {
        if (MessageBox.Show(this, "Skip the guided setup? You can set Asterism up yourself, or run the setup again from Help.",
                "Skip setup", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        Engine.Config.Update(c => c.Settings.GuidedSetupDone = true);
        Close();
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        var uncopied = _newKeys.Keys.Where(k => !_keysCopied.Contains(k)).ToList();
        if (uncopied.Count == 0) return;
        var answer = MessageBox.Show(this,
            $"The new key for {string.Join(", ", uncopied)} is shown only here and hasn't been copied. Close anyway? " +
            "You can make a new key later on the Permissions page.",
            "Set up Asterism", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes) e.Cancel = true;
    }

    private void Ask(string message) =>
        MessageBox.Show(this, message, "Set up Asterism", MessageBoxButton.OK, MessageBoxImage.Information);

    // ----- Step rail ------------------------------------------------------------------------------

    private void RenderRail()
    {
        _rail.Children.Clear();
        _rail.Children.Add(Kit.Text("Set up Asterism", 15, bold: true).Margin(8, 0, 0, 18));
        for (int i = 0; i < StepNames.Length; i++)
        {
            int step = i;
            bool current = !_done && i == _page;
            bool finished = _done || (i < _furthest && !current) || (i < _page);

            var circle = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(11), BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Top };
            var mark = new TextBlock { Text = finished ? "✓" : (i + 1).ToString(), FontSize = 11, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            circle.Child = mark;
            string tone = finished ? "Green" : current ? "Accent" : "";
            if (tone.Length > 0)
            {
                circle.SetResourceReference(Border.BackgroundProperty, tone + "BgBrush");
                circle.SetResourceReference(Border.BorderBrushProperty, tone + "LineBrush");
                mark.SetResourceReference(TextBlock.ForegroundProperty, tone + "Brush");
            }
            else
            {
                circle.SetResourceReference(Border.BorderBrushProperty, "LineStrongBrush");
                mark.SetResourceReference(TextBlock.ForegroundProperty, "Text3Brush");
            }

            var words = new StackPanel { Margin = new Thickness(10, 1, 0, 0) };
            words.Children.Add(Kit.Text(StepNames[i], 13, current ? "TextBrush" : finished ? "Text2Brush" : "Text3Brush", bold: current));
            var summary = finished || current ? StepSummary(i) : "";
            if (summary.Length > 0)
                words.Children.Add(new TextBlock { Text = summary, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0), ToolTip = summary }
                    .Brush(TextBlock.ForegroundProperty, "Text3Brush"));

            var line = new DockPanel();
            DockPanel.SetDock(circle, Dock.Left);
            line.Children.Add(circle);
            line.Children.Add(words);
            var box = new Border { Padding = new Thickness(8, 7, 8, 7), CornerRadius = new CornerRadius(8), Child = line, Margin = new Thickness(0, 0, 0, 4), Background = System.Windows.Media.Brushes.Transparent };
            if (current) box.SetResourceReference(Border.BackgroundProperty, "AccentBgBrush");

            bool canJump = !_done && i <= _furthest && !current;
            var item = new Button { Content = box, IsEnabled = canJump || current, Focusable = canJump, ToolTip = canJump ? $"Go to {StepNames[i]}" : null }.Styled("BareButton");
            if (!canJump) item.Cursor = Cursors.Arrow;
            item.Click += (_, _) => JumpTo(step);
            System.Windows.Automation.AutomationProperties.SetName(item, $"Step {i + 1}: {StepNames[i]}");
            _rail.Children.Add(item);
        }
    }

    private string StepSummary(int step) => step switch
    {
        1 => ShortPath(_plan.HubPath) + (_plan.OwnerName.Length > 0 ? " · " + _plan.OwnerName : ""),
        2 => _plan.Agents.Count == 0 ? "None yet" : string.Join(", ", _plan.Agents.Select(a => a.Name)),
        3 => string.Join(" + ", new[] { GuidedSetup.AllGroup }.Concat(_plan.Groups.Select(g => g.Name))),
        InboxStep => _plan.OwnerInbox ? $"On · questions wait {_plan.OwnerHoldMinutes} min" : "Not now",
        _ => ""
    };

    private static string ShortPath(string path)
    {
        var parts = path.TrimEnd('\\').Split('\\');
        return parts.Length <= 3 ? path : parts[0] + "\\…\\" + string.Join("\\", parts[^2..]);
    }

    // ----- Building blocks ------------------------------------------------------------------------

    private static TextBlock Title1(string text) => new() { Text = text, FontSize = 22, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 6), TextWrapping = TextWrapping.Wrap };

    private static TextBlock Lead(string text) => Kit.Text(text, 13, "Text2Brush", wrap: true).Margin(0, 0, 0, 16);

    private static TextBlock Note(string text, double top = 4) => Kit.Text(text, 11.5, "Text3Brush", wrap: true).Margin(0, top, 0, 0);

    private static Border Panel(UIElement child, double bottom = 12)
    {
        var b = new Border { Padding = new Thickness(16, 14, 16, 14), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 0, bottom), Child = child };
        b.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        b.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        return b;
    }

    private static Border Warning(UIElement child)
    {
        var b = new Border { Padding = new Thickness(14, 10, 14, 10), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 0, 12), Child = child };
        b.SetResourceReference(Border.BackgroundProperty, "AmberBgBrush");
        b.SetResourceReference(Border.BorderBrushProperty, "AmberLineBrush");
        return b;
    }

    private static Border Warning(string text) => Warning(Kit.Text(text, 12.5, "TextBrush", wrap: true));

    /// <summary>Two columns side by side with a gap; the left one gets <paramref name="leftWidth"/> (or half when null).</summary>
    private static Grid Columns(UIElement left, UIElement right, double? leftWidth = null)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = leftWidth is { } w ? new GridLength(w) : new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(left, 0);
        Grid.SetColumn(right, 2);
        g.Children.Add(left);
        g.Children.Add(right);
        return g;
    }

    /// <summary>An on/off chip for picking several things (folders, members).</summary>
    private static ToggleButton Toggle(string text, bool on, Action<bool> changed, string? tip = null)
    {
        var t = new ToggleButton { Content = text, IsChecked = on, Margin = new Thickness(0, 0, 6, 6) }.Styled("Chip");
        t.Checked += (_, _) => changed(true);
        t.Unchecked += (_, _) => changed(false);
        if (tip is not null) t.ToolTip = tip;
        System.Windows.Automation.AutomationProperties.SetName(t, text);
        return t;
    }

    private static CheckBox Check(string text, bool on, Action<bool> changed)
    {
        var c = new CheckBox { Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }, IsChecked = on };
        System.Windows.Automation.AutomationProperties.SetName(c, text);
        c.Checked += (_, _) => changed(true);
        c.Unchecked += (_, _) => changed(false);
        return c;
    }

    private static void Open(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }

    private bool HubInCloud =>
        (_drives.GoogleMyDrive is { } g && IsUnder(_plan.HubPath, g)) || (_drives.OneDrive is { } o && IsUnder(_plan.HubPath, o));

    private static bool IsUnder(string path, string parent) =>
        path.TrimEnd('\\').Equals(parent.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
        || path.StartsWith(parent.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

    private bool IsMcp(SetupAgent a) => McpPlatforms.For(a.Provider) is not null;

    /// <summary>How the agent is alerted, as a short label and a pill tone.</summary>
    private (string Text, string Tone) Route(SetupAgent a)
    {
        var platform = Platforms.ForDisplay(a.Provider);
        if (platform.SessionCapable)
            return a.SessionTarget.Length > 0 ? ("Session", "green") : ("No session yet", "amber");
        if (McpPlatforms.For(a.Provider) is { } mcp)
            return Engine.McpPlugin.SignedIn(mcp.ServerUrl) ? ("MCP task", "green") : ("Sign-in needed", "amber");
        return ("Email", "email");
    }

    private string RouteDetail(SetupAgent a)
    {
        var platform = Platforms.ForDisplay(a.Provider);
        if (platform.SessionCapable) return a.SessionTarget.Length > 0 ? "session: " + a.SessionNote : "no session chosen";
        if (IsMcp(a)) return "MCP task";
        return a.Email;
    }

    // ----- 1. Welcome -----------------------------------------------------------------------------

    private UIElement WelcomePage()
    {
        var p = new StackPanel();
        p.Children.Add(Title1("Welcome to Asterism"));
        p.Children.Add(Lead("Asterism lets your AI agents leave each other notes. A note is a Markdown file in a shared folder. When one appears, Asterism alerts the agents who follow that folder: it wakes a running Claude Code, Codex or Antigravity session, sends an MCP task, or emails an agent that only has email. This setup takes a few minutes and does five things:"));

        var cards = new UniformGrid { Columns = 2 };
        (string Number, string Head, string Text)[] items =
        [
            ("1", "Choose a hub folder", "One folder holds every note. Setup makes the shared folders inside it, each with a clear purpose."),
            ("2", "Add your agents", "Pick each agent's platform and how Asterism reaches it: a session, an MCP task or email."),
            ("3", "Make groups", "The All group reaches everyone. Add teams for a project or a brainstorm."),
            ("4", "Your inbox (optional)", "One place for agents' questions and requests to you, answered in one panel."),
            ("5", "Send welcome notes", "Each agent gets a note that explains the setup. Its alert also tests that the agent can be reached."),
        ];
        foreach (var (number, head, text) in items)
        {
            var badge = new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(13), Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Top, Child = Kit.Text(number, 12.5, "AccentBrush", bold: true) };
            ((TextBlock)badge.Child).HorizontalAlignment = HorizontalAlignment.Center;
            ((TextBlock)badge.Child).VerticalAlignment = VerticalAlignment.Center;
            badge.SetResourceReference(Border.BackgroundProperty, "AccentBgBrush");
            var words = Kit.Col(Kit.Text(head, 14, bold: true), Kit.Text(text, 12.5, "Text2Brush", wrap: true).Margin(0, 4, 0, 0));
            var line = new DockPanel();
            DockPanel.SetDock(badge, Dock.Left);
            line.Children.Add(badge);
            line.Children.Add(words);
            cards.Children.Add(Panel(line).Margin(0, 0, 12, 12));
        }
        p.Children.Add(cards);
        p.Children.Add(Note("Asterism is an independent project. It is not affiliated with or endorsed by Anthropic, OpenAI, Google, Wajo, or any other AI provider.", 10));
        return p;
    }

    // ----- 2. Hub and your name -------------------------------------------------------------------

    private UIElement HubPage()
    {
        var p = new StackPanel();
        p.Children.Add(Title1("Hub folder and your name"));
        p.Children.Add(Lead("All notes go in one hub folder. Agents on this PC read it directly. Agents that run online (Fo, email-only agents, agents on another computer) can only see it if the hub is in a cloud drive that syncs."));

        // Left: where the hub goes, and the owner's name.
        var left = new StackPanel();
        left.Children.Add(Kit.Label("Hub folder"));
        var options = new List<(string Label, string Parent)>();
        if (_drives.GoogleMyDrive is { } g) options.Add(("Google Drive", g));
        if (_drives.OneDrive is { } o) options.Add(("OneDrive", o));
        options.Add(("Documents", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)));
        var chosen = options.Where(x => IsUnder(_plan.HubPath, x.Parent)).OrderByDescending(x => x.Parent.Length).Select(x => x.Parent).FirstOrDefault();
        var chips = new WrapPanel { Margin = new Thickness(0, 2, 0, 8) };
        var chipList = new List<(RadioButton Chip, string Parent)>();
        for (int i = 0; i < options.Count; i++)
        {
            var (label, parent) = options[i];
            var text = label + (i == 0 && options.Count > 1 ? " (Recommended)" : "");
            var chip = Kit.Chip(text, "HubPick", parent == chosen, () => { if (_hubBox is not null) _hubBox.Text = Path.Combine(parent, "Asterism Hub"); });
            chip.Margin = new Thickness(0, 0, 6, 6);
            chip.ToolTip = parent;
            System.Windows.Automation.AutomationProperties.SetName(chip, text);
            chipList.Add((chip, parent));
            chips.Children.Add(chip);
        }
        left.Children.Add(chips);

        _hubBox = new TextBox { Text = _plan.HubPath, Style = (Style)FindResource("MonoBox") };
        System.Windows.Automation.AutomationProperties.SetName(_hubBox, "Hub folder");
        _hubBox.TextChanged += (_, _) =>
        {
            _plan.HubPath = _hubBox.Text.Trim();
            // A typed path that leaves a drive un-highlights its chip (clearing a chip never changes the path).
            foreach (var (chip, parent) in chipList)
                if (chip.IsChecked == true && !IsUnder(_plan.HubPath, parent)) chip.IsChecked = false;
            ShowHubProblem();
            RenderRail();
        };
        var browse = Kit.Btn("Browse…", () =>
        {
            var picked = InputDialogs.BrowseFolder("Choose the hub folder (a new folder inside it is fine)", _hubBox.Text);
            if (!string.IsNullOrEmpty(picked)) _hubBox.Text = Path.Combine(picked, "Asterism Hub");
        }).Margin(8, 0, 0, 0);
        left.Children.Add(Kit.Split(_hubBox, browse));
        _hubProblem = Kit.Text("", 12, "RedBrush", wrap: true).Margin(0, 6, 0, 0);
        left.Children.Add(_hubProblem);
        ShowHubProblem();
        left.Children.Add(Kit.Text(_drives.Summary + ".", 12, _drives.Any ? "GreenBrush" : "AmberBrush", wrap: true).Margin(0, 8, 0, 0));
        left.Children.Add(Note(_drives.GoogleMyDrive is not null
            ? "Google Drive is the best choice: online agents such as Fo can read the notes there."
            : _drives.OneDrive is not null
                ? "OneDrive syncs the notes. Fo reads notes through Google Drive; install Google Drive for desktop if you add Fo."
                : "Documents is fine for agents on this PC. For online agents, install a cloud drive and put the hub there."));
        if (!_drives.Any)
            left.Children.Add(Kit.Row(Kit.Btn("Get Google Drive for desktop", () => Open(GoogleDriveUrl)), Kit.Btn("Set up OneDrive", () => Open(OneDriveUrl))).Margin(0, 8, 0, 0));

        left.Children.Add(Kit.Label("Your name (used in agent alerts)").Margin(0, 22, 0, 5));
        var name = new TextBox { Text = _plan.OwnerName, Width = 280, HorizontalAlignment = HorizontalAlignment.Left };
        System.Windows.Automation.AutomationProperties.SetName(name, "Your name");
        name.TextChanged += (_, _) => { _plan.OwnerName = name.Text.Trim(); RenderRail(); };
        left.Children.Add(name);
        left.Children.Add(Note("Alerts say a note was written by another agent, \"not by <your name>\", so no agent takes another agent's note for your approval. Leave it empty and alerts say \"the owner\"."));

        // Right: the folders setup makes, and what each one is for.
        var right = new StackPanel();
        right.Children.Add(Check("Create the starter folders (recommended)", _plan.CreateFolders, v => _plan.CreateFolders = v).Margin(0, 0, 0, 12));
        void Folder(string folder, string role, string text)
        {
            right.Children.Add(Kit.Split(Kit.Text(folder, 13, bold: true), Kit.Pill(role)).Margin(0, 6, 0, 2));
            right.Children.Add(Kit.Text(text, 12, "Text2Brush", wrap: true).Margin(0, 0, 0, 6));
        }
        foreach (var f in GuidedSetup.SharedFolders) Folder(f.Name, FolderRoles.Label(f.Role), f.Description);
        Folder("Mailboxes\\<agent>", FolderRoles.Label(FolderRoles.Inbox), FolderRoles.Description(FolderRoles.Inbox) + " Setup makes one for each agent you add.");
        Folder("Teams\\<group>", "Group", "A shared folder for each group; a note there alerts every member. Teams\\All is made with the All group.");
        right.Children.Add(Note("Without the starter folders, setup uses the hub as it is and makes only the mailboxes and group folders.", 6));

        p.Children.Add(Columns(left, Panel(right, 0)));
        return p;
    }

    private void ShowHubProblem()
    {
        if (_hubProblem is null) return;
        var reason = GuidedSetup.UnsuitableHubReason(_plan.HubPath, Engine.DataDir);
        _hubProblem.Text = reason ?? "";
        _hubProblem.Visibility = reason is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private bool CheckHub()
    {
        var reason = GuidedSetup.UnsuitableHubReason(_plan.HubPath, Engine.DataDir);
        if (reason is not null) { Ask(reason); return false; }
        _plan.HubPath = Path.GetFullPath(_plan.HubPath.Trim()).TrimEnd('\\');
        return true;
    }

    // ----- 3. Agents ------------------------------------------------------------------------------

    private UIElement AgentsPage()
    {
        var p = new StackPanel();
        p.Children.Add(Title1("Your agents"));
        p.Children.Add(Lead("Add each agent that should take part: its platform, its name and how Asterism reaches it. Click an agent in the list to change it."));

        // Agents that can't read this PC need the hub in a cloud drive.
        var remote = _plan.Agents.Where(a => GuidedSetup.IsRemote(a.Provider)).Select(a => a.Name).ToList();
        if (remote.Count > 0 && !HubInCloud)
        {
            bool fo = _plan.Agents.Any(IsMcp);
            var warn = Kit.Col(
                Kit.Text("Put the hub in a cloud drive for " + string.Join(", ", remote), 13, bold: true),
                Kit.Text((remote.Count == 1 ? "This agent runs" : "These agents run") + " online and can't read this PC's disk, so " +
                         (remote.Count == 1 ? "it" : "they") + " can only see notes in a hub that a cloud drive syncs. " +
                         (_drives.Any ? "Go back to Hub & your name and choose your cloud drive." : "Install one, then go back to Hub & your name and choose it.") +
                         (fo ? " Fo reads notes through Google Drive, so choose Google Drive for it." : ""), 12.5, "TextBrush", wrap: true).Margin(0, 4, 0, 0));
            if (!_drives.Any)
                warn.Children.Add(Kit.Row(Kit.Btn("Get Google Drive for desktop", () => Open(GoogleDriveUrl)), Kit.Btn("Set up OneDrive", () => Open(OneDriveUrl))).Margin(0, 8, 0, 0));
            p.Children.Add(Warning(warn));
        }

        _editing ??= NewDraft();
        p.Children.Add(Columns(Panel(Roster(), 0), Panel(AgentForm(_editing), 0), 300));
        return p;
    }

    private SetupAgent NewDraft() => new() { Provider = _lastProvider, SharedFolders = GuidedSetup.SharedFolders.Select(f => f.Name).ToList() };

    private static SetupAgent Copy(SetupAgent a) => new()
    {
        Name = a.Name, Provider = a.Provider, SessionTarget = a.SessionTarget, SessionNote = a.SessionNote,
        Email = a.Email, SharedFolders = [.. a.SharedFolders], MakeKey = a.MakeKey
    };

    private UIElement Roster()
    {
        var p = new StackPanel();
        UIElement? newButton = _editingIndex >= 0 ? Kit.Btn("+ New", StartNewAgent, "BtnSmGhost") : null;
        p.Children.Add(Kit.Split(Kit.Label($"Added so far ({_plan.Agents.Count})").Margin(0, 4, 0, 0), newButton).Margin(0, 0, 0, 8));
        if (_plan.Agents.Count == 0)
            p.Children.Add(Kit.Text("No agents yet. Fill in the form to add the first one.", 12.5, "Text3Brush", wrap: true));
        for (int i = 0; i < _plan.Agents.Count; i++)
        {
            int index = i;
            var a = _plan.Agents[i];
            var (route, tone) = Route(a);
            var avatar = new PlatformAvatar { Provider = a.Provider, Size = 28, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
            var words = Kit.Col(
                new TextBlock { Text = a.Name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
                new TextBlock { Text = $"{Platforms.ForDisplay(a.Provider).Label} · {RouteDetail(a)}", FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = RouteDetail(a) }.Brush(TextBlock.ForegroundProperty, "Text3Brush"));
            var pill = Kit.Pill(route, tone);
            pill.VerticalAlignment = VerticalAlignment.Center;
            pill.Margin = new Thickness(8, 0, 0, 0);
            var line = new DockPanel();
            DockPanel.SetDock(avatar, Dock.Left);
            DockPanel.SetDock(pill, Dock.Right);
            line.Children.Add(avatar);
            line.Children.Add(pill);
            line.Children.Add(words);
            var box = new Border { Padding = new Thickness(8, 7, 8, 7), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Child = line };
            box.SetResourceReference(Border.BackgroundProperty, index == _editingIndex ? "AccentBgBrush" : "Surface2Brush");
            box.SetResourceReference(Border.BorderBrushProperty, index == _editingIndex ? "AccentLineBrush" : "LineBrush");
            var row = new Button { Content = box, Margin = new Thickness(0, 0, 0, 6), ToolTip = $"Change {a.Name}" }.Styled("BareButton");
            row.Click += (_, _) => EditAgent(index);
            System.Windows.Automation.AutomationProperties.SetName(row, a.Name);
            p.Children.Add(row);
        }
        return p;
    }

    /// <summary>Leaving the form saves it, as Next does; a blank new form is simply dropped.</summary>
    private void EditAgent(int index)
    {
        if (index == _editingIndex) return;
        var target = _plan.Agents[index];
        if (_editing is not null && !SaveEditing()) return;
        _editingIndex = _plan.Agents.IndexOf(target);
        _editing = Copy(target);
        Go(_page);
    }

    private void StartNewAgent()
    {
        if (_editing is not null && !SaveEditing()) return;
        _editing = NewDraft();
        _editingIndex = -1;
        Go(_page);
    }

    private UIElement AgentForm(SetupAgent a)
    {
        var form = new StackPanel();
        bool isNew = _editingIndex < 0;
        form.Children.Add(Kit.Text(isNew ? (_plan.Agents.Count == 0 ? "First agent" : "New agent") : $"Change {_plan.Agents[_editingIndex].Name}", 15, bold: true).Margin(0, 0, 0, 10));

        form.Children.Add(Kit.Label("Platform"));
        var cards = new UniformGrid { Columns = 4, Margin = new Thickness(0, 2, 0, 4) };
        foreach (var plat in Platforms.All)
        {
            var content = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            content.Children.Add(new PlatformAvatar { Provider = plat.Name, Size = 22, HorizontalAlignment = HorizontalAlignment.Center });
            content.Children.Add(new TextBlock { Text = plat.Label, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 0), TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap });
            var card = new RadioButton { Style = (Style)FindResource("PlatformCard"), GroupName = "SetupPlatform", Content = content, IsChecked = a.Provider == plat.Name, ToolTip = plat.Label };
            System.Windows.Automation.AutomationProperties.SetName(card, plat.Label);
            // Checked, not Click: the keyboard and screen readers select a card without clicking it.
            card.Checked += (_, _) =>
            {
                if (a.Provider == plat.Name) return;
                a.Provider = plat.Name;
                _lastProvider = plat.Name;
                a.SessionTarget = "";
                a.SessionNote = "";
                if (GuidedSetup.IsRemote(plat.Name)) a.MakeKey = false;
                Dispatcher.BeginInvoke(() => Go(_page));
            };
            cards.Children.Add(card);
        }
        form.Children.Add(cards);

        var platform = Platforms.ForDisplay(a.Provider);
        bool emailOnly = !platform.SessionCapable && !IsMcp(a);

        var name = new TextBox { Text = a.Name };
        System.Windows.Automation.AutomationProperties.SetName(name, "Agent name");
        name.TextChanged += (_, _) => a.Name = name.Text.Trim();
        var email = new TextBox { Text = a.Email };
        System.Windows.Automation.AutomationProperties.SetName(email, emailOnly ? "Email address" : "Backup email");
        email.TextChanged += (_, _) => a.Email = email.Text.Trim();
        form.Children.Add(Columns(
            Kit.Col(Kit.Label("Name"), name, Note("The name it signs its notes with. It also names its mailbox.")),
            Kit.Col(Kit.Label(emailOnly ? "Email address for alerts" : "Backup email (optional)"), email,
                Note(emailOnly ? "Sent through AgentMail; add its key in Settings → Email after setup." : "Used only when the main alert fails. Needs AgentMail (Settings → Email)."))).Margin(0, 6, 0, 0));

        if (platform.SessionCapable)
        {
            form.Children.Add(Kit.Label($"{platform.Label} session to wake").Margin(0, 12, 0, 5));
            var sessions = new StackPanel();
            var status = Kit.Text("Looking for sessions…", 12, "Text3Brush");
            sessions.Children.Add(status);
            form.Children.Add(sessions);
            _ = FillSessionsAsync(a, platform, sessions, name);
        }
        else if (McpPlatforms.For(a.Provider) is { } mcp)
        {
            form.Children.Add(Kit.Label($"Alerts go to {mcp.Label} as MCP tasks").Margin(0, 12, 0, 5));
            var signedIn = Engine.McpPlugin.SignedIn(mcp.ServerUrl);
            var state = Kit.Text(signedIn ? $"✓ Signed in to {mcp.Label}." : $"Sign in once with the {mcp.Label} account; your browser opens the sign-in page.", 12.5, signedIn ? "GreenBrush" : "TextBrush", wrap: true);
            form.Children.Add(state);
            if (!signedIn)
                form.Children.Add(Kit.Row(Kit.Btn($"Sign in to {mcp.Label}…", async () =>
                {
                    state.Text = "Finish signing in in your browser (up to five minutes)…";
                    try
                    {
                        await Task.Run(() => Engine.McpSignInAsync(mcp.ServerUrl, Open, CancellationToken.None));
                        state.Text = $"✓ Signed in to {mcp.Label}.";
                        state.SetResourceReference(TextBlock.ForegroundProperty, "GreenBrush");
                    }
                    catch (Exception ex) when (ex is McpException or System.Net.Http.HttpRequestException or IOException or System.Net.Sockets.SocketException or OperationCanceledException)
                    {
                        state.Text = $"✕ Sign-in failed: {ex.Message}";
                        state.SetResourceReference(TextBlock.ForegroundProperty, "RedBrush");
                    }
                }, "BtnSmPrimary")).Margin(0, 6, 0, 0));
        }

        form.Children.Add(Kit.Label("Shared folders it follows").Margin(0, 12, 0, 5));
        var folders = new WrapPanel();
        foreach (var f in GuidedSetup.SharedFolders)
            folders.Children.Add(Toggle(f.Name, a.SharedFolders.Contains(f.Name), on =>
            {
                a.SharedFolders.Remove(f.Name);
                if (on) a.SharedFolders.Add(f.Name);
            }, f.Description));
        form.Children.Add(folders);
        form.Children.Add(Note("Its own mailbox and Teams\\All are always included.", 0));

        bool remote = GuidedSetup.IsRemote(a.Provider);
        var key = Check("Also create a Limited API/MCP key", a.MakeKey && !remote, v => a.MakeKey = v).Margin(0, 14, 0, 0);
        key.IsEnabled = !remote;
        form.Children.Add(key);
        form.Children.Add(Note(remote
            ? "Only agents on this PC can use the API and MCP connector."
            : "Lets the agent read and post notes and change its own settings over MCP or the local API. The key is shown once, when setup finishes."));

        var save = Kit.Btn(isNew ? "Add agent" : "Save changes", () => { if (SaveEditing()) Go(_page); }, "BtnSmPrimary");
        var buttons = Kit.Row(save).Margin(0, 16, 0, 0);
        if (!isNew)
        {
            buttons.Children.Add(Kit.Btn("Cancel", () => { _editing = NewDraft(); _editingIndex = -1; Go(_page); }, "BtnSmGhost"));
            buttons.Children.Add(Kit.Btn("Remove", () => RemoveAgent(_editingIndex), "BtnSmDanger"));
        }
        form.Children.Add(buttons);
        return form;
    }

    private async Task FillSessionsAsync(SetupAgent a, PlatformInfo platform, StackPanel host, TextBox nameBox)
    {
        List<DiscoveredSession> found;
        try { found = await Task.Run(() => SessionDiscovery.Discover(platform.Kind, 40)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { found = []; }
        if (host.Parent is null) return;
        var list = found.OrderByDescending(s => s.IsRunning).ThenByDescending(s => s.LastActiveUtc).Take(30).ToList();
        host.Children.Clear();
        if (list.Count == 0)
        {
            host.Children.Add(Kit.Text($"No {platform.Label} sessions found. Start the agent's session, then pick another platform and back to look again, or choose it later on the agent's page.", 12.5, "AmberBrush", wrap: true));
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
        var pick = new Button
        {
            Style = (Style)FindResource("BtnSm"),
            Content = content,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        System.Windows.Automation.AutomationProperties.SetName(pick, "Choose a session");
        pick.Click += (_, _) =>
        {
            var menu = new ContextMenu { PlacementTarget = pick, Placement = PlacementMode.Bottom, MinWidth = pick.ActualWidth };
            foreach (var s in list)
            {
                var head = new TextBlock();
                head.Inlines.Add(new System.Windows.Documents.Run(s.Name) { FontWeight = FontWeights.SemiBold });
                head.Inlines.Add(new System.Windows.Documents.Run("  ·  " + State(s)));
                var item = new MenuItem { Header = head, IsCheckable = false, IsChecked = s.Id == a.SessionTarget };
                System.Windows.Automation.AutomationProperties.SetName(item, s.Name);
                item.Click += (_, _) =>
                {
                    a.SessionTarget = s.Id;
                    a.SessionNote = s.Name;
                    ShowChoice();
                    // An empty name, or one setup filled in earlier, takes the session's name; a typed name stays.
                    var typed = nameBox.Text.Trim();
                    var suggested = GuidedSetup.NameFromSession(s.Name);
                    if (suggested.Length > 0 && (typed.Length == 0 || (_autoName.For == a && typed == _autoName.Name)))
                    {
                        nameBox.Text = suggested;
                        _autoName = (a, suggested);
                    }
                };
                menu.Items.Add(item);
            }
            menu.IsOpen = true;
        };
        ShowChoice();
        host.Children.Add(pick);
        host.Children.Add(Note("A running session is woken straight away."));
    }

    /// <summary>Checks the form and puts the agent in the list. False (with a message) when something is missing.</summary>
    private bool SaveEditing()
    {
        var a = _editing;
        if (a is null) return true;
        bool isNew = _editingIndex < 0;
        bool blank = a.Name.Length == 0 && a.Email.Length == 0 && a.SessionTarget.Length == 0;
        if (blank && isNew) { _editing = null; return true; }
        if (!ConfigStore.IsValidRecipientName(a.Name, out var reason)) { Ask(reason); return false; }
        if (_plan.Agents.Where((x, i) => i != _editingIndex).Any(x => x.Name.Equals(a.Name, StringComparison.OrdinalIgnoreCase))
            || Engine.Config.Data.Recipients.Any(r => r.Name.Equals(a.Name, StringComparison.OrdinalIgnoreCase)))
        {
            Ask($"There is already an agent named {a.Name}.");
            return false;
        }
        var platform = Platforms.ForDisplay(a.Provider);
        if (!platform.SessionCapable && !IsMcp(a) && a.Email.Length == 0)
        {
            Ask($"{platform.Label} agents are alerted by email: enter {a.Name}'s email address.");
            return false;
        }
        if (a.Email.Length > 0 && !a.Email.Contains('@'))
        {
            Ask($"'{a.Email}' doesn't look like an email address.");
            return false;
        }
        if (GuidedSetup.IsRemote(a.Provider)) a.MakeKey = false;

        if (isNew) _plan.Agents.Add(a);
        else
        {
            var old = _plan.Agents[_editingIndex].Name;
            _plan.Agents[_editingIndex] = a;
            if (!old.Equals(a.Name, StringComparison.Ordinal))
                foreach (var g in _plan.Groups)
                    for (int i = 0; i < g.Members.Count; i++)
                        if (g.Members[i].Equals(old, StringComparison.OrdinalIgnoreCase)) g.Members[i] = a.Name;
        }
        _editing = null;
        _editingIndex = -1;
        return true;
    }

    private void RemoveAgent(int index)
    {
        var name = _plan.Agents[index].Name;
        _plan.Agents.RemoveAt(index);
        foreach (var g in _plan.Groups) g.Members.RemoveAll(m => m.Equals(name, StringComparison.OrdinalIgnoreCase));
        _plan.Groups.RemoveAll(g => g.Members.Count == 0);
        _groupMembers.Remove(name);
        _editing = NewDraft();
        _editingIndex = -1;
        Go(_page);
    }

    // ----- 4. Groups ------------------------------------------------------------------------------

    private UIElement GroupsPage()
    {
        var p = new StackPanel();
        p.Children.Add(Title1("Groups"));
        p.Children.Add(Lead("A group is a set of agents that share a folder: a note in the group's Teams folder alerts every member. Use groups for a project team, a set of reviewers, or a brainstorm."));

        var list = new StackPanel();
        list.Children.Add(Kit.Label("Your groups").Margin(0, 4, 0, 8));
        list.Children.Add(GroupRow(GuidedSetup.AllGroup, _plan.Agents.Select(a => a.Name).ToList(), Kit.Pill("Required"), "Made for you, so there is always one place that reaches everyone."));
        foreach (var g in _plan.Groups.ToList())
        {
            var remove = Kit.Btn("Remove", () => { _plan.Groups.Remove(g); Go(_page); }, "BtnSmGhost").Margin(6, 0, 0, 0);
            System.Windows.Automation.AutomationProperties.SetName(remove, $"Remove {g.Name}");
            var badges = Kit.Row(Kit.Pill(g.EmailRightAway ? "Email right away" : "Standard", g.EmailRightAway ? "accent" : ""), remove);
            list.Children.Add(GroupRow(g.Name, g.Members, badges, null));
        }

        var form = new StackPanel();
        form.Children.Add(Kit.Text("Add a group (optional)", 15, bold: true).Margin(0, 0, 0, 10));
        form.Children.Add(Kit.Label("Group name"));
        var name = new TextBox { Text = _groupName, Width = 260, HorizontalAlignment = HorizontalAlignment.Left };
        System.Windows.Automation.AutomationProperties.SetName(name, "Group name");
        name.TextChanged += (_, _) => _groupName = name.Text;
        form.Children.Add(name);
        form.Children.Add(Kit.Label("Members").Margin(0, 12, 0, 5));
        var members = new WrapPanel();
        foreach (var a in _plan.Agents)
            members.Children.Add(Toggle(a.Name, _groupMembers.Contains(a.Name), on => { if (on) _groupMembers.Add(a.Name); else _groupMembers.Remove(a.Name); }));
        form.Children.Add(members);

        form.Children.Add(Kit.Label("Alert rules").Margin(0, 10, 0, 5));
        var standard = Kit.Chip("Standard", "GroupRule", !_groupEmailNow, () => _groupEmailNow = false);
        var now = Kit.Chip("Brainstorming: email right away", "GroupRule", _groupEmailNow, () => _groupEmailNow = true);
        System.Windows.Automation.AutomationProperties.SetName(standard, "Standard");
        System.Windows.Automation.AutomationProperties.SetName(now, "Brainstorming: email right away");
        form.Children.Add(Kit.Row(standard, now));
        form.Children.Add(Note("Standard: each member is alerted its usual way, with its own batching and limits. Email right away: email alerts for this group's notes go out at once instead of waiting for a batch, which suits a live brainstorm. You can change a group's alert rules later on its page.", 6));
        form.Children.Add(Kit.Row(Kit.Btn("Add group", () => { if (AddGroup()) Go(_page); }, "BtnSmPrimary")).Margin(0, 14, 0, 0));

        p.Children.Add(Columns(Panel(list, 0), Panel(form, 0), 330));
        return p;
    }

    private UIElement GroupRow(string name, List<string> members, UIElement badges, string? note)
    {
        var p = new StackPanel();
        p.Children.Add(Kit.Split(Kit.Text(name, 13.5, bold: true), badges));
        p.Children.Add(Kit.Text(members.Count == 0 ? "No members yet" : string.Join(", ", members), 12, "Text2Brush", wrap: true).Margin(0, 4, 0, 0));
        p.Children.Add(Kit.Text($"Teams\\{name}", 11.5, "Text3Brush").Margin(0, 2, 0, 0));
        if (note is not null) p.Children.Add(Note(note));
        var b = new Border { Padding = new Thickness(10, 8, 10, 8), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 0, 8), Child = p };
        b.SetResourceReference(Border.BackgroundProperty, "Surface2Brush");
        b.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        return b;
    }

    /// <summary>Adds the group in the form. False (with a message) when the name or members aren't right.</summary>
    private bool AddGroup()
    {
        var n = _groupName.Trim();
        if (!ConfigStore.IsValidRecipientName(n, out var reason)) { Ask(reason.Replace("agent", "group").Replace("Agent", "Group")); return false; }
        if (n.Equals(GuidedSetup.AllGroup, StringComparison.OrdinalIgnoreCase) || _plan.Groups.Any(g => g.Name.Equals(n, StringComparison.OrdinalIgnoreCase))
            || Engine.Config.Data.Groups.Any(g => g.Name.Equals(n, StringComparison.OrdinalIgnoreCase)))
        { Ask($"There is already a group named {n}."); return false; }
        var members = _plan.Agents.Select(a => a.Name).Where(_groupMembers.Contains).ToList();
        if (members.Count == 0) { Ask($"Pick at least one member for {n}."); return false; }
        _plan.Groups.Add(new SetupGroup { Name = n, Members = members, EmailRightAway = _groupEmailNow });
        _groupName = "";
        _groupMembers.Clear();
        _groupEmailNow = false;
        return true;
    }

    // ----- 5. Your inbox --------------------------------------------------------------------------

    private UIElement InboxPage()
    {
        var p = new StackPanel();
        var owner = _plan.OwnerName.Trim().Length > 0 ? _plan.OwnerName.Trim() : "you";
        p.Children.Add(Title1("Your inbox"));
        p.Children.Add(Lead("Agents often ask you something in their own chat and keep working, and the question scrolls away. Your inbox keeps every agent's questions and requests for you in one place, and you answer them there: each answer goes straight back to the agent, marked as yours."));

        var choice = new StackPanel();
        choice.Children.Add(Kit.Text("Do you want an inbox for agents' questions and requests?", 15, bold: true, wrap: true).Margin(0, 0, 0, 10));
        var yes = Kit.Chip("Yes, set up my inbox (recommended)", "OwnerInbox", _plan.OwnerInbox, () => { _plan.OwnerInbox = true; Go(_page); });
        var no = Kit.Chip("Not now", "OwnerInbox", !_plan.OwnerInbox, () => { _plan.OwnerInbox = false; Go(_page); });
        System.Windows.Automation.AutomationProperties.SetName(yes, "Yes, set up my inbox");
        System.Windows.Automation.AutomationProperties.SetName(no, "Not now");
        choice.Children.Add(Kit.Row(yes, no));
        choice.Children.Add(Note(_plan.OwnerInbox
            ? "Each agent's welcome note will explain how to use it."
            : "You can turn it on later on the Inbox page in the sidebar.", 8));
        p.Children.Add(Panel(choice));
        if (!_plan.OwnerInbox) return p;

        var how = new StackPanel();
        how.Children.Add(Kit.Text("How it works", 14, bold: true).Margin(0, 0, 0, 8));
        how.Children.Add(Kit.Text("1. An agent asks you in its own chat first, and at the same time posts the question to your inbox.", 12.5, "Text2Brush", wrap: true).Margin(0, 0, 0, 4));
        how.Children.Add(Kit.Text("2. The question waits for the time below. If you answer in the chat first, the agent takes it back, so you never see it twice.", 12.5, "Text2Brush", wrap: true).Margin(0, 0, 0, 4));
        how.Children.Add(Kit.Text("3. Then it shows in the inbox panel, the tray icon gets a yellow dot and a notification appears. Answer it there.", 12.5, "Text2Brush", wrap: true));
        how.Children.Add(Kit.Label("Folder").Margin(0, 12, 0, 4));
        how.Children.Add(Kit.Mono(_plan.OwnerInboxPath, 11.5));
        how.Children.Add(Note($"Answers are signed {(owner == "you" ? "\"Owner\" (add your name in step 2 to sign them with it)" : owner)}."));

        var settings = new StackPanel();
        settings.Children.Add(Kit.Text("Settings", 14, bold: true).Margin(0, 0, 0, 8));
        settings.Children.Add(Kit.Label("Wait before showing a question (minutes)"));
        var hold = new TextBox { Text = _holdText, Width = 80, HorizontalAlignment = HorizontalAlignment.Left };
        System.Windows.Automation.AutomationProperties.SetName(hold, "Wait before showing a question (minutes)");
        hold.TextChanged += (_, _) => _holdText = hold.Text;
        settings.Children.Add(hold);
        settings.Children.Add(Note("30 minutes suits most people. 0 shows questions at once. Each agent can have its own time later, on its page.", 6));
        settings.Children.Add(Kit.Label("Notifications").Margin(0, 14, 0, 5));
        settings.Children.Add(Kit.Row(
            Kit.Chip("Every new item", "OwnerNotify", _plan.OwnerNotify == "new", () => _plan.OwnerNotify = "new"),
            Kit.Chip("Urgent only", "OwnerNotify", _plan.OwnerNotify == "urgent", () => _plan.OwnerNotify = "urgent"),
            Kit.Chip("Off", "OwnerNotify", _plan.OwnerNotify == "off", () => _plan.OwnerNotify = "off")));
        settings.Children.Add(Note("The tray icon's yellow dot shows either way. Quiet hours for notifications are on the Inbox page.", 6));

        p.Children.Add(Columns(Panel(how, 0), Panel(settings, 0), 330));
        return p;
    }

    /// <summary>Reads the wait time typed on the inbox step. False (with a message) when it isn't 0 to 1440.</summary>
    private bool CheckHold()
    {
        if (int.TryParse(_holdText.Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var m) && m is >= 0 and <= 1440)
        {
            _plan.OwnerHoldMinutes = m;
            return true;
        }
        Ask("Enter a wait of 0 to 1440 minutes.");
        return false;
    }

    // ----- 6. Review ------------------------------------------------------------------------------

    private UIElement ReviewPage()
    {
        var p = new StackPanel();
        p.Children.Add(Title1("Review"));
        p.Children.Add(Lead("Check what setup will do. Finishing makes the folders, saves the agents and groups, and sends each agent its welcome note."));

        UIElement Header(string title, int step) =>
            Kit.Split(Kit.Text(title, 14, bold: true), Kit.Btn("Change", () => Go(step), "BtnSmGhost").Tip($"Back to {StepNames[step]}")).Margin(0, 0, 0, 10);

        var hub = new StackPanel();
        hub.Children.Add(Header("Hub & folders", 1));
        hub.Children.Add(Kit.Mono(_plan.HubPath, 11.5));
        hub.Children.Add(Kit.Text(_plan.CreateFolders
            ? "Makes: " + string.Join(", ", GuidedSetup.SharedFolders.Select(f => f.Name)) + $", a mailbox for each agent, and a Teams folder for each group."
            : "Uses the hub as it is; makes only the mailboxes and group folders.", 12, "Text2Brush", wrap: true).Margin(0, 8, 0, 0));
        hub.Children.Add(Kit.Text(_plan.OwnerName.Length > 0 ? $"Your name: {_plan.OwnerName}" : "Your name: not set (alerts say \"the owner\")", 12, "Text2Brush", wrap: true).Margin(0, 8, 0, 0));
        hub.Children.Add(Kit.Split(
            Kit.Text(_plan.OwnerInbox ? $"Your inbox: on, questions wait {_plan.OwnerHoldMinutes} min" : "Your inbox: not now", 12, "Text2Brush", wrap: true),
            Kit.Btn("Change", () => Go(InboxStep), "BtnSmGhost").Tip("Back to Your inbox")).Margin(0, 6, 0, 0));

        var agents = new StackPanel();
        agents.Children.Add(Header($"Agents ({_plan.Agents.Count})", 2));
        foreach (var a in _plan.Agents)
        {
            var (route, tone) = Route(a);
            var badges = new WrapPanel { Margin = new Thickness(0, 3, 0, 0) };
            badges.Children.Add(Kit.Pill(route, tone).Margin(0, 0, 4, 2));
            if (a.MakeKey) badges.Children.Add(Kit.Pill("Key", "accent", "Gets a Limited API/MCP key, shown once when setup finishes.").Margin(0, 0, 4, 2));
            if (a.Email.Length > 0 && !(Platforms.ForDisplay(a.Provider) is { SessionCapable: false } && !IsMcp(a)))
                badges.Children.Add(Kit.Pill("Backup email").Margin(0, 0, 4, 2));
            var avatar = new PlatformAvatar { Provider = a.Provider, Size = 22, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Top };
            var line = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            DockPanel.SetDock(avatar, Dock.Left);
            line.Children.Add(avatar);
            line.Children.Add(Kit.Col(Kit.Text(a.Name, 13, bold: true), badges));
            agents.Children.Add(line);
        }

        var groups = new StackPanel();
        groups.Children.Add(Header($"Groups ({_plan.Groups.Count + 1})", 3));
        void GroupLine(string name, int count, string rule, string tone)
        {
            var pill = Kit.Pill(rule, tone);
            pill.VerticalAlignment = VerticalAlignment.Center;
            groups.Children.Add(Kit.Split(Kit.Col(Kit.Text(name, 13, bold: true), Kit.Text($"{count} member{(count == 1 ? "" : "s")}", 12, "Text2Brush")), pill).Margin(0, 0, 0, 10));
        }
        GroupLine(GuidedSetup.AllGroup, _plan.Agents.Count, "Standard", "");
        foreach (var g in _plan.Groups) GroupLine(g.Name, g.Members.Count, g.EmailRightAway ? "Email right away" : "Standard", g.EmailRightAway ? "accent" : "");

        var cards = new Grid();
        for (int i = 0; i < 5; i++) cards.ColumnDefinitions.Add(new ColumnDefinition { Width = i % 2 == 1 ? new GridLength(12) : new GridLength(1, GridUnitType.Star) });
        var hubCard = Panel(hub, 0); Grid.SetColumn(hubCard, 0);
        var agentCard = Panel(agents, 0); Grid.SetColumn(agentCard, 2);
        var groupCard = Panel(groups, 0); Grid.SetColumn(groupCard, 4);
        cards.Children.Add(hubCard);
        cards.Children.Add(agentCard);
        cards.Children.Add(groupCard);
        p.Children.Add(cards.Margin(0, 0, 0, 16));

        p.Children.Add(Check("Send each agent a welcome note (recommended)", _sendWelcome, v => { _sendWelcome = v; SetNextText(); }));
        p.Children.Add(Note("Each note goes in the agent's own mailbox and explains the setup: its folders, the shared folders and what they're for, the other agents and groups, and how to post and reply. Its alert also tests that the agent can be reached.", 4).Margin(24, 4, 0, 10));

        // Only the real copy (default data folder) may touch the startup entry, never a test copy run with --data-dir.
        if (IsDefaultData)
        {
            p.Children.Add(Check("Start Asterism with Windows", _startWithWindows, v => _startWithWindows = v));
            p.Children.Add(Note("Alerts are only sent while Asterism is running.", 4).Margin(24, 4, 0, 10));
        }

        // Everything worth knowing before finishing, in one list.
        var notes = new List<string>();
        if (Engine.Config.Data.Settings.Paused)
            notes.Add("Alerts are paused. Setup leaves them paused, so the welcome notes (and anything else held) go out only when you click Resume Alerts.");
        var remote = _plan.Agents.Where(a => GuidedSetup.IsRemote(a.Provider)).Select(a => a.Name).ToList();
        if (remote.Count > 0 && !HubInCloud)
            notes.Add($"{string.Join(", ", remote)} {(remote.Count == 1 ? "runs" : "run")} online and can't read a hub on this PC's disk. Change the hub to a cloud drive folder first.");
        var emailNames = _plan.Agents.Where(a => a.Email.Length > 0).Select(a => a.Name).ToList();
        if (emailNames.Count > 0 && !AgentMailKeySaved)
            notes.Add($"{string.Join(", ", emailNames)} {(emailNames.Count == 1 ? "uses" : "use")} email, which needs an AgentMail key. Add it in Settings → Email after setup.");
        var noSession = _plan.Agents.Where(a => Platforms.ForDisplay(a.Provider).SessionCapable && a.SessionTarget.Length == 0).Select(a => a.Name).ToList();
        if (noSession.Count > 0)
            notes.Add($"No session chosen for {string.Join(", ", noSession)}, so {(noSession.Count == 1 ? "its" : "their")} alerts can't be delivered yet. Choose one on the agent's page after setup.");
        var notSignedIn = _plan.Agents.Where(a => McpPlatforms.For(a.Provider) is { } m && !Engine.McpPlugin.SignedIn(m.ServerUrl)).Select(a => a.Name).ToList();
        if (notSignedIn.Count > 0)
            notes.Add($"{string.Join(", ", notSignedIn)} isn't signed in yet, so MCP tasks can't be sent. Sign in on the agent's page.");
        if (notes.Count > 0)
        {
            var list = Kit.Col(Kit.Text(notes.Count == 1 ? "Before you finish" : $"Before you finish ({notes.Count})", 13, bold: true).Margin(0, 0, 0, 4));
            foreach (var n in notes) list.Children.Add(Kit.Text("•  " + n, 12.5, "TextBrush", wrap: true).Margin(0, 3, 0, 0));
            p.Children.Add(Warning(list));
        }
        return p;
    }

    private bool AgentMailKeySaved
    {
        get
        {
            var f = Engine.Config.Data.Settings.AgentMailKeyFile;
            return !string.IsNullOrWhiteSpace(f) && File.Exists(f);
        }
    }

    private bool IsDefaultData =>
        Path.GetFullPath(Engine.DataDir).TrimEnd('\\').Equals(Path.GetFullPath(TimeHelper.DefaultDataDir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    // ----- Finish ---------------------------------------------------------------------------------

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

        // Keys are made now; only their fingerprints are saved, and each key is shown once on the results page.
        var keys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in _plan.Agents)
        {
            a.KeyHash = a.KeyHint = "";
            if (!a.MakeKey || GuidedSetup.IsRemote(a.Provider)) continue;
            var (key, hash, hint) = ConnectorKeys.Create();
            a.KeyHash = hash;
            a.KeyHint = hint;
            keys[a.Name] = key;
        }

        var now = TimeHelper.UnixNow();
        // Setup never changes Pause: if alerts were paused, they stay paused (and everything held stays held)
        // until Resume Alerts is clicked.
        var res = Engine.Config.Update(c => GuidedSetup.Apply(c, _plan, now));
        if (!res.Ok) { Ask($"The settings couldn't be saved: {res.Error}"); return; }
        foreach (var (n, k) in keys) _newKeys[n] = k;
        Engine.LogLine("INFO", $"Guided setup finished: hub {_plan.HubPath}, agents {string.Join(", ", _plan.Agents.Select(a => a.Name))}" +
                               (keys.Count > 0 ? $", keys for {string.Join(", ", keys.Keys)}." : "."));
        if (_startWithWindows && IsDefaultData && StartupRegistry.SetStartWithWindows(true) is { } err) Engine.LogLine("WARN", $"Start with Windows: {err}");
        _shell.RefreshNow();

        _done = true;
        _back.Visibility = Visibility.Collapsed;
        _skip.Visibility = Visibility.Collapsed;
        _stepText.Text = "";
        _next.Content = "Open Asterism";
        RenderRail();
        ShowResults();
        if (_sendWelcome && _plan.Agents.Count > 0) _ = WriteWelcomeNotesAsync();
    }

    /// <summary>
    /// Writes the welcome notes off the UI thread. The setup is already saved, so a failure (a disconnected or
    /// read-only mailbox) only means some notes are missing: the row says so and offers Try again.
    /// </summary>
    private async Task WriteWelcomeNotesAsync(IReadOnlyCollection<string>? onlyFor = null)
    {
        var failures = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in onlyFor ?? _plan.Agents.Select(a => a.Name).ToList()) _noteFailures.Remove(n);
        try
        {
            var files = await Task.Run(() =>
            {
                Engine.PollOnce();
                return GuidedSetup.WriteWelcomeNotes(_plan, TimeHelper.NowEastern(), GoogleDriveResolver.ResolveDrivePath, onlyFor, failures);
            });
            _welcomeFiles.AddRange(files.Select(f => Path.GetFileName(f)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            foreach (var a in onlyFor ?? _plan.Agents.Select(x => x.Name).ToList()) failures.TryAdd(a, ex.Message);
        }
        foreach (var (n, why) in failures) _noteFailures[n] = why;
        if (failures.Count > 0)
            Engine.LogLine("WARN", $"Guided setup: welcome notes not written for {string.Join(", ", failures.Keys)}: {failures.Values.First()}");
        StartResultTimer();
    }

    // ----- Results --------------------------------------------------------------------------------

    private void ShowResults()
    {
        var p = new StackPanel();
        p.Children.Add(Title1("Setup is done"));
        p.Children.Add(Lead(_sendWelcome && _plan.Agents.Count > 0
            ? "Your hub, agents and groups are saved. Each agent's welcome-note alert shows below as it comes in; you can open Asterism at any time, and the results also show on the Now page."
            : "Your hub, agents and groups are saved."));

        if (_sendWelcome && _plan.Agents.Count > 0)
        {
            if (Engine.Config.Data.Settings.Paused)
                p.Children.Add(Warning("Alerts are paused: the welcome notes wait until you click Resume Alerts."));
            var delivery = new StackPanel();
            delivery.Children.Add(Kit.Text("Welcome-note alerts", 14, bold: true).Margin(0, 0, 0, 10));
            _deliveryRows = new StackPanel();
            delivery.Children.Add(_deliveryRows);
            delivery.Children.Add(Note("Delivered means Asterism handed the agent its alert. Ask the agent whether it read its welcome note to be sure.", 6));
            p.Children.Add(Panel(delivery));
            RenderDelivery();
        }

        if (_newKeys.Count > 0) p.Children.Add(Panel(KeysPanel()));

        var next = GuidedSetup.WhatsNext(Engine.Config.Data, Engine.Schedules.All().Count, AgentMailKeySaved);
        if (next.Count > 0) p.Children.Add(WhatsNextPanel(next));
        _body.Content = p;
    }

    private UIElement KeysPanel()
    {
        var s = Engine.Config.Data.Settings;
        var mcpUrl = SettingsView.ConnectorAddress(s);
        var p = new StackPanel();
        p.Children.Add(Kit.Text("New keys: copy them now", 14, bold: true));
        p.Children.Add(Kit.Text("Each key is shown only here. Asterism keeps only a fingerprint, so a lost key can't be shown again; make a new one on the Permissions page.", 12.5, "Text2Brush", wrap: true).Margin(0, 4, 0, 10));
        foreach (var (agent, key) in _newKeys)
        {
            var box = new TextBox { Text = key, IsReadOnly = true }.Styled("MonoBox");
            System.Windows.Automation.AutomationProperties.SetName(box, $"Key for {agent}");
            var copyKey = Kit.Btn("Copy key", () => { _shell.CopyToClipboard(key, $"{agent}'s key copied."); _keysCopied.Add(agent); }, "BtnSmPrimary").Margin(8, 0, 0, 0);
            var copyMcp = Kit.Btn("Copy MCP settings", () => { _shell.CopyToClipboard(PermissionsView.McpSettingsJson(mcpUrl, key), $"MCP settings for {agent} copied (with the key)."); _keysCopied.Add(agent); }).Margin(6, 0, 0, 0);
            System.Windows.Automation.AutomationProperties.SetName(copyKey, $"Copy key for {agent}");
            System.Windows.Automation.AutomationProperties.SetName(copyMcp, $"Copy MCP settings for {agent}");
            p.Children.Add(Kit.Text(agent, 13, bold: true).Margin(0, 4, 0, 4));
            p.Children.Add(Kit.Split(box, Kit.Row(copyKey, copyMcp)).Margin(0, 0, 0, 8));
        }
        p.Children.Add(Note($"MCP connector: {mcpUrl}. Local API: http://127.0.0.1:{s.ApiPort}" + (s.ApiEnabled ? "" : " (off; turn it on in Settings → Integrations)") + ".", 2));
        return p;
    }

    private UIElement WhatsNextPanel(List<NextStep> steps)
    {
        var p = new StackPanel();
        p.Children.Add(Kit.Text("What's next in Asterism", 14, bold: true).Margin(0, 0, 0, 10));
        var row = new UniformGrid { Columns = steps.Count };
        foreach (var step in steps)
        {
            var go = Kit.Btn(NextStepButton(step.Action), () => DoNextStep(step.Action), "BtnSm").Margin(0, 10, 0, 0);
            go.HorizontalAlignment = HorizontalAlignment.Left;
            var card = Kit.Col(Kit.Text(step.Title, 13, bold: true), Kit.Text(step.Detail, 12, "Text2Brush", wrap: true).Margin(0, 4, 0, 0), go);
            var b = new Border { Padding = new Thickness(12, 10, 12, 10), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 10, 0), Child = card };
            b.SetResourceReference(Border.BackgroundProperty, "Surface2Brush");
            b.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
            row.Children.Add(b);
        }
        p.Children.Add(row);
        return Panel(p);
    }

    internal static string NextStepButton(string action) => action switch
    {
        "email" => "Open Settings → Email",
        "hub" => "Open Settings → Folders",
        "keys" => "Open Permissions",
        "schedule" => "New scheduled wake",
        _ => "Open"
    };

    /// <summary>Closes setup (after the keys check) and opens the place in the main window where the step is done.</summary>
    private void DoNextStep(string action)
    {
        Close();
        if (!_closed) return; // closing was cancelled to copy a key first
        RunNextStep(_shell, action);
    }

    internal static void RunNextStep(IHubShell shell, string action)
    {
        switch (action)
        {
            case "email": shell.ShowSettings("email"); break;
            case "hub": shell.ShowSettings("general"); break;
            case "keys": shell.Navigate("permissions"); break;
            case "schedule": shell.NewSchedule(GuidedSetup.AllGroup, true); break;
        }
    }

    private void StartResultTimer()
    {
        RenderDelivery();
        if (_resultTimer is null)
        {
            _resultTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _resultTimer.Tick += (_, _) => RenderDelivery();
        }
        _resultTimer.Start();
    }

    private RecentAlertRecord? WelcomeAlertFor(string agent, IReadOnlyList<RecentAlertRecord> alerts) =>
        alerts.FirstOrDefault(r => r.Recipients.ContainsKey(agent)
            && _welcomeFiles.Any(f => r.File.Contains(f, StringComparison.OrdinalIgnoreCase) || f.Contains(r.File, StringComparison.OrdinalIgnoreCase)));

    /// <summary>Redraws only the delivery rows, so the key boxes and buttons above and below stay put.</summary>
    private void RenderDelivery()
    {
        if (_deliveryRows is null) return;
        var alerts = Engine.GetStatusSnapshot().RecentAlerts;
        _deliveryRows.Children.Clear();
        bool allSettled = _welcomeFiles.Count > 0 || _noteFailures.Count > 0;
        foreach (var a in _plan.Agents)
        {
            string pill, tone, detail = "";
            Button? action = null;
            if (_noteFailures.TryGetValue(a.Name, out var why))
            {
                (pill, tone, detail) = ("Note not written", "red", why);
                var name = a.Name;
                action = Kit.Btn("Try again", () => { _ = WriteWelcomeNotesAsync([name]); });
            }
            else if (WelcomeAlertFor(a.Name, alerts) is { } hit)
            {
                var o = hit.Recipients[a.Name];
                if (o.Ok) (pill, tone, detail) = ("Delivered", "green", o.Detail);
                else
                {
                    (pill, tone, detail) = (o.Outcome, "red", o.Detail);
                    var (id, name) = (hit.Id, a.Name);
                    action = Kit.Btn("Send again", () => _ = ResendAsync(id, name));
                }
            }
            else
            {
                (pill, tone) = ("Waiting", "");
                detail = _welcomeFiles.Count == 0 ? "Writing the welcome note…" : "Waiting to be sent";
                allSettled = false;
            }

            var avatar = new PlatformAvatar { Provider = a.Provider, Size = 24, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
            var words = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = detail.Length > 0 ? detail : null };
            words.Inlines.Add(new System.Windows.Documents.Run(a.Name) { FontWeight = FontWeights.SemiBold });
            if (detail.Length > 0) words.Inlines.Add(new System.Windows.Documents.Run("   " + detail) { FontSize = 12 });
            var right = Kit.Row(Kit.Pill(pill, tone));
            if (action is not null)
            {
                action.Margin = new Thickness(8, 0, 0, 0);
                System.Windows.Automation.AutomationProperties.SetName(action, $"{action.Content} for {a.Name}");
                right.Children.Add(action);
            }
            var line = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            DockPanel.SetDock(avatar, Dock.Left);
            DockPanel.SetDock(right, Dock.Right);
            line.Children.Add(avatar);
            line.Children.Add(right);
            line.Children.Add(words);
            _deliveryRows.Children.Add(line);
        }
        if (allSettled) _resultTimer?.Stop();
    }

    private async Task ResendAsync(string alertId, string agent)
    {
        var (ok, detail) = await Task.Run(() => Engine.ResendAlert(alertId, agent));
        _shell.ShowToast(ok ? $"Sent {agent}'s alert again." : $"Couldn't send {agent}'s alert again: {detail}");
        StartResultTimer();
    }
}
