using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace Asterism.Core;

/// <summary>A running Antigravity hub. IsAppHub: the Antigravity app's own language server, as opposed to a
/// command-line hub (agy.exe) that another program started. StartedBy names that program when it is known.</summary>
public sealed record AntigravityHub(int Pid, int HttpPort, string CsrfToken, bool IsAppHub, DateTime WrittenUtc, string StartedBy = "");

/// <summary>A live Claude Code process and the session it holds.</summary>
public sealed record ClaudeProcess(string SessionId, string Name, int Pid);

/// <summary>One problem found; Key changes when the set of processes involved changes.</summary>
public sealed record AgentServerProblem(string Key, string Message, string Popup);

/// <summary>
/// Finds agent servers running more than once. Each copy loads a conversation into its own memory, so an agent
/// open in two of them runs as two copies that don't see each other's turns but write to the same history.
/// </summary>
public static class AgentServerCheck
{
    /// <summary>Checks only the platforms that an enabled recipient wakes. Never throws for missing or busy files.</summary>
    public static List<AgentServerProblem> Find(HubConfig cfg)
    {
        var kinds = cfg.Recipients
            .Where(r => r.Enabled && r.Delivery.SessionWake.Enabled)
            .Select(r => (r.Delivery.SessionWake.Kind ?? "").Trim().ToLowerInvariant())
            .ToHashSet();
        return Evaluate(
            kinds.Contains("antigravity") ? ListAntigravityHubs() : [],
            kinds.Contains("claude_code") ? ListClaudeProcesses() : []);
    }

    public static List<AgentServerProblem> Evaluate(IReadOnlyList<AntigravityHub> hubs, IReadOnlyList<ClaudeProcess> claude)
    {
        var problems = new List<AgentServerProblem>();

        if (hubs.Count > 1)
        {
            var parts = hubs.OrderByDescending(h => h.IsAppHub).Select(Describe).ToList();
            var extras = hubs.Where(h => !h.IsAppHub).ToList();
            var fix = extras.Count > 0
                ? string.Join(" ", extras.Select(h => h.StartedBy.Length > 0
                    ? $"Close or restart {h.StartedBy} (or the extension in it that started Antigravity) to stop its copy."
                    : $"End agy.exe (process {h.Pid}) in Task Manager to stop the extra copy."))
                : "Close Antigravity completely and open it once.";
            problems.Add(new AgentServerProblem(
                "dup:antigravity:" + string.Join(",", hubs.Select(h => h.Pid).OrderBy(p => p)),
                $"Antigravity is running {Times(hubs.Count)}: {JoinAnd(parts)}. Each copy loads conversations on its own. " +
                "An agent whose conversation is open in two of them runs as two copies that can't see each other's turns " +
                "but write to the same history, so replies get missed or doubled. " +
                (hubs.Any(h => h.IsAppHub) ? "Asterism wakes agents through the Antigravity app. " : "") +
                "Use one app at a time for your agents. " + fix,
                $"Antigravity is running {Times(hubs.Count)}, so an agent can split into two copies. Use one app at a time. Details are on the Now page."));
        }

        foreach (var group in claude.GroupBy(c => c.SessionId, StringComparer.OrdinalIgnoreCase)
                     .Where(g => g.Select(c => c.Pid).Distinct().Count() > 1))
        {
            var pids = group.Select(c => c.Pid).Distinct().OrderBy(p => p).ToList();
            var name = group.Select(c => c.Name).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)) ?? group.Key;
            name = SafetyChecks.ForWakeMessage(name, 80);
            problems.Add(new AgentServerProblem(
                $"dup:claude:{group.Key.ToLowerInvariant()}:{string.Join(",", pids)}",
                $"Claude Code session \"{name}\" is open {Times(pids.Count)} (processes {string.Join(", ", pids)}). " +
                "Each copy works on its own but writes to the same conversation, so turns get missed or mixed, and a wake " +
                "reaches only one of them. Keep each session open in one place: close the extra window.",
                $"Claude Code session \"{name}\" is open {Times(pids.Count)}. Close the extra window. Details are on the Now page."));
        }
        return problems;
    }

    private static string Describe(AntigravityHub h) =>
        h.IsAppHub ? "the Antigravity app"
        : h.StartedBy.Length > 0 ? $"a command-line copy (agy.exe) started by {h.StartedBy}"
        : "a command-line copy (agy.exe)";

    private static string Times(int n) => n == 2 ? "twice" : $"{n} times";

    private static string JoinAnd(List<string> parts) =>
        parts.Count <= 1 ? string.Join("", parts) : string.Join(", ", parts.Take(parts.Count - 1)) + " and " + parts[^1];

    // ----- Antigravity ------------------------------------------------------------------------------

    /// <summary>The Antigravity hubs whose process is still running, read from ~/.gemini/antigravity/daemon/hub_*.json.</summary>
    public static List<AntigravityHub> ListAntigravityHubs(string? home = null)
    {
        var daemonDir = Path.Combine(home ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".gemini", "antigravity", "daemon");
        var live = new List<AntigravityHub>();
        if (!Directory.Exists(daemonDir)) return live;
        IEnumerable<string> files;
        try { files = Directory.EnumerateFiles(daemonDir, "hub_*.json").ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return live; }

        foreach (var file in files)
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file, Encoding.UTF8));
                var root = doc.RootElement;
                if (!root.TryGetProperty("pid", out var pidProp) || !pidProp.TryGetInt32(out int pid)) continue;
                using var proc = Process.GetProcessById(pid);
                if (proc.HasExited || !IsHubProcess(proc.ProcessName, proc.StartTime.ToUniversalTime(), File.GetLastWriteTimeUtc(file))) continue;

                if (!root.TryGetProperty("httpPort", out var portProp) || !portProp.TryGetInt32(out int port)) continue;
                var token = root.TryGetProperty("csrfToken", out var tokProp) ? tokProp.GetString() : null;
                if (port <= 0 || string.IsNullOrWhiteSpace(token)) continue;
                // The app starts language_server.exe as its hub; agy.exe is the command-line hub.
                bool isApp = IsProgram(proc.ProcessName, "language_server");
                live.Add(new AntigravityHub(pid, port, token, isApp, File.GetLastWriteTimeUtc(file), isApp ? "" : StartedBy(proc)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException
                                           or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // Stale hub file or exited process; try the next one.
            }
        }
        return live;
    }

    /// <summary>Whether a running process is the hub a hub file describes. Hub files stay behind when a hub exits,
    /// and Windows reuses process ids, so a live pid alone can belong to an unrelated program. The process must be an
    /// Antigravity hub (agy.exe or the app's language_server.exe) that started before the file was written.</summary>
    public static bool IsHubProcess(string processName, DateTime processStartUtc, DateTime fileWrittenUtc) =>
        (IsProgram(processName, "agy") || IsProgram(processName, "language_server"))
        && processStartUtc <= fileWrittenUtc.AddSeconds(5);

    /// <summary>Whether a process name is this program. Antigravity updates itself while running by renaming the
    /// running program (agy.exe becomes agy.exe.old.64e438cc), and that renamed name is what Windows then reports.</summary>
    private static bool IsProgram(string processName, string program) =>
        processName.Equals(program, StringComparison.OrdinalIgnoreCase)
        || processName.StartsWith(program + ".exe.old.", StringComparison.OrdinalIgnoreCase);

    // ----- Claude Code ------------------------------------------------------------------------------

    /// <summary>Live Claude Code processes from ~/.claude/sessions/*.json (reads only sessionId, name and pid).</summary>
    public static List<ClaudeProcess> ListClaudeProcesses(string? claudeRoot = null, Func<int, bool>? isRunning = null)
    {
        var dir = Path.Combine(claudeRoot ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude"), "sessions");
        isRunning ??= IsRunning;
        var list = new List<ClaudeProcess>();
        if (!Directory.Exists(dir)) return list;
        IEnumerable<string> files;
        try { files = Directory.EnumerateFiles(dir, "*.json").ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return list; }

        foreach (var file in files)
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file, Encoding.UTF8));
                var root = doc.RootElement;
                if (!root.TryGetProperty("pid", out var p) || !p.TryGetInt32(out int pid) || !isRunning(pid)) continue;
                var id = root.TryGetProperty("sessionId", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString()!.Trim() : "";
                if (id.Length == 0) continue;
                var name = root.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString()!.Trim() : "";
                list.Add(new ClaudeProcess(id, name, pid));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
            {
                // A session file being rewritten; it is read again on the next check.
            }
        }
        return list;
    }

    private static bool IsRunning(int pid)
    {
        if (pid <= 0) return false;
        try
        {
            using var proc = Process.GetProcessById(pid);
            return !proc.HasExited;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    // ----- Which program started a process ----------------------------------------------------------

    /// <summary>A friendly name for the program that started <paramref name="proc"/>, or "" when unknown.</summary>
    private static string StartedBy(Process proc)
    {
        try
        {
            var parentPid = ParentPid(proc);
            if (parentPid is not { } ppid || ppid <= 0) return "";
            using var parent = Process.GetProcessById(ppid);
            // A reused id: the real parent ended and another process took its number later.
            if (parent.StartTime > proc.StartTime) return "";
            var name = Friendly(parent.ProcessName);
            if (name != "a terminal") return name;
            // A shell: say which program opened it (an agent's command, an editor's terminal), when that is known.
            var owner = Owner(parent, 3);
            return owner.Length > 0 ? $"a terminal command run by {owner}" : name;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return "";
        }
    }

    /// <summary>The first program above a shell that isn't itself a shell or terminal, up to a few levels.</summary>
    private static string Owner(Process shell, int levels)
    {
        var current = shell;
        for (int i = 0; i < levels; i++)
        {
            var ppid = ParentPid(current);
            if (ppid is not { } id || id <= 0) return "";
            Process up;
            try { up = Process.GetProcessById(id); }
            catch (ArgumentException) { return ""; }
            if (up.StartTime > current.StartTime) return "";
            var name = Friendly(up.ProcessName);
            if (name != "a terminal") return up.ProcessName.Equals("claude", StringComparison.OrdinalIgnoreCase) ? "Claude Code"
                : up.ProcessName.Equals("codex", StringComparison.OrdinalIgnoreCase) ? "ChatGPT Codex" : name;
            current = up;
        }
        return "";
    }

    internal static string Friendly(string processName) => processName.ToLowerInvariant() switch
    {
        "code" => "VS Code",
        "code - insiders" => "VS Code Insiders",
        "cursor" => "Cursor",
        "windsurf" => "Windsurf",
        "antigravity" => "the Antigravity app",
        "windowsterminal" or "openconsole" or "conhost" or "cmd" or "powershell" or "pwsh" or "bash" => "a terminal",
        "explorer" => "Windows",
        _ => processName + ".exe"
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessBasicInformation
    {
        public IntPtr ExitStatus;
        public IntPtr PebBaseAddress;
        public IntPtr AffinityMask;
        public IntPtr BasePriority;
        public IntPtr UniqueProcessId;
        public IntPtr InheritedFromUniqueProcessId;
    }

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(IntPtr processHandle, int processInformationClass,
        ref ProcessBasicInformation processInformation, int processInformationLength, out int returnLength);

    private static int? ParentPid(Process proc)
    {
        var info = new ProcessBasicInformation();
        int status = NtQueryInformationProcess(proc.Handle, 0, ref info, Marshal.SizeOf<ProcessBasicInformation>(), out _);
        return status == 0 ? info.InheritedFromUniqueProcessId.ToInt32() : null;
    }
}
