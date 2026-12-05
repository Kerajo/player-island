using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using Windows.Foundation;
using Windows.Media.Control;
using Windows.Storage.Streams;

internal static class MusicApp
{
    private const string AppId = "ru.yandex.desktop.music";

    public static bool IsMusic(string identity)
    {
        return string.Equals(identity, AppId, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(identity, "YandexMusic", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(identity, "Yandex Music", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(identity, "Яндекс Музыка", StringComparison.OrdinalIgnoreCase);
    }

    public static void Open()
    {
        if (MusicWindows.TryShow()) return;
        Launch();
    }

    internal static void Launch()
    {
        var shortcut = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Яндекс Музыка.lnk");
        if (File.Exists(shortcut)) Process.Start(shortcut);
        else Process.Start("explorer.exe", @"shell:AppsFolder\" + AppId);
    }
}

internal sealed class MusicSession : IDisposable
{
    public event Action Changed;
    // Events invalidate the cache immediately. The periodic check also catches providers
    // that omit notifications when the source window is hidden or the device resumes.
    private const int RecheckMilliseconds = 12000;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly CoverArt artwork = new CoverArt();
    private GlobalSystemMediaTransportControlsSessionManager manager;
    private GlobalSystemMediaTransportControlsSession session;
    private int sessionsChanged = 1, metadataChanged = 1;
    private long recheckSessionsAt, recheckMetadataAt;
    private bool hasMetadata, disposed;
    private int trackNumber;
    private BitmapSource cover;
    private string title;
    private string artist;
    private string album;

    public async Task<TrackSnapshot> ReadAsync()
    {
        if (disposed) return null;
        try
        {
            return await ReadCurrentAsync();
        }
        catch
        {
            // An invalidated broker or source cannot serve subsequent reads.
            // Reacquire both on the next poll without retaining their subscriptions.
            Disconnect();
            throw;
        }
    }

    private async Task<TrackSnapshot> ReadCurrentAsync()
    {
        if (manager == null)
        {
            var connected = await Complete(GlobalSystemMediaTransportControlsSessionManager.RequestAsync());
            if (disposed) return null;
            manager = connected;
            manager.SessionsChanged += OnSessionsChanged;
        }
        if (Interlocked.Exchange(ref sessionsChanged, 0) != 0 || clock.ElapsedMilliseconds >= recheckSessionsAt)
        {
            var next = manager.GetSessions().FirstOrDefault(item => MusicApp.IsMusic(item.SourceAppUserModelId));
            SetSession(next);
            recheckSessionsAt = clock.ElapsedMilliseconds + (next == null ? 750 : RecheckMilliseconds);
        }
        var target = session;
        if (target == null) return null;

        bool updated = Interlocked.Exchange(ref metadataChanged, 0) != 0;
        if (updated || clock.ElapsedMilliseconds >= recheckMetadataAt)
            await RefreshMetadataAsync(target, updated);
        if (disposed || !ReferenceEquals(target, session) || !hasMetadata) return null;

        var playback = session.GetPlaybackInfo();
        var timeline = session.GetTimelineProperties();
        var controls = playback.Controls;
        var playing = playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
        double rate = playback.PlaybackRate ?? 1;
        if (double.IsNaN(rate) || double.IsInfinity(rate) || rate < 0) rate = 1;
        var duration = timeline.EndTime - timeline.StartTime;
        var position = timeline.Position - timeline.StartTime;
        if (playing && duration > TimeSpan.Zero && timeline.LastUpdatedTime > DateTimeOffset.MinValue)
        {
            var elapsed = DateTimeOffset.UtcNow - timeline.LastUpdatedTime;
            if (elapsed > TimeSpan.Zero)
                position += TimeSpan.FromSeconds(elapsed.TotalSeconds * rate);
        }

        TimeSpan minimum, maximum;
        bool hasSeekRange = GetSeekRange(timeline, out minimum, out maximum);
        return new TrackSnapshot
        {
            SourceSession = session,
            Title = title,
            Artist = artist,
            Album = album,
            TrackNumber = trackNumber,
            Cover = artwork.Current ?? cover,
            Playing = playing,
            PlaybackRate = rate,
            CanToggle = controls.IsPlayPauseToggleEnabled || (playing ? controls.IsPauseEnabled : controls.IsPlayEnabled),
            CanGoBack = controls.IsPreviousEnabled,
            CanGoForward = controls.IsNextEnabled,
            CanSeek = hasMetadata && controls.IsPlaybackPositionEnabled && hasSeekRange,
            SeekMinimum = minimum,
            SeekMaximum = maximum,
            Duration = duration,
            Position = TimeSpan.FromSeconds(Math.Max(0, Math.Min(position.TotalSeconds, duration.TotalSeconds)))
        };
    }

    private async Task RefreshMetadataAsync(GlobalSystemMediaTransportControlsSession target, bool updated)
    {
        var properties = await Complete(target.TryGetMediaPropertiesAsync());
        if (!ReferenceEquals(target, session)) return;
        var image = cover;
        bool hasTrack = properties != null && !string.IsNullOrWhiteSpace(properties.Title);
        if (!hasTrack) image = null;
        else if (updated || image == null || title != properties.Title || artist != properties.Artist ||
                 album != properties.AlbumTitle || trackNumber != properties.TrackNumber)
            image = await ReadCoverAsync(properties);
        if (!ReferenceEquals(target, session)) return;

        hasMetadata = hasTrack;
        title = hasMetadata ? properties.Title : null;
        artist = hasMetadata ? properties.Artist : null;
        album = hasMetadata ? properties.AlbumTitle : null;
        trackNumber = hasMetadata ? properties.TrackNumber : 0;
        if (!ReferenceEquals(cover, image))
            artwork.Select(title, artist, album, image);
        cover = image;
        int retryDelay = cover == null ? 1500 : RecheckMilliseconds;
        recheckMetadataAt = clock.ElapsedMilliseconds + (hasMetadata ? retryDelay : 250);
    }

    private void OnSessionsChanged(GlobalSystemMediaTransportControlsSessionManager sender, SessionsChangedEventArgs args)
    {
        if (!ReferenceEquals(sender, manager)) return;
        Interlocked.Exchange(ref sessionsChanged, 1);
        NotifyChanged();
    }

    private void OnMediaPropertiesChanged(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args)
    {
        if (!ReferenceEquals(sender, session)) return;
        Interlocked.Exchange(ref metadataChanged, 1);
        NotifyChanged();
    }

    private void OnPlaybackInfoChanged(GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args)
    {
        if (ReferenceEquals(sender, session)) NotifyChanged();
    }

    private void OnTimelineChanged(GlobalSystemMediaTransportControlsSession sender, TimelinePropertiesChangedEventArgs args)
    {
        if (ReferenceEquals(sender, session)) NotifyChanged();
    }

    private void NotifyChanged()
    {
        var handler = Changed;
        if (handler != null) handler();
    }

    private void SetSession(GlobalSystemMediaTransportControlsSession next)
    {
        if (ReferenceEquals(session, next)) return;
        var previous = session;
        session = next;
        if (previous != null)
        {
            try { previous.MediaPropertiesChanged -= OnMediaPropertiesChanged; }
            catch (Exception error) { Trace.WriteLine(error); }
            try { previous.PlaybackInfoChanged -= OnPlaybackInfoChanged; }
            catch (Exception error) { Trace.WriteLine(error); }
            try { previous.TimelinePropertiesChanged -= OnTimelineChanged; }
            catch (Exception error) { Trace.WriteLine(error); }
        }
        title = artist = album = null;
        trackNumber = 0;
        hasMetadata = false;
        artwork.Clear();
        cover = null;
        if (next != null)
        {
            next.MediaPropertiesChanged += OnMediaPropertiesChanged;
            next.PlaybackInfoChanged += OnPlaybackInfoChanged;
            next.TimelinePropertiesChanged += OnTimelineChanged;
        }
        Interlocked.Exchange(ref metadataChanged, 1);
    }

    private void Disconnect()
    {
        var previous = manager;
        manager = null;
        SetSession(null);
        if (previous != null)
        {
            try { previous.SessionsChanged -= OnSessionsChanged; }
            catch (Exception error) { Trace.WriteLine(error); }
        }
        Interlocked.Exchange(ref sessionsChanged, 1);
    }

    public void Dispose()
    {
        disposed = true;
        Disconnect();
    }

    public async Task<bool> SeekAsync(TrackSnapshot expectedTrack, TimeSpan position)
    {
        var target = session;
        if (target == null || expectedTrack == null || !expectedTrack.CanSeek ||
            !ReferenceEquals(target, expectedTrack.SourceSession)) return false;
        try
        {
            // A drag can outlive the track. Recheck the source immediately before sending the seek.
            var properties = await Complete(target.TryGetMediaPropertiesAsync());
            if (properties == null || !ReferenceEquals(target, session) ||
                properties.Title != expectedTrack.Title || properties.Artist != expectedTrack.Artist ||
                properties.AlbumTitle != expectedTrack.Album || properties.TrackNumber != expectedTrack.TrackNumber)
                return false;
            var timeline = target.GetTimelineProperties();
            TimeSpan minimum, maximum;
            if (timeline.EndTime - timeline.StartTime != expectedTrack.Duration ||
                !target.GetPlaybackInfo().Controls.IsPlaybackPositionEnabled ||
                !GetSeekRange(timeline, out minimum, out maximum)) return false;
            long relativeTicks = Math.Max(minimum.Ticks, Math.Min(maximum.Ticks, position.Ticks));
            return await Complete(target.TryChangePlaybackPositionAsync(timeline.StartTime.Ticks + relativeTicks));
        }
        catch (COMException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    private static bool GetSeekRange(GlobalSystemMediaTransportControlsSessionTimelineProperties timeline,
        out TimeSpan minimum, out TimeSpan maximum)
    {
        long start = timeline.StartTime.Ticks;
        minimum = TimeSpan.FromTicks(Math.Max(start, timeline.MinSeekTime.Ticks) - start);
        maximum = TimeSpan.FromTicks(Math.Max(start, Math.Min(timeline.EndTime.Ticks, timeline.MaxSeekTime.Ticks)) - start);
        return maximum > minimum;
    }

    public async Task<bool> SetPlayingAsync(TrackSnapshot expected, bool playing)
    {
        var target = session;
        if (expected == null || target == null || !ReferenceEquals(expected.SourceSession, target)) return false;
        var info = target.GetPlaybackInfo();
        var controls = info.Controls;
        if (playing && controls.IsPlayEnabled) return await Complete(target.TryPlayAsync());
        if (!playing && controls.IsPauseEnabled) return await Complete(target.TryPauseAsync());
        if (controls.IsPlayPauseToggleEnabled) return await Complete(target.TryTogglePlayPauseAsync());
        return playing == (info.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing);
    }

    public async Task CommandAsync(PlaybackCommand command)
    {
        var target = session;
        if (target == null) return;
        switch (command)
        {
            case PlaybackCommand.Previous:
                await Complete(target.TrySkipPreviousAsync());
                break;
            case PlaybackCommand.Next:
                await Complete(target.TrySkipNextAsync());
                break;
        }
    }

    internal static Task<T> Complete<T>(IAsyncOperation<T> operation)
    {
        // Use the system's split WinMD files without requiring a Windows SDK at build time.
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        operation.Completed = (result, status) =>
        {
            try
            {
                if (status == AsyncStatus.Canceled) completion.TrySetCanceled();
                else completion.TrySetResult(result.GetResults());
            }
            catch (Exception error) { completion.TrySetException(error); }
        };
        return completion.Task;
    }

    private static async Task<BitmapSource> ReadCoverAsync(GlobalSystemMediaTransportControlsSessionMediaProperties properties)
    {
        if (properties.Thumbnail == null) return null;
        try
        {
            using (var input = await Complete(properties.Thumbnail.OpenReadAsync()))
            using (var reader = new DataReader(input.GetInputStreamAt(0)))
            {
                if (input.Size == 0 || input.Size > 16 * 1024 * 1024) return null;
                var size = await Complete<uint>(reader.LoadAsync((uint)input.Size));
                var bytes = new byte[size];
                reader.ReadBytes(bytes);
                return CoverArt.Decode(bytes);
            }
        }
        catch (Exception error)
        {
            Trace.WriteLine(error);
            return null;
        }
    }
}

internal enum PlaybackCommand { Previous, Next }

internal sealed class TrackSnapshot
{
    internal GlobalSystemMediaTransportControlsSession SourceSession;
    internal string Album;
    internal int TrackNumber;
    public string Title, Artist;
    public BitmapSource Cover;
    public bool Playing, CanToggle, CanGoBack, CanGoForward, CanSeek;
    public double PlaybackRate = 1;
    public TimeSpan Duration, Position, SeekMinimum, SeekMaximum;

    internal bool IsCurrent()
    {
        if (SourceSession == null) return false;
        var pending = MusicSession.Complete(SourceSession.TryGetMediaPropertiesAsync());
        if (!((IAsyncResult)pending).AsyncWaitHandle.WaitOne(500)) return false;
        var info = pending.GetAwaiter().GetResult();
        return info != null && info.Title == Title && info.Artist == Artist &&
            info.AlbumTitle == Album && info.TrackNumber == TrackNumber;
    }

    public bool IsSameTrack(TrackSnapshot other)
    {
        return other != null && ReferenceEquals(SourceSession, other.SourceSession) &&
            Title == other.Title && Artist == other.Artist && Album == other.Album &&
            TrackNumber == other.TrackNumber && Duration == other.Duration;
    }
}
