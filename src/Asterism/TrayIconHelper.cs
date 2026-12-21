using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;

namespace Asterism;

/// <summary>
/// The tray icon: the supplied Asterism icon while running, its paused version while alerts are paused, and its error
/// version while something needs attention, each with a yellow dot while the owner's inbox has items waiting. The PNGs
/// are only scaled to the tray size, never redrawn.
/// </summary>
public static class TrayIconFactory
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    private const int SmCxSmIcon = 49;

    public static Icon CreateStatusIcon(string status, bool inboxDot = false)
    {
        var file = status switch
        {
            "yellow" => "asterism-icon-umbra-paused",
            "red" => "asterism-icon-umbra-error",
            _ => "asterism-icon-umbra"
        } + (inboxDot ? "-inbox.png" : ".png");

        // The tray's icon size at the current display scaling (16 at 100 %, 24 at 150 %, 32 at 200 %).
        int size = Math.Clamp(GetSystemMetrics(SmCxSmIcon), 16, 64);

        using var bmp = LoadScaled(file, size) ?? LoadScaled("asterism-icon-umbra.png", size) ?? new Bitmap(size, size);
        IntPtr hIcon = bmp.GetHicon();
        try
        {
            using var tmp = Icon.FromHandle(hIcon);
            return (Icon)tmp.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    /// <summary>The icon PNG scaled to the given size with Windows' high-quality (Fant) scaler, or null if it is not in the build.</summary>
    private static Bitmap? LoadScaled(string file, int size)
    {
        try
        {
            // Names this assembly explicitly, so the lookup does not depend on which assembly started the process.
            var asm = typeof(TrayIconFactory).Assembly.GetName().Name;
            var uri = new Uri($"pack://application:,,,/{asm};component/Assets/AppIcon/{file}", UriKind.Absolute);
            if (System.Windows.Application.GetResourceStream(uri) is not { } info) return null;
            using var stream = info.Stream;
            var scaled = new BitmapImage();
            scaled.BeginInit();
            scaled.StreamSource = stream;
            scaled.DecodePixelWidth = size;
            scaled.DecodePixelHeight = size;
            scaled.CacheOption = BitmapCacheOption.OnLoad;
            scaled.EndInit();

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(scaled));
            using var png = new MemoryStream();
            encoder.Save(png);
            png.Position = 0;
            using var loaded = new Bitmap(png);
            return new Bitmap(loaded); // a copy, so it does not depend on the closed stream
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or InvalidOperationException)
        {
            return null;
        }
    }
}
