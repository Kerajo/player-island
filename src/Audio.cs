using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

internal static class MusicVolume
{
    private static readonly object Sync = new object();
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static MusicAccessibility slider;
    private static long nextSearchAt;
    private static int retryDelay = 750;

    public static int? Read() { return Access(null); }
    public static bool Write(int percent) { return Access(Math.Max(0, Math.Min(100, percent))).HasValue; }

    // Only the explicit connect action may briefly show the music window. A
    // renderer first launched in the background can expose an empty document.
    public static int? Connect()
    {
        lock (Sync)
        {
            ResetSearchDelay();
            var current = Read();
            if (current.HasValue) return current;
            foreach (var window in MusicWindows.FindWindows())
            {
                var previous = MusicWindows.GetForegroundWindow();
                bool hidden = !MusicWindows.IsWindowVisible(window);
                bool minimized = MusicWindows.IsIconic(window);
                try
                {
                    if (minimized || hidden) MusicWindows.ShowWindowAsync(window, minimized ? 9 : 5);
                    MusicWindows.SetForegroundWindow(window);
                    var timeout = Stopwatch.StartNew();
                    do
                    {
                        Thread.Sleep(100);
                        // Chromium creates its renderer HWND asynchronously on restore.
                        var renderer = FindWindowEx(window, IntPtr.Zero, "Chrome_RenderWidgetHostHWND", null);
                        slider = renderer == IntPtr.Zero ? null : MusicAccessibility.Find(renderer);
                        if (slider == null) slider = MusicAccessibility.Find(window);
                        if (slider != null)
                        {
                            int level = slider.Read();
                            ResetSearchDelay();
                            return level;
                        }
                    } while (timeout.ElapsedMilliseconds < 1800);
                }
                catch (COMException) { slider = null; }
                catch (InvalidOperationException) { slider = null; }
                finally
                {
                    bool restoreFocus = MusicWindows.GetForegroundWindow() == window;
                    if (minimized) MusicWindows.ShowWindowAsync(window, 7); // SW_SHOWMINNOACTIVE
                    if (hidden) MusicWindows.ShowWindowAsync(window, 0);
                    if (restoreFocus && previous != IntPtr.Zero && previous != window)
                        MusicWindows.SetForegroundWindow(previous);
                }
            }
            return null;
        }
    }

    private static int? Access(int? percent)
    {
        // The UI reads and writes on MTA workers. A cached accessibility object can go stale
        // when Music restarts or replaces its player view.
        lock (Sync)
        {
            if (percent.HasValue) ResetSearchDelay();
            else if (slider == null && Clock.ElapsedMilliseconds < nextSearchAt) return null;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    if (slider == null) slider = FindSlider();
                    if (slider == null) break;
                    if (!percent.HasValue)
                    {
                        int level = slider.Read();
                        ResetSearchDelay();
                        return level;
                    }
                    if (slider.Write(percent.Value)) return percent;
                    slider = null;
                    return null;
                }
                catch (COMException) { slider = null; }
                catch (InvalidOperationException) { slider = null; }
            }
            nextSearchAt = Clock.ElapsedMilliseconds + retryDelay;
            retryDelay = Math.Min(5000, retryDelay * 2);
            return null;
        }
    }

    private static void ResetSearchDelay()
    {
        nextSearchAt = 0;
        retryDelay = 750;
    }

    private static MusicAccessibility FindSlider()
    {
        foreach (var window in MusicWindows.FindWindows())
        {
            var found = MusicAccessibility.Find(window);
            if (found != null) return found;
        }
        return null;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string windowClass, string name);
}
