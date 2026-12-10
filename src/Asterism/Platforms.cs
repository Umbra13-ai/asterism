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
    /// <summary>Icon file in Assets/Platforms.</summary>
    public required string Icon { get; init; }

    public bool SessionCapable => Kind != "email_only";
    public string ShortName => Label.Split(' ')[0];
}

/// <summary>
/// The platform list, colors and icons, from the redesign mockup (mockup.html, PLATFORMS).
/// The icons are original, generic PNGs rendered from the redesign's SVG files (no third-party logos);
/// see Assets/Platforms/source/README.md.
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
            Color = Rgb(0x63, 0x66, 0xF1), Background = Argb(0x26, 0x63, 0x66, 0xF1), Border = Argb(0x66, 0x63, 0x66, 0xF1)
        },
        new()
        {
            Name = "Instinct", Label = "Instinct", Kind = "email_only", Icon = "instinct.png",
            Color = Rgb(0xF5, 0x9E, 0x0B), Background = Argb(0x24, 0xF5, 0x9E, 0x0B), Border = Argb(0x61, 0xF5, 0x9E, 0x0B)
        },
        new()
        {
            Name = "Muse", Label = "Muse", Kind = "email_only", Icon = "muse.png",
            Color = Rgb(0xEC, 0x48, 0x99), Background = Argb(0x24, 0xEC, 0x48, 0x99), Border = Argb(0x66, 0xEC, 0x48, 0x99)
        },
        new()
        {
            Name = "Fo", Label = "Fo", Kind = "email_only", Icon = "other-ai.png",
            Color = Rgb(0x14, 0xB8, 0xA6), Background = Argb(0x24, 0x14, 0xB8, 0xA6), Border = Argb(0x61, 0x14, 0xB8, 0xA6)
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

    /// <summary>The platform-colour brush for the dashboard breakdown dot.</summary>
    public static System.Windows.Media.Brush DotBrush(PlatformInfo p) => Brush(p.Color);

    public static SolidColorBrush Brush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static readonly Dictionary<string, ImageSource?> ImageCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The platform's icon, or null if the file is not in the build.</summary>
    public static ImageSource? IconImage(PlatformInfo p)
    {
        var file = p.Icon;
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
        Rebuild();
    }

    private void Rebuild()
    {
        var p = Platforms.ForDisplay(Provider);
        Width = Size;
        Height = Size;
        CornerRadius = new CornerRadius(Size >= 40 ? 11 : Size >= 34 ? 9 : 7);
        Background = Platforms.Brush(p.Background);
        if (p.Border is { } border) BorderBrush = Platforms.Brush(border);
        else SetResourceReference(BorderBrushProperty, "LineStrongBrush");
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
        Background = Platforms.Brush(p.Background);
        _text.Foreground = Platforms.Brush(p.Color);
    }
}
