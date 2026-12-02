using System;
using System.Runtime.InteropServices;
using Avalonia.Controls;

namespace TarkovAtlas.Services;

/// <summary>
/// Windows paints the native window frame (title bar strip + 1px resize borders)
/// itself. This app is borderless-dark inside, but that frame follows the SYSTEM
/// light/dark theme, so on a light Windows theme the client area is dark while
/// the frame stays a #2B2B2B grey band — visible as "grey showing through" above
/// the header. Forcing the DWM dark-mode flag makes Windows draw the frame in the
/// same dark family, so the two no longer clash.
///
/// Only the frame colour changes: the app keeps its own caption buttons, drag
/// area and resize grips, so layout and hit-testing are untouched.
/// </summary>
internal static class WindowChrome
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaUseImmersiveDarkModeLegacy = 19;
    private const int DwmwaCaptionColor = 35;
    private const int DwmwaBorderColor = 34;

    // COLORREF is 0x00BBGGRR. HeaderBg #0B1016 -> R 0B, G 10, B 16.
    private const uint HeaderColorRef = 0x0016_100B;
    // BorderSoft #25313D -> R 25, G 31, B 3D; the resize edge should read as a
    // deliberate hairline rather than a grey seam.
    private const uint BorderColorRef = 0x003D_3125;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute,
        ref int value, int size);

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute,
        ref uint value, int size);

    /// <summary>
    /// Apply the dark frame as soon as the window has a native handle. Safe to
    /// call on every window; the overlay is borderless and simply reports false.
    /// </summary>
    public static void Attach(Window window)
    {
        if (!OperatingSystem.IsWindows()) return;
        void Apply(object? sender, EventArgs e)
        {
            window.Opened -= Apply;
            TryApply(window);
        }
        window.Opened += Apply;
    }

    /// <summary>Whether dark frame styling could be applied (Windows 10 1809+).</summary>
    public static bool TryApply(Window window)
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            var handle = window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            if (handle == IntPtr.Zero) return false;

            var on = 1;
            // 20 is the current attribute; 19 was the preview-build name. Trying
            // both keeps older Windows 10 builds dark too; a build that knows
            // only one returns E_INVALIDARG for the other, which is harmless.
            if (DwmSetWindowAttribute(handle, DwmwaUseImmersiveDarkMode, ref on, sizeof(int)) != 0)
            {
                if (DwmSetWindowAttribute(handle, DwmwaUseImmersiveDarkModeLegacy, ref on,
                        sizeof(int)) != 0)
                {
                    return false;
                }
            }

            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            {
                var caption = HeaderColorRef;
                var border = BorderColorRef;
                DwmSetWindowAttribute(handle, DwmwaCaptionColor, ref caption, sizeof(uint));
                DwmSetWindowAttribute(handle, DwmwaBorderColor, ref border, sizeof(uint));
            }

            return true;
        }
        catch (DllNotFoundException)
        {
            return false;
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }
        catch (Exception ex)
        {
            AppPaths.LogCrash(ex);
            return false;
        }
    }
}
