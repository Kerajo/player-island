using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;

internal static class MusicNavigation
{
    public static void Open(TrackSnapshot track, int? artistOffset)
    {
        if (track == null || !track.IsCurrent()) return;
        MusicApp.Open();
        if (TryOpenFooterLink(track, artistOffset)) return;

        using (var timeout = new CancellationTokenSource(3000))
        {
            var routes = new HashSet<string>();
            string album = artistOffset.HasValue ? null : track.Album;
            foreach (var match in CoverArt.MatchingTracks(track.Title, track.Artist, album, timeout.Token))
            {
                if (artistOffset.HasValue)
                {
                    var route = ArtistRoute(match, artistOffset.Value);
                    if (route != null) routes.Add(route);
                }
                else
                {
                    foreach (var route in ReleaseRoutes(match, album)) routes.Add(route);
                }
                if (routes.Count > 1) return;
            }
            if (routes.Count == 1 && track.IsCurrent())
                foreach (var route in routes)
                    OpenRoute(route);
        }
    }

    private static bool TryOpenFooterLink(TrackSnapshot track, int? artistOffset)
    {
        lock (MusicWindows.ControlSync)
        {
            var wait = Stopwatch.StartNew();
            do
            {
                foreach (var window in MusicWindows.FindWindows())
                {
                    if (!MusicWindows.IsWindowVisible(window) || MusicWindows.IsIconic(window)) continue;
                    try
                    {
                        var footer = MusicFooter.Find(window, track);
                        if (footer == null) continue;
                        var link = artistOffset.HasValue ? footer.ArtistLink(artistOffset.Value) : footer.ReleaseLink;
                        if (link == null) return false;
                        var route = NativeRoute(link.get_accValue(0), artistOffset.HasValue);
                        if (route == null) return false;
                        if (track.IsCurrent()) OpenRoute(route);
                        return true;
                    }
                    catch (COMException) { }
                    catch (InvalidCastException) { }
                }
                Thread.Sleep(180);
            } while (wait.ElapsedMilliseconds < 1200);
        }
        return false;
    }

    internal static string NativeRoute(string address, bool artist)
    {
        Uri uri;
        if (!Uri.TryCreate(address, UriKind.Absolute, out uri) || uri.Scheme != "music-application" ||
            uri.Host != "desktop" || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0) return null;

        var ids = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var item in uri.Query.TrimStart('?').Split('&'))
        {
            var fields = item.Split('=');
            long id;
            if (fields.Length == 2 && long.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out id) && id > 0)
                ids[fields[0]] = id;
        }
        long artistId, album, track;
        if (artist && uri.AbsolutePath == "/artist" && ids.TryGetValue("artistId", out artistId))
            return "artist/" + artistId.ToString(CultureInfo.InvariantCulture);
        if (!artist && ids.TryGetValue("albumId", out album))
        {
            string albumRoute = "album/" + album.ToString(CultureInfo.InvariantCulture);
            if (uri.AbsolutePath == "/album") return albumRoute;
            if ((uri.AbsolutePath == "/track" || uri.AbsolutePath == "/album/track") &&
                ids.TryGetValue("trackId", out track)) return albumRoute;
        }
        return null;
    }

    private static void OpenRoute(string route)
    {
        Process.Start(new ProcessStartInfo("yandexmusic://" + route) { UseShellExecute = true });
    }

    private static string ArtistRoute(CoverArt.Track track, int offset)
    {
        foreach (var artist in track.artists)
        {
            if (artist == null) continue;
            int length = (artist.name ?? "").Length;
            if (offset < length && artist.id > 0) return "artist/" + artist.id.ToString(CultureInfo.InvariantCulture);
            offset -= length + 2;
        }
        return null;
    }

    private static IEnumerable<string> ReleaseRoutes(CoverArt.Track track, string album)
    {
        if (!string.IsNullOrWhiteSpace(album))
        {
            var release = track.MatchingRelease(album);
            if (release != null && release.id > 0)
                yield return "album/" + release.id.ToString(CultureInfo.InvariantCulture);
            yield break;
        }

        // Windows can omit the album title. Use the catalogue only when it identifies a single release.
        if (track.albums == null) yield break;
        foreach (var release in track.albums)
            if (release != null && release.id > 0)
                yield return "album/" + release.id.ToString(CultureInfo.InvariantCulture);
    }
}
