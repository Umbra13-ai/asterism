using System.Windows;
using System.Windows.Controls;

namespace Asterism;

public static class InputDialogs
{
    public static string? AskText(Window owner, string title, string prompt, string defaultValue = "")
    {
        var win = new Window
        {
            Title = title,
            Owner = owner,
            Width = 400,
            SizeToContent = SizeToContent.Height,
            MinHeight = 160,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = (System.Windows.Media.Brush)System.Windows.Application.Current.Resources["WindowBg"],
            Foreground = (System.Windows.Media.Brush)System.Windows.Application.Current.Resources["TextPrimary"],
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI"),
            FontSize = 13
        };
        win.SourceInitialized += (_, _) => ThemeHelper.ApplyTitleBarTheme(win);

        var grid = new Grid { Margin = new Thickness(14) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var lbl = new TextBlock { Text = prompt, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
        var tb = new System.Windows.Controls.TextBox { Text = defaultValue, Padding = new Thickness(6, 4, 6, 4), Margin = new Thickness(0, 0, 0, 12) };
        Grid.SetRow(tb, 1);

        var btns = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Right };
        var okBtn = new System.Windows.Controls.Button { Content = "OK", Width = 78, Padding = new Thickness(8, 5, 8, 5), Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
        var cancelBtn = new System.Windows.Controls.Button { Content = "Cancel", Width = 78, Padding = new Thickness(8, 5, 8, 5), IsCancel = true };
        okBtn.Click += (_, _) => { win.DialogResult = true; win.Close(); };
        btns.Children.Add(okBtn);
        btns.Children.Add(cancelBtn);
        Grid.SetRow(btns, 2);

        grid.Children.Add(lbl);
        grid.Children.Add(tb);
        grid.Children.Add(btns);
        win.Content = grid;
        tb.Focus();
        tb.SelectAll();

        return win.ShowDialog() == true ? tb.Text : null;
    }

    public static string? AskSecret(Window owner, string title, string prompt)
    {
        var win = new Window
        {
            Title = title,
            Owner = owner,
            Width = 440,
            SizeToContent = SizeToContent.Height,
            MinHeight = 170,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = (System.Windows.Media.Brush)System.Windows.Application.Current.Resources["WindowBg"],
            Foreground = (System.Windows.Media.Brush)System.Windows.Application.Current.Resources["TextPrimary"],
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI"),
            FontSize = 13
        };
        win.SourceInitialized += (_, _) => ThemeHelper.ApplyTitleBarTheme(win);

        var grid = new Grid { Margin = new Thickness(14) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var lbl = new TextBlock { Text = prompt, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
        var pb = new PasswordBox
        {
            Padding = new Thickness(6, 4, 6, 4),
            Margin = new Thickness(0, 0, 0, 12),
            Background = (System.Windows.Media.Brush)System.Windows.Application.Current.Resources["ControlBg"],
            Foreground = (System.Windows.Media.Brush)System.Windows.Application.Current.Resources["TextPrimary"],
            BorderBrush = (System.Windows.Media.Brush)System.Windows.Application.Current.Resources["BorderColor"]
        };
        Grid.SetRow(pb, 1);

        var btns = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Right };
        var okBtn = new System.Windows.Controls.Button { Content = "Save Key", Width = 88, Padding = new Thickness(8, 5, 8, 5), Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
        var cancelBtn = new System.Windows.Controls.Button { Content = "Cancel", Width = 78, Padding = new Thickness(8, 5, 8, 5), IsCancel = true };
        okBtn.Click += (_, _) => { win.DialogResult = true; win.Close(); };
        btns.Children.Add(okBtn);
        btns.Children.Add(cancelBtn);
        Grid.SetRow(btns, 2);

        grid.Children.Add(lbl);
        grid.Children.Add(pb);
        grid.Children.Add(btns);
        win.Content = grid;
        pb.Focus();

        return win.ShowDialog() == true ? pb.Password : null;
    }

    public static string? AskChoice(Window owner, string title, string prompt, List<string> choices, string okButtonText = "OK")
    {
        var win = new Window
        {
            Title = title,
            Owner = owner,
            Width = 380,
            SizeToContent = SizeToContent.Height,
            MinHeight = 160,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = (System.Windows.Media.Brush)System.Windows.Application.Current.Resources["WindowBg"],
            Foreground = (System.Windows.Media.Brush)System.Windows.Application.Current.Resources["TextPrimary"],
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI"),
            FontSize = 13
        };
        win.SourceInitialized += (_, _) => ThemeHelper.ApplyTitleBarTheme(win);

        var grid = new Grid { Margin = new Thickness(14) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var lbl = new TextBlock { Text = prompt, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
        var cb = new System.Windows.Controls.ComboBox { ItemsSource = choices, SelectedIndex = 0, Margin = new Thickness(0, 0, 0, 14) };
        Grid.SetRow(cb, 1);

        var btns = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Right };
        var okBtn = new System.Windows.Controls.Button { Content = okButtonText, Width = 78, Padding = new Thickness(8, 5, 8, 5), Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
        var cancelBtn = new System.Windows.Controls.Button { Content = "Cancel", Width = 78, Padding = new Thickness(8, 5, 8, 5), IsCancel = true };
        okBtn.Click += (_, _) => { win.DialogResult = true; win.Close(); };
        btns.Children.Add(okBtn);
        btns.Children.Add(cancelBtn);
        Grid.SetRow(btns, 2);

        grid.Children.Add(lbl);
        grid.Children.Add(cb);
        grid.Children.Add(btns);
        win.Content = grid;

        return win.ShowDialog() == true ? cb.SelectedItem as string : null;
    }

    public static string? BrowseFolder(string description, string currentPath = "")
    {
        using var dialog = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = description,
            UseDescriptionForTitle = true,
            ShowNewFolderButton = false
        };
        if (!string.IsNullOrWhiteSpace(currentPath) && System.IO.Directory.Exists(currentPath))
            dialog.InitialDirectory = currentPath;
        return dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK ? dialog.SelectedPath : null;
    }

    public static string? BrowseFile(string title, string filter, string currentPath = "")
    {
        using var dialog = new System.Windows.Forms.OpenFileDialog
        {
            Title = title,
            Filter = filter,
            CheckFileExists = true
        };
        if (!string.IsNullOrWhiteSpace(currentPath))
        {
            var dir = System.IO.Path.GetDirectoryName(currentPath);
            if (!string.IsNullOrWhiteSpace(dir) && System.IO.Directory.Exists(dir))
                dialog.InitialDirectory = dir;
        }
        return dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK ? dialog.FileName : null;
    }
}
