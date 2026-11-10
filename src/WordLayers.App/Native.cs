using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace WordLayers.App;

static class Native
{
    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    const int DarkMode = 20;       // DWMWA_USE_IMMERSIVE_DARK_MODE
    const int CaptionColor = 35;   // DWMWA_CAPTION_COLOR (Windows 11)

    /// <summary>Give a window a dark title bar to match the rest of the app.</summary>
    public static void DarkTitleBar(Window window)
    {
        void Apply()
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;
            var on = 1;
            DwmSetWindowAttribute(hwnd, DarkMode, ref on, sizeof(int));
            var color = 0x00231F1E;  // 0x00BBGGRR: #1E1F23
            DwmSetWindowAttribute(hwnd, CaptionColor, ref color, sizeof(int));
        }
        if (new WindowInteropHelper(window).Handle != IntPtr.Zero) Apply();
        else window.SourceInitialized += (_, _) => Apply();
    }
}
