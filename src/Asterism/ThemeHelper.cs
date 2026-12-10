using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace Asterism;

/// <summary>Sets the theme brushes (dark or light, following Windows) used by Styles.xaml and every window.</summary>
public static class ThemeHelper
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwcpRound = 2;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    /// <summary>The theme in use now (after the "system" setting is resolved).</summary>
    public static bool IsDark { get; private set; }

    /// <summary>Raised after the brushes switch between dark and light, for things drawn from files (the platform icons).</summary>
    public static event Action? ThemeChanged;

    public static bool IsWindowsDarkMode()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            var val = key?.GetValue("AppsUseLightTheme");
            if (val is int i) return i == 0;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException)
        {
            // Theme setting unreadable: use the light theme.
        }
        return false;
    }

    /// <summary>Sets the brushes for a theme setting: "light", "dark", or "system" (follow Windows).</summary>
    public static void ApplyTheme(ResourceDictionary resources, string mode)
    {
        bool dark = mode switch
        {
            "dark" => true,
            "light" => false,
            _ => IsWindowsDarkMode()
        };
        bool changed = dark != IsDark || !resources.Contains("CanvasBrush");
        IsDark = dark;
        if (!changed) return;
        var t = IsDark ? Dark : Light;
        foreach (var (key, hex) in t)
            resources[key] = Brush(hex);
        foreach (var (key, hex) in Shared)
            resources[key] = Brush(hex);

        // Names used by the small input dialogs.
        resources["WindowBg"] = resources["CanvasBrush"];
        resources["CardBg"] = resources["SurfaceBrush"];
        resources["ControlBg"] = resources["InputBrush"];
        resources["BorderColor"] = resources["LineBrush"];
        resources["TextPrimary"] = resources["TextBrush"];
        resources["TextSecondary"] = resources["Text2Brush"];

        foreach (Window w in System.Windows.Application.Current?.Windows ?? new WindowCollection())
            ApplyTitleBarTheme(w);
        ThemeChanged?.Invoke();
    }

    // Values from the redesign mockup (mockup.html, :root theme variables).
    private static readonly (string, string)[] Dark =
    [
        ("CanvasBrush", "#0D1117"), ("SidebarBrush", "#111621"), ("SurfaceBrush", "#161C28"), ("Surface2Brush", "#1C2434"),
        ("SurfaceHoverBrush", "#1F283A"), ("InputBrush", "#0F141E"), ("LineBrush", "#252F42"), ("LineStrongBrush", "#364560"),
        ("TextBrush", "#F1F5F9"), ("Text2Brush", "#94A3B8"), ("Text3Brush", "#64748B"),
        ("AccentBrush", "#38BDF8"), ("Accent2Brush", "#818CF8"), ("AccentBgBrush", "#1F38BDF8"), ("AccentLineBrush", "#5938BDF8"),
        ("GreenBrush", "#22C55E"), ("GreenBgBrush", "#2422C55E"), ("AmberBrush", "#F59E0B"), ("AmberBgBrush", "#24F59E0B"),
        ("RedBrush", "#EF4444"), ("RedSoftBrush", "#FCA5A5"), ("RedBgBrush", "#24EF4444"),
        ("DisabledBgBrush", "#261419"), ("DisabledLineBrush", "#7F1D1D"), ("DisabledHoverBrush", "#301920"),
        ("TitlebarBrush", "#0C1017"),
        // Instinct has no brand colour: a sand tint that follows the theme (--instinct-* in the mockup).
        ("InstinctBgBrush", "#1FF3EFEA"), ("InstinctLineBrush", "#57F3EFEA"), ("InstinctTagBgBrush", "#1FF3EFEA"), ("InstinctTagFgBrush", "#E7DFD5")
    ];

    private static readonly (string, string)[] Light =
    [
        ("CanvasBrush", "#F4F6FB"), ("SidebarBrush", "#EBEFF7"), ("SurfaceBrush", "#FFFFFF"), ("Surface2Brush", "#F8FAFC"),
        ("SurfaceHoverBrush", "#F1F5F9"), ("InputBrush", "#FFFFFF"), ("LineBrush", "#DDE4F0"), ("LineStrongBrush", "#CBD5E1"),
        ("TextBrush", "#0F172A"), ("Text2Brush", "#475569"), ("Text3Brush", "#64748B"),
        ("AccentBrush", "#0284C7"), ("Accent2Brush", "#6366F1"), ("AccentBgBrush", "#1A0284C7"), ("AccentLineBrush", "#590284C7"),
        ("GreenBrush", "#16A34A"), ("GreenBgBrush", "#1F16A34A"), ("AmberBrush", "#D97706"), ("AmberBgBrush", "#1FD97706"),
        ("RedBrush", "#DC2626"), ("RedSoftBrush", "#991B1B"), ("RedBgBrush", "#1CDC2626"),
        ("DisabledBgBrush", "#FEF2F2"), ("DisabledLineBrush", "#EF4444"), ("DisabledHoverBrush", "#FEE2E2"),
        ("TitlebarBrush", "#E3E8F2"),
        ("InstinctBgBrush", "#F3EFEA"), ("InstinctLineBrush", "#D6CEC4"), ("InstinctTagBgBrush", "#F3EFEA"), ("InstinctTagFgBrush", "#292524")
    ];

    private static readonly (string, string)[] Shared =
    [
        ("GreenLineBrush", "#5922C55E"), ("AmberLineBrush", "#59F59E0B"), ("RedLineBrush", "#66EF4444"),
        ("EmailBrush", "#A78BFA"), ("EmailBgBrush", "#218B5CF6"), ("EmailLineBrush", "#598B5CF6")
    ];

    public static void ApplyTitleBarTheme(Window window)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;
            int dark = IsDark ? 1 : 0;
            DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // Older Windows without dark title bars: keep the default title bar.
        }
    }

    /// <summary>Asks Windows 11 for rounded corners on a window that draws its own title bar (ignored on older Windows).</summary>
    public static void ApplyRoundedCorners(Window window)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;
            int pref = DwmwcpRound;
            DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref pref, sizeof(int));
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // Not available: square corners.
        }
    }

    private static SolidColorBrush Brush(string hex)
    {
        var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        b.Freeze();
        return b;
    }
}
