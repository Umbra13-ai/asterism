using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Asterism.Core;
using TextBox = System.Windows.Controls.TextBox;

namespace Asterism;

/// <summary>
/// The owner's inbox panel: a narrow window that can sit beside other windows, on top. It lists every question agents
/// left for the owner, oldest first and grouped by agent, and sends the owner's answer back to the agent.
/// </summary>
public sealed class OwnerInboxWindow : Window
{
    private readonly AsterismEngine _engine;
    private readonly StackPanel _list = new();
    private readonly TextBlock _count = Kit.Text("", 12, "Text2Brush", wrap: true);
    private readonly TextBlock _status = Kit.Text("", 12, "Text2Brush", wrap: true);
    private readonly Dictionary<string, string> _drafts = new();
    private readonly Dictionary<string, string> _picked = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(30) };
    private bool _history;
    private string _shown = "";

    public OwnerInboxWindow(AsterismEngine engine)
    {
        _engine = engine;
        var oi = engine.Config.Data.Settings.OwnerInbox;
        Title = "Your inbox · Asterism";
        MinWidth = 300;
        MinHeight = 300;
        PlacePanel();
        WindowStartupLocation = WindowStartupLocation.Manual;
        Topmost = oi.KeepOnTop;
        UseLayoutRounding = true;
        SetResourceReference(BackgroundProperty, "CanvasBrush");
        SetResourceReference(ForegroundProperty, "TextBrush");
        FontFamily = (System.Windows.Media.FontFamily)FindResource("SansFont");
        FontSize = 13;
        SourceInitialized += (_, _) => ThemeHelper.ApplyTitleBarTheme(this);
        // A minimized window that stays topmost leaves Windows unable to bring Asterism's other windows,
        // or its tray menu, to the front. Keep "on top" only while the panel is showing.
        StateChanged += (_, _) => Topmost = WindowState != WindowState.Minimized
            && _engine.Config.Data.Settings.OwnerInbox.KeepOnTop;

        var open = Kit.Seg("Open", "ownerTab", true, () => { _history = false; Rebuild(force: true); });
        var history = Kit.Seg("History", "ownerTab", false, () => { _history = true; Rebuild(force: true); });
        var onTop = Kit.Switch(oi.KeepOnTop, on =>
        {
            Topmost = on && WindowState != WindowState.Minimized;
            var res = _engine.Config.Update(c => c.Settings.OwnerInbox.KeepOnTop = on);
            if (!res.Ok) _status.Text = res.Error;
        }, "Keep this window on top of other windows.");
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var topRight = Kit.Row(Kit.Text("On top", 12, "Text2Brush").Margin(0, 0, 6, 0), onTop);
        DockPanel.SetDock(topRight, Dock.Right);
        header.Children.Add(topRight);
        header.Children.Add(Kit.Col(Kit.Text("Your inbox", 17, bold: true), _count));

        var root = new DockPanel { Margin = new Thickness(14, 12, 14, 10) };
        var top = Kit.Col(header, Kit.Row(open, history).Margin(0, 0, 0, 8));
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        DockPanel.SetDock(_status, Dock.Bottom);
        _status.Margin = new Thickness(0, 8, 0, 0);
        root.Children.Add(_status);
        root.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _list });
        Content = root;

        _engine.OwnerInboxChanged += OnChanged;
        _timer.Tick += (_, _) => Rebuild(force: false);
        _timer.Start();
        Closing += (_, _) => SavePlacement();
        Closed += (_, _) => { _engine.OwnerInboxChanged -= OnChanged; _timer.Stop(); };
        Rebuild(force: true);
    }

    private void OnChanged() => Dispatcher.BeginInvoke(() => Rebuild(force: false));

    /// <summary>Draws the list again when items changed. Unsent answers typed in a box are kept.</summary>
    public void Rebuild(bool force)
    {
        var items = _engine.OwnerItems();
        var now = TimeHelper.UnixNow();
        var cfg = _engine.Config.Data;
        var visible = _history
            ? items.Where(i => i.IsDone && !(i.State == OwnerNotes.Answered && !i.Delivered)).OrderByDescending(i => Math.Max(i.AnsweredAt, i.SeenAt)).ToList()
            : items.Where(i => i.IsOpen || (i.State == OwnerNotes.Answered && !i.Delivered)).ToList();
        var waiting = items.Count(i => i.State == OwnerNotes.Waiting);
        var openCount = items.Count(i => i.IsOpen || (i.State == OwnerNotes.Answered && !i.Delivered));
        var signature = $"{_history}|{waiting}|{string.Join(",", visible.Select(i => i.Id + i.State + i.Delivered))}";
        _count.Text = (openCount == 0 ? "Nothing waiting for you" : openCount == 1 ? "1 item waiting for you" : $"{openCount} items waiting for you")
            + (waiting > 0 ? $" · {waiting} more if not answered in chat" : "");
        if (!cfg.Settings.OwnerInbox.Enabled)
            _count.Text = "Your inbox is off. Turn it on from the Inbox page.";
        if (!force && signature == _shown) return;
        _shown = signature;

        SaveDrafts();
        _list.Children.Clear();
        if (visible.Count == 0)
        {
            _list.Children.Add(Kit.Desc(_history
                ? "Answered, dismissed and taken-back items appear here."
                : waiting > 0
                    ? $"Nothing to answer yet. {waiting} question(s) wait in case you answer them in the agent's chat first."
                    : "Nothing to answer. Agents' questions appear here when you haven't answered them in their chat in time."));
            return;
        }
        if (_history)
        {
            foreach (var item in visible) _list.Children.Add(HistoryCard(item));
            return;
        }
        // Grouped by agent: agents with an urgent item first, then the agent whose oldest item waits longest; items oldest first.
        foreach (var group in visible.GroupBy(i => Who(i)).OrderBy(g => g.Any(i => i.Urgent) ? 0 : 1).ThenBy(g => g.Min(i => i.AskedAt)))
        {
            _list.Children.Add(Kit.Text(group.Key, 12.5, "Text2Brush", bold: true).Margin(2, 4, 0, 6));
            foreach (var item in group.OrderBy(i => i.AskedAt)) _list.Children.Add(OpenCard(item, now));
        }
    }

    private static string Who(OwnerItem i) => i.Sender.Length > 0 ? i.Sender : i.From.Length > 0 ? i.From : "Unknown author";

    private void SaveDrafts()
    {
        foreach (var box in FindBoxes(_list))
            if (box.Tag is string id) _drafts[id] = box.Text;
    }

    private string PlacementFile => System.IO.Path.Combine(_engine.DataDir, "owner-panel.json");

    private sealed record Placement(double Left, double Top, double Width, double Height);

    /// <summary>
    /// Puts the panel where the owner last left it. With no saved place, or one that no longer fits on any screen,
    /// it opens wider than tall at the top right of the work area.
    /// </summary>
    private void PlacePanel()
    {
        var work = SystemParameters.WorkArea;
        try
        {
            if (System.IO.File.Exists(PlacementFile)
                && System.Text.Json.JsonSerializer.Deserialize<Placement>(System.IO.File.ReadAllText(PlacementFile)) is { } p
                && p.Width >= MinWidth && p.Height >= MinHeight && OnSomeScreen(p))
            {
                (Left, Top, Width, Height) = (p.Left, p.Top, p.Width, p.Height);
                return;
            }
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            _engine.LogLine("WARN", $"Your inbox: couldn't read the panel's saved place ({ex.GetType().Name}); using the default.");
        }
        Width = Math.Min(640, work.Width - 16);
        Height = Math.Min(480, work.Height - 16);
        Left = work.Right - Width - 8;
        Top = work.Top + 8;
    }

    /// <summary>True when at least the panel's top strip is on the virtual screen, so it can be grabbed and moved.</summary>
    private static bool OnSomeScreen(Placement p)
    {
        double l = SystemParameters.VirtualScreenLeft, t = SystemParameters.VirtualScreenTop;
        double r = l + SystemParameters.VirtualScreenWidth, b = t + SystemParameters.VirtualScreenHeight;
        return p.Left + 80 <= r && p.Left + p.Width - 80 >= l && p.Top >= t && p.Top + 30 <= b;
    }

    private void SavePlacement()
    {
        var rect = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        if (rect.IsEmpty) return;
        try
        {
            System.IO.File.WriteAllText(PlacementFile, System.Text.Json.JsonSerializer.Serialize(new Placement(rect.Left, rect.Top, rect.Width, rect.Height)));
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            _engine.LogLine("WARN", $"Your inbox: couldn't save the panel's place ({ex.GetType().Name}).");
        }
    }

    private static IEnumerable<TextBox> FindBoxes(DependencyObject parent)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
        {
            if (child is TextBox t) yield return t;
            foreach (var inner in FindBoxes(child)) yield return inner;
        }
    }

    private Border OpenCard(OwnerItem item, double now)
    {
        var col = new StackPanel();
        var tags = new List<UIElement> { Kit.Pill(KindLabel(item.Kind), item.Kind == OwnerNotes.Approval ? "accent" : "") };
        if (item.Urgent) tags.Add(Kit.Pill("Urgent", "red"));
        if (!item.Verified)
            tags.Add(Kit.Pill("From line not checked", "amber",
                "This note was written straight into your inbox folder, so any agent could have written its From line. Notes agents post with ask_owner are checked."));
        tags.Add(Kit.Text(Kit.When(item.AskedAt), 11.5, "Text3Brush").Margin(4, 0, 0, 0));
        col.Children.Add(Kit.Wrap(tags).Margin(0, 0, 0, 6));
        col.Children.Add(Kit.Text(item.Subject, 14, bold: true, wrap: true).Margin(0, 0, 0, 4));
        if (item.ReplyTo.Length > 0) col.Children.Add(Kit.Text($"The answer goes to {item.ReplyTo}.", 11.5, "Text2Brush", wrap: true));
        if (item.Text.Length > 0)
            col.Children.Add(new ScrollViewer
            {
                MaxHeight = 220,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = Kit.Text(item.Text, 12.5, wrap: true),
                Margin = new Thickness(0, 4, 0, 4)
            });
        var openNote = Kit.Btn("Open the whole note", () => OpenNote(item), "BtnSmGhost").Margin(0, 0, 0, 8);
        openNote.HorizontalAlignment = HorizontalAlignment.Left;
        col.Children.Add(openNote);

        if (item.State == OwnerNotes.Answered)
        {
            col.Children.Add(Kit.Text($"Your answer to {item.AnsweredTo} was not delivered: {item.DeliveryDetail}", 12, "RedBrush", wrap: true));
            col.Children.Add(Kit.Text(item.Answer, 12.5, wrap: true).Margin(0, 4, 0, 8));
            col.Children.Add(Kit.Wrap([
                Kit.Btn("Redeliver", () => Act(_engine.RedeliverOwnerAnswer(item.Id)), "BtnSmPrimary"),
                Kit.Btn("Don't send", () => Act(_engine.DismissOwnerItem(item.Id)), "BtnSmGhost", "Close it without sending the answer.")
            ]));
            return Kit.Card(col, 10, "RedLineBrush");
        }

        var box = new TextBox
        {
            Tag = item.Id,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 96,
            VerticalContentAlignment = VerticalAlignment.Top,
            MaxLength = AsterismEngine.MaxOwnerAnswerChars,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Text = _drafts.TryGetValue(item.Id, out var draft) ? draft : ""
        };
        Ui.SetPlaceholder(box, item.Choices.Count > 0 ? "Add a note to your choice (optional)" : "Your answer");
        if (item.Choices.Count > 0)
        {
            var chips = item.Choices.Select(c => (UIElement)Kit.Chip(c, "choice" + item.Id, _picked.TryGetValue(item.Id, out var p) && p == c, () => _picked[item.Id] = c).Margin(0, 0, 6, 6)).ToList();
            col.Children.Add(Kit.Wrap(chips));
        }
        col.Children.Add(box);
        var actions = new List<UIElement>
        {
            Kit.Btn(item.AnswerTarget.Length > 0 ? $"Send to {item.AnswerTarget}" : "Send", () => Submit(item, box), "BtnSmPrimary"),
            Kit.Btn("Dismiss", () => Act(_engine.DismissOwnerItem(item.Id)), "BtnSmGhost", "Close it without an answer. The agent isn't told.")
        };
        col.Children.Add(Kit.Wrap(actions).Margin(0, 8, 0, 0));
        return Kit.Card(col, 10, item.Urgent ? "RedLineBrush" : null);
    }

    private Border HistoryCard(OwnerItem item)
    {
        var col = new StackPanel();
        var (word, tone) = item.State switch
        {
            OwnerNotes.Answered => (item.DeliveryDetail.StartsWith("not sent", StringComparison.Ordinal) ? "Not sent" : "Answered", "green"),
            OwnerNotes.Withdrawn => ("Taken back", ""),
            _ => ("Dismissed", "")
        };
        col.Children.Add(Kit.Wrap([Kit.Pill(word, tone), Kit.Text($"{Who(item)} · {Kit.When(item.AskedAt)}", 11.5, "Text3Brush").Margin(6, 0, 0, 0)]).Margin(0, 0, 0, 4));
        col.Children.Add(Kit.Text(item.Subject, 13, bold: true, wrap: true));
        if (item.State == OwnerNotes.Answered)
            col.Children.Add(Kit.Text($"You: {item.Answer}", 12.5, "Text2Brush", wrap: true).Margin(0, 4, 0, 0));
        if (item.State == OwnerNotes.Withdrawn && item.WithdrawnWhy.Length > 0)
            col.Children.Add(Kit.Text(char.ToUpperInvariant(item.WithdrawnWhy[0]) + item.WithdrawnWhy[1..] + ".", 12, "Text2Brush", wrap: true).Margin(0, 4, 0, 0));
        var open = Kit.Btn("Open the note", () => OpenNote(item), "BtnSmGhost").Margin(0, 6, 0, 0);
        open.HorizontalAlignment = HorizontalAlignment.Left;
        col.Children.Add(open);
        return Kit.Card(col, 8);
    }

    private static string KindLabel(string kind) => kind switch
    {
        OwnerNotes.Approval => "Approval",
        OwnerNotes.Information => "For your information",
        _ => "Question"
    };

    private void Submit(OwnerItem item, TextBox box)
    {
        var note = box.Text.Trim();
        var choice = _picked.TryGetValue(item.Id, out var p) ? p : "";
        if (item.Choices.Count > 0 && choice.Length == 0 && note.Length == 0)
        {
            _status.Text = "Pick one of the choices, or write an answer.";
            return;
        }
        var answer = choice.Length > 0 ? (note.Length > 0 ? $"{choice}\n\n{note}" : choice) : note;
        var (ok, detail) = _engine.AnswerOwnerItem(item.Id, answer);
        if (ok)
        {
            _drafts.Remove(item.Id);
            _picked.Remove(item.Id);
            box.Text = "";
        }
        _status.Text = detail;
        Rebuild(force: true);
    }

    private void Act((bool Ok, string Detail) result)
    {
        _status.Text = result.Detail;
        Rebuild(force: true);
    }

    private void OpenNote(OwnerItem item)
    {
        try
        {
            if (!File.Exists(item.Path)) { _status.Text = "That note is no longer in your inbox folder."; return; }
            Process.Start(new ProcessStartInfo(item.Path) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            _status.Text = $"Couldn't open the note ({ex.Message}).";
        }
    }
}
