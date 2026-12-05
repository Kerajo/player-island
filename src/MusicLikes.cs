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
                    if (controls == null || (controls.NeedsSessionCheck && !IsCurrent(track))) continue;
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
                if (!IsCurrent(track)) return null;
                var windows = MusicWindows.FindWindows().Where(MusicWindows.IsResponsive)
                    .OrderBy(window => !IsOpen(window)).ToList();
                foreach (var window in windows.Where(IsOpen))
                {
                    var controls = Locate(window, track);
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
        if (!IsCurrent(track)) return null;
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
                    var controls = Locate(opened, track);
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
            if (close == null || !IsCurrent(track)) return;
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

    private static bool TryApply(TrackSnapshot track, bool liked, PlayerControls controls, out bool? actual)
    {
        actual = controls.State();
        if (!actual.HasValue) return false;
        if (!IsCurrent(track))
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
            var current = PlayerControls.FromRegion(region, track);
            var sample = current == null ? null : current.State();
            confirmed = sample == previousSample ? sample : null;
            if (confirmed == liked) break;
            previousSample = sample;
        } while (timeout.ElapsedMilliseconds < 700);
        actual = IsCurrent(track) ? confirmed : null;
        return true;
    }

    private static PlayerControls FindControls(IntPtr window, TrackSnapshot track)
    {
        if (lastWindow == window && lastRegion != null && Clock.ElapsedMilliseconds < refreshRegionAt)
        {
            var live = PlayerControls.FromRegion(lastRegion, track);
            if (live != null) return live;
        }
        var controls = Locate(window, track);
        lastWindow = window;
        lastRegion = controls == null ? null : controls.Region;
        refreshRegionAt = Clock.ElapsedMilliseconds + 2000;
        return controls;
    }

    private static bool IsCurrent(TrackSnapshot track)
    {
        if (track.SourceSession == null) return false;
        var pending = MusicSession.Complete(track.SourceSession.TryGetMediaPropertiesAsync());
        if (!((IAsyncResult)pending).AsyncWaitHandle.WaitOne(500)) return false;
        var info = pending.GetAwaiter().GetResult();
        return info != null && info.Title == track.Title && info.Artist == track.Artist &&
            info.AlbumTitle == track.Album && info.TrackNumber == track.TrackNumber;
    }

    private static PlayerControls Locate(IntPtr window, TrackSnapshot track)
    {
        PlayerControls found = null;
        MusicAccessibility.Walk(MusicAccessibility.Root(window), (region, role) =>
        {
            if (role != 16) return false;
            string name = region.get_accName(0);
            if (name != "Плеер" && name != "Player" && name != "Pleyer") return false;
            found = PlayerControls.FromRegion(region, track);
            return found != null;
        });
        return found;
    }

    private static bool IsLike(string name)
    {
        return name == "Нравится" || name == "Like" || name == "Ұнайды" || name == "Yoqadi";
    }

    private static string Artist(string label)
    {
        foreach (var prefix in ArtistPrefixes)
            if (label != null && label.StartsWith(prefix, StringComparison.Ordinal)) return label.Substring(prefix.Length);
        return null;
    }

    private static readonly string[] ArtistPrefixes = { "Артист ", "Artist ", "Әртіс " };

    private static bool MatchesTitle(IAccessible link, string label, string title)
    {
        if (string.IsNullOrWhiteSpace(title)) return false;
        string caption;
        if (label.StartsWith("Трек ", StringComparison.Ordinal)) caption = label.Substring(5);
        else if (label.StartsWith("Track ", StringComparison.Ordinal)) caption = label.Substring(6);
        else if (label.EndsWith(" treki", StringComparison.Ordinal)) caption = label.Substring(0, label.Length - 6);
        else return false;

        title = title.Trim();
        caption = caption.Trim();
        if (string.Equals(caption, title, StringComparison.OrdinalIgnoreCase)) return true;
        if (!caption.StartsWith(title + " ", StringComparison.OrdinalIgnoreCase)) return false;

        // The footer can append version or featured-artist credits to the link's
        // accessible name. Its visible text node still contains the SMTC title.
        bool matches = false;
        MusicAccessibility.Walk(link, (node, role) =>
        {
            matches = role == 41 && string.Equals((node.get_accName(0) ?? "").Trim(), title,
                StringComparison.OrdinalIgnoreCase);
            return matches;
        });
        return matches;
    }

    private sealed class PlayerControls
    {
        public IAccessible Region;
        public IAccessible Button;
        private int buttonCount;
        private bool hasTransport;
        private readonly List<IAccessible> links = new List<IAccessible>();
        public bool NeedsSessionCheck { get { return links.Count == 0; } }

        public static PlayerControls FromRegion(IAccessible region, TrackSnapshot track)
        {
            var controls = new PlayerControls { Region = region };
            MusicAccessibility.Walk(region, controls.Collect);
            return controls.Matches(track) ? controls : null;
        }

        private bool Collect(IAccessible element, int role)
        {
            if (role == 30) links.Add(element);
            if (role != 43) return false;
            var name = element.get_accName(0);
            if (name == "Следующая песня" || name == "Предыдущая песня" || name == "Next track" ||
                name == "Previous track" || name == "Next song" || name == "Previous song" ||
                name == "Пауза" || name == "Pause" || name == "Play" || name == "Воспроизвести") hasTransport = true;
            if (IsLike(name))
            {
                buttonCount++;
                Button = element;
            }
            return false;
        }

        public bool Matches(TrackSnapshot track)
        {
            if (buttonCount != 1 || !IsLike(Button.get_accName(0))) return false;
            // When Chromium paints only the transport buttons, its player landmark
            // still targets the current track. Verify that track against SMTC.
            if (NeedsSessionCheck) return hasTransport;
            var artists = new List<string>();
            int titles = 0;
            foreach (var link in links)
            {
                string name = (link.get_accName(0) ?? "").Trim();
                if (MatchesTitle(link, name, track.Title)) titles++;
                string artist = Artist(name);
                if (artist != null) artists.Add(artist);
            }
            if (titles != 1 || artists.Count == 0 || string.IsNullOrWhiteSpace(track.Artist)) return false;
            // The accessible tree can enumerate links in reverse display order.
            return string.Equals(string.Join(", ", artists), track.Artist, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(string.Join(", ", Enumerable.Reverse(artists)), track.Artist, StringComparison.OrdinalIgnoreCase);
        }

        public bool? State()
        {
            var raw = Button.get_accState(0);
            if (raw == null) return null;
            int flags = Convert.ToInt32(raw);
            if ((flags & (1 | 32 | 32768)) != 0) return null; // unavailable, mixed or invisible.
            return (flags & (8 | 16)) != 0; // Chromium maps aria-pressed to STATE_SYSTEM_PRESSED or CHECKED.
        }
    }
}
