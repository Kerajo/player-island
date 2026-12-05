using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Drawing;
using System.Windows.Forms;

internal static class MusicWindows
{
    internal static readonly object ControlSync = new object();
    private static readonly string[] ProcessNames = { "Яндекс Музыка", "Yandex Music", "YandexMusic" };

    public static bool TryShow()
    {
        foreach (var window in FindWindows())
        {
            if (!IsWindowVisible(window)) continue;
            if (IsIconic(window)) ShowWindowAsync(window, 9); // SW_RESTORE
            if (SetForegroundWindow(window)) return true;
        }
        return false;
    }

    internal static List<IntPtr> FindWindows()
    {
        var processIds = new HashSet<int>();
        foreach (var name in ProcessNames)
        {
            foreach (var process in Process.GetProcessesByName(name))
            {
                using (process) processIds.Add(process.Id);
            }
        }
        // MainWindowHandle excludes hidden windows. Also look for the player when the user
        // has minimized it to its own notification icon.
        var windows = new List<IntPtr>();
        if (processIds.Count == 0) return windows;
        EnumWindows((window, data) =>
        {
            int processId;
            GetWindowThreadProcessId(window, out processId);
            if (!processIds.Contains(processId)) return true;
            var name = new StringBuilder(64);
            GetClassName(window, name, name.Capacity);
            if (name.ToString() == "Chrome_WidgetWin_1" && GetWindowTextLength(window) > 0) windows.Add(window);
            return true;
        }, IntPtr.Zero);
        return windows;
    }

    internal static IntPtr Renderer(IntPtr window)
    {
        return FindWindowEx(window, IntPtr.Zero, "Chrome_RenderWidgetHostHWND", null);
    }

    internal static bool IsResponsive(IntPtr window)
    {
        IntPtr result;
        return SendMessageTimeout(window, 0, IntPtr.Zero, IntPtr.Zero, 2, 200, out result) != IntPtr.Zero;
    }

    internal sealed class ControlWindow : IDisposable
    {
        private readonly IntPtr window, previous;
        private readonly bool minimized, openedFromTray;
        private readonly Rectangle? originalBounds;

        public ControlWindow(IntPtr window, bool placeNearTray = false)
        {
            this.window = window;
            openedFromTray = !IsWindowVisible(window);
            minimized = IsIconic(window);
            previous = GetForegroundWindow();
            if (openedFromTray)
            {
                if (placeNearTray && !minimized && !IsZoomed(window))
                    originalBounds = MoveNearTray(window);
                // The official launcher forwards the request to the running Electron instance.
                // That instance updates both the window and its internal tray state.
                try { MusicApp.Launch(); }
                catch
                {
                    RestoreHiddenPosition();
                    throw;
                }
                return;
            }
            if (minimized) ShowWindowAsync(window, 9);
            SetForegroundWindow(window);
        }

        public void Dispose()
        {
            if (openedFromTray)
            {
                RestoreHiddenPosition();
                return;
            }
            bool hasFocus = GetForegroundWindow() == window;
            if (minimized) ShowWindowAsync(window, 7);
            if (hasFocus && previous != IntPtr.Zero && previous != window) SetForegroundWindow(previous);
        }

        private void RestoreHiddenPosition()
        {
            if (originalBounds.HasValue && !IsWindowVisible(window))
                Move(window, originalBounds.Value.Left, originalBounds.Value.Top);
        }
    }

    private static Rectangle? MoveNearTray(IntPtr window)
    {
        NativeRect rect;
        if (!GetWindowRect(window, out rect)) return null;
        var bounds = Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
        if (bounds.Width <= 0 || bounds.Height <= 0) return null;
        var area = Screen.FromRectangle(bounds).WorkingArea;
        // Keep the whole renderer on screen so the client can refresh its controls.
        if (bounds.Width > area.Width || bounds.Height > area.Height) return null;
        int gap = (int)Math.Round(12 * (Math.Max(96u, GetDpiForWindow(window)) / 96.0));
        int left = Math.Max(area.Left, area.Right - gap - bounds.Width);
        int top = Math.Max(area.Top, area.Bottom - gap - bounds.Height);
        return Move(window, left, top) ? (Rectangle?)bounds : null;
    }

    private static bool Move(IntPtr window, int left, int top)
    {
        const uint flags = 0x0001 | 0x0004 | 0x0010 | 0x0200 | 0x4000; // Move only, without activation or a synchronous cross-thread call.
        return SetWindowPos(window, IntPtr.Zero, left, top, 0, 0, flags);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    private delegate bool EnumWindowCallback(IntPtr window, IntPtr data);
    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowCallback callback, IntPtr data);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out int processId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr window, StringBuilder name, int capacity);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLength(IntPtr window);
    [DllImport("user32.dll")]
    internal static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    internal static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")]
    internal static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")]
    internal static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")]
    private static extern bool IsZoomed(IntPtr window);
    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr window);
    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr window, out NativeRect rect);
    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")]
    internal static extern bool ShowWindowAsync(IntPtr window, int command);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr childAfter, string className, string title);
    [DllImport("user32.dll")]
    private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr wParam, IntPtr lParam,
        uint flags, uint timeout, out IntPtr result);
}
