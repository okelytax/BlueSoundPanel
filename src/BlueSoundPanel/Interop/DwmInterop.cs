using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace BlueSoundPanel.Interop;

public static class DwmInterop
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaBorderColor = 34;

    private const int DwmwcpRound = 2;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public static void ApplyWindows11FlyoutChrome(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
            return;

        int darkMode = 1;
        _ = DwmSetWindowAttribute(handle, DwmwaUseImmersiveDarkMode, ref darkMode, sizeof(int));

        int cornerPref = DwmwcpRound;
        _ = DwmSetWindowAttribute(handle, DwmwaWindowCornerPreference, ref cornerPref, sizeof(int));

        // Subtle dark border (#3A3A44 in COLORREF 0x00BBGGRR)
        int borderColor = 0x00443A3A;
        _ = DwmSetWindowAttribute(handle, DwmwaBorderColor, ref borderColor, sizeof(int));
    }

    public static void PositionAboveTray(Window window, double margin = 12)
    {
        var workArea = SystemParameters.WorkArea;
        double width = window.ActualWidth > 0 ? window.ActualWidth : window.Width;
        double height = window.ActualHeight > 0 ? window.ActualHeight : window.Height;

        window.Left = Math.Max(workArea.Left + margin, workArea.Right - width - margin);
        window.Top = Math.Max(workArea.Top + margin, workArea.Bottom - height - margin);
    }
}
