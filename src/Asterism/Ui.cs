using System.Windows;

namespace Asterism;

/// <summary>Attached properties used by the control templates in Styles.xaml.</summary>
public static class Ui
{
    public static readonly DependencyProperty CornerRadiusProperty = DependencyProperty.RegisterAttached(
        "CornerRadius", typeof(CornerRadius), typeof(Ui), new FrameworkPropertyMetadata(new CornerRadius(8)));

    public static CornerRadius GetCornerRadius(DependencyObject d) => (CornerRadius)d.GetValue(CornerRadiusProperty);
    public static void SetCornerRadius(DependencyObject d, CornerRadius value) => d.SetValue(CornerRadiusProperty, value);

    public static readonly DependencyProperty HoverBackgroundProperty = DependencyProperty.RegisterAttached(
        "HoverBackground", typeof(System.Windows.Media.Brush), typeof(Ui), new FrameworkPropertyMetadata(null));

    public static System.Windows.Media.Brush? GetHoverBackground(DependencyObject d) => (System.Windows.Media.Brush?)d.GetValue(HoverBackgroundProperty);
    public static void SetHoverBackground(DependencyObject d, System.Windows.Media.Brush? value) => d.SetValue(HoverBackgroundProperty, value);

    public static readonly DependencyProperty HoverBorderBrushProperty = DependencyProperty.RegisterAttached(
        "HoverBorderBrush", typeof(System.Windows.Media.Brush), typeof(Ui), new FrameworkPropertyMetadata(null));

    public static System.Windows.Media.Brush? GetHoverBorderBrush(DependencyObject d) => (System.Windows.Media.Brush?)d.GetValue(HoverBorderBrushProperty);
    public static void SetHoverBorderBrush(DependencyObject d, System.Windows.Media.Brush? value) => d.SetValue(HoverBorderBrushProperty, value);

    /// <summary>Grey hint text shown in an empty text box.</summary>
    public static readonly DependencyProperty PlaceholderProperty = DependencyProperty.RegisterAttached(
        "Placeholder", typeof(string), typeof(Ui), new FrameworkPropertyMetadata(""));

    public static string GetPlaceholder(DependencyObject d) => (string)d.GetValue(PlaceholderProperty);
    public static void SetPlaceholder(DependencyObject d, string value) => d.SetValue(PlaceholderProperty, value);
}
