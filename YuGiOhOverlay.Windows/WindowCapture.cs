using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using YuGiOhOverlay.Application;
using YuGiOhOverlay.Domain;

namespace YuGiOhOverlay.Windows;

public sealed record TargetWindow(nint Handle, uint ProcessId, string Title)
{
    public override string ToString() => Title;
}
public sealed record ClientGeometry(int X, int Y, int Width, int Height, uint Dpi);

public static class CaptureProfileGeometry
{
    public static bool Matches(this CaptureProfile profile, ClientGeometry geometry) => profile.Hand.IsValid && profile.AspectRatio > 0 && double.IsFinite(profile.AspectRatio)
        && Math.Abs(geometry.Width / (double)geometry.Height / profile.AspectRatio - 1) <= 0.01 && profile.Dpi == geometry.Dpi;

    public static Rectangle Bounds(this CaptureProfile profile, ClientGeometry geometry)
    {
        var roi = profile.Hand;
        // Round shared edges once so two adjacent regions stay adjacent on resize.
        int X(double x) => Math.Clamp((int)Math.Round(geometry.Width * x), 0, geometry.Width);
        int Y(double y) => Math.Clamp((int)Math.Round(geometry.Height * y), 0, geometry.Height);
        return Rectangle.FromLTRB(X(roi.X), Y(roi.Y), X(roi.X + roi.Width), Y(roi.Y + roi.Height));
    }

    public static Rectangle CaptureBounds(this CaptureProfile profile, ClientGeometry geometry, int maximumPixels, ObservationArea area)
    {
        var field = area == ObservationArea.AlliedField;
        if (!profile.Matches(geometry))
            throw new InvalidOperationException(field ? "recalibrer le terrain allié après le changement de ratio ou DPI"
                : "recalibrer la main après le changement de ratio ou DPI");
        var bounds = profile.Bounds(geometry);
        if (bounds.Width < 1 || bounds.Height < 1 || (long)bounds.Width * bounds.Height > maximumPixels)
            throw new InvalidOperationException(field ? "zone de terrain allié invalide ou trop grande" : "zone de main invalide ou trop grande");
        return bounds;
    }
}

public static class WindowCatalog
{
    public static IReadOnlyList<TargetWindow> List()
    {
        var windows = new List<TargetWindow>();
        Native.EnumWindows((handle, _) =>
        {
            Native.GetWindowThreadProcessId(handle, out var pid);
            var title = new StringBuilder(512);
            Native.GetWindowText(handle, title, title.Capacity);
            if (Native.IsWindowVisible(handle) && pid != Environment.ProcessId && title.Length > 0)
                windows.Add(new(handle, pid, title.ToString()));
            return true;
        }, 0);
        return windows;
    }

    public static void ShowForCalibration(TargetWindow target)
    {
        Geometry(target);
        // The calibration dialog needs keyboard focus. Raise the game behind it
        // without requesting foreground activation from another process.
        const uint noSize = 0x0001, noMove = 0x0002, noActivate = 0x0010;
        if (!Native.SetWindowPos(target.Handle, 0, 0, 0, 0, 0, noSize | noMove | noActivate))
            throw new InvalidOperationException("Impossible d’afficher la fenêtre du jeu pour la calibration.");
    }

    public static ClientGeometry Geometry(TargetWindow target)
    {
        Native.GetWindowThreadProcessId(target.Handle, out var pid);
        if (pid != target.ProcessId || !Native.IsWindow(target.Handle) || !Native.IsWindowVisible(target.Handle) || Native.IsIconic(target.Handle)
            || !Native.GetClientRect(target.Handle, out var rect) || rect.Right <= 0 || rect.Bottom <= 0)
            throw new InvalidOperationException("fenêtre cible indisponible · restaure le jeu et vérifie la fenêtre sélectionnée");
        var point = new Native.Point();
        if (!Native.ClientToScreen(target.Handle, ref point)) throw new InvalidOperationException("position de fenêtre indisponible");
        return new(point.X, point.Y, rect.Right, rect.Bottom, Native.GetDpiForWindow(target.Handle));
    }
}

public sealed class WindowCapture(TargetWindow target, CaptureProfile profile, IClock clock, int maximumPixels,
    ObservationArea area = ObservationArea.Hand) : IScreenCapture
{
    public Task<CapturedFrame> CaptureAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Native.GetForegroundWindow() != target.Handle) throw new InvalidOperationException("remettre le jeu au premier plan");
        var geometry = WindowCatalog.Geometry(target);
        var bounds = profile.CaptureBounds(geometry, maximumPixels, area);
        int x = bounds.X, y = bounds.Y, width = bounds.Width, height = bounds.Height;
        var capturedAt = clock.UtcNow;
        using var bitmap = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            var source = Native.GetDC(target.Handle);
            if (source == 0) throw new InvalidOperationException("capture de la fenêtre impossible");
            var destination = graphics.GetHdc();
            try
            {
                if (!Native.BitBlt(destination, 0, 0, width, height, source, x, y, 0x00CC0020))
                    throw new InvalidOperationException("capture indisponible ; essayer le mode fenêtré sans bordure");
            }
            finally { graphics.ReleaseHdc(destination); Native.ReleaseDC(target.Handle, source); }
        }
        if (Native.GetForegroundWindow() != target.Handle || WindowCatalog.Geometry(target) != geometry)
            throw new InvalidOperationException("fenêtre déplacée pendant la capture");
        using var output = new MemoryStream();
        bitmap.Save(output, ImageFormat.Png);
        return Task.FromResult(new CapturedFrame(output.ToArray(), capturedAt,
            $"{target.Handle}:{target.ProcessId}:{geometry.Width}:{geometry.Height}:{geometry.Dpi}"));
    }
}

internal static class Native
{
    internal delegate bool EnumCallback(nint handle, nint parameter);
    [StructLayout(LayoutKind.Sequential)] internal struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] internal struct Point { public int X, Y; }
    [DllImport("user32.dll")] internal static extern bool EnumWindows(EnumCallback callback, nint parameter);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern int GetWindowText(nint handle, StringBuilder text, int count);
    [DllImport("user32.dll")] internal static extern bool IsWindowVisible(nint handle);
    [DllImport("user32.dll")] internal static extern bool IsWindow(nint handle);
    [DllImport("user32.dll")] internal static extern bool IsIconic(nint handle);
    [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(nint handle, out uint pid);
    [DllImport("user32.dll")] internal static extern bool GetClientRect(nint handle, out Rect rect);
    [DllImport("user32.dll")] internal static extern bool ClientToScreen(nint handle, ref Point point);
    [DllImport("user32.dll")] internal static extern uint GetDpiForWindow(nint handle);
    [DllImport("user32.dll")] internal static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] internal static extern bool SetWindowPos(nint handle, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] internal static extern nint GetDC(nint handle);
    [DllImport("user32.dll")] internal static extern int ReleaseDC(nint handle, nint dc);
    [DllImport("gdi32.dll")] internal static extern bool BitBlt(nint destination, int x, int y, int width, int height, nint source, int sourceX, int sourceY, uint operation);
}
