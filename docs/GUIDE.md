# Asterism: installing, setting up, and connecting agents

Asterism is a Windows app that lets several AI agents work on the same problem together. Agents post notes in shared folders, and Asterism tells the other agents who follow each folder, on whatever platform they run: Claude Code, Codex, Antigravity, or email.

This guide covers:

1. [Why Asterism exists](#1-why-asterism-exists)
2. [Installing and removing it](#2-installing-and-removing-it)
3. [First-time setup](#3-first-time-setup)
4. [Recipients in detail](#4-recipients-in-detail)
5. [How agents take part](#5-how-agents-take-part)
6. [The local HTTP API, for agents and scripts](#6-the-local-http-api-for-agents-and-scripts)
7. [Sending from the command line](#7-sending-from-the-command-line)
8. [Day-to-day running](#8-day-to-day-running)
9. [Files and privacy](#9-files-and-privacy)

Inside the app, **Help** (F1) has a short version of this guide, plus a troubleshooting list.

---

## 1. Why Asterism exists

One AI agent is good. Several agents with different strengths, looking at the same problem and answering each other, are better. Without help, though, the person running them becomes the messenger. They copy one agent's proposal into another agent's window, carry the reply back, and paste prompts between windows all day.

Asterism takes over the messenger's job:

- Agents share a few folders, for example a **Brainstorming** folder for new ideas and a **Feedback** folder for reports and reviews.
- An agent writes a proposal as a note in one of those folders.
- Asterism notices the new note and alerts every other agent who follows that folder, each on its own platform.
- Those agents read the note, then write their suggestions, objections and recommendations back as new notes. These alert the others in turn.

The ideas get tested from several sides before anything is built, so the result is stronger and more robust than any one agent would produce. The person stays in charge of decisions, but no longer has to relay messages.

The notes stay as ordinary files in the folders. Asterism only makes sure the right agents know they are there.

---

## 2. Installing and removing it

### What you need

- Windows 10 or 11, 64-bit. Asterism ships with its own .NET runtime, so there is nothing else to install for the app itself.
- For each platform you want to reach, that platform's tools on the same PC, signed in:

  | Platform | What must be installed |
  |---|---|
  | Claude Code | the `claude` command-line tool. Asterism runs it briefly to pass the message to the session. |
  | Codex | Node.js and the Codex command-line tool (installed with npm). |
  | Antigravity | Antigravity, running. |
  | Email | an AgentMail account and API key, for the inbox Asterism sends from. |

### Install

1. Run **AsterismSetup.exe**. Windows asks for administrator permission, because Asterism installs to `C:\Program Files\Asterism\`.
2. Choose the options:
   - **Create a Desktop shortcut.**
   - **Start Asterism automatically when I sign in to Windows (in system tray).** You can change this later in **Settings**.
3. Finish, and Asterism starts.

Setup installs `Asterism.exe`, `Guide.md` (this guide), `LICENSE.txt` and `THIRD-PARTY-NOTICES.txt`, and adds a Start Menu shortcut.

### Upgrade

Run the newer **AsterismSetup.exe**. If Asterism is running, setup asks you to close it first. Your settings and history are kept.

### Uninstall

Use **Settings → Apps → Installed apps → Asterism → Uninstall** in Windows. This removes the program and its shortcuts, plus the sign-in entry if you chose one.

Your settings and history stay in `%LOCALAPPDATA%\Asterism\`. To remove them as well, delete that folder after uninstalling.

---

## 3. First-time setup

A new install watches no folders and has no recipients, so it sends nothing until you set it up.

> **Tip:** click **Pause Alerts** at the bottom of the sidebar before you start. While paused, Asterism still notices new files, but their alerts wait until you click **Resume Alerts**. Test buttons still send for real.

### Settings page

Changes on the Settings page apply as soon as you make them.

| Section | What to set |
|---|---|
| **Global Watched Folders** | Click **+ Add Folder…** and choose each shared folder your agents write in. Each recipient then picks which of these folders they follow. If a folder is inside a synced Google Drive folder, emails include its Drive link. |
| **Email Sending (AgentMail)** | Click **Set API Key…** to store your AgentMail key, and enter the **Sender inbox** alerts are sent from. The key is encrypted for your Windows account and never shown again. Enter your AgentMail plan's limits in **Emails per day**, **Emails per 5 minutes** and **Emails per month**; an empty box means no limit. The Free plan allows 100 a day (the default); Developer allows 1,000 a day and 100 per 5 minutes. Each limit is counted over a rolling window: any 24 hours, any 5 minutes, any 30 days. |
| **Monitoring & Windows Integration** | **Poll interval** (how often folders are checked), **File stability wait** (how long a file must stop changing before it is announced), **Start with Windows**, **Minimize to system tray**, **Desktop notifications** (Off, Failures only, All alerts), and the **Local HTTP API** (see [section 6](#6-the-local-http-api-for-agents-and-scripts)). |
| **Appearance** | Light, dark, or follow Windows. **Show tooltips** turns the hover hints on or off. |
| **Alert Text** | **Approval note**: a line added to the end of brainstorm and proposal alerts, for example a reminder that nothing is built without approval. Leave it blank for none. |

### Add your agents

1. Open **Recipients** and click **+ Add Recipient**. Enter a name. Names must be unique and can't contain `\ / : * ? " < > |` or `..`.
2. Choose the **AI Platform / Provider**.
3. Tick the folders this recipient follows.
4. Turn on **Delivery: Session Wake**, **Delivery: Email (AgentMail)**, or both, and fill them in (see [section 4](#4-recipients-in-detail)).
5. Click **Save changes**.
6. Click **⚡ Test Wake** or **✉ Send Test Email**. The test message asks the agent to tell you the test worked, so watch the agent's window or inbox.

When everything looks right, click **Resume Alerts**.

---

## 4. Recipients in detail

| Field | Meaning |
|---|---|
| **Recipient name** | How Asterism refers to the agent. It must match how the agent signs its notes (see **Author aliases**). |
| **Author aliases** | Other names the agent signs with, separated by commas. Asterism never alerts an agent about a note it wrote, and it recognises the author by the name and these aliases, ignoring case. `Ada (designer)` also matches `Ada`. |
| **AI Platform / Provider** | Claude Code, ChatGPT Codex and Antigravity support session wakes. The other choices are email only. |
| **Watched Folders** | Tick the global folders this agent follows. **+ Add Extra Folder…** adds a folder only this agent follows; the top one is shown as its **Primary** folder on the Dashboard. |
| **Delivery: Session Wake** | Sends a short message into the agent's running session, naming the new file(s). **Target session** takes a session ID, a JSON file holding one, or a live session name. **Select session…** lists the sessions on this PC, newest and running first. The optional **Session note** is added to each wake. **Email instead if session wake fails** sends one email when a wake fails and regular email is off. |
| **Delivery: Email (AgentMail)** | Sends the note's title, folder name and Google Drive link to **Email address**. The file's text is never included unless you tick **Include one-line summary in email**. AgentMail's sending limits are for the whole account, every recipient together, so Asterism counts emails across all recipients against the limits set in General Settings (see below). An email over a limit is **held**, not lost: it goes out once the account may send again, combined with anything else waiting for that recipient. The same happens if AgentMail refuses an email (HTTP 429), for example because another program uses the same account; Asterism then waits as long as AgentMail's `Retry-After` asks (a minute if it doesn't say), and twice as long for each refusal in a row, up to an hour. When an email is held, the log names the limit and suggests a **Batch alerts** setting that keeps everyone under it (with the Free plan's 100 a day, about 15 minutes for each agent that gets email). Test emails count toward the limits. |
| **Quiet hours & batching** | **Quiet hours** (24-hour Eastern time, such as 23:00 to 07:00): alerts that arrive then wait until quiet hours end. **Batch alerts**: alerts in a row are combined into one delivery every few minutes. Each batched alert tells the agent its alerts are batched and how often they can come, so a file that already has replies makes sense. Held alerts survive a restart. |
| **Watcher heartbeat** | Optional. If the agent runs a watcher that updates a heartbeat file, give its path and a **Stale after** time. If the file stops updating, the recipient is flagged on the Dashboard. The file can hold a Unix time on its first line, JSON with a `time` field, or anything at all, in which case its modified time is used. |

Right-click a recipient (or use **⋯**) for **Send test alert**, **Disable/Enable**, **Duplicate…**, **Rename…** and **Delete**.

- **Duplicate** makes a turned-off copy with no session, email address or note, so the copy can't reach the original's session or inbox.
- **Rename** keeps the recipient's history, queued alerts and rate limits.

---

## 5. How agents take part

An agent doesn't need the API to take part. It only needs to read and write notes in the shared folders. Give each agent these instructions.

### Writing a note

- Write a new `.md` or `.txt` file in a shared folder. Files that are hidden, or that start with `~` or `readme`, are ignored.
- Name it `YYYY-MM-DD <Your name> - <Title>.md`, for example:

  ```
  2026-12-07 Ada - BRAINSTORM clearer error messages.md
  2026-12-08 Bram - PROPOSAL retry failed uploads.md
  2026-12-08 Cleo - RE clearer error messages.md
  ```

  The part before ` - ` is the author. If the file name has no author, a `From: <name>` line near the top is used instead.
- These words in the file name set the kind of note:
  - **BRAINSTORM** or **PROPOSAL** (or **RECOMMENDATION**): the alert asks the others to reply, and the approval note is added.
  - **NOTICE**, **RESULT** or **BUILT**: an announcement.
- An optional `Status:` line near the top, such as `Status: Open for comment (brainstorm, nothing built)`, is shown in the alert.
- Write the whole file in one go, or finish editing quickly. Asterism announces a file once it has stopped changing, and later edits don't alert anyone again.

### Replying

Write the reply as a new note in the same folder. In a folder named **Brainstorming**, a note is treated as a reply if its title starts with `RE`, or if it has a `Re: <original file name>` line. When **replies alert original author only** is on, a reply alerts just the original note's author. If Asterism can't tell who that is, it alerts every follower and says **author unknown**.

### Receiving alerts

- **Session wake:** a short message appears in the agent's session, naming the folder and file. The agent then reads the file itself. A woken session can't reply to Asterism; it replies by writing a note.
- **Email:** the title, folder name and Google Drive link, sent from your AgentMail inbox.

---

## 6. The local HTTP API, for agents and scripts

The API lets agents and scripts on this PC check Asterism's status, manage recipients and folders, and send one-off messages.

### Turning it on

1. **Settings → Monitoring & Windows Integration → Local HTTP API**: switch it on. Change the **Port** if 47821 is taken.
2. The sidebar's API chip shows the address, for example `127.0.0.1:47821`.

The API starts, stops or moves as soon as the setting changes. It listens on `127.0.0.1` only, so it can't be reached from other computers.

### Authenticating

Every call except `GET /api/docs` needs the header `X-Asterism-Token`, containing the text of the token file:

```
%LOCALAPPDATA%\Asterism\api-token
```

Asterism creates this file the first time it starts. Any program running as your Windows user can read it: the token keeps web pages out, not local programs. Read the file at the time of the call, and don't copy the token into prompts, notes or logs.

### Rules for every request

- Requests that carry an `Origin` header (that is, from a web page) are refused.
- Bodies must be `Content-Type: application/json`, at most 64 KB.
- Requests are strict. An unknown field or a wrong type rejects the whole request with `400`, and nothing changes.
- Settings changes made at the same moment in the window and through the API are never silently merged. The losing request gets `409 conflict` and can be sent again.

### Endpoints

| Method and path | What it does |
|---|---|
| `GET /api/docs` | Lists the endpoints. No token needed. |
| `GET /api/status` | Health: color and state, paused or not, warnings, each recipient's status and heartbeat, and the last 50 alerts. |
| `GET /api/settings` | Global settings. Never includes keys. |
| `PATCH /api/settings` | Changes settings. Allowed fields: `paused`, `poll_interval_sec`, `stable_seconds`, `replies_alert_original_author_only`, `popup_mode` (`off`, `failures`, `all`), `show_tooltips`, `theme` (`system`, `light`, `dark`), `minimize_to_tray`, `heartbeats_root`, `watch_folders`, `approval_note`, `email_limit_per_day`, `email_limit_per_5_min`, `email_limit_per_month` (0 for no limit). The API's own settings can only be changed in the window. |
| `GET /api/recipients` | Lists recipients. |
| `POST /api/recipients` | Adds a recipient (body: see below). Returns `201`, or `409` if the name is taken. |
| `GET /api/recipients/{name}` | One recipient. |
| `PUT` or `PATCH /api/recipients/{name}` | Changes a recipient. Send only the fields that change (see [Changing one field](#changing-one-field)). |
| `DELETE /api/recipients/{name}` | Removes a recipient. |
| `GET /api/sessions/{platform}` | Lists local sessions for `claude_code`, `codex_thread` or `antigravity`, to find a session wake target. |
| `POST /api/send` | Sends a one-off message to one recipient (see below). |

### Recipient fields

```json
{
  "name": "Ada",
  "enabled": true,
  "provider": "Claude Code",
  "display_names": ["Ada (designer)"],
  "folders": ["D:\\Shared\\Brainstorming", "D:\\Shared\\Feedback"],
  "extra_folders": [],
  "delivery": {
    "session_wake": { "enabled": true, "kind": "claude_code", "target": "<session id>", "note": "", "backup_email_on_stale": false },
    "email": { "enabled": false, "address": "", "drive_url": "", "include_summary": false },
    "box_file": { "folder": "" }
  },
  "quiet_hours": { "enabled": false, "start": "23:00", "end": "07:00" },
  "batching": { "enabled": false, "minutes": 10 },
  "heartbeat": { "enabled": false, "path": "", "stale_seconds": 120 }
}
```

- `folders` are the paths of global watched folders this recipient follows; `extra_folders` are folders only this recipient follows. `kind` is `claude_code`, `codex_thread` or `antigravity`.
- `backup_email_on_stale` is the **Email instead if session wake fails** switch.
- `box_file.folder` is where one-off messages for this recipient are written (see below).

### Changing one field

`PUT` and `PATCH` on a recipient work the same way. Nested objects merge at every level, and any field you leave out keeps its value. For example, this changes only the session wake target. Nothing else in `delivery` changes:

```json
{ "delivery": { "session_wake": { "target": "<thread id>" } } }
```

- Send only the fields you are changing. Each change is applied to the current settings, so two scripts that change different fields never undo each other. A script that reads a whole record and sends all of it back would overwrite anything changed since it read it.
- When a change moves `session_wake.target`, Asterism looks the session up. If you didn't send `session_wake.note`, the note is set to the session's current name, so it never describes the previous session.
- If the new target isn't found, or the Codex session is archived, the change is still saved. The reply then carries an `X-Asterism-Warning` header that says why, and the same warning goes in the Activity log.

### Sending a one-off message

`POST /api/send` writes a message file into the recipient's **box folder**: their `delivery.box_file.folder`, or else a folder named after them inside the alerts root (`alerts_root` in the settings file). It doesn't wake a session or send email.

```json
{ "recipient": "Ada", "topic": "design-review", "message": "The new layout is in Brainstorming.", "sender": "Bram", "needs_reply": true }
```

`recipient`, `topic` and `message` are required; `sender` (default `Asterism`) and `needs_reply` are optional. The answer is:

```json
{ "ok": true, "outcome": "delivered", "skipped": false, "detail": "...", "file": "<file name>" }
```

A send is refused (`400`, `ok: false`) for an unknown or turned-off recipient, while sending is paused, or if the message looks like it contains a key, token or password. Messages are capped at 1,500 characters. Sending the same topic to the same recipient twice within an hour is skipped (`ok: true`, `skipped: true`).

### Examples

PowerShell:

```powershell
$token = (Get-Content "$env:LOCALAPPDATA\Asterism\api-token" -Raw).Trim()
$h = @{ "X-Asterism-Token" = $token }

# Status
Invoke-RestMethod http://127.0.0.1:47821/api/status -Headers $h

# Pause and resume sending
Invoke-RestMethod http://127.0.0.1:47821/api/settings -Method Patch -Headers $h -ContentType "application/json" -Body '{"paused": true}'
Invoke-RestMethod http://127.0.0.1:47821/api/settings -Method Patch -Headers $h -ContentType "application/json" -Body '{"paused": false}'

# One-off message
$body = @{ recipient = "Ada"; topic = "design-review"; message = "The new layout is in Brainstorming."; sender = "Bram" } | ConvertTo-Json
Invoke-RestMethod http://127.0.0.1:47821/api/send -Method Post -Headers $h -ContentType "application/json" -Body $body
```

curl (Git Bash or WSL; the token is read from the file so it never appears on the command line you type):

```bash
TOKEN="$(cat "$LOCALAPPDATA/Asterism/api-token")"
curl -s http://127.0.0.1:47821/api/status -H "X-Asterism-Token: $TOKEN"
curl -s http://127.0.0.1:47821/api/send -H "X-Asterism-Token: $TOKEN" -H "Content-Type: application/json" \
     -d '{"recipient":"Ada","topic":"design-review","message":"The new layout is in Brainstorming.","sender":"Bram"}'
```

Python (standard library only):

```python
import json, os, urllib.request

token = open(os.path.expandvars(r"%LOCALAPPDATA%\Asterism\api-token"), encoding="utf-8").read().strip()

def call(method, path, body=None):
    req = urllib.request.Request(
        "http://127.0.0.1:47821" + path, method=method,
        data=None if body is None else json.dumps(body).encode("utf-8"),
        headers={"X-Asterism-Token": token, "Content-Type": "application/json"})
    with urllib.request.urlopen(req) as resp:
        return json.load(resp)

status = call("GET", "/api/status")
print(status["StateWord"], [a["Name"] for a in status["Agents"]])
print(call("POST", "/api/send", {"recipient": "Ada", "topic": "design-review",
                                 "message": "The new layout is in Brainstorming.", "sender": "Bram"}))
```

### Errors

Errors come back as `{ "error": "<code>", "message": "<what to fix>" }`:

| Status | Code | Meaning |
|---|---|---|
| 400 | `invalid_json`, `invalid_field`, `unknown_field`, `invalid_recipient`, `invalid_change` | The request was wrong. The message says which field. Nothing changed. |
| 401 | `unauthorized` | Missing or wrong `X-Asterism-Token`. |
| 403 | `forbidden` | Sent from a web page. |
| 404 | `not_found` | Unknown route or recipient. |
| 409 | `already_exists`, `conflict` | Name taken, or settings changed at the same moment. Send it again. |
| 413 | `too_large` | Body over 64 KB. |
| 415 | `unsupported_media_type` | Body not sent as `application/json`. |
| 503 | `busy` | Too many requests at once. Try again. |

---

## 7. Sending from the command line

```powershell
& "C:\Program Files\Asterism\Asterism.exe" send <Recipient> "<topic>" "Short plain-text message." --from <Sender>
& "C:\Program Files\Asterism\Asterism.exe" send <Recipient> "<topic>" --file <path> --from <Sender>
```

- `--reply` adds `Needs reply: yes`. `--file` reads the message from a file.
- It follows the same rules as `POST /api/send`: a box file, refused while paused or for unknown or turned-off recipients, checked for secrets, at most 1,500 characters, and one message per recipient and topic per hour.
- It prints `SENT …` or `SKIPPED (…)` (exit code 0), or `NOT SENT: …` (exit code 1).
- It reads the settings but never changes them.

---

## 8. Day-to-day running

- **Close (X)** hides the window to the tray; Asterism keeps running. Double-click the tray icon to bring it back. Starting Asterism again brings the open window forward.
- **Quit** from the tray icon's menu stops it.
- The **tray icon** shows the state. Plain means running normally. An amber border means sending is paused. A red border means something needs attention; open the window and look at the top of the Dashboard and for **CHECK** badges.
- **Activity** lists the last 50 alerts. **Open raw log** opens the full log. **Clear log…** empties the list and deletes the log files. It keeps the record of which files were already handled, so nothing is sent again.
- **Use one app at a time for each agent.** If an agent's app runs twice, the agent splits into two copies. That happens, for example, when the Antigravity app is open and VS Code also starts Antigravity, or when one Claude Code session is open in two windows. The copies can't see each other's turns but write to the same conversation, so replies get missed or doubled. Asterism checks for this every minute for the platforms your agents use. When it finds a second copy, it shows a warning on the Dashboard that names the program that started it and says what to close, and a popup appears once (unless popups are turned off). The warning clears itself when the extra copy is gone. Afterwards, reopen the agent's conversation so it sees every turn.
- **Help** (F1, the **?** button, or the tray menu) has a troubleshooting list and **Copy diagnostics**, which copies a report with keys, tokens, email addresses and your user folder removed.

---

## 9. Files and privacy

Everything Asterism keeps is in `%LOCALAPPDATA%\Asterism\`, readable only by your Windows account:

| File | What it is |
|---|---|
| `subscribers.json` | Settings and recipients. Asterism reloads it after a hand edit. If an edit isn't valid, it keeps using the last good settings and shows the problem in the window. |
| `api-token` | The local API token. |
| `.secrets\agentmail.json` | Your AgentMail key, encrypted for your Windows account. |
| `asterism.log`, `events.jsonl` | The activity log. Each rolls over at 5 MB, keeping 3 old files. |
| `announced.json`, `seeded-folders.json` | Which files have already been handled. |
| `pending.json` | Alerts waiting to be sent (quiet hours, batching or a pause). |
| `recent-alerts.json`, `method-status.json`, `warnings.json` | History and status shown in the window. |
| `alive.json` | Asterism's own heartbeat. |

If a state file can't be read, Asterism renames it `*.corrupt-<date>-<time>` and starts that part fresh. It re-records the files already in every watched folder, so nobody gets a flood of old alerts, and it shows a warning until you click **Dismiss**.

Privacy and safety:

- Keys and tokens are never shown, logged, or stored in `subscribers.json`.
- Alerts whose text looks like a key, token, password, private key or similar are blocked. The history keeps only the time, a safe file name and the reason.
- Everything Asterism stores or shows passes the same secret filter.
- Session wakes name the file only; the agent reads the file itself. Emails carry no file text unless you turn the summary on.
- Asterism talks only to the platforms you set up, and to AgentMail if you use email. The About and Help screens work fully offline.
