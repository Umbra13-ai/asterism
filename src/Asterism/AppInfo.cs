using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Asterism;

/// <summary>Version, build date and the license texts that ship inside the app.</summary>
public static class AppInfo
{
    private static readonly Assembly Asm = typeof(AppInfo).Assembly;

    /// <summary>The version from the build (Version in Asterism.csproj), without any source-control suffix.</summary>
    public static string Version
    {
        get
        {
            var v = Asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                    ?? Asm.GetName().Version?.ToString(3) ?? "0.0.0";
            int plus = v.IndexOf('+');
            return plus >= 0 ? v[..plus] : v;
        }
    }

    /// <summary>The date the exe was built, stamped in by Asterism.csproj.</summary>
    public static DateTime? BuildDate =>
        Asm.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "BuildDate")?.Value is { } s
        && DateTime.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    public static string WindowsVersion => Environment.OSVersion.Version.ToString();

    public static string DotNetVersion => RuntimeInformation.FrameworkDescription.Replace(".NET ", "", StringComparison.Ordinal);

    /// <summary>"Version 1.0.0 (built Dec 7, 2026)"</summary>
    public static string DisplayVersion =>
        BuildDate is { } d ? $"Version {Version} (built {d.ToString("MMM d, yyyy", CultureInfo.InvariantCulture)})" : $"Version {Version}";

    /// <summary>"Asterism 1.0.0 (build 2026-12-07), Windows 10.0.26300.0, .NET 10.0.13"</summary>
    public static string VersionLine =>
        $"Asterism {Version}{(BuildDate is { } d ? $" (build {d:yyyy-MM-dd})" : "")}, Windows {WindowsVersion}, .NET {DotNetVersion}";

    public static string LicenseText => ReadResource("Legal/LICENSE.txt");
    public static string ThirdPartyNoticesText => ReadResource("Legal/THIRD-PARTY-NOTICES.txt");

    private static string ReadResource(string path)
    {
        var info = System.Windows.Application.GetResourceStream(new Uri($"pack://application:,,,/{Asm.GetName().Name};component/{path}"));
        if (info is null) return "";
        using var reader = new StreamReader(info.Stream);
        return reader.ReadToEnd();
    }
}
