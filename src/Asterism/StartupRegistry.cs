using System.IO;
using System.Security;
using Microsoft.Win32;

namespace Asterism;

/// <summary>The "Start with Windows" switch. The registry Run entry is the only record of it.</summary>
public static class StartupRegistry
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    // The installer's autostart task writes the same value; keep the two in step.
    private const string ValueName = "Asterism";

    /// <summary>Turns starting with Windows on or off. Returns an error message, or null when it worked.</summary>
    public static string? SetStartWithWindows(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (key is null) return "The Windows startup list could not be opened.";
            if (enabled)
            {
                var exe = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exe)) return "Could not find Asterism's program file.";
                key.SetValue(ValueName, $"\"{exe}\" --tray --started-via \"Started with Windows (tray)\"");
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            }
            return null;
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            return $"Could not change the Windows startup setting: {ex.Message}";
        }
    }

    /// <summary>Reads whether Asterism starts with Windows. Returns null when the registry cannot be read.</summary>
    public static bool? IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            return key?.GetValue(ValueName) is not null;
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    /// <summary>
    /// When the startup entry points to a program file that no longer exists (for example after the app was moved),
    /// points it at this program instead. An entry for a file that still exists is left alone. Returns a note for the log, or null.
    /// </summary>
    public static string? RepairMissingTarget()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (key?.GetValue(ValueName) is not string command) return null;
            // The command is "<exe>" --tray ...: take the quoted path.
            var target = command.StartsWith('"') && command.IndexOf('"', 1) is var end and > 1 ? command[1..end] : "";
            if (target.Length == 0 || File.Exists(target)) return null;
            var exe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exe)) return null;
            key.SetValue(ValueName, $"\"{exe}\" --tray --started-via \"Started with Windows (tray)\"");
            return $"Start with Windows pointed to a missing program ({target}); it now starts {exe}.";
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            return null; // Reading or writing the startup list failed: leave it as it is.
        }
    }
}
