using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Asterism.Core;

namespace Asterism;

public static class Program
{
    // The installer's AppMutex waits on this name (default data folder); keep the two in step.
    private const string MutexBaseName = @"Local\AsterismSingleInstanceMutex";
    private const string PipeBaseName = "AsterismActivatePipe";

    private static Mutex? _instanceMutex;

    /// <summary>
    /// Lets go of the one-instance lock before an update, so the installer (which waits on it) can start while
    /// this copy is quitting. Called on the thread that took the lock (the UI thread, which runs Main).
    /// </summary>
    public static void ReleaseInstanceLock()
    {
        if (_instanceMutex is null) return;
        try { _instanceMutex.ReleaseMutex(); } catch (ApplicationException) { }
        _instanceMutex.Dispose();
        _instanceMutex = null;
    }

    /// <summary>What happened to a restore applied at this start, for the log; null when there was none.</summary>
    public static string? RestoreMessage { get; private set; }

    /// <summary>
    /// Starts a new copy of Asterism for the same data folder and quits this one; the new copy waits for this one to exit.
    /// </summary>
    public static void RestartApp(string dataDir, bool isDefaultData)
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("No program path.");
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false };
        psi.ArgumentList.Add("--started-via");
        psi.ArgumentList.Add("Restarted after a restore");
        psi.ArgumentList.Add("--wait-pid");
        psi.ArgumentList.Add(Environment.ProcessId.ToString());
        if (!isDefaultData) { psi.ArgumentList.Add("--data-dir"); psi.ArgumentList.Add(dataDir); }
        // Start the new copy first: it waits for this one to exit before taking the lock, so the lock is only
        // given up once the hand-over is certain. If the start fails this copy keeps running, still locked.
        Process.Start(psi);
        ReleaseInstanceLock();
    }

    /// <summary>The window-activation pipe for this data folder (set in Main).</summary>
    public static string ActivatePipeName { get; private set; } = PipeBaseName;

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int dwProcessId);

    [STAThread]
    public static int Main(string[] args)
    {
        // CLI subcommand: Asterism.exe send <recipient> <topic> <message> [--from Sender] [--reply] [--file path]
        if (args.Length > 0 && args[0].Equals("send", StringComparison.OrdinalIgnoreCase))
        {
            AttachConsole(-1);
            return RunSendCli(args.Skip(1).ToArray());
        }

        bool startInTray = args.Any(a => a.Equals("--tray", StringComparison.OrdinalIgnoreCase));
        string startedVia = GetArgValue(args, "--started-via") ?? (startInTray ? "Started with Windows (tray)" : "Started manually");
        string dataDir = GetArgValue(args, "--data-dir") ?? TimeHelper.DefaultDataDir;

        // A restart after a restore: let the old copy finish quitting (it may still be saving files) first.
        if (int.TryParse(GetArgValue(args, "--wait-pid"), out int waitPid))
        {
            try { using var old = Process.GetProcessById(waitPid); old.WaitForExit(60_000); }
            catch (ArgumentException) { } // already gone
            catch (InvalidOperationException) { }
        }

        // One instance per data folder; the default folder uses the plain names, which the installer waits on.
        var suffix = InstanceSuffix(dataDir);
        ActivatePipeName = PipeBaseName + suffix;
        var mutex = new Mutex(initiallyOwned: true, MutexBaseName + suffix, out bool createdNew);
        if (!createdNew)
        {
            mutex.Dispose();
            SignalExistingInstance();
            return 0;
        }
        _instanceMutex = mutex;

        // A restore chosen in Settings is applied here, before the engine opens any file.
        try { RestoreMessage = Backup.ApplyPendingRestore(dataDir, AppInfo.Version, DateTimeOffset.Now); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            RestoreMessage = $"WARN:The backup could not be restored ({ex.Message}). The settings in place are unchanged.";
        }

        var app = new App(dataDir, startedVia, startInTray);
        app.InitializeComponent();
        var code = app.Run();
        ReleaseInstanceLock();
        return code;
    }

    private static string InstanceSuffix(string dataDir)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataDir));
        var def = Path.TrimEndingDirectorySeparator(Path.GetFullPath(TimeHelper.DefaultDataDir));
        if (full.Equals(def, StringComparison.OrdinalIgnoreCase)) return "";
        return "-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(full.ToLowerInvariant())))[..12];
    }

    private static string? GetArgValue(string[] args, string flag)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals(flag, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        }
        return null;
    }

    private static void SignalExistingInstance()
    {
        try
        {
            using var client = new NamedPipeClientStream(".", ActivatePipeName, PipeDirection.Out);
            client.Connect(1500);
            using var writer = new StreamWriter(client);
            writer.WriteLine("SHOW");
            writer.Flush();
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            // The running copy is busy or closing; this second copy simply exits.
            System.Diagnostics.Debug.WriteLine($"Could not reach the running Asterism: {ex.GetType().Name}");
        }
    }

    private static int RunSendCli(string[] args)
    {
        bool needsReply = false;
        string sender = "Asterism";
        string? filePath = null;
        string dataDir = TimeHelper.DefaultDataDir;
        var pos = new List<string>();

        for (int i = 0; i < args.Length; i++)
        {
            var a = args[i];
            if (a.Equals("--reply", StringComparison.OrdinalIgnoreCase)) needsReply = true;
            else if (a.Equals("--from", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) sender = args[++i];
            else if (a.Equals("--file", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) filePath = args[++i];
            else if (a.Equals("--data-dir", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) dataDir = args[++i];
            else pos.Add(a);
        }

        if (pos.Count < 2 || (filePath is null && pos.Count < 3))
        {
            Console.WriteLine("Usage: Asterism.exe send <Recipient or Group> <topic> <message> [--from Sender] [--reply]");
            Console.WriteLine("       Asterism.exe send <Recipient or Group> <topic> --file <path> [--from Sender] [--reply]");
            return 1;
        }

        string recipient = pos[0];
        string topic = pos[1];
        string message;
        try
        {
            message = filePath is not null ? File.ReadAllText(filePath) : string.Join(" ", pos.Skip(2));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Console.WriteLine($"NOT SENT: could not read message file: {ex.Message}");
            return 1;
        }

        // Send-only path: reads the settings without changing them and never touches the folder watcher's state.
        if (!File.Exists(Path.Combine(dataDir, "subscribers.json")))
        {
            Console.WriteLine("NOT SENT: Asterism has no settings yet. Start the app once and add recipients.");
            return 1;
        }
        var config = ConfigStore.OpenReadOnly(dataDir);
        var report = OneOffSender.SendToTarget(config, new BoxFilePlugin(dataDir), new HubLog(dataDir), recipient, topic, message, sender, needsReply);
        foreach (var (name, res) in report.Results)
        {
            switch (res.Outcome)
            {
                case DeliveryOutcome.Delivered:
                    Console.WriteLine($"SENT to {name}: {res.Detail}");
                    break;
                case DeliveryOutcome.Skipped:
                    Console.WriteLine($"SKIPPED {(report.IsGroup ? name + " " : "")}({res.Detail})");
                    break;
                default:
                    Console.WriteLine($"NOT SENT{(report.IsGroup ? " to " + name : "")}: {res.Detail}");
                    break;
            }
        }
        return report.AllOk ? 0 : 1; // a skip counts as done, so existing scripts keep working
    }
}
