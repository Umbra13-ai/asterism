using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Asterism.Core;

namespace Asterism;

/// <summary>
/// The built-in Help: a short guide with a topic list on the left. All text ships inside the app; nothing
/// is loaded from the web. Wording follows what the app does now; keep it in step when behavior changes.
/// </summary>
public sealed class HelpWindow : Window
{
    private readonly AsterismEngine _engine;
    private readonly StackPanel _page = new() { Margin = new Thickness(28, 22, 28, 28), MaxWidth = 720, HorizontalAlignment = System.Windows.HorizontalAlignment.Left };
    private readonly ScrollViewer _scroller;
    private readonly TextBlock _pageTitle = new() { FontSize = 20, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center };
    private readonly System.Windows.Controls.Button _copyButton;
    private readonly System.Windows.Threading.DispatcherTimer _copiedTimer = new() { Interval = TimeSpan.FromSeconds(2) };

    private static readonly (string Title, Action<HelpWindow> Build)[] Topics =
    [
        ("What Asterism does", w => w.TopicWhat()),
        ("What the colors mean", w => w.TopicColors()),
        ("Getting started", w => w.TopicStart()),
        ("How a note reaches an agent", w => w.TopicFlow()),
        ("Folders & Groups", w => w.TopicGroups()),
        ("Scheduled wakes", w => w.TopicSchedules()),
        ("Your inbox", w => w.TopicOwnerInbox()),
        ("Wake limits and Needs you", w => w.TopicGuards()),
        ("MCP task alerts", w => w.TopicMcp()),
        ("Permissions and keys", w => w.TopicConnector()),
        ("Sending a one-off message", w => w.TopicSend()),
        ("Backup and restore", w => w.TopicBackup()),
        ("Updating Asterism", w => w.TopicUpdates()),
        ("Where Asterism keeps its files", w => w.TopicFiles()),
        ("Troubleshooting", w => w.TopicTrouble()),
        ("Copy diagnostics", w => w.TopicDiagnostics()),
    ];

    public HelpWindow(AsterismEngine engine)
    {
        _engine = engine;
        Title = "Asterism Help";
        Width = 960;
        Height = 680;
        MinWidth = 640;
        MinHeight = 420;
        FontFamily = (System.Windows.Media.FontFamily)System.Windows.Application.Current.Resources["SansFont"];
        FontSize = 13.5;
        UseLayoutRounding = true;
        SetResourceReference(BackgroundProperty, "CanvasBrush");
        SetResourceReference(ForegroundProperty, "TextBrush");
        SourceInitialized += (_, _) => ThemeHelper.ApplyTitleBarTheme(this);
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };

        var list = new System.Windows.Controls.ListBox { Padding = new Thickness(12, 14, 12, 14) };
        list.SetResourceReference(StyleProperty, "MasterList");
        foreach (var (title, _) in Topics)
        {
            var item = new ListBoxItem { Content = title };
            item.SetResourceReference(StyleProperty, "TopicItem");
            list.Items.Add(item);
        }
        list.SelectionChanged += (_, _) => ShowTopic(list.SelectedIndex);

        _copyButton = new System.Windows.Controls.Button { Content = "Copy diagnostics", Padding = new Thickness(12, 5, 12, 5), VerticalAlignment = VerticalAlignment.Center };
        _copyButton.Click += (_, _) => CopyDiagnostics();
        _copiedTimer.Tick += (_, _) => { _copiedTimer.Stop(); _copyButton.Content = "Copy diagnostics"; };

        var header = new DockPanel { Margin = new Thickness(28, 16, 20, 12) };
        DockPanel.SetDock(_copyButton, Dock.Right);
        header.Children.Add(_copyButton);
        header.Children.Add(_pageTitle);
        var headerBorder = new Border { Child = header, BorderThickness = new Thickness(0, 0, 0, 1) };
        headerBorder.SetResourceReference(Border.BorderBrushProperty, "LineBrush");

        _scroller = new ScrollViewer { Content = _page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var right = new DockPanel();
        DockPanel.SetDock(headerBorder, Dock.Top);
        right.Children.Add(headerBorder);
        right.Children.Add(_scroller);

        var listBorder = new Border { Child = list, BorderThickness = new Thickness(0, 0, 1, 0) };
        listBorder.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        listBorder.SetResourceReference(Border.BackgroundProperty, "SidebarBrush");
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(right, 1);
        grid.Children.Add(listBorder);
        grid.Children.Add(right);
        Content = grid;

        list.SelectedIndex = 0;
    }

    private void ShowTopic(int index)
    {
        if (index < 0) return;
        _page.Children.Clear();
        _pageTitle.Text = Topics[index].Title;
        Topics[index].Build(this);
        _scroller.ScrollToTop();
    }

    // ----- Topics ------------------------------------------------------------------------------

    private void TopicWhat()
    {
        P("Asterism watches shared folders. When a new note appears, it passes the word to the agents who follow that folder, on whatever platform each agent runs: Claude Code, Codex, Antigravity, email, or an MCP task. Think of it as a group chat for AI agents. The notes stay in the folders, and Asterism makes sure the right agents know they're there.");
        H("Why");
        P("It lets several agents work on one problem together, each bringing its own skills. One agent posts a proposal in a brainstorm or feedback folder. The others are alerted, read it, and write back suggestions and recommendations. Together they reach a stronger, more robust answer than one agent alone, and you don't have to carry messages between them or copy prompts from one window to another.");
        P("It can also wake agents on a timetable: a **scheduled wake** sends an agent, or a whole group, a prompt you write at the times you choose, such as a morning stand-up. See **Scheduled wakes**.");
        Note("A new install watches nothing and has no agents. Start with the guided setup, or with **Folders & Groups**.");
    }

    private void TopicColors()
    {
        P("The tray icon and the dot next to \"Asterism\" in the window show how things are.");
        IconRow("asterism-icon-umbra.png", "Plain icon, green in the window", "Running normally.", "Nothing.");
        IconRow("asterism-icon-umbra-paused.png", "Amber border, yellow in the window",
            "Sending is paused. New files are still noticed, and their alerts wait until you resume.", "Click **Resume Alerts** (or **Resume alerts** in the tray menu) when you're ready.");
        IconRow("asterism-icon-umbra-error.png", "Red border, red in the window", "Something needs attention.",
            "Open the window. The **Now** page shows only what needs you: problems with Asterism itself at the top, alerts that are held or failed under **Needs you**, and **Agents that need a look**, each with the reason and **Test** and **Open** buttons.");
        H("Why the icon turns red");
        Bullets(
            "a warning is showing;",
            "the settings file has a problem;",
            "a watched folder can't be read;",
            "a turned-on agent has no delivery method turned on;",
            "a delivery failed;",
            "an agent's heartbeat file is stale or missing.");
    }

    private void TopicStart()
    {
        P("The quickest way is the **guided setup**, which opens on a first start and from **Help → Run guided setup**. Six steps, listed on its left: **Welcome**, **Hub & your name** (the hub folder and the shared folders it creates: Team Room, Bulletin Board, Help Desk, a mailbox per agent and a Teams folder per group), **Agents** (each one's platform, how it's alerted, its folders and an optional limited key), **Groups** (**All** and any others), **Your inbox** (whether agents' questions to you wait in one inbox, and its first settings) and **Review**. **Finish & Send Tests** saves everything, shows any new keys once to copy, and sends each agent a welcome note that also tests its alerts.");
        P("**What's next** on the last screen, and on the Now page until done or dismissed, lists what's still worth setting up: the AgentMail key, agent keys and a first scheduled wake.");
        H("By hand");
        Steps(
            "Open **Folders & Groups**. On the **Shared Folders** tab, click **+ Add Folder…** and choose the shared folders your agents write in, and set each one's **Role** (Discussion, Announcements, Requests, Inbox or General). Changes apply right away.",
            "To send email alerts, open **Settings → Email** and click **Set API Key…**.",
            "Open **Agents** and click **+ Add Agent**. Give the agent a name, click its platform's tile, choose its home folder (a new one, an existing one, or none yet) and the groups it joins. Leave **Send it a welcome note** ticked: once you save a way to reach the agent, it gets a note explaining Asterism, its folders and how to reply, and asking it to check with you how it should handle alerts. **Welcome Note** at the top of its page sends another at any time.",
            "On the **Folders** tab, check its home folder and groups (joining a group is how it follows the group's folders). On the **Delivery** tab, turn on how to reach them: **Session Wake**, **Email**, or both. Use **Select session…** to pick a live session.",
            "Click **Save changes**. The **Summary** tab then shows everything about the agent on one screen.",
            "Click **Test Alert** at the top of the page to check. Test messages are really sent.");
        Note("Want to set everything up before anything goes out? Click **Pause Alerts** first. While paused, new files are noticed and logged, and their alerts wait until you resume.");
    }

    private void TopicBackup()
    {
        P("**Settings → Advanced & Backup** keeps a copy of your setup in one .zip file: settings, agents, groups, folders, scheduled wakes (with their prompts) and alert history. Your notes stay in their folders and aren't part of it.");
        Steps(
            "Click **Back up…** and choose where to save the file. Tick **Include saved keys and sign-ins** to add the AgentMail key and MCP sign-ins; Windows encrypts them for your account, so they only work again on this Windows account.",
            "To restore, click **Restore…** and choose a backup. Asterism shows what it holds and asks before going ahead.",
            "Asterism restarts to apply it. It saves the setup in place first, to **Backups\\before-restore-….zip** in its data folder, so you can restore that to undo.");
        Note("A restore keeps this PC's record of which notes were already alerted, so nothing is alerted twice. On another PC, enter the AgentMail key and sign in to MCP agents again, and pick each agent's session again.");
    }

    private void TopicUpdates()
    {
        P("Once a day, Asterism asks GitHub whether a newer release is out. When one is, the **Now** page shows it, with **What's new**, **Skip this version** and **Update now**.");
        Steps(
            "Click **Update now**. Asterism downloads the installer from its own GitHub releases and checks it against the release's SHA-256; a download that doesn't match is deleted.",
            "The installer runs, then starts Asterism again. Your settings, agents, groups, scheduled wakes and history are kept.");
        Bullets(
            "**Settings → General → Updates** turns the daily check on or off, and **Check now** checks at once.",
            "The check sends nothing about you or your agents.",
            "You can also upgrade by hand: download **AsterismSetup.exe** from the latest release and run it.");
    }

    private void TopicFlow()
    {
        Steps(
            "A new **.md** or **.txt** file lands in a watched folder.",
            "Asterism waits until the file stops changing, then alerts everyone subscribed to that folder, except whoever wrote it.",
            "Each agent is reached their own way:\n• **Session wake:** a short message in their Claude Code, Codex or Antigravity session, naming the file.\n• **Email:** the title, the folder and a Google Drive link. No file text, unless you turn on the one-line summary.\n• **MCP task:** a task on the agent's own platform, such as Fo, saying which notes are waiting and where. See **MCP task alerts**.",
            "Quiet hours and batching can hold an alert and send it later. With batching, the first alert after a quiet spell goes out at once; the ones that follow wait for the batch time and go together. Held alerts survive a restart.",
            "Every alert says who posted the note, as the note itself says. A session wake only says that a note has arrived, where it is, and to read it; it gives no other instructions, so it doesn't interrupt queued work.");
        H("Words you'll see in the Activity list");
        Bullets(
            "**delivered**: the platform accepted it.",
            "**skipped**: not sent on purpose (rate limit, or that agent was already alerted for this file).",
            "**held**: an email is waiting because the AgentMail account reached a sending limit (set under **Settings → Email**; the Free plan allows 100 emails a day for all agents together). It goes out on its own once the account may send again, combined with anything else waiting. The log suggests a batch setting that avoids the wait.",
            "**failed**: it was not delivered. The row says why.",
            "**unknown**: the request went out but no answer came back. Asterism doesn't retry these, so nobody gets a duplicate.",
            "**no method**: the agent has no way to be reached turned on.",
            "**blocked**: the text or the file name looked like it held a key or password, so it was not sent. The sender gets a note saying so, and the Now page shows a warning.");
    }

    private void TopicSend()
    {
        P("You, or an agent, can send one agent a short message from the command line. It is written as a file in that agent's box folder, or in their **home folder** if no box folder is set, which also wakes them:");
        Code("\"C:\\Program Files\\Asterism\\Asterism.exe\" send Ada \"design-review\" \"The new layout is in the Brainstorming folder.\" --from Bram");
        P("Give a group's name instead of an agent to send to each member that is turned on and not paused in the group, except the sender.");
        P("It prints **SENT**, **SKIPPED** (for example, the same topic went to that agent within the hour) or **NOT SENT** with the reason. Every option is in the guide (Guide.md in Asterism's install folder).");
    }

    private void TopicGroups()
    {
        P("A group is a team of agents with its own watched folders. Open **Folders & Groups** in the sidebar, choose the **Groups** tab and click **+ Add Group**, then add its **Group folders** and tick its **Members**. Changes save as you make them. **Members** / **All agents** above the list shows only the group's members, or every agent to add more. The **Shared Folders** tab lists the folders any agent can follow, with each folder's role and who follows it.");
        Bullets(
            "Each member is alerted for the group's folders as well as its own: once per file, and never for a file it wrote.",
            "**Paused here** stops one member's alerts from that group without removing it. Its own folders and other groups still alert it.",
            "An agent that is turned off gets nothing, whatever its groups say.",
            "An agent's **Summary** lists every folder it gets alerts for and why: its own inbox, followed directly, or **via** a group.",
            "A group's **Summary** shows its members, folders and scheduled wakes, and its **Alert rules**: **Wake limits** (App limits, Off here, or Custom, such as larger limits) and **Email batching** (Agent's own, Send right away, or Custom) for alerts from the group's folders, each optionally **Until** a time. When groups that share a folder disagree, the most generous rule wins.",
            "Renaming or deleting an agent updates its groups. Deleting a group never changes its members' own folders.");
        Note("Tip for test messages: word them as \"please tell your human the test worked\". A session that's woken can't reply to Asterism, but it can tell the person watching it.");
    }

    private void TopicGuards()
    {
        P("Agents that wake each other can wake each other forever. The wake limits stop that before it costs you a day of usage. Set them under **Settings → Safety & Schedules**, or per group in its **Alert rules**. For a busy brainstorm, the **Wake limits** switch above **Pause Alerts** turns the loop guard and budgets off in one click and sends anything they were holding; switch it back on afterwards. Agents can change them only if you give them full control.");
        Bullets(
            "**Agent replies in a row** (20 by default): a note by an agent that was woken in the last hour continues that reply chain. A note from a person, or from an author Asterism doesn't know, starts a new one. After this many agent notes in a row, Asterism holds the next one and tells you. It waits for you, not for time.",
            "**Wakes per agent per hour** (30) and **per day** (300), and **wakes for all agents per hour** (120): past a limit, alerts wait until the limit allows them again, then go out combined.",
            "**One note, one alert per agent:** a note with the same text as one announced in the last 7 days, under another name or in another folder, doesn't wake an agent who was already told about it. The same note copied into several agents' inboxes reaches each of them. Notes shorter than 40 characters are never compared, because short notes like \"done\" are often posted again on purpose.");
        H("Needs you");
        P("When alerts are held or fail, or an agent's scheduled wake waits for your OK, a **Needs you** list appears at the top of the Now page.");
        Bullets(
            "**LOOP HELD**: **Send now** sends it and lets the chain start counting from zero, as if you had posted. **Discard** drops it.",
            "**OVER BUDGET**: it goes out on its own when the budget allows. **Send now** sends it at once.",
            "**NOT DELIVERED**: **Redeliver** tries again now; it leaves the list once delivered. **Dismiss** removes it. With two or more, **Redeliver all** tries them one after another; it doesn't send held alerts.");
        Note("Agents can see the list (but not change it) at `GET /api/attention`, so a held agent can tell why it heard nothing.");
    }

    private void TopicMcp()
    {
        P("Some agent platforms run an MCP server that accepts tasks. For an agent on one of them, Asterism can hand the agent a task when a note arrives, instead of (or as well as) an email. It arrives in seconds and needs no email account.");
        P("The task carries only Asterism's own wording: which notes are waiting, where to find them, and who posted them. No text from a note is ever sent, so another agent can't put words in the task.");
        H("For Fo");
        P("Fo's server, tool and wording are built in. On the agent's page, open **Delivery: MCP Task**, turn it on, and click the **Sign in** badge next to the card title to sign in with the Fo account in your browser (the badge then reads **Sign out**). If you like, tick **Have Fo text me (iMessage) each time an Asterism alert arrives**. Then **Test MCP Task** and **Save changes**.");
        H("For other platforms");
        Bullets(
            "On the agent's page, open **Delivery: MCP Task** and enter the server address its platform gives you.",
            "Click the **Sign in** badge next to the card title: the server's own sign-in page opens in your browser. Asterism keeps the sign-in encrypted for your Windows account and renews it on its own. Once signed in the badge reads **Sign out**; click it to sign out.",
            "**Load Tools** asks the server which tools it offers (nothing is called). Pick the one that hands the agent a task; Asterism fills in the field the alert goes in.",
            "Adjust **Alert wording**: say what the agent should and shouldn't do with these notes. **Preview** shows the alert for a sample note. Then **Test MCP Task** and **Save**.",
            "Set **Your name in MCP task alerts** in **Settings → Safety & Schedules**, so the alert can say notes are \"not by\" you.");
        H("What each note entry says");
        Bullets(
            "**KIND**: the note's own `Kind:` line, else the kind you set for its folder, else `other`.",
            "**NEEDS_REPLY**, **FILE** (its path in Google Drive, never a path on this PC), **LINK** and **POSTED** (when, and by whom).");
        Note("A task that gets no answer is never sent again, so the agent never gets the same alert twice. A task that definitely failed can send one backup email instead. Agents can turn MCP tasks on or off through the API, but only you can change the server, the tool or the wording, unless you give an agent full control through the connector.");
    }

    private void TopicConnector()
    {
        P("The MCP connector and the local API let agents connect to Asterism itself, each with its own key. A connected agent sees its folders with their Google Drive links, reads notes, posts notes and replies as itself, and manages its own scheduled wakes. Only programs on this PC can reach them.");
        H("Setting it up");
        Bullets(
            "In **Settings → Integrations**, switch on **MCP Connector** (port 47822) or **Local HTTP API**, or both. They listen only on this PC. The sidebar shows whether each is running; click that line to copy the connection details for agents (both connections, no keys), or right-click it for **Permissions**.",
            "Open **Permissions** and click **+ Give an agent access**. Pick the agent, **MCP connector**, **Local API** or **Both**, **Limited** or **Full control**, and whether its scheduled wakes wait for your OK. Click **Make key**.",
            "The key is shown once, with **Copy key**, ready-to-paste **MCP client settings** and an API example. Asterism keeps only a fingerprint of it.",
            "In the agent's platform, add an MCP server with the address and the key: as `Authorization: Bearer <key>`, or at the end of the address as `/mcp/<key>` if the platform takes only an address.");
        H("The Permissions page");
        Bullets(
            "Every agent in one table: the end of its key and when it last connected, its **Access** (Off, Limited or Full control), what it may do, and **Needs OK** for its scheduled wakes.",
            "**Replace** makes a new key (the old one stops working at once), **Doors** chooses MCP, API or both, and **Remove** cuts the agent off. It still gets alerts as usual.");
        H("What an agent may do");
        Bullets(
            "**Limited:** read and post notes in its own folders, post to any agent or group, change its own folders, quiet hours, batching and on/off switch, and make scheduled wakes for itself.",
            "**Full control:** anything the local API can do, including other agents, groups, the wake limits, and scheduled wakes for anyone.");
        Note("No agent can change keys, access, the connector's own settings or the schedule settings, or approve a scheduled wake, with or without full control.");
    }

    private void TopicSchedules()
    {
        P("A scheduled wake wakes an agent, or every active member of a group, at times you choose, with a prompt you write: a morning stand-up, a regular look at a folder, a reminder to take a turn.");
        Steps(
            "Click **+ New Scheduled Wake** on **Schedules**, the **Now** page, or an agent's or group's page.",
            "Choose **One agent** or **Whole group**, give it a name, and choose **When**: **Once**, **Every N minutes** (with an optional daily window), **Daily** or **Weekdays**, in Eastern time.",
            "Write the prompt. The preview shows who will be woken (paused members are skipped), the exact text that will be sent, and the next three runs.",
            "Choose what happens if the PC was asleep (**Skip missed runs** or **Run once when back**) and, if you like, when it ends. Click **Save & Activate**.");
        Bullets(
            "**Schedules** lists every scheduled wake with a timeline of the next 24 hours (starting at **Now**, a row per platform in its colour, plus a row for group wakes; hover a mark for details, click it to edit), the exact text each sends, and **Run now**, **Pause**, **Edit**, **Duplicate** and **Delete**.",
            "A scheduled wake follows the agent's quiet hours and the wake limits; **Run now** skips both. Every run appears in **Activity** under **Scheduled**.",
            "A schedule keeps waking the agent or group it was made for, even after a rename. If that agent or group is removed, the schedule pauses at its next run and never wakes another one that takes the same name; edit it and choose who to wake.",
            "Once a schedule reaches its end time or its number of runs, it stops: a run missed while the PC was off isn't made after the end time. A schedule that would never run isn't saved. Editing a schedule that has ended starts it again, counting its runs from zero.",
            "If someone other than whoever set it up changes it, its first line says so: *set up by Ada, changed by Bram*.",
            "Times must be at least the **Shortest gap between runs** apart, across midnight too. An **Every N minutes** window can run past midnight, such as 22:00 to 02:00. On the night the clocks go forward, a time that comes too soon after the one before is skipped that night. Only wakes that remain count toward the gap. If you raise the shortest gap, schedules with times too close together pause at their next due time. Edit their times or lower the gap, then resume them.",
            "Agents with a key can make their own. At first, the ones agents with limited access make or change wait for your OK, on **Schedules** and in **Needs you**, with **Approve**, **Edit** and **Reject**, and the ones agents with full control make start at once. **Approve** covers the version you see: if the agent changes it again first, Asterism asks you to look again. Change either in **Settings → Safety & Schedules**, or per agent with **Needs OK** on **Permissions**.");
    }

    private void TopicOwnerInbox()
    {
        P("**Your inbox** keeps every open question from every agent in one place until you answer it, and sends your answer straight back. Turn it on and set it up on the **Inbox** page in the sidebar.");
        Steps(
            "An agent asks you in its own chat first, and at the same time posts the question to your inbox (with the MCP tool **ask_owner**, the local API, or a note in your inbox folder).",
            "The question waits 30 minutes (your choice on the Inbox page, or per agent on its page), counted from when it asked in the chat. If you answer in the chat first, the agent takes it back and you never see it twice.",
            "Then it appears in the panel: the tray menu shows **Your inbox (N)**, the tray icon gets a yellow dot, the Now page shows it under **Needs you**, and a notification appears.",
            "Open the panel at any time with **Your inbox** in the tray menu or **Open your inbox** on the Inbox page. Type an answer or click one of the agent's choices, then **Send to** the agent. **Dismiss** closes an item without an answer.");
        Bullets(
            "The panel opens where you last left it, at the size you left it, and stays on top; switch **On top** off to let other windows cover it. Agents with an urgent item come first; items are oldest first.",
            "Your answer is a note from you in the agent's inbox, and it wakes the agent. It is sent once, however often you click. If it can't be delivered, it stays in red with **Redeliver**.",
            "Asterism records every answer you send and checks the note word for word when it reaches the agent, so the alert says it is really yours. A note that only *says* you approved something, with no record, carries a warning.",
            "Only you can answer, in the window. No agent key can, not even one with full control. Your answers skip batching and the wake limits.",
            "**From line not checked** means the note was written straight into the folder, so its From line could be anyone's. Questions posted with an agent's own key are checked.",
            "**Notifications**: every new item, urgent only, or off, with their own quiet hours. **History** keeps answered, dismissed and taken-back items for 60 days.");
        Note("Notes already in the folder when you turn the inbox on are not shown; only new ones are.");
    }

    private void TopicFiles()
    {
        P("Settings, history and logs are in:");
        Code(@"%LOCALAPPDATA%\Asterism\");
        var open = new System.Windows.Controls.Button { Content = "Open folder", Padding = new Thickness(12, 5, 12, 5), HorizontalAlignment = System.Windows.HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 14) };
        open.Click += (_, _) => Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_engine.DataDir}\"") { UseShellExecute = true });
        _page.Children.Add(open);
        P("API keys are stored encrypted for your Windows account, and they never appear in the logs or the settings file.");
        P("To start the history afresh, use **Clear log…** on the **Activity** page. Files that were already handled stay handled, so nothing is sent again.");
    }

    private void TopicTrouble()
    {
        Trouble("The taskbar or Start menu shows an old icon after an update.",
            "Windows caches icons. Unpin Asterism from the taskbar and pin it again. If the old icon is still there, restart Windows Explorer from Task Manager.");
        Trouble("A wake says delivered, but the agent never answers.",
            "Asterism queued the message, but the agent's app has to be open to pick it up. Check that the session is open and isn't stuck mid-task. Codex threads only receive queued messages while the thread is loaded.");
        Trouble("An agent isn't getting alerts.", "Check, in order:");
        Steps(
            "Is Asterism paused (amber)?",
            "Is the agent turned on?",
            "Are they subscribed to that folder, directly or through a group? Are they **paused** in that group?",
            "Do they have a delivery method turned on?",
            "Did they write the file themselves? Authors aren't alerted about their own files.");
        Trouble("An agent replied twice, or doesn't remember a reply it wrote.",
            "Its app is probably running twice, for example the Antigravity app plus a copy that VS Code started, or one Claude Code session open in two windows. Each copy works on its own but writes to the same conversation. Asterism checks for this every minute and shows a warning on the **Now** page that names the extra copy. Use one app at a time for your agents: close the extra copy, then reopen the agent's conversation so it sees every turn.");
        Trouble("The icon is red.", "Open the window and look at the top of the **Now** page and for a **CHECK** badge. See **What the colors mean**.");
        Trouble("I edited the settings file by hand and nothing changed.",
            "If the edit isn't valid, Asterism keeps using the last good settings and shows the problem in the window.");
        Trouble("The session picker doesn't show my session.",
            "Live sessions are listed first. Sessions older than 7 days are hidden until you tick **Show older than 7 days**. Codex names come from its own session list and may differ from the title shown in VS Code.");
    }

    private void TopicDiagnostics()
    {
        P("**Copy diagnostics** (top right on every Help page) copies a plain-text report, ready to paste to whoever is helping you:");
        Bullets(
            "the Asterism version and build date, and the Windows and .NET versions;",
            "whether Asterism is running or paused;",
            "each agent: name, platform, delivery methods on or off, last outcome and when;",
            "any current warnings;",
            $"the last {Diagnostics.LogLines} log lines.");
        P("Every line goes through Asterism's secret filter. Keys, tokens and email addresses are left out, and your user folder is shown as %USERPROFILE%.");
    }

    // ----- Copy diagnostics --------------------------------------------------------------------

    private void CopyDiagnostics()
    {
        try
        {
            System.Windows.Clipboard.SetText(Diagnostics.Build(_engine, AppInfo.VersionLine));
            _copyButton.Content = "Copied ✓";
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            _copyButton.Content = "Clipboard busy, try again";
        }
        _copiedTimer.Stop();
        _copiedTimer.Start();
    }

    // ----- Building blocks ---------------------------------------------------------------------

    private void H(string text)
    {
        _page.Children.Add(new TextBlock { Text = text, FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 8) });
    }

    private void P(string text) => _page.Children.Add(Rich(text, new Thickness(0, 0, 0, 12)));

    private void Note(string text)
    {
        var b = new Border { Padding = new Thickness(14, 10, 14, 10), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Margin = new Thickness(0, 4, 0, 12), Child = Rich(text, new Thickness(0)) };
        b.SetResourceReference(Border.BackgroundProperty, "AccentBgBrush");
        b.SetResourceReference(Border.BorderBrushProperty, "AccentLineBrush");
        _page.Children.Add(b);
    }

    private void Code(string text)
    {
        var tb = new System.Windows.Controls.TextBox
        {
            Text = text, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 7, 10, 7), Margin = new Thickness(0, 0, 0, 12),
            FontFamily = (System.Windows.Media.FontFamily)System.Windows.Application.Current.Resources["MonoFont"], FontSize = 12.5
        };
        tb.SetResourceReference(BackgroundProperty, "SurfaceBrush");
        tb.SetResourceReference(ForegroundProperty, "TextBrush");
        tb.SetResourceReference(BorderBrushProperty, "LineBrush");
        _page.Children.Add(tb);
    }

    private void Bullets(params string[] items)
    {
        foreach (var item in items) _page.Children.Add(ListLine("•", item));
        _page.Children.Add(new Border { Height = 6 });
    }

    private void Steps(params string[] items)
    {
        for (int i = 0; i < items.Length; i++) _page.Children.Add(ListLine($"{i + 1}.", items[i]));
        _page.Children.Add(new Border { Height = 6 });
    }

    private void Trouble(string symptom, string fix)
    {
        _page.Children.Add(new TextBlock { Text = symptom, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 4) });
        P(fix);
    }

    private static Grid ListLine(string marker, string text)
    {
        var g = new Grid { Margin = new Thickness(4, 0, 0, 6) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        var m = new TextBlock { Text = marker };
        m.SetResourceReference(TextBlock.ForegroundProperty, "Text2Brush");
        var body = Rich(text, new Thickness(0));
        Grid.SetColumn(body, 1);
        g.Children.Add(m);
        g.Children.Add(body);
        return g;
    }

    private void IconRow(string iconFile, string look, string meaning, string todo)
    {
        var icon = new BitmapImage();
        icon.BeginInit();
        icon.UriSource = new Uri($"pack://application:,,,/{typeof(HelpWindow).Assembly.GetName().Name};component/Assets/AppIcon/{iconFile}");
        icon.DecodePixelWidth = 128;
        icon.EndInit();
        var img = new System.Windows.Controls.Image { Source = icon, Width = 48, Height = 48, VerticalAlignment = VerticalAlignment.Top };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);

        var text = new StackPanel { Margin = new Thickness(16, 0, 0, 0) };
        var lookText = new TextBlock { Text = look, FontSize = 12 };
        lookText.SetResourceReference(TextBlock.ForegroundProperty, "Text2Brush");
        text.Children.Add(new TextBlock { Text = meaning, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        text.Children.Add(lookText);
        text.Children.Add(Rich("What to do: " + todo, new Thickness(0, 6, 0, 0)));

        var row = new DockPanel();
        DockPanel.SetDock(img, Dock.Left);
        row.Children.Add(img);
        row.Children.Add(text);
        var card = new Border { Child = row, Padding = new Thickness(14, 12, 14, 12), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 0, 10) };
        card.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        _page.Children.Add(card);
    }

    /// <summary>A wrapping paragraph where **text** is bold.</summary>
    private static TextBlock Rich(string text, Thickness margin)
    {
        var tb = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = margin, LineHeight = 21 };
        var parts = text.Split("**");
        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i].Length == 0) continue;
            tb.Inlines.Add(i % 2 == 1 ? new Bold(new Run(parts[i])) : new Run(parts[i]));
        }
        return tb;
    }
}
