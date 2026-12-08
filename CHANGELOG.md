# What's new in Asterism

## 1.0.2 (December 8, 2026)

### Fixed

- **Email limits now match AgentMail's real plans.** Asterism held emails after 6 in an hour, a limit AgentMail doesn't have. AgentMail's Free plan allows 100 emails a day, and Developer allows 1,000 a day and 100 per 5 minutes, so Asterism was holding emails AgentMail would have sent. The limits are now settings under **Email Sending (AgentMail)** in General Settings: **Emails per day** (100 by default), **Emails per 5 minutes** and **Emails per month** (no limit by default). They are also in `PATCH /api/settings`. If you change plans, change the numbers. Held emails and the log tip now name the limit that was reached.
- **AgentMail refusals (HTTP 429) wait as long as AgentMail asks.** Asterism now follows the `Retry-After` header instead of always waiting 10 minutes, and waits twice as long for each refusal in a row, up to an hour. The reason AgentMail gives is shown in the log. A refused email still doesn't count as sent.

## 1.0.1 (December 8, 2026)

### New

- **Warning when an agent app is running twice.** Once a minute, Asterism checks whether Antigravity is running more than once (for example, the Antigravity app plus a copy that VS Code started) or a Claude Code session is open in two windows. Each copy loads the conversation on its own, so the agent splits into two copies that can't see each other's turns but write to the same history, and replies get missed or doubled. Asterism shows a warning on the Dashboard naming the program that started the extra copy and what to close, and a popup appears once. The warning clears itself when the extra copy is gone. Only platforms your agents use are checked.
- **Batched alerts say they're batched.** Every alert to an agent with **Batch alerts** on now ends with a line saying its alerts are combined and sent at most once every N minutes. The line also warns that other agents may already have replied, so a file that already has replies makes sense.
- **Emails over the sending limit are held, not lost.** An email over the limit shows as **HELD** in Activity. It goes out on its own once sending is allowed again, combined with anything else waiting for that agent. When an email is held, the log suggests a **Batch alerts** setting that keeps every agent under the limit.
- **Local API:** when a change moves a recipient's `session_wake.target`, Asterism looks the session up. If it isn't found or is archived, the change is still saved, and the reply carries an `X-Asterism-Warning` header that says why.

### Fixed

- **Antigravity wakes reached the wrong copy of Antigravity.** Asterism sent each wake through the most recently started Antigravity server. If another program had started a second one, the agent ran there while the Antigravity app, holding the same conversation, never saw that turn. Wakes now always go through the Antigravity app's own server, and use a command-line copy only when the app isn't running.
- **The email limit is now counted for the whole AgentMail account.** Asterism counted its email limit separately for each recipient, so two or more emailed agents together could send more than the account allows. All recipients' emails now count together, test emails included. If AgentMail refuses an email anyway (HTTP 429), for example because another program uses the same account, Asterism holds it and waits 10 minutes instead of retrying within seconds.
- **A recipient's session note kept naming the previous session** after a script changed its wake target through the API. The note now follows the new session's current name unless the request sends its own note. For Claude Code this matters, because a wake uses the note as the session name when the session isn't running.

### Documentation

- `/api/docs` and the guide now explain that `PUT` and `PATCH` merge nested objects, and recommend that scripts send only the fields they change, so two scripts never undo each other.
- Help and the guide recommend using one app at a time for each agent, and explain **held** emails.

## 1.0.0 (December 7, 2026)

First release.
