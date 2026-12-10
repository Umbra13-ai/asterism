using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Asterism.Core;

namespace Asterism;

/// <summary>One AI platform (provider) a recipient can run on.</summary>
public sealed class PlatformInfo
{
    /// <summary>The provider text stored in subscribers.json.</summary>
    public required string Name { get; init; }
    /// <summary>Label on the picker cards.</summary>
    public required string Label { get; init; }
    /// <summary>The session wake kind this platform uses (email_only when it has no local sessions).</summary>
    public required string Kind { get; init; }
    /// <summary>Brand color: platform tag text and the dashboard breakdown dot.</summary>
    public required Color Color { get; init; }
    /// <summary>Avatar and tag background tint.</summary>
    public required Color Background { get; init; }
    /// <summary>Avatar border; null uses the theme's strong border.</summary>
    public Color? Border { get; init; }
    /// <summary>
    /// When set, the colors come from theme brushes named {ThemeKey}BgBrush, {ThemeKey}LineBrush, {ThemeKey}TagBgBrush
    /// and {ThemeKey}TagFgBrush (ThemeHelper) instead of the fixed colors above, so they change with dark/light mode.
    /// </summary>
    public string? ThemeKey { get; init; }
    /// <summary>Icon file in Assets/Platforms (and the light-theme version when it differs).</summary>
    public required string Icon { get; init; }
    public string IconLight { get; init; } = "";

    public bool SessionCapable => Kind != "email_only";
    public string ShortName => Label.Split(' ')[0];
}

/// <summary>
/// The platform list, colors and icons, from the redesign mockup (mockup.html, PLATFORMS).
/// The icons are PNGs rendered from the redesign's SVG files; see Assets/Platforms/source/README.md.
/// </summary>
public static class Platforms
{
    public static readonly IReadOnlyList<PlatformInfo> All =
    [
        new()
        {
            Name = "Claude Code", Label = "Claude Code", Kind = "claude_code", Icon = "claude-code.png",
            Color = Rgb(0xD9, 0x77, 0x57), Background = Argb(0x24, 0xD9, 0x77, 0x57), Border = Argb(0x61, 0xD9, 0x77, 0x57)
        },
        new()
        {
            Name = "ChatGPT Codex", Label = "ChatGPT Codex", Kind = "codex_thread", Icon = "chatgpt-codex.png",
            Color = Rgb(0x10, 0xA3, 0x7F), Background = Argb(0x24, 0x10, 0xA3, 0x7F), Border = Argb(0x61, 0x10, 0xA3, 0x7F)
        },
        new()
        {
            Name = "Antigravity (Gemini)", Label = "Antigravity", Kind = "antigravity", Icon = "antigravity.png",
            Color = Rgb(0x31, 0x86, 0xFF), Background = Argb(0x24, 0x31, 0x86, 0xFF), Border = Argb(0x66, 0x31, 0x86, 0xFF)
        },
        new()
        {
            Name = "Instinct", Label = "Instinct", Kind = "email_only", Icon = "instinct-dark.png", IconLight = "instinct-light.png",
            Color = Rgb(0xE7, 0xDF, 0xD5), Background = Argb(0x1F, 0xF3, 0xEF, 0xEA), Border = Argb(0x57, 0xF3, 0xEF, 0xEA),
            ThemeKey = "Instinct"
        },
        new()
        {
            Name = "Muse", Label = "Muse", Kind = "email_only", Icon = "muse.png",
            Color = Rgb(0x00, 0x82, 0xFB), Background = Argb(0x24, 0x00, 0x82, 0xFB), Border = Argb(0x66, 0x00, 0x82, 0xFB)
        },
        new()
        {
            Name = "Fo", Label = "Fo", Kind = "email_only", Icon = "fo.png",
            Color = Rgb(0xE8, 0x7E, 0xB0), Background = Argb(0xFF, 0x23, 0x10, 0x20), Border = Argb(0x80, 0xE8, 0x7E, 0xB0)
        },
        new()
        {
            Name = "Other", Label = "Other", Kind = "email_only", Icon = "other-ai.png",
            Color = Rgb(0xA8, 0x55, 0xF7), Background = Argb(0x24, 0xA8, 0x55, 0xF7), Border = Argb(0x66, 0xA8, 0x55, 0xF7)
        },
        new()
        {
            Name = "Human", Label = "Human", Kind = "email_only", Icon = "human.png",
            Color = Rgb(0x0E, 0xA5, 0xE9), Background = Argb(0x26, 0x0E, 0xA5, 0xE9), Border = Argb(0x61, 0x0E, 0xA5, 0xE9)
        }
    ];

    private static PlatformInfo Named(string name) => All.First(p => p.Name == name);

    public static PlatformInfo Other => Named("Other");

    /// <summary>The preset whose stored name matches the provider text, or null for a custom provider.</summary>
    public static PlatformInfo? Preset(string? provider)
    {
        var p = (provider ?? "").Trim();
        if (p.Length == 0) return null;
        var exact = All.FirstOrDefault(x => x.Name.Equals(p, StringComparison.OrdinalIgnoreCase));
        if (exact is not null) return exact;
        // Short names written by version 1.0.
        return p.ToLowerInvariant() switch
        {
            "antigravity" or "gemini" => Named("Antigravity (Gemini)"),
            "chatgpt" or "codex" => Named("ChatGPT Codex"),
            // The "Cloud / Email only" card was removed: those recipients show as Other.
            "cloud" or "email" or "email only" or "cloud / email only" => Other,
            "wajo" or "fo (wajo)" => Named("Fo"),
            _ => null
        };
    }

    /// <summary>The platform shown for a provider: its preset, or Other for custom text.</summary>
    public static PlatformInfo ForDisplay(string? provider) => Preset(provider) ?? Other;

    /// <summary>The session wake kind to store for a provider (presets fixed, custom text inferred).</summary>
    public static string KindFor(string? provider)
    {
        var preset = Preset(provider);
        if (preset is not null) return preset.Kind;
        var p = (provider ?? "").ToLowerInvariant();
        if (p.Contains("codex") || p.Contains("chatgpt")) return "codex_thread";
        if (p.Contains("claude code")) return "claude_code";
        if (p.Contains("antigravity")) return "antigravity";
        return "email_only";
    }

    /// <summary>Whether a session wake can be used: the same rule the engine applies when delivering.</summary>
    public static bool SupportsSession(string? provider) =>
        AsterismEngine.ProviderSupportsSession(provider) && KindFor(provider) != "email_only";

    /// <summary>The brand-colour brush for the dashboard breakdown dot (the theme brush for theme-tinted platforms).</summary>
    public static System.Windows.Media.Brush DotBrush(PlatformInfo p) =>
        p.ThemeKey is { } key && System.Windows.Application.Current?.TryFindResource(key + "TagFgBrush") is System.Windows.Media.Brush b
            ? b
            : Brush(p.Color);

    public static SolidColorBrush Brush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static readonly Dictionary<string, ImageSource?> ImageCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The platform's icon for the current Windows theme, or null if the file is not in the build.</summary>
    public static ImageSource? IconImage(PlatformInfo p)
    {
        var file = !ThemeHelper.IsDark && p.IconLight.Length > 0 ? p.IconLight : p.Icon;
        if (ImageCache.TryGetValue(file, out var cached)) return cached;
        ImageSource? img = null;
        try
        {
            var uri = new Uri($"pack://application:,,,/Assets/Platforms/{file}", UriKind.Absolute);
            if (System.Windows.Application.GetResourceStream(uri) is { } info)
            {
                using var stream = info.Stream;
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = stream;
                bmp.EndInit();
                bmp.Freeze();
                img = bmp;
            }
        }
        catch (IOException)
        {
            // Missing from the build: the avatar shows only its tint.
        }
        ImageCache[file] = img;
        return img;
    }

    private static Color Rgb(byte r, byte g, byte b) => Color.FromRgb(r, g, b);
    private static Color Argb(byte a, byte r, byte g, byte b) => Color.FromArgb(a, r, g, b);
}

/// <summary>The tinted rounded square with a platform's icon (icon 22 px at every size, as in the mockup).</summary>
public sealed class PlatformAvatar : Border
{
    public static readonly DependencyProperty ProviderProperty = DependencyProperty.Register(
        nameof(Provider), typeof(string), typeof(PlatformAvatar), new PropertyMetadata("", (d, _) => ((PlatformAvatar)d).Rebuild()));

    public static readonly DependencyProperty SizeProperty = DependencyProperty.Register(
        nameof(Size), typeof(double), typeof(PlatformAvatar), new PropertyMetadata(34.0, (d, _) => ((PlatformAvatar)d).Rebuild()));

    public string Provider
    {
        get => (string)GetValue(ProviderProperty);
        set => SetValue(ProviderProperty, value);
    }

    public double Size
    {
        get => (double)GetValue(SizeProperty);
        set => SetValue(SizeProperty, value);
    }

    private readonly System.Windows.Controls.Image _image = new()
    {
        Width = 22,
        Height = 22,
        Stretch = Stretch.Uniform,
        HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center
    };

    public PlatformAvatar()
    {
        BorderThickness = new Thickness(1);
        VerticalAlignment = VerticalAlignment.Center;
        HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.HighQuality);
        Child = _image;
        // Some icons have a light-theme version: reload when the theme switches (subscribed only while shown).
        Loaded += (_, _) => { ThemeHelper.ThemeChanged += Rebuild; Rebuild(); };
        Unloaded += (_, _) => ThemeHelper.ThemeChanged -= Rebuild;
        Rebuild();
    }

    private void Rebuild()
    {
        var p = Platforms.ForDisplay(Provider);
        Width = Size;
        Height = Size;
        CornerRadius = new CornerRadius(Size >= 40 ? 11 : Size >= 34 ? 9 : 7);
        if (p.ThemeKey is { } key)
        {
            SetResourceReference(BackgroundProperty, key + "BgBrush");
            SetResourceReference(BorderBrushProperty, key + "LineBrush");
        }
        else
        {
            Background = Platforms.Brush(p.Background);
            if (p.Border is { } border) BorderBrush = Platforms.Brush(border);
            else SetResourceReference(BorderBrushProperty, "LineStrongBrush");
        }
        _image.Source = Platforms.IconImage(p);
    }
}

/// <summary>The small rounded label with the platform name under a recipient's name.</summary>
public sealed class PlatformTag : Border
{
    public static readonly DependencyProperty ProviderProperty = DependencyProperty.Register(
        nameof(Provider), typeof(string), typeof(PlatformTag), new PropertyMetadata("", (d, _) => ((PlatformTag)d).Rebuild()));

    public string Provider
    {
        get => (string)GetValue(ProviderProperty);
        set => SetValue(ProviderProperty, value);
    }

    private readonly TextBlock _text = new() { FontSize = 11, FontWeight = FontWeights.Medium, TextTrimming = TextTrimming.CharacterEllipsis };

    public PlatformTag()
    {
        CornerRadius = new CornerRadius(9);
        Padding = new Thickness(7, 1, 7, 1);
        Margin = new Thickness(0, 2, 0, 0);
        HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
        Child = _text;
        Rebuild();
    }

    private void Rebuild()
    {
        var p = Platforms.ForDisplay(Provider);
        _text.Text = string.IsNullOrWhiteSpace(Provider) ? p.Name : Provider;
        if (p.ThemeKey is { } key)
        {
            SetResourceReference(BackgroundProperty, key + "TagBgBrush");
            _text.SetResourceReference(TextBlock.ForegroundProperty, key + "TagFgBrush");
        }
        else
        {
            Background = Platforms.Brush(p.Background);
            _text.Foreground = Platforms.Brush(p.Color);
        }
    }
}
