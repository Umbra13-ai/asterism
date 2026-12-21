using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Asterism.Core;

namespace Asterism;

/// <summary>
/// The Inbox page: how many questions wait for the owner, a button that opens the inbox panel at any time, and the
/// inbox's settings (on or off, folder, wait time, notifications, quiet hours).
/// </summary>
public sealed class InboxView : UserControl
{
    private IHubShell _shell = null!;
    private string _signature = "";
    private bool _loading;

    private ConfigStore Config => _shell.Engine.Config;

    public void Init(IHubShell shell)
    {
        _shell = shell;
        Refresh();
    }

    public void Refresh()
    {
        if (_shell is null) return;
        // Rebuild when the settings or the items change, but never under a field being typed in.
        var items = _shell.Engine.OwnerItems();
        var sig = Config.Revision + "|" + string.Join(",", items.Select(i => i.Id + i.State)) + "|" + Math.Floor(TimeHelper.UnixNow() / 60);
        if (sig == _signature || IsKeyboardFocusWithin && Keyboard.FocusedElement is TextBox) return;
        _signature = sig;
        _loading = true;
        var s = Config.Data.Settings;
        Content = Kit.Page(Kit.Col(
            Kit.PageHeader("Your inbox", "Agents' questions for you, in one place. Answer them from the inbox panel; each answer goes straight back to the agent, marked as yours.",
                Kit.Btn("Open your inbox", _shell.ShowOwnerInbox, "BtnPrimary")),
            BuildStatus(s, items),
            BuildSetup(s)));
        _loading = false;
    }

    private UIElement BuildStatus(HubSettings s, List<OwnerItem> items)
    {
        int open = items.Count(i => i.IsOpen);
        int held = items.Count(i => i.State == OwnerNotes.Waiting);
        int answered = items.Count(i => i.State == OwnerNotes.Answered);
        string line = !s.OwnerInbox.Enabled
            ? "Your inbox is off. Turn it on with the switch below, then tell your agents (the welcome note explains it to new ones)."
            : open == 0 && held == 0 ? "Nothing waits for you."
            : $"{Plural(open, "question waits", "questions wait")} for you" + (held > 0 ? $"; {Plural(held, "more is", "more are")} held while the agent may still hear from you in chat." : ".");
        var col = Kit.Col(
            Kit.Text(line, 13.5, s.OwnerInbox.Enabled && open > 0 ? "AmberBrush" : "TextBrush", bold: open > 0, wrap: true),
            Kit.Desc($"Answered so far: {answered}. Answers are signed \"{OwnerNotes.OwnerLabel(s)}\"" +
                (string.IsNullOrWhiteSpace(s.OwnerName) ? "; set Your name in Settings to sign them with your name." : ".")).Margin(0, 6, 0, 0));
        if (string.IsNullOrWhiteSpace(s.OwnerName))
            col.Children.Add(Kit.Row(Kit.Btn("Set your name", () => _shell.Navigate("settings"), "BtnSmGhost")).Margin(0, 8, 0, 0));
        return Kit.Card(col, 14, s.OwnerInbox.Enabled && open > 0 ? "AccentLineBrush" : null);
    }

    private static string Plural(int n, string one, string many) => n == 1 ? $"1 {one}" : $"{n} {many}";

    private void Save(Action<HubSettings> change, string? toast = null)
    {
        if (_loading) return;
        if (_shell.UpdateConfig(c => change(c.Settings)))
        {
            if (toast is not null) _shell.ShowToast(toast);
            _shell.RefreshNow();
        }
        _signature = "";
        Refresh();
    }

    /// <summary>The setup card: on or off, its folder, how long questions wait, notifications and quiet hours.</summary>
    private UIElement BuildSetup(HubSettings s)
    {
        var oi = s.OwnerInbox;
        var cfg = Config.Data;
        var col = new StackPanel();
        col.Children.Add(Kit.Split(Kit.Text("Inbox settings", 14, bold: true),
            Kit.Switch(oi.Enabled, on => Save(x => x.OwnerInbox.Enabled = on, on ? "Your inbox is on" : "Your inbox is off"))));
        col.Children.Add(Kit.Desc("Agents leave their questions for you in one folder. Each waits for the time below, in case you answer it in the agent's own chat first " +
            "(the agent then takes it back), and then shows in the inbox panel, where you answer it. Your answer goes straight back to the agent, marked as yours.").Margin(0, 4, 0, 10));

        var folder = AsterismEngine.OwnerInboxFolder(cfg);
        col.Children.Add(Kit.Label("Folder"));
        col.Children.Add(Kit.Mono(folder ?? "Set the Hub folder first (Settings, Folders).", 12, folder is null ? "AmberBrush" : "TextBrush"));
        col.Children.Add(Kit.Row(
            Kit.Btn("Choose...", () =>
            {
                var picked = InputDialogs.BrowseFolder("Choose your inbox folder: agents put their questions for you here", folder ?? "");
                if (!string.IsNullOrEmpty(picked)) Save(x => x.OwnerInbox.Folder = picked, "Inbox folder saved");
            }),
            oi.Folder.Length > 0 ? Kit.Btn("Use the default", () => Save(x => x.OwnerInbox.Folder = "", "Your inbox uses a folder named for you in the agents' home folders"), "BtnSmGhost") : new TextBlock()).Margin(0, 6, 0, 12));

        var hold = new TextBox { Text = oi.HoldMinutes.ToString(CultureInfo.InvariantCulture), Width = 70, HorizontalAlignment = HorizontalAlignment.Left };
        void SaveHold()
        {
            if (int.TryParse(hold.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var m) && m is >= 0 and <= 1440)
            {
                if (m != Config.Data.Settings.OwnerInbox.HoldMinutes) Save(x => x.OwnerInbox.HoldMinutes = m, $"Questions wait {m} min before your inbox shows them");
            }
            else { _shell.ShowToast("Enter 0 to 1440 minutes."); hold.Text = Config.Data.Settings.OwnerInbox.HoldMinutes.ToString(CultureInfo.InvariantCulture); }
        }
        hold.LostKeyboardFocus += (_, _) => SaveHold();
        hold.KeyDown += (_, e) => { if (e.Key == Key.Enter) SaveHold(); };
        col.Children.Add(Kit.Label("Wait before showing a question (minutes)"));
        col.Children.Add(hold);
        var overrides = cfg.Recipients.Where(r => r.OwnerHoldMinutes is not null).Select(r => $"{r.Name} {r.OwnerHoldMinutes} min").ToList();
        col.Children.Add(Kit.Desc("Every agent uses this unless its own page sets another time" + (overrides.Count > 0 ? $" (now: {string.Join(", ", overrides)})." : ".") +
            " 0 shows questions at once.").Margin(0, 4, 0, 12));

        col.Children.Add(Kit.Label("Notifications"));
        col.Children.Add(Kit.Row(
            Kit.Seg("Every new item", "ownerNotify", oi.Notify == "new", () => Save(x => x.OwnerInbox.Notify = "new", "A notification for every new item")),
            Kit.Seg("Urgent only", "ownerNotify", oi.Notify == "urgent", () => Save(x => x.OwnerInbox.Notify = "urgent", "Notifications for urgent items only")),
            Kit.Seg("Off", "ownerNotify", oi.Notify == "off", () => Save(x => x.OwnerInbox.Notify = "off", "No notifications; items still appear in the panel"))));
        col.Children.Add(Kit.Desc("Shown when an item appears in the panel. The tray icon gets a yellow dot while anything waits for you.").Margin(0, 4, 0, 12));

        var qh = oi.QuietHours;
        var start = new TextBox { Text = qh.Start, Width = 70 };
        var end = new TextBox { Text = qh.End, Width = 70 };
        void SaveQuiet(bool on)
        {
            var a = start.Text.Trim();
            var b = end.Text.Trim();
            if (!TimeHelper.TryParseClockTime(a, out _) || !TimeHelper.TryParseClockTime(b, out _)) { _shell.ShowToast("Use 24-hour times like 23:00 and 07:00."); return; }
            var cur = Config.Data.Settings.OwnerInbox.QuietHours;
            if (cur.Enabled == on && cur.Start == a && cur.End == b) return;
            Save(x => { x.OwnerInbox.QuietHours.Enabled = on; x.OwnerInbox.QuietHours.Start = a; x.OwnerInbox.QuietHours.End = b; },
                on ? $"No inbox notifications {a} to {b}" : "Inbox notifications at any hour");
        }
        var quietSwitch = Kit.Switch(qh.Enabled, on => SaveQuiet(on));
        start.LostKeyboardFocus += (_, _) => SaveQuiet(quietSwitch.IsChecked == true);
        end.LostKeyboardFocus += (_, _) => SaveQuiet(quietSwitch.IsChecked == true);
        col.Children.Add(Kit.Row(quietSwitch, Kit.Text("Quiet hours, from", 12.5).Margin(8, 0, 6, 0), start, Kit.Text("to", 12.5).Margin(6, 0, 6, 0), end, Kit.Text("Eastern", 12, "Text2Brush").Margin(6, 0, 0, 0)));
        col.Children.Add(Kit.Desc("No notifications in these hours; items still wait in the panel.").Margin(0, 4, 0, 0));
        return Kit.Card(col);
    }
}
