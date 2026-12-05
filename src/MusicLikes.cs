using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Accessibility;
using Windows.Media.Control;

internal static class MusicLikes
{
    private const int ReopenTimeoutMilliseconds = 4500;
    private static readonly object Sync = MusicWindows.ControlSync;
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static TrackSnapshot lastSearch;
    private static long retryAt, refreshRegionAt;
    private static IntPtr lastWindow;
    private static IAccessible lastRegion;

    public static bool? Read(TrackSnapshot track)
    {
        if (track == null || string.IsNullOrWhiteSpace(track.Title)) return null;
        if (!Monitor.TryEnter(Sync)) return null;
        try
        {
            try
            {
                if (track.IsSameTrack(lastSearch) && Clock.ElapsedMilliseconds < retryAt) return null;
                lastSearch = track;
                retryAt = 0;
                // Closing Music to its tray can leave an old accessibility tree alive.
                foreach (var window in MusicWindows.FindWindows().Where(IsOpen))
                {
                    var controls = FindControls(window, track);
                    if (controls == null || (controls.NeedsSessionCheck && !track.IsCurrent())) continue;
                    var state = controls.State();
                    if (state.HasValue) return state;
                }
                retryAt = Clock.ElapsedMilliseconds + 1000;
                return null;
            }
            catch (COMException) { return null; }
            catch (InvalidOperationException) { return null; }
        }
        finally { Monitor.Exit(Sync); }
    }

    public static bool? Set(TrackSnapshot track, bool liked)
    {
        if (track == null || track.SourceSession == null) return null;
        lock (Sync)
        {
            try
            {
                if (!track.IsCurrent()) return null;
                var windows = MusicWindows.FindWindows().Where(MusicWindows.IsResponsive)
                    .OrderBy(window => !IsOpen(window)).ToList();
                foreach (var window in windows.Where(IsOpen))
                {
                    var controls = MusicFooter.Find(window, track);
                    bool? actual;
                    if (controls != null && TryApply(track, liked, controls, out actual)) return actual;
                }
                return windows.Count == 0 ? null : SetAfterOpening(windows[0], track, liked);
            }
            catch (COMException) { return null; }
            catch (InvalidOperationException) { return null; }
            finally
            {
                lastRegion = null;
                retryAt = 0;
            }
        }
    }

    private static bool? SetAfterOpening(IntPtr window, TrackSnapshot track, bool liked)
    {
        if (!track.IsCurrent()) return null;
        bool openedFromTray = !MusicWindows.IsWindowVisible(window);

        using (new MusicWindows.ControlWindow(window, placeNearTray: true))
        {
            var timeout = Stopwatch.StartNew();
            IntPtr lastReadyWindow = IntPtr.Zero;
            bool? lastReadyState = null;
            while (timeout.ElapsedMilliseconds < ReopenTimeoutMilliseconds)
            {
                Thread.Sleep(220);
                IntPtr readyWindow = IntPtr.Zero;
                bool? readyState = null;
                // Re-enumerate once the launcher has handed control to the running client.
                foreach (var opened in MusicWindows.FindWindows().Where(IsOpen))
                {
                    if (MusicWindows.Renderer(opened) == IntPtr.Zero) continue;
                    var controls = MusicFooter.Find(opened, track);
                    if (controls == null || controls.NeedsSessionCheck) continue;
                    var state = controls.State();
                    if (!state.HasValue) continue;
                    bool? actual;
                    if (opened == lastReadyWindow && state == lastReadyState &&
                        TryApply(track, liked, controls, out actual))
                    {
                        if (openedFromTray && actual == liked) ReturnToTray(opened, track);
                        return actual;
                    }
                    readyWindow = opened;
                    readyState = state;
                    break;
                }
                lastReadyWindow = readyWindow;
                lastReadyState = readyState;
            }
        }
        return null;
    }

    private static void ReturnToTray(IntPtr window, TrackSnapshot track)
    {
        try
        {
            var close = MusicAccessibility.FindWindowCloseButton(window);
            if (close == null || !track.IsCurrent()) return;
            var session = track.SourceSession;
            var playback = session.GetPlaybackInfo();
            if (playback.PlaybackStatus != GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing) return;
            var timeline = session.GetTimelineProperties();
            var position = timeline.Position;
            if (timeline.LastUpdatedTime > DateTimeOffset.MinValue)
            {
                var age = DateTimeOffset.UtcNow - timeline.LastUpdatedTime;
                if (age > TimeSpan.Zero)
                    position += TimeSpan.FromSeconds(age.TotalSeconds * (playback.PlaybackRate ?? 1));
            }
            // The client's Close action quits when playback stops. Avoid the end of a track.
            if (timeline.EndTime - position < TimeSpan.FromSeconds(3)) return;
            close.accDoDefaultAction(0);
            // The client's click handler hides the window asynchronously.
            var closeTimeout = Stopwatch.StartNew();
            while (MusicWindows.IsWindowVisible(window) && closeTimeout.ElapsedMilliseconds < 500)
                Thread.Sleep(25);
        }
        catch (COMException error) { Trace.WriteLine(error); }
        catch (InvalidOperationException error) { Trace.WriteLine(error); }
    }

    private static bool IsOpen(IntPtr window)
    {
        return MusicWindows.IsWindowVisible(window) && !MusicWindows.IsIconic(window);
    }

    private static bool TryApply(TrackSnapshot track, bool liked, MusicFooter controls, out bool? actual)
    {
        actual = controls.State();
        if (!actual.HasValue) return false;
        if (!track.IsCurrent())
        {
            actual = null;
            return true;
        }
        if (actual == liked) return true;

        controls.Button.accDoDefaultAction(0);
        // Reacquire the button inside the footer. A click can replace this node.
        // Never issue a second toggle when the first action might still finish.
        bool? previousSample = null;
        bool? confirmed = null;
        var timeout = Stopwatch.StartNew();
        var region = controls.Region;
        do
        {
            Thread.Sleep(125);
            var current = MusicFooter.FromRegion(region, track);
            var sample = current == null ? null : current.State();
            confirmed = sample == previousSample ? sample : null;
            if (confirmed == liked) break;
            previousSample = sample;
        } while (timeout.ElapsedMilliseconds < 700);
        actual = track.IsCurrent() ? confirmed : null;
        return true;
    }

    private static MusicFooter FindControls(IntPtr window, TrackSnapshot track)
    {
        if (lastWindow == window && lastRegion != null && Clock.ElapsedMilliseconds < refreshRegionAt)
        {
            var live = MusicFooter.FromRegion(lastRegion, track);
            if (live != null) return live;
        }
        var controls = MusicFooter.Find(window, track);
        lastWindow = window;
        lastRegion = controls == null ? null : controls.Region;
        refreshRegionAt = Clock.ElapsedMilliseconds + 2000;
        return controls;
    }
}
