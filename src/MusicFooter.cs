using System;
using System.Collections.Generic;
using Accessibility;

internal sealed class MusicFooter
{
    public static MusicFooter Find(IntPtr window, TrackSnapshot track)
    {
        MusicFooter found = null;
        MusicAccessibility.Walk(MusicAccessibility.Root(window), (region, role) =>
        {
            if (role != 16) return false;
            string name = region.get_accName(0);
            if (name != "Плеер" && name != "Player" && name != "Pleyer") return false;
            found = MusicFooter.FromRegion(region, track);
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

    public IAccessible Region;
    public IAccessible Button;
    private int buttonCount;
    private bool hasTransport;
    private readonly List<IAccessible> links = new List<IAccessible>();
    private readonly List<IAccessible> artistLinks = new List<IAccessible>();
    private readonly List<string> artistNames = new List<string>();
    public IAccessible ReleaseLink { get; private set; }
    public bool NeedsSessionCheck { get { return links.Count == 0; } }

    public static MusicFooter FromRegion(IAccessible region, TrackSnapshot track)
    {
        var controls = new MusicFooter { Region = region };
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

    private bool Matches(TrackSnapshot track)
    {
        if (buttonCount != 1 || !IsLike(Button.get_accName(0))) return false;
        // When Chromium paints only the transport buttons, its player landmark
        // still targets the current track. Verify that track against SMTC.
        if (NeedsSessionCheck) return hasTransport;
        int titles = 0;
        foreach (var link in links)
        {
            string name = (link.get_accName(0) ?? "").Trim();
            if (MatchesTitle(link, name, track.Title))
            {
                titles++;
                ReleaseLink = link;
            }
            string artist = Artist(name);
            if (artist != null)
            {
                artistNames.Add(artist);
                artistLinks.Add(link);
            }
        }
        if (titles != 1 || artistNames.Count == 0 || string.IsNullOrWhiteSpace(track.Artist)) return false;
        if (string.Equals(string.Join(", ", artistNames), track.Artist, StringComparison.OrdinalIgnoreCase)) return true;
        // The accessible tree can enumerate links in reverse display order.
        artistNames.Reverse();
        artistLinks.Reverse();
        return string.Equals(string.Join(", ", artistNames), track.Artist, StringComparison.OrdinalIgnoreCase);
    }

    public IAccessible ArtistLink(int offset)
    {
        // Map the displayed character to the original link, including names containing commas.
        for (int i = 0; i < artistNames.Count; i++)
        {
            if (offset < artistNames[i].Length) return artistLinks[i];
            offset -= artistNames[i].Length + 2;
        }
        return null;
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
