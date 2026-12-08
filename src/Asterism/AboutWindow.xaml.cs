using System.Diagnostics;
using System.Windows;
using System.Windows.Input;

namespace Asterism;

public partial class AboutWindow : Window
{
    // Shown only once the repository is public, so the dialog never links to a page that returns 404.
    // Set to "https://github.com/Umbra13-ai/asterism" when the repository goes public.
    private static readonly string? SourceUrl = "https://github.com/Umbra13-ai/asterism";

    public AboutWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => ThemeHelper.ApplyTitleBarTheme(this);
        TxtVersion.Text = AppInfo.DisplayVersion;
        if (SourceUrl is not null)
        {
            LnkSource.Visibility = Visibility.Visible;
            LnkIssues.Visibility = Visibility.Visible;
            LnkGitHub.Visibility = Visibility.Visible;
        }
    }

    // The author credit links to Umbra's public website (opened only when clicked; nothing loads when About opens).
    private const string AuthorUrl = "https://umbra13.dev";

    private void OnAuthorClick(object sender, MouseButtonEventArgs e) => OpenUrl(AuthorUrl);

    private void OnCopyVersionClick(object sender, RoutedEventArgs e)
    {
        try
        {
            System.Windows.Clipboard.SetText(AppInfo.VersionLine);
            BtnCopy.Content = "Copied";
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            BtnCopy.Content = "Clipboard busy, try again";
        }
    }

    private void OnViewLicenseClick(object sender, MouseButtonEventArgs e) =>
        TextViewerWindow.Open(this, "Asterism license", AppInfo.LicenseText, width: 640, height: 560);

    private void OnNoticesClick(object sender, MouseButtonEventArgs e) =>
        TextViewerWindow.Open(this, "Third-party notices", AppInfo.ThirdPartyNoticesText, width: 820, height: 680);

    private void OnSourceClick(object sender, MouseButtonEventArgs e) => OpenUrl(SourceUrl);
    private void OnIssuesClick(object sender, MouseButtonEventArgs e) => OpenUrl(SourceUrl is null ? null : SourceUrl + "/issues");

    private static void OpenUrl(string? url)
    {
        if (url is null) return;
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}

/// <summary>A read-only, scrolling box for the license and notices texts.</summary>
public static class TextViewerWindow
{
    public static void Open(Window owner, string title, string text, double width, double height)
    {
        var box = new System.Windows.Controls.TextBox
        {
            Text = text,
            IsReadOnly = true,
            IsReadOnlyCaretVisible = false,
            TextWrapping = TextWrapping.NoWrap,
            AcceptsReturn = true,
            VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto,
            FontFamily = (System.Windows.Media.FontFamily)System.Windows.Application.Current.Resources["MonoFont"],
            FontSize = 12,
            Padding = new Thickness(10),
            BorderThickness = new Thickness(0),
        };
        box.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, "SurfaceBrush");
        box.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, "TextBrush");
        var win = new Window
        {
            Title = title,
            Owner = owner,
            Width = width,
            Height = height,
            MinWidth = 360,
            MinHeight = 240,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            Content = box,
        };
        win.SetResourceReference(Window.BackgroundProperty, "CanvasBrush");
        win.SourceInitialized += (_, _) => ThemeHelper.ApplyTitleBarTheme(win);
        win.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) win.Close(); };
        win.Show();
    }
}
