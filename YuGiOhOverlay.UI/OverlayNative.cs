using System.Runtime.InteropServices;

namespace YuGiOhOverlay.UI;

internal static class OverlayNative
{
    private const int ExtendedStyle = -20;
    private const long Transparent = 0x20, NoActivate = 0x08000000, Layered = 0x80000;
    internal static void SetPassive(nint handle, bool passive)
    {
        // WindowCapture requires the game to stay in the foreground, including
        // while clicking a suggestion or navigating the guide.
        var style = GetWindowLongPtr(handle, ExtendedStyle).ToInt64() | Layered | NoActivate;
        style = passive ? style | Transparent : style & ~Transparent;
        SetWindowLongPtr(handle, ExtendedStyle, (nint)style);
    }
    internal static void ExcludeFromCapture(nint handle) => SetWindowDisplayAffinity(handle, 0x11);
    internal static void Position(nint handle, int x, int y, int width, int height)
    {
        // Move the hidden HWND in physical pixels. ShowDialog owns visibility and activation.
        const uint noActivate = 0x0010;
        if (!SetWindowPos(handle, new nint(-1), x, y, width, height, noActivate))
            throw new InvalidOperationException("Impossible de positionner le cadre de calibration sur le jeu.");
    }
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtr(nint handle, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern nint SetWindowLongPtr(nint handle, int index, nint value);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint handle, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(nint handle, uint affinity);
    [DllImport("user32.dll")] internal static extern bool RegisterHotKey(nint handle, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] internal static extern bool UnregisterHotKey(nint handle, int id);
}
