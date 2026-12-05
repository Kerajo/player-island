using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

internal static class MusicVolume
{
    private static readonly object Sync = MusicWindows.ControlSync;
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static MusicAccessibility slider;
    private static long nextSearchAt;
    private static int retryDelay = 750;

    public static int? Read()
    {
        if (!Monitor.TryEnter(Sync)) return null;
        try { return Access(null); }
        finally { Monitor.Exit(Sync); }
    }

    public static int? Write(int percent) { return Access(Math.Max(0, Math.Min(100, percent))); }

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
                if (!MusicWindows.IsResponsive(window)) continue;
                try
                {
                    using (new MusicWindows.ControlWindow(window))
                    {
                        var timeout = Stopwatch.StartNew();
                        do
                        {
                            Thread.Sleep(220);
                            slider = FindSlider();
                            if (slider != null)
                            {
                                int level = slider.Read();
                                ResetSearchDelay();
                                return level;
                            }
                        } while (timeout.ElapsedMilliseconds < 4500);
                    }
                }
                catch (COMException) { slider = null; }
                catch (InvalidCastException) { slider = null; }
                catch (InvalidOperationException) { slider = null; }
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
                    int actual = slider.Read();
                    slider = null;
                    return actual;
                }
                catch (COMException) { slider = null; }
                catch (InvalidCastException) { slider = null; }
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

}
