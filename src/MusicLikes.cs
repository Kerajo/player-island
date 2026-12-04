using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Accessibility;

internal static class MusicLikes
{
    private static readonly object Sync = new object();
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static TrackSnapshot lastSearch;
    private static long retryAt, refreshRegionAt;
    private static IAccessible playerRegion;

    public static bool? Read(TrackSnapshot track)
    {
        if (track == null || string.IsNullOrWhiteSpace(track.Title)) return null;
        lock (Sync)
        {
            try
            {
                var controls = GetControls(track, false);
                return controls == null || (controls.NeedsSessionCheck && !IsCurrent(track)) ? null : controls.State();
            }
            catch (COMException) { playerRegion = null; return null; }
            catch (InvalidOperationException) { playerRegion = null; return null; }
        }
    }

    public static bool? Set(TrackSnapshot track, bool liked)
    {
        if (track == null || track.SourceSession == null) return null;
        lock (Sync)
        {
            try
            {
                // Re-resolve the footer after a track change or a renderer restart.
                var controls = GetControls(track, true);
                if (controls == null) return null;
                var before = controls.State();
                if (!IsCurrent(track)) return null;
                if (!before.HasValue || before == liked) return before;
                controls.Button.accDoDefaultAction(0);
                // A toggle is not idempotent. Send one action and only read during acknowledgement.
                for (int i = 0; i < 8; i++)
                {
                    Thread.Sleep(i == 0 ? 30 : 100);
                    controls = GetControls(track, false);
                    if (controls != null && controls.State() == liked) return IsCurrent(track) ? (bool?)liked : null;
                }
                controls = GetControls(track, true);
                return controls == null || !IsCurrent(track) ? null : controls.State();
            }
            catch (COMException) { playerRegion = null; return null; }
            catch (InvalidOperationException) { playerRegion = null; return null; }
            finally { retryAt = 0; }
        }
    }

    private static PlayerControls GetControls(TrackSnapshot track, bool fresh)
    {
        long now = Clock.ElapsedMilliseconds;
        if (!fresh && track.IsSameTrack(lastSearch))
        {
            if (playerRegion == null && now < retryAt) return null;
            if (playerRegion != null && now < refreshRegionAt)
            {
                // Chromium can replace the heart node when its pressed state changes.
                // Keep only its player region and read the current children each time.
                var current = PlayerControls.FromRegion(playerRegion, track);
                if (current != null) return current;
            }
        }
        lastSearch = track;
        playerRegion = null;
        var controls = Locate(track);
        if (controls != null) playerRegion = controls.Region;
        refreshRegionAt = now + 3000;
        retryAt = controls == null ? now + 1500 : 0;
        return controls;
    }

    private static bool IsCurrent(TrackSnapshot track)
    {
        if (track.SourceSession == null) return false;
        var info = MusicSession.Complete(track.SourceSession.TryGetMediaPropertiesAsync()).GetAwaiter().GetResult();
        return info != null && info.Title == track.Title && info.Artist == track.Artist &&
            info.AlbumTitle == track.Album && info.TrackNumber == track.TrackNumber;
    }

    private static PlayerControls Locate(TrackSnapshot track)
    {
        foreach (var window in MusicWindows.FindWindows())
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
            if (found != null) return found;
        }
        return null;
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
        public readonly IAccessible Region;
        public IAccessible Button;
        private int buttonCount;
        private bool hasTransport;
        private readonly List<IAccessible> links = new List<IAccessible>();
        public bool NeedsSessionCheck { get { return links.Count == 0; } }

        private PlayerControls(IAccessible region) { Region = region; }

        public static PlayerControls FromRegion(IAccessible region, TrackSnapshot track)
        {
            var controls = new PlayerControls(region);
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
