using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Asterism.Core;

namespace Asterism;

/// <summary>
/// Small builders for the pages made in code (Schedules, Permissions, the Summary tabs). They use the same styles
/// and theme brushes as the XAML pages, so the two look alike and follow the theme.
/// </summary>
internal static class Kit
{
    public static T Brush<T>(this T el, DependencyProperty p, string key) where T : FrameworkElement
    {
        el.SetResourceReference(p, key);
        return el;
    }

    public static T Styled<T>(this T el, string style) where T : FrameworkElement
    {
        el.SetResourceReference(FrameworkElement.StyleProperty, style);
        return el;
    }

    public static T Tip<T>(this T el, string tip) where T : FrameworkElement
    {
        el.ToolTip = tip;
        return el;
    }

    public static T Margin<T>(this T el, double l, double t, double r, double b) where T : FrameworkElement
    {
        el.Margin = new Thickness(l, t, r, b);
        return el;
    }

    public static TextBlock Text(string s, double size = 12.5, string brush = "TextBrush", bool bold = false, bool wrap = false)
    {
        var t = new TextBlock { Text = s, FontSize = size, TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Center };
        if (!wrap) t.TextTrimming = TextTrimming.CharacterEllipsis;
        if (bold) t.FontWeight = FontWeights.SemiBold;
        return t.Brush(TextBlock.ForegroundProperty, brush);
    }

    public static TextBlock Desc(string s) => new TextBlock { Text = s, TextWrapping = TextWrapping.Wrap }.Styled("Desc");
    public static TextBlock Section(string s) => new TextBlock { Text = s }.Styled("SectionTitle");
    public static TextBlock Label(string s) => new TextBlock { Text = s }.Styled("FieldLabel");

    public static TextBlock Mono(string s, double size = 12, string brush = "TextBrush", bool wrap = true)
    {
        var t = Text(s, size, brush, wrap: wrap);
        t.SetResourceReference(TextBlock.FontFamilyProperty, "MonoFont");
        return t;
    }

    /// <summary>A card: the themed rounded box used on every page.</summary>
    public static Border Card(UIElement child, double bottom = 14, string? accentLine = null)
    {
        var b = new Border { Child = child, Margin = new Thickness(0, 0, 0, bottom) }.Styled("Card");
        if (accentLine is not null) b.SetResourceReference(Border.BorderBrushProperty, accentLine);
        return b;
    }

    /// <summary>A small rounded label. Tone: "" (plain), green, amber, accent, red.</summary>
    public static Border Pill(string text, string tone = "", string? tip = null)
    {
        var b = new Border { Child = new TextBlock { Text = text } }.Styled("Pill");
        if (tone.Length > 0)
        {
            var name = char.ToUpperInvariant(tone[0]) + tone[1..];
            b.SetResourceReference(Border.BackgroundProperty, name + "BgBrush");
            b.SetResourceReference(Border.BorderBrushProperty, name + "LineBrush");
            b.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, name + "Brush");
        }
        if (tip is not null) b.ToolTip = tip;
        return b;
    }

    public static Button Btn(string text, Action click, string style = "BtnSm", string? tip = null)
    {
        var b = new Button { Content = text, Margin = new Thickness(0, 0, 6, 0) }.Styled(style);
        b.Click += (_, _) => click();
        if (tip is not null) b.ToolTip = tip;
        return b;
    }

    public static RadioButton Chip(string text, string group, bool on, Action picked)
    {
        var r = new RadioButton { Content = text, GroupName = group, IsChecked = on }.Styled("Chip");
        r.Checked += (_, _) => picked();
        return r;
    }

    public static RadioButton Seg(string text, string group, bool on, Action picked)
    {
        var r = new RadioButton { Content = text, GroupName = group, IsChecked = on }.Styled("Seg");
        r.Checked += (_, _) => picked();
        return r;
    }

    public static ToggleButton Switch(bool on, Action<bool> changed, string? tip = null)
    {
        var s = new ToggleButton { IsChecked = on, VerticalAlignment = VerticalAlignment.Center }.Styled("Switch");
        s.Click += (_, _) => changed(s.IsChecked == true);
        if (tip is not null) s.ToolTip = tip;
        return s;
    }

    /// <summary>A button showing the current choice; clicking it opens a menu of the choices (the app's themed menu).</summary>
    public static Button Pick(IReadOnlyList<(string Value, string Label)> items, string selected, Action<string> changed, double minWidth = 120)
    {
        string LabelOf(string v) => items.FirstOrDefault(i => i.Value == v).Label ?? v;
        var b = new Button { Content = LabelOf(selected) + "  ▾", MinWidth = minWidth, HorizontalContentAlignment = HorizontalAlignment.Left }.Styled("BtnSm");
        b.Click += (_, _) =>
        {
            var menu = new ContextMenu { PlacementTarget = b, Placement = PlacementMode.Bottom };
            foreach (var (v, l) in items)
            {
                var mi = new MenuItem { Header = l, IsCheckable = true, IsChecked = v == selected };
                mi.Click += (_, _) =>
                {
                    selected = v;
                    b.Content = l + "  ▾";
                    changed(v);
                };
                menu.Items.Add(mi);
            }
            menu.IsOpen = true;
        };
        return b;
    }

    public static StackPanel Row(params UIElement[] items)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var i in items) p.Children.Add(i);
        return p;
    }

    public static WrapPanel Wrap(IEnumerable<UIElement> items)
    {
        var p = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        foreach (var i in items) p.Children.Add(i);
        return p;
    }

    public static StackPanel Col(params UIElement[] items)
    {
        var p = new StackPanel();
        foreach (var i in items) p.Children.Add(i);
        return p;
    }

    /// <summary>A line with something docked on the right (buttons, a switch) and the rest filling the left.</summary>
    public static DockPanel Split(UIElement left, UIElement? right)
    {
        var d = new DockPanel { LastChildFill = true };
        if (right is not null)
        {
            DockPanel.SetDock(right, Dock.Right);
            d.Children.Add(right);
        }
        d.Children.Add(left);
        return d;
    }

    /// <summary>The page title, its one-line description and the page's main buttons on the right.</summary>
    public static DockPanel PageHeader(string title, string sub, params UIElement[] actions)
    {
        var left = Col(new TextBlock { Text = title }.Styled("PageTitle"), new TextBlock { Text = sub }.Styled("PageSub"));
        return Split(left, actions.Length == 0 ? null : Row(actions)).Margin(0, 0, 0, 16);
    }

    /// <summary>
    /// A box showing text word for word, as it is sent: the fixed first part highlighted on its own line, and the
    /// rest (a schedule's prompt) below it in a code block. When sent, the two parts are joined by one space.
    /// </summary>
    public static Border ExactText(string fixedPart, string rest)
    {
        var head = new TextBlock { Text = fixedPart, TextWrapping = TextWrapping.Wrap, FontSize = 12.5, FontWeight = FontWeights.SemiBold };
        head.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        var body = new TextBlock { Text = rest, TextWrapping = TextWrapping.Wrap, FontSize = 12 };
        body.SetResourceReference(TextBlock.FontFamilyProperty, "MonoFont");
        body.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        var code = new Border { Child = body, Padding = new Thickness(10, 7, 10, 7), CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1), Margin = new Thickness(0, 6, 0, 0) };
        code.SetResourceReference(Border.BackgroundProperty, "CanvasBrush");
        code.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        var t = new StackPanel();
        t.Children.Add(head);
        t.Children.Add(code);
        var b = new Border { Child = t, Padding = new Thickness(10, 8, 10, 10), CornerRadius = new CornerRadius(7), BorderThickness = new Thickness(1), Margin = new Thickness(0, 8, 0, 0) };
        b.SetResourceReference(Border.BackgroundProperty, "InputBrush");
        b.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        return b;
    }

    /// <summary>"in 14 min", "in 3 h", "yesterday"-style short wording for a time near now.</summary>
    public static string Relative(double unix, double now)
    {
        var d = unix - now;
        var a = Math.Abs(d);
        string span = a < 90 ? "1 min" : a < 3600 ? $"{Math.Round(a / 60)} min" : a < 36 * 3600 ? $"{Math.Round(a / 3600)} h" : $"{Math.Round(a / 86400)} days";
        return d >= 0 ? "in " + span : span + " ago";
    }

    /// <summary>Time of a run as shown on the pages, such as "Today 9:00 AM" or "Mon Dec 15 9:00 AM".</summary>
    public static string When(double unix)
    {
        if (unix <= 0) return "—";
        var t = TimeHelper.FromUnixSecondsEastern(unix);
        var today = TimeHelper.NowEastern().Date;
        var c = System.Globalization.CultureInfo.InvariantCulture;
        if (t.Date == today) return "Today " + t.ToString("h:mm tt", c);
        if (t.Date == today.AddDays(1)) return "Tomorrow " + t.ToString("h:mm tt", c);
        if (t.Date == today.AddDays(-1)) return "Yesterday " + t.ToString("h:mm tt", c);
        return t.ToString("ddd MMM d h:mm tt", c);
    }

    public static ScrollViewer Page(UIElement content) =>
        new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = new Border { Padding = new Thickness(24, 20, 24, 36), Child = content } };
}
