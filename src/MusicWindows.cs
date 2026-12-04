using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

internal static class MusicWindows
{
    private static readonly string[] ProcessNames = { "Яндекс Музыка", "Yandex Music", "YandexMusic" };

    public static bool TryShow()
    {
        foreach (var window in FindWindows())
        {
            if (IsIconic(window)) ShowWindowAsync(window, 9); // SW_RESTORE
            else if (!IsWindowVisible(window)) ShowWindowAsync(window, 5); // SW_SHOW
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
    internal static extern bool ShowWindowAsync(IntPtr window, int command);
}
