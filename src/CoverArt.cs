using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Media;
using System.Windows.Media.Imaging;

// The system thumbnail is available immediately. The public catalog can supply a
// larger copy of the same artwork without signing in to the desktop app.
internal sealed class CoverArt
{
    private readonly Dictionary<string, BitmapSource> cache = new Dictionary<string, BitmapSource>();
    private readonly Queue<string> cacheOrder = new Queue<string>();
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private CancellationTokenSource cancellation;
    private Task<BitmapSource> download;
    private BitmapSource resolved;
    private string key, title, artist, album;
    private byte[] referencePixels;
    private long retryAt;

    public void Clear()
    {
        if (cancellation != null)
        {
            cancellation.Cancel();
            cancellation.Dispose();
            cancellation = null;
        }
        download = null;
        resolved = null;
        key = null;
        retryAt = 0;
    }

    public void Select(string trackTitle, string trackArtist, string albumTitle, BitmapSource thumbnail)
    {
        if (thumbnail == null || Math.Min(thumbnail.PixelWidth, thumbnail.PixelHeight) >= 600 ||
            string.IsNullOrWhiteSpace(trackTitle) || string.IsNullOrWhiteSpace(trackArtist))
        {
            Clear();
            return;
        }
        var pixels = Sample(thumbnail);
        string next = string.Join("\n", trackTitle, trackArtist, albumTitle, Convert.ToBase64String(pixels));
        if (key == next) return;
        Clear();
        key = next;
        title = trackTitle;
        artist = trackArtist;
        album = albumTitle;
        referencePixels = pixels;
        cache.TryGetValue(key, out resolved);
    }

    // Only the caller that polls the visible player touches these fields. A
    // completed task for an old track is detached when Select changes the key.
    public BitmapSource Current
    {
        get
        {
            if (key == null || resolved != null) return resolved;
            if (download != null && download.IsCompleted)
            {
                resolved = download.Status == TaskStatus.RanToCompletion ? download.Result : null;
                download = null;
                cancellation.Dispose();
                cancellation = null;
                if (resolved != null)
                {
                    if (cache.Count >= 8) cache.Remove(cacheOrder.Dequeue());
                    cache.Add(key, resolved);
                    cacheOrder.Enqueue(key);
                    return resolved;
                }
                retryAt = clock.ElapsedMilliseconds + 120000;
            }
            if (download == null && clock.ElapsedMilliseconds >= retryAt)
            {
                cancellation = new CancellationTokenSource();
                var token = cancellation.Token;
                string song = title, artists = artist, release = album;
                var reference = referencePixels;
                download = Task.Run(() => Find(song, artists, release, reference, token));
            }
            return null;
        }
    }

    private static BitmapSource Find(string title, string artist, string album, byte[] reference, CancellationToken token)
    {
        try
        {
            var tried = new HashSet<string>();
            foreach (var track in MatchingTracks(title, artist, album, token))
            {
                var release = track.MatchingRelease(album);
                string path = track.coverUri ?? (release == null ? null : release.coverUri);
                if (path == null || !path.EndsWith("/%%", StringComparison.Ordinal) || !tried.Add(path)) continue;
                Uri image;
                if (!Uri.TryCreate("https://" + path.Replace("/%%", "/600x600"), UriKind.Absolute, out image) ||
                    !image.IsDefaultPort || image.UserInfo.Length != 0 || image.Query.Length != 0 ||
                    image.Fragment.Length != 0 || image.Host != "avatars.yandex.net" ||
                    !image.AbsolutePath.StartsWith("/get-music-content/", StringComparison.Ordinal)) continue;
                var large = Decode(Fetch(image.AbsoluteUri, 4 * 1024 * 1024, token));
                if (Math.Min(large.PixelWidth, large.PixelHeight) >= 600 && MatchesPixels(reference, Sample(large)))
                    return large;
                if (tried.Count >= 2) break;
            }
        }
        catch (Exception error) { Trace.WriteLine(error.Message); }
        return null;
    }

    internal static IEnumerable<Track> MatchingTracks(string title, string artist, string album, CancellationToken token)
    {
        string query = title + " " + artist;
        if (query.Length > 600 || string.IsNullOrWhiteSpace(title)) yield break;
        var url = "https://api.music.yandex.net/search?type=track&page=0&nocorrect=false&text=" +
            Uri.EscapeDataString(query);
        var bytes = Fetch(url, 2 * 1024 * 1024, token);
        var response = new JavaScriptSerializer().Deserialize<SearchResponse>(Encoding.UTF8.GetString(bytes));
        var tracks = response == null || response.result == null ? null : response.result.tracks;
        if (tracks == null || tracks.results == null) yield break;
        foreach (var track in tracks.results)
        {
            if (track == null || !(Matches(track.title, title) ||
                Matches(track.title + " (" + track.version + ")", title)) || track.artists == null ||
                !Matches(string.Join(", ", track.artists.Where(a => a != null).Select(a => a.name)), artist)) continue;
            if (string.IsNullOrWhiteSpace(album) || track.MatchingRelease(album) != null) yield return track;
        }
    }

    private static bool Matches(string left, string right)
    {
        return string.Equals((left ?? "").Trim(), (right ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
    }

    private static byte[] Fetch(string url, int limit, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (ServicePointManager.SecurityProtocol != 0)
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        var request = (HttpWebRequest)WebRequest.Create(url);
        request.AllowAutoRedirect = false;
        request.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
        request.Timeout = request.ReadWriteTimeout = 5000;
        using (token.Register(request.Abort))
        using (var response = (HttpWebResponse)request.GetResponse())
        using (var input = response.GetResponseStream())
        using (var output = new MemoryStream())
        {
            if (response.StatusCode != HttpStatusCode.OK || response.ContentLength > limit)
                throw new InvalidDataException("Invalid artwork response.");
            var buffer = new byte[16384];
            int read;
            while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                token.ThrowIfCancellationRequested();
                if (output.Length + read > limit) throw new InvalidDataException("Artwork response is too large.");
                output.Write(buffer, 0, read);
            }
            return output.ToArray();
        }
    }

    internal static BitmapSource Decode(byte[] bytes)
    {
        using (var stream = new MemoryStream(bytes, false))
        {
            var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
            int width = frame.PixelWidth, height = frame.PixelHeight;
            stream.Position = 0;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            if (width >= height && width > 1024) image.DecodePixelWidth = 1024;
            else if (height > 1024) image.DecodePixelHeight = 1024;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
    }

    private static byte[] Sample(BitmapSource image)
    {
        const int side = 16;
        var scaled = new TransformedBitmap(image, new ScaleTransform((double)side / image.PixelWidth,
            (double)side / image.PixelHeight));
        var rgb = new FormatConvertedBitmap(scaled, PixelFormats.Bgr24, null, 0);
        var pixels = new byte[rgb.PixelWidth * rgb.PixelHeight * 3];
        rgb.CopyPixels(pixels, rgb.PixelWidth * 3, 0);
        return pixels;
    }

    private static bool MatchesPixels(byte[] left, byte[] right)
    {
        if (left.Length != right.Length || left.Length == 0) return false;
        int difference = 0;
        for (int i = 0; i < left.Length; i++) difference += Math.Abs(left[i] - right[i]);
        return difference <= 12 * left.Length;
    }

    private sealed class SearchResponse { public SearchResult result { get; set; } }
    private sealed class SearchResult { public Tracks tracks { get; set; } }
    private sealed class Tracks { public Track[] results { get; set; } }
    internal sealed class Track
    {
        public string id { get; set; }
        public string title { get; set; }
        public string version { get; set; }
        public string coverUri { get; set; }
        public Artist[] artists { get; set; }
        public Release[] albums { get; set; }

        public Release MatchingRelease(string album)
        {
            var releases = albums ?? new Release[0];
            return releases.FirstOrDefault(a => a != null && Matches(a.title, album));
        }
    }
    internal sealed class Artist { public long id { get; set; } public string name { get; set; } }
    internal sealed class Release { public long id { get; set; } public string title { get; set; } public string coverUri { get; set; } }
}
