using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace GearShift.Services;

/// <summary>
/// Integración con el compositor de Windows: esquinas redondeadas, borde de 1 px y
/// modo oscuro nativo del marco. Todo es opcional: si el sistema no lo soporta, no pasa nada.
/// </summary>
public static class WindowIntegration
{
    private const int DwmwaUseImmersiveDarkModeLegacy = 19;
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaBorderColor = 34;
    private const int DwmwcpRound = 2;
    private const int DwmwcpDefault = 0;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? className, string windowName);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int command);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    public static bool IsWindows11 => Environment.OSVersion.Version.Build >= 22000;

    /// <summary>Aplica el tema al marco de la ventana. Se puede llamar tras cambiar de tema.</summary>
    public static void ApplyTheme(Window window, bool light)
    {
        try
        {
            var handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero) return;

            var dark = light ? 0 : 1;
            if (DwmSetWindowAttribute(handle, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int)) != 0)
                DwmSetWindowAttribute(handle, DwmwaUseImmersiveDarkModeLegacy, ref dark, sizeof(int));

            if (IsWindows11)
            {
                var corner = window.WindowState == WindowState.Maximized ? DwmwcpDefault : DwmwcpRound;
                DwmSetWindowAttribute(handle, DwmwaWindowCornerPreference, ref corner, sizeof(int));

                // COLORREF es 0x00BBGGRR: así el borde de 1 px coincide con el fondo de la app.
                var background = ThemeService.Current.Bg;
                var colorRef = background.R | (background.G << 8) | (background.B << 16);
                DwmSetWindowAttribute(handle, DwmwaBorderColor, ref colorRef, sizeof(int));
            }
        }
        catch { }
    }

    /// <summary>Trae al frente una ventana ya abierta con el mismo título (instancia única de la UI).</summary>
    public static bool ActivateExistingWindow(string title)
    {
        try
        {
            var handle = FindWindow(null, title);
            if (handle == IntPtr.Zero) return false;
            if (IsIconic(handle)) ShowWindow(handle, SwRestore);
            ShowWindow(handle, SwShow);
            return SetForegroundWindow(handle);
        }
        catch { return false; }
    }

    private const int SwRestore = 9;
    private const int SwShow = 5;

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);
}
