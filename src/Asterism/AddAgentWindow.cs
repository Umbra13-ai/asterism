using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Asterism.Core;

namespace Asterism;

/// <summary>
/// Adds an agent: its name, its platform (shown as tiles, so the choice is plain), its home folder (made in the
/// agents' home folder location, an existing folder, or none yet) and the groups it joins.
/// </summary>
public sealed class AddAgentWindow : Window
{
    private readonly IHubShell _shell;
    private readonly TextBox _name = new();
    private readonly TextBlock _createPath = Kit.Mono("", 12, "Text2Brush");
    private readonly TextBlock _existingPath = Kit.Mono("", 12, "Text2Brush");
    private readonly TextBlock _problem = Kit.Text("", 12.5, "RedBrush", wrap: true);
    private readonly RadioButton _create, _existing, _none;
    private readonly Dictionary<string, CheckBox> _groups = new(StringComparer.OrdinalIgnoreCase);
    private readonly CheckBox _welcome = new() { Content = "Send it a welcome note once it can be reached (recommended)", IsChecked = true, Margin = new Thickness(0, 14, 0, 0) };
    private string _provider = "";
    private string _existingFolder = "";

    /// <summary>The new agent's id once it is added.</summary>
    public string? AddedId { get; private set; }

    private AsterismEngine Engine => _shell.Engine;

    public AddAgentWindow(IHubShell shell)
    {
        _shell = shell;
        Title = "Add Agent";
        Width = 680;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        SetResourceReference(BackgroundProperty, "CanvasBrush");
        SetResourceReference(ForegroundProperty, "TextBrush");
        FontFamily = (System.Windows.Media.FontFamily)FindResource("SansFont");
        FontSize = 13;
        SourceInitialized += (_, _) => ThemeHelper.ApplyTitleBarTheme(this);

        var cfg = Engine.Config.Data;
        var form = new StackPanel();
        form.Children.Add(Kit.PageHeader("Add Agent", "Name the agent, pick its platform, and choose where notes sent to it land."));

        form.Children.Add(Kit.Label("Name"));
        System.Windows.Automation.AutomationProperties.SetName(_name, "Agent name");
        _name.TextChanged += (_, _) => ShowCreatePath();
        form.Children.Add(_name);
        form.Children.Add(Kit.Desc("The name it signs its notes with. It also names its home folder."));

        form.Children.Add(Kit.Label("Platform: which AI app the agent runs in").Margin(0, 14, 0, 6));
        var tiles = new UniformGrid { Columns = 4 };
        foreach (var plat in Platforms.All)
        {
            var content = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            content.Children.Add(new PlatformAvatar { Provider = plat.Name, Size = 22, HorizontalAlignment = HorizontalAlignment.Center });
            content.Children.Add(new TextBlock { Text = plat.Label, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 0), TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap });
            var tile = new RadioButton { Style = (Style)FindResource("PlatformCard"), GroupName = "AddAgentPlatform", Content = content, ToolTip = plat.Label };
            System.Windows.Automation.AutomationProperties.SetName(tile, plat.Label);
            tile.Checked += (_, _) => _provider = plat.Name;
            tiles.Children.Add(tile);
        }
        form.Children.Add(tiles);

        form.Children.Add(Kit.Label("Home folder: where notes sent straight to it land").Margin(0, 14, 0, 6));
        bool canCreate = GuidedSetup.MailboxesParent(cfg) is not null;
        _create = Choice("Make a new folder for it", canCreate);
        _existing = Choice("Use a folder that already exists", true);
        _none = Choice("No home folder for now", true);
        var browse = Kit.Btn("Browse…", BrowseExisting);
        form.Children.Add(_create);
        form.Children.Add((canCreate ? _createPath : Kit.Text("Set the hub folder in Settings → General → Folders first, or use a folder that already exists.", 12, "AmberBrush", wrap: true)).Margin(26, 2, 0, 8));
        form.Children.Add(_existing);
        form.Children.Add(Kit.Row(browse, _existingPath).Margin(26, 4, 0, 8));
        form.Children.Add(_none);
        form.Children.Add(Kit.Desc("You can add one later on the agent's Folders tab.").Margin(26, 2, 0, 0));
        (canCreate ? _create : _existing).IsChecked = true;
        ShowCreatePath();

        if (cfg.Groups.Count > 0)
        {
            form.Children.Add(Kit.Label("Groups it joins").Margin(0, 14, 0, 6));
            var wrap = new WrapPanel();
            foreach (var g in cfg.Groups.OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase))
            {
                var box = new CheckBox { Content = g.Name, Margin = new Thickness(0, 0, 18, 6), IsChecked = g.Name.Equals(GuidedSetup.AllGroup, StringComparison.OrdinalIgnoreCase) };
                _groups[g.Name] = box;
                wrap.Children.Add(box);
            }
            form.Children.Add(wrap);
            form.Children.Add(Kit.Desc("A group shares its folders with every member, so joining one is how an agent follows them."));
        }

        form.Children.Add(_welcome);
        form.Children.Add(Kit.Desc("Goes in its home folder when you first save a way to reach it (a session to wake, an email address or MCP): what Asterism is, the folders it follows, the other agents and how to reply. Its alert also tests that the agent can be reached. The Welcome Note button on its page sends one at any time.").Margin(26, 2, 0, 0));
        form.Children.Add(_problem.Margin(0, 12, 0, 0));
        var add = Kit.Btn("Add agent", Add, "BtnPrimary");
        add.IsDefault = true;
        var cancel = Kit.Btn("Cancel", Close, "BtnGhost");
        cancel.IsCancel = true;
        form.Children.Add(Kit.Split(new Border(), Kit.Row(cancel, add)).Margin(0, 14, 0, 0));

        Content = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MaxHeight = SystemParameters.WorkArea.Height - 80,
            Content = new Border { Padding = new Thickness(24, 20, 24, 20), Child = form }
        };
        Loaded += (_, _) => _name.Focus();
    }

    private RadioButton Choice(string text, bool enabled)
    {
        var r = new RadioButton { Content = text, GroupName = "AddAgentHome", IsEnabled = enabled, Margin = new Thickness(0, 4, 0, 0) };
        r.SetResourceReference(ForegroundProperty, "TextBrush");
        return r;
    }

    private void ShowCreatePath()
    {
        var name = _name.Text.Trim();
        _createPath.Text = GuidedSetup.SuggestedHomeFolder(Engine.Config.Data, name)
                           ?? (GuidedSetup.MailboxesParent(Engine.Config.Data) is { } parent ? Path.Combine(parent, "<agent name>") : "");
    }

    private void BrowseExisting()
    {
        var picked = InputDialogs.BrowseFolder("Choose the agent's home folder", _existingFolder.Length > 0 ? _existingFolder : GuidedSetup.MailboxesParent(Engine.Config.Data) ?? "");
        if (string.IsNullOrEmpty(picked)) return;
        _existingFolder = picked;
        _existingPath.Text = picked;
        _existing.IsChecked = true;
    }

    private void Add()
    {
        _problem.Text = "";
        var cfg = Engine.Config.Data;
        var name = _name.Text.Trim();
        if (!ConfigStore.IsValidRecipientName(name, out var reason)) { _problem.Text = reason; return; }
        if (cfg.Recipients.Any(r => r.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) { _problem.Text = $"An agent named '{name}' already exists."; return; }
        if (_provider.Length == 0) { _problem.Text = "Pick the agent's platform."; return; }

        string? home = null;
        if (_create.IsChecked == true)
        {
            home = GuidedSetup.SuggestedHomeFolder(cfg, name);
            if (home is null) { _problem.Text = "Set the hub folder first, or use a folder that already exists."; return; }
            if (Directory.Exists(home))
            {
                var use = MessageBox.Show(this, $"The folder {home} already exists.\n\nUse it as {name}'s home folder? Anything already in it stays.",
                    "Add Agent", MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (use != MessageBoxResult.Yes) return;
            }
            else
            {
                try { Directory.CreateDirectory(home); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _problem.Text = $"Couldn't make {home}: {ex.Message}";
                    return;
                }
            }
        }
        else if (_existing.IsChecked == true)
        {
            if (_existingFolder.Length == 0) { _problem.Text = "Click Browse… to choose the folder."; return; }
            home = _existingFolder;
        }

        var rec = ConfigStore.MakeRecipient(name, provider: _provider, folders: [], wakeKind: Platforms.KindFor(_provider),
            emailEnabled: false, heartbeatEnabled: false, heartbeatsRoot: cfg.Settings.HeartbeatsRoot);
        if (home is not null) rec.ExtraFolders = [ConfigStore.NormalizeFolderPath(home, cfg.Settings.FeedbackRoot)];
        rec.WelcomePending = home is not null && _welcome.IsChecked == true;
        var join = _groups.Where(kv => kv.Value.IsChecked == true).Select(kv => kv.Key).ToList();
        bool ok = _shell.UpdateConfig(c =>
        {
            c.Recipients.Add(rec);
            foreach (var g in c.Groups.Where(g => join.Contains(g.Name, StringComparer.OrdinalIgnoreCase)))
                if (!g.Members.Contains(name, StringComparer.OrdinalIgnoreCase)) g.Members.Add(name);
        });
        if (!ok) return;
        Engine.LogLine("INFO", $"Agent '{name}' added.");
        AddedId = rec.Id;
        DialogResult = true;
    }
}
