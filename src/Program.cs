using System;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DrawingPoint = System.Drawing.Point;
using DrawingRect = System.Drawing.Rectangle;
using Screen = System.Windows.Forms.Screen;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        bool firstInstance;
        using (var instance = new Mutex(true, @"Local\YandexMusicMiniPlayer", out firstInstance))
        {
            if (!firstInstance) return;
            try
            {
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                using (var player = new Player())
                    app.Run();
            }
            catch (Exception error)
            {
                MessageBox.Show("Не удалось запустить мини-плеер.\n\n" + error.Message,
                    "Яндекс Музыка", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }
}

internal sealed class Player : IDisposable
{
    private const int MissingTrackGraceMilliseconds = 1500;
    private readonly Window window;
    private readonly TrayIcon tray;
    private readonly IntPtr windowHandle;
    private readonly DispatcherTimer hoverTimer;
    private readonly DispatcherTimer updateTimer;
    private readonly DispatcherTimer progressTimer;
    private readonly MusicSession session = new MusicSession();
    private readonly TrackLikeControl likeControl;
    private readonly Geometry play = Geometry.Parse("M 4,0 L 19,9.5 L 4,19 Z");
    private readonly Geometry pause = Geometry.Parse("M 2,0 H 7.5 V 19 H 2 Z M 12.5,0 H 18 V 19 H 12.5 Z");
    private readonly Brush placeholder;
    private readonly Border card;
    private readonly FrostedBackdrop backdrop;
    private Size designSize;
    private int design;
    private RevealAnimation? animation;
    private bool frostedGlass;
    private readonly ScaleTransform fitToScreen = new ScaleTransform();
    private readonly PlayerRevealMotion reveal;
    private bool closing;
    private readonly Button previous, playPause, next;
    private readonly Button openRelease;
    private bool openingLink;
    private readonly TextBlock title, artist, albumContext, elapsed, duration, volumeValue;
    private readonly Border artwork;
    private readonly FrameworkElement artworkPlaceholder;
    private readonly System.Windows.Shapes.Path playGlyph;
    private readonly Slider volume, seekBar;
    private readonly Stopwatch outside = new Stopwatch();
    private readonly Stopwatch missingTrack = new Stopwatch();
    private DrawingRect anchor, bounds;
    private DrawingPoint keyboardOpenPointer;
    private BitmapSource cover;
    private bool reading, readingVolume, writingVolume, updatingSlider, keyboardOpen, showingMenu;
    private int volumeRevision;
    private int? pendingVolume, lastConfirmedVolume;
    private readonly Button connectVolume;
    private readonly Button speaker;
    private readonly Border volumePanel;
    private readonly VolumePopupMotion volumePopup;
    private readonly Stopwatch outsideVolume = new Stopwatch();
    private bool volumeOpenedWithoutPointer;
    private bool connectingVolume;
    private int unavailableVolumeReads;
    private TrackSnapshot displayedTrack, dragTrack, pendingSeek, activeSeek;
    private TimeSpan pendingPosition;
    private TrackSnapshot acceptedSeek;
    private TimeSpan acceptedPosition;
    private readonly Stopwatch sinceSeek = new Stopwatch();
    private bool updatingSeek;
    private readonly PlaybackProgress progress = new PlaybackProgress();
    private readonly Stopwatch progressClock = Stopwatch.StartNew();
    private TrackSnapshot timelineTrack;
    private int mediaRevision;
    private int mediaChangeQueued;
    private bool refreshAfterRead;
    private TrackSnapshot playbackIntentTrack;
    private bool desiredPlaying, sendingPlayback;
    private readonly Stopwatch sincePlaybackAccepted = new Stopwatch();

    public Player()
    {
        using (var xaml = Assembly.GetExecutingAssembly().GetManifestResourceStream("Player.xaml"))
            window = (Window)XamlReader.Load(xaml);

        previous = Find<Button>("Previous");
        card = Find<Border>("Card");
        backdrop = new FrostedBackdrop(card);
        var playerSurface = Find<Grid>("PlayerSurface");
        design = PlayerPreferences.LoadDesign();
        animation = PlayerPreferences.LoadAnimation();
        frostedGlass = PlayerPreferences.LoadFrostedGlass();
        designSize = PlayerDesign.Apply(window, design);
        likeControl = new TrackLikeControl(Find<Button>("Like"), Find<System.Windows.Shapes.Path>("LikeGlyph"));
        playerSurface.LayoutTransform = fitToScreen;
        reveal = new PlayerRevealMotion(playerSurface, card, Find<Canvas>("LayoutSurface"),
            Find<System.Windows.Shapes.Path>("IslandShadow"), Find<Grid>("IslandShadowLayer"));
        playPause = Find<Button>("PlayPause");
        playPause.Foreground = backdrop.Palette;
        next = Find<Button>("Next");
        title = Find<TextBlock>("TrackTitle");
        artist = Find<TextBlock>("TrackArtist");
        openRelease = Find<Button>("OpenRelease");
        albumContext = Find<TextBlock>("AlbumContext");
        elapsed = Find<TextBlock>("Elapsed");
        duration = Find<TextBlock>("Duration");
        artwork = Find<Border>("Artwork");
        var openArtwork = Find<Button>("OpenArtwork");
        PlayerLinkMotion.AttachArtwork(openArtwork, artwork);
        PlayerLinkMotion.AttachTitle(openRelease, title);
        openArtwork.Click += (sender, args) => OpenMusic();
        openRelease.Click += (sender, args) => OpenTrackLink(null);
        placeholder = artwork.Background;
        artworkPlaceholder = Find<FrameworkElement>("ArtworkPlaceholder");
        seekBar = Find<Slider>("SeekBar");
        playGlyph = Find<System.Windows.Shapes.Path>("PlayGlyph");
        volume = Find<Slider>("Volume");
        volumeValue = Find<TextBlock>("VolumeValue");
        connectVolume = Find<Button>("ConnectVolume");
        speaker = Find<Button>("Speaker");
        volumePanel = Find<Border>("VolumeBar");
        volumePopup = new VolumePopupMotion(volumePanel);
        speaker.MouseEnter += (sender, args) =>
        {
            if (!IsVolumePopupOpen && !seekBar.IsMouseCaptured) SetVolumePopup(true);
        };
        speaker.Click += (sender, args) =>
        {
            bool keyboard = InputManager.Current.MostRecentInputDevice is KeyboardDevice;
            SetVolumePopup(!IsVolumePopupOpen, keyboard || !speaker.IsMouseOver);
        };
        volume.PreviewKeyDown += StepSlider;
        seekBar.PreviewKeyDown += StepSlider;
        SetVolumePopup(false, animate: false);
        connectVolume.Click += (sender, args) => ConnectVolume();

        previous.Click += async (sender, args) => await SendAsync(PlaybackCommand.Previous);
        playPause.Click += (sender, args) => TogglePlayback();
        next.Click += async (sender, args) => await SendAsync(PlaybackCommand.Next);
        volume.ValueChanged += (sender, args) =>
        {
            if (!updatingSlider) RequestVolume((int)Math.Round(args.NewValue));
        };
        volume.PreviewMouseLeftButtonDown += (sender, args) =>
        {
            if (!volume.CaptureMouse()) return;
            volume.Focus();
            SetVolumeFromPointer(args);
            args.Handled = true;
        };
        volume.PreviewMouseMove += (sender, args) =>
        {
            if (volume.IsMouseCaptured) SetVolumeFromPointer(args);
        };
        volume.PreviewMouseLeftButtonUp += (sender, args) =>
        {
            if (!volume.IsMouseCaptured) return;
            SetVolumeFromPointer(args);
            volume.ReleaseMouseCapture();
            args.Handled = true;
        };
        seekBar.PreviewMouseLeftButtonDown += StartScrubbing;
        seekBar.PreviewMouseMove += (sender, args) => { if (dragTrack != null) PreviewPosition(args); };
        seekBar.PreviewMouseLeftButtonUp += FinishScrubbing;
        seekBar.LostMouseCapture += (sender, args) =>
        {
            if (dragTrack == null) return;
            dragTrack = null;
            UpdateTimeline(displayedTrack);
        };
        seekBar.ValueChanged += OnSeekValueChanged;
        Find<Button>("OpenMusic").Click += (sender, args) => OpenMusic();
        window.PreviewMouseDown += (sender, args) =>
        {
            var target = args.OriginalSource as Visual;
            if (IsVolumePopupOpen && target != null &&
                !volumePanel.IsAncestorOf(target) && target != volumePanel &&
                !speaker.IsAncestorOf(target) && target != speaker)
                SetVolumePopup(false);
        };
        window.PreviewKeyDown += (sender, args) =>
        {
            if (args.Key != Key.Escape) return;
            if (IsVolumePopupOpen) { SetVolumePopup(false); speaker.Focus(); }
            else Hide();
            args.Handled = true;
        };
        window.Deactivated += (sender, args) =>
        {
            if (connectingVolume || likeControl.Changing) return;
            SetVolumePopup(false);
            if (keyboardOpen) Hide();
        };
        windowHandle = new WindowInteropHelper(window).EnsureHandle();

        hoverTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(45) };
        hoverTimer.Tick += (sender, args) => CheckPointer();
        updateTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(750) };
        updateTimer.Tick += (sender, args) => Refresh();
        progressTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(25) };
        progressTimer.Tick += (sender, args) => DrawTimelineProgress();
        tray = new TrayIcon();
        tray.Hover += point => { if ((!window.IsVisible || closing) && !showingMenu) Show(point, false); };
        tray.Open += Show;
        tray.Menu += Menu;
    }

    private T Find<T>(string name) where T : FrameworkElement { return (T)window.FindName(name); }

    private bool IsIsland { get { return design == PlayerDesign.IslandIndex; } }
    private RevealAnimation SelectedAnimation
    {
        get { return animation ?? (IsIsland ? RevealAnimation.Capsule : RevealAnimation.Standard); }
    }
    private bool IsVolumePopupOpen { get { return IsIsland && volumePopup.IsOpen; } }

    private void SetVolumePopup(bool open, bool focus = false, bool animate = true)
    {
        outsideVolume.Reset();
        volumeOpenedWithoutPointer = open && focus;
        if (!IsIsland)
        {
            if (!animate) volumePopup.ResetInline();
            return;
        }
        if (!open && animate && window.IsActive && volumePanel.IsKeyboardFocusWithin) speaker.Focus();
        volumePopup.SetOpen(open, animate && window.IsVisible);
        string label = open ? "Закрыть громкость" : "Открыть громкость";
        AutomationProperties.SetName(speaker, label);
        if (open)
        {
            RefreshVolume();
            if (focus)
            {
                if (volume.IsEnabled) volume.Focus();
                else if (connectVolume.IsVisible) connectVolume.Focus();
            }
        }
    }

    private void Show(DrawingPoint point, bool activate)
    {
        if (!window.IsVisible)
        {
            var location = tray.Location();
            if (location.HasValue && (activate || DrawingRect.Inflate(location.Value, 5, 5).Contains(point)))
                anchor = location.Value;
            else
                anchor = new DrawingRect(point.X - 7, point.Y - 7, 14, 14);

            PlaceWindow();
            backdrop.Prepare(bounds, IsIsland && frostedGlass);
            double cardX = Math.Max(0, Math.Min(1, (anchor.Left + anchor.Width * 0.5 - bounds.Left) / bounds.Width));
            reveal.Prepare(SelectedAnimation, designSize, cardX, anchor.Top >= bounds.Bottom);
            window.Show();
            PlaceWindow();
            AnimateVisibility(true);
            outside.Reset();
            hoverTimer.Start();
            updateTimer.Start();
            session.Changed += OnSessionChanged;
            Refresh();
        }
        else if (closing)
        {
            outside.Reset();
            AnimateVisibility(true);
        }
        if (activate)
        {
            keyboardOpenPointer = System.Windows.Forms.Cursor.Position;
            keyboardOpen = true;
            window.Activate();
            if (playPause.IsEnabled) playPause.Focus();
            else Find<Button>("OpenMusic").Focus();
        }
    }

    private void PlaceWindow()
    {
        var area = Screen.FromRectangle(anchor).WorkingArea;
        var cursor = new NativePoint { X = anchor.Left + anchor.Width / 2, Y = anchor.Top + anchor.Height / 2 };
        uint dpi, dpiY;
        var monitor = MonitorFromPoint(cursor, 2);
        if (GetDpiForMonitor(monitor, 0, out dpi, out dpiY) != 0) dpi = 96;
        var scale = dpi / 96.0;
        var shadow = IsIsland ? PlayerDesign.ShadowMargin : new Thickness(0);
        var horizontalGap = (int)Math.Round(Math.Max(7, shadow.Left) * scale);
        var verticalGap = (int)Math.Round((IsIsland ? 14 : 7) * scale);
        var preferredScale = IsIsland ? 1.05 : 1.0;
        var fit = Math.Min(preferredScale, Math.Min((area.Width - 2 * horizontalGap) / (designSize.Width * scale),
            (area.Height - 2 * verticalGap) / (designSize.Height * scale)));
        fitToScreen.ScaleX = fitToScreen.ScaleY = fit;
        window.Width = (designSize.Width + shadow.Left + shadow.Right) * fit;
        window.Height = (designSize.Height + shadow.Top + shadow.Bottom) * fit;
        var width = (int)Math.Round(designSize.Width * fit * scale);
        var height = (int)Math.Round(designSize.Height * fit * scale);
        var x = cursor.X - width / 2;
        var y = Math.Min(anchor.Top, area.Bottom) - height - verticalGap;
        if (cursor.X < area.Left) x = area.Left + horizontalGap;
        if (cursor.X >= area.Right) x = area.Right - width - horizontalGap;
        if (y < area.Top + verticalGap) y = Math.Max(anchor.Bottom + verticalGap, area.Top + verticalGap);
        x = Math.Max(area.Left + horizontalGap, Math.Min(x, area.Right - width - horizontalGap));
        y = Math.Max(area.Top + verticalGap, Math.Min(y, area.Bottom - height - verticalGap));
        bounds = new DrawingRect(x, y, width, height);
        // Anchor and hover against the visible card; only the HWND includes the shadow.
        SetWindowPos(windowHandle, IntPtr.Zero, x - (int)Math.Round(shadow.Left * fit * scale),
            y - (int)Math.Round(shadow.Top * fit * scale), (int)Math.Round(window.Width * scale),
            (int)Math.Round(window.Height * scale), 0x0014);
    }

    private void CheckPointer()
    {
        if (IsVolumePopupOpen && !volumeOpenedWithoutPointer)
            CheckVolumeHover(Mouse.GetPosition(volumePanel));
        var cursor = System.Windows.Forms.Cursor.Position;
        if (keyboardOpen)
        {
            // Keep keyboard navigation available until the user takes over with the mouse.
            if (cursor == keyboardOpenPointer) return;
            keyboardOpen = false;
        }
        var bridgeTop = bounds.Bottom <= anchor.Top ? bounds.Bottom : anchor.Top;
        var bridgeBottom = bounds.Top >= anchor.Bottom ? bounds.Top : anchor.Bottom;
        var bridge = DrawingRect.FromLTRB(Math.Min(anchor.Left - 16, bounds.Right - 12), bridgeTop,
            Math.Max(anchor.Right + 16, bounds.Left + 12), bridgeBottom);
        if (bounds.Contains(cursor) || bridge.Contains(cursor) || volume.IsMouseCaptureWithin || seekBar.IsMouseCaptured)
        {
            outside.Reset();
            if (closing) AnimateVisibility(true);
            return;
        }
        if (!outside.IsRunning) outside.Start();
        else if (!closing && outside.ElapsedMilliseconds >= 240) AnimateVisibility(false);
    }

    private void CheckVolumeHover(Point pointer)
    {
        // Keep the six-pixel crossing between the speaker and its slider usable even at a slow pointer speed.
        var speakerTop = speaker.TranslatePoint(new Point(), volumePanel).Y;
        bool inGap = pointer.X >= 0 && pointer.X < volumePanel.ActualWidth &&
            pointer.Y >= volumePanel.ActualHeight && pointer.Y < speakerTop;
        if (speaker.IsMouseOver || volumePanel.IsMouseOver || volume.IsMouseCaptureWithin || connectingVolume || inGap)
            outsideVolume.Reset();
        else if (!outsideVolume.IsRunning)
            outsideVolume.Start();
        else if (outsideVolume.ElapsedMilliseconds >= 240)
            SetVolumePopup(false);
    }

    private void AnimateVisibility(bool opening)
    {
        closing = !opening;
        reveal.SetOpen(opening, Hide);
    }

    private void Hide()
    {
        session.Changed -= OnSessionChanged;
        reveal.Cancel();
        closing = false;
        keyboardOpen = false;
        if (seekBar.IsMouseCaptured) seekBar.ReleaseMouseCapture();
        if (volume.IsMouseCaptured) volume.ReleaseMouseCapture();
        SetVolumePopup(false, animate: false);
        window.Hide();
        backdrop.Clear();
        hoverTimer.Stop();
        updateTimer.Stop();
        progressTimer.Stop();
        timelineTrack = null;
        outside.Reset();
    }

    private void Menu(DrawingPoint point)
    {
        showingMenu = true;
        Hide();
        var choice = tray.ShowMenu(point, design, SelectedAnimation, frostedGlass);
        showingMenu = false;
        int selected = (int)choice - TrayIcon.FirstDesignCommand;
        if (selected >= 0 && selected < PlayerDesign.Names.Length)
        {
            designSize = PlayerDesign.Apply(window, selected);
            design = selected;
            UpdateArtistLinks(displayedTrack);
            SetVolumePopup(false, animate: false);
            CoverPalette.Apply(backdrop.Palette, artwork, cover, IsIsland, false);
            PlayerPreferences.SaveDesign(design);
            Show(point, true);
            return;
        }
        int animationIndex = (int)choice - TrayIcon.FirstAnimationCommand;
        if (animationIndex >= 0 && animationIndex < PlayerRevealMotion.Names.Length)
        {
            animation = (RevealAnimation)animationIndex;
            PlayerPreferences.SaveAnimation(animation.Value);
            Show(point, true);
            return;
        }
        if (choice == TrayIcon.ToggleFrostedGlassCommand)
        {
            frostedGlass = !frostedGlass;
            PlayerPreferences.SaveFrostedGlass(frostedGlass);
            Show(point, true);
            return;
        }
        if (choice == 1) Show(point, true);
        if (choice == 2) Application.Current.Shutdown();
    }

    private void OpenMusic()
    {
        Hide();
        try { MusicApp.Open(); }
        catch (Exception error) { Trace.WriteLine(error); }
    }

    private async void OpenTrackLink(int? artistOffset)
    {
        var track = displayedTrack;
        if (track == null || openingLink) return;
        openingLink = true;
        Hide();
        try { await Task.Run(() => MusicNavigation.Open(track, artistOffset)); }
        catch (Exception error) { Trace.WriteLine(error); }
        finally { openingLink = false; }
    }

    private void UpdateArtistLinks(TrackSnapshot track)
    {
        PlayerLinkMotion.SetArtists(artist, track == null ? "Здесь появится текущий трек" : TextOr(track.Artist, ""),
            track != null, offset => OpenTrackLink(offset));
    }

    private void Refresh()
    {
        if (!window.IsVisible) return;
        RefreshMedia();
        RefreshVolume();
    }

    private async void RefreshMedia()
    {
        if (reading) return;
        reading = true;
        int revision = mediaRevision;
        try
        {
            var snapshot = await session.ReadAsync();
            if (revision == mediaRevision && !refreshAfterRead) ApplyTrack(snapshot);
        }
        catch (Exception error)
        {
            Trace.WriteLine(error);
            if (revision == mediaRevision && !refreshAfterRead) ApplyTrack(null);
        }
        finally
        {
            reading = false;
            if (refreshAfterRead)
            {
                refreshAfterRead = false;
                if (window.IsVisible) RefreshMedia();
            }
        }
    }

    private void OnSessionChanged()
    {
        // A track change can publish playback and metadata events together from WinRT workers.
        if (Interlocked.Exchange(ref mediaChangeQueued, 1) != 0) return;
        window.Dispatcher.BeginInvoke(new Action(() =>
        {
            Interlocked.Exchange(ref mediaChangeQueued, 0);
            if (!window.IsVisible) return;
            if (reading) refreshAfterRead = true;
            else RefreshMedia();
        }));
    }

    private void ApplyTrack(TrackSnapshot track)
    {
        // A skip can briefly unpublish the current track or its entire Windows media session.
        if (track == null && displayedTrack != null)
        {
            if (!missingTrack.IsRunning) missingTrack.Start();
            if (missingTrack.ElapsedMilliseconds < MissingTrackGraceMilliseconds) return;
        }
        missingTrack.Reset();

        if (track == null ? displayedTrack != null : !track.IsSameTrack(displayedTrack))
        {
            var album = track == null ? null : track.Album;
            albumContext.Text = string.IsNullOrWhiteSpace(album) ? "Яндекс Музыка" : "Альбом «" + album.Trim() + "»";
            title.Text = track == null ? "Включите музыку" : TextOr(track.Title, "Яндекс Музыка");
            openRelease.IsEnabled = track != null && !string.IsNullOrWhiteSpace(track.Title);
            UpdateArtistLinks(track);
        }

        var image = track == null ? null : track.Cover;
        // Track metadata may be ready before its thumbnail. Retain the displayed
        // artwork and palette until a replacement arrives or playback is cleared.
        if ((track == null || image != null) && !ReferenceEquals(cover, image))
        {
            cover = image;
            artwork.Background = cover == null ? placeholder : new ImageBrush(cover) { Stretch = Stretch.UniformToFill };
            artworkPlaceholder.Visibility = cover == null ? Visibility.Visible : Visibility.Collapsed;
            CoverPalette.Apply(backdrop.Palette, artwork, cover, IsIsland, window.IsVisible);
        }

        if (playbackIntentTrack != null && (!playbackIntentTrack.IsSameTrack(track) ||
            (!sendingPlayback && (track.Playing == desiredPlaying || sincePlaybackAccepted.ElapsedMilliseconds >= 2000))))
            playbackIntentTrack = null;
        ShowPlaybackState(!IsIsland && playbackIntentTrack != null ? desiredPlaying : track != null && track.Playing);
        playPause.IsEnabled = track != null && track.CanToggle;
        previous.IsEnabled = track != null && track.CanGoBack;
        next.IsEnabled = track != null && track.CanGoForward;
        displayedTrack = track;
        UpdateTimeline(track);
        if (window.IsVisible) likeControl.Update(track);
    }

    private void UpdateTimeline(TrackSnapshot track)
    {
        bool hasTimeline = track != null && track.Duration > TimeSpan.Zero;
        bool canSeek = hasTimeline && track.CanSeek;
        if (dragTrack != null && (!canSeek || !dragTrack.IsSameTrack(track)))
        {
            dragTrack = null;
            seekBar.ReleaseMouseCapture();
        }
        updatingSeek = true;
        try
        {
            seekBar.IsEnabled = canSeek;
            seekBar.Maximum = hasTimeline ? track.Duration.TotalSeconds : 1;
        }
        finally { updatingSeek = false; }
        duration.Text = hasTimeline ? FormatTime(track.Duration) : "–:––";

        // Windows can acknowledge a seek before publishing its new timeline.
        if (acceptedSeek != null && (!acceptedSeek.IsSameTrack(track) || sinceSeek.ElapsedMilliseconds > 1500 ||
            Math.Abs((track.Position - acceptedPosition).TotalSeconds) < 1.25))
            acceptedSeek = null;
        if (dragTrack != null || (activeSeek != null && activeSeek.IsSameTrack(track)))
        {
            progressTimer.Stop();
            return;
        }

        double rate = hasTimeline && track.Playing ? track.PlaybackRate : 0;
        double position = hasTimeline ? track.Position.TotalSeconds : 0;
        if (acceptedSeek != null)
            position = acceptedPosition.TotalSeconds + sinceSeek.Elapsed.TotalSeconds * rate;

        progress.Synchronize(progressClock.Elapsed.TotalSeconds, position, rate,
            !hasTimeline || !track.IsSameTrack(timelineTrack));
        timelineTrack = hasTimeline ? track : null;
        DrawTimelineProgress();
        if (window.IsVisible && rate > 0 && seekBar.Value < seekBar.Maximum)
            progressTimer.Start();
    }

    private void DrawTimelineProgress()
    {
        double now = progressClock.Elapsed.TotalSeconds;
        var position = Math.Max(0, Math.Min(seekBar.Maximum, progress.PositionAt(now)));
        updatingSeek = true;
        try { seekBar.Value = position; }
        finally { updatingSeek = false; }
        var label = timelineTrack == null ? "–:––" : FormatTime(TimeSpan.FromSeconds(position));
        if (elapsed.Text != label) elapsed.Text = label;
        if (!progress.IsAdvancing(now) || position >= seekBar.Maximum) progressTimer.Stop();
    }

    private void StartScrubbing(object sender, MouseButtonEventArgs args)
    {
        if (displayedTrack == null || !displayedTrack.CanSeek || !seekBar.CaptureMouse()) return;
        progressTimer.Stop();
        timelineTrack = null;
        dragTrack = displayedTrack;
        seekBar.Focus();
        PreviewPosition(args);
        args.Handled = true;
    }

    private void PreviewPosition(MouseEventArgs args)
    {
        seekBar.Value = ValueAtPointer(seekBar, args);
    }

    private static double ValueAtPointer(Slider slider, MouseEventArgs args)
    {
        var rail = (Track)slider.Template.FindName("PART_Track", slider);
        double thumbWidth = rail.Thumb.ActualWidth;
        double travel = rail.ActualWidth - thumbWidth;
        if (travel <= 0) return slider.Value;
        // Track.ValueFromPoint depends on the previous layout's thumb center. An absolute
        // coordinate also works when two mouse events arrive before the next layout.
        double fraction = (args.GetPosition(rail).X - thumbWidth / 2) / travel;
        return slider.Minimum + Math.Max(0, Math.Min(1, fraction)) * (slider.Maximum - slider.Minimum);
    }

    private static void StepSlider(object sender, KeyEventArgs args)
    {
        if (args.Key != Key.Left && args.Key != Key.Right) return;
        var slider = (Slider)sender;
        double step = args.Key == Key.Right ? slider.SmallChange : -slider.SmallChange;
        slider.Value = Math.Max(slider.Minimum, Math.Min(slider.Maximum, slider.Value + step));
        args.Handled = true;
    }

    private void FinishScrubbing(object sender, MouseButtonEventArgs args)
    {
        if (dragTrack == null) return;
        PreviewPosition(args);
        var targetTrack = dragTrack;
        dragTrack = null;
        seekBar.ReleaseMouseCapture();
        RequestSeek(targetTrack);
        args.Handled = true;
    }

    private void OnSeekValueChanged(object sender, RoutedPropertyChangedEventArgs<double> args)
    {
        if (updatingSeek || displayedTrack == null || !displayedTrack.CanSeek) return;
        double allowed = Math.Max(displayedTrack.SeekMinimum.TotalSeconds, Math.Min(args.NewValue, displayedTrack.SeekMaximum.TotalSeconds));
        if (allowed != args.NewValue)
        {
            seekBar.Value = allowed;
            return;
        }
        elapsed.Text = FormatTime(TimeSpan.FromSeconds(args.NewValue));
        if (dragTrack == null) RequestSeek(displayedTrack); // Keyboard and accessibility input.
    }

    private async void RequestSeek(TrackSnapshot track)
    {
        progressTimer.Stop();
        timelineTrack = null;
        pendingPosition = TimeSpan.FromSeconds(seekBar.Value);
        pendingSeek = track;
        mediaRevision++;
        if (activeSeek != null) return;
        try
        {
            while (pendingSeek != null)
            {
                activeSeek = pendingSeek;
                pendingSeek = null;
                var target = pendingPosition;
                acceptedSeek = null;
                if (await session.SeekAsync(activeSeek, target))
                {
                    acceptedSeek = activeSeek;
                    acceptedPosition = target;
                    sinceSeek.Restart();
                }
            }
        }
        catch (Exception error) { Trace.WriteLine(error); }
        finally
        {
            activeSeek = null;
            mediaRevision++;
            if (window.IsVisible) RefreshMedia();
        }
    }

    private static string TextOr(string text, string fallback) { return string.IsNullOrWhiteSpace(text) ? fallback : text; }

    private static string FormatTime(TimeSpan time)
    {
        return time.TotalHours >= 1 ? time.ToString(@"h\:mm\:ss") : time.ToString(@"m\:ss");
    }

    private void ShowPlaybackState(bool playing)
    {
        playPause.Tag = playing;
        var glyph = playing ? pause : play;
        if (ReferenceEquals(playGlyph.Data, glyph)) return;
        playGlyph.Data = glyph;
        AutomationProperties.SetName(playPause, playing ? "Пауза" : "Воспроизвести");
    }

    private async void TogglePlayback()
    {
        var track = displayedTrack;
        if (track == null || !track.CanToggle) return;
        desiredPlaying = !(playbackIntentTrack != null ? desiredPlaying : track.Playing);
        playbackIntentTrack = track;
        mediaRevision++;
        if (!IsIsland) ShowPlaybackState(desiredPlaying);
        if (sendingPlayback) return;

        sendingPlayback = true;
        try
        {
            // Serialize commands while keeping the glyph responsive to every press.
            while (playbackIntentTrack != null)
            {
                var target = playbackIntentTrack;
                bool requested = desiredPlaying;
                bool accepted = false;
                try { accepted = await session.SetPlayingAsync(target, requested); }
                catch (Exception error) { Trace.WriteLine(error); }
                if (!target.IsSameTrack(playbackIntentTrack)) continue;
                if (desiredPlaying != requested && (accepted || displayedTrack.Playing != desiredPlaying)) continue;
                if (accepted)
                {
                    sincePlaybackAccepted.Restart();
                }
                else
                {
                    playbackIntentTrack = null;
                    ShowPlaybackState(displayedTrack != null && displayedTrack.Playing);
                }
                break;
            }
        }
        finally
        {
            sendingPlayback = false;
            mediaRevision++;
            if (window.IsVisible) RefreshMedia();
        }
    }

    private async Task SendAsync(PlaybackCommand command)
    {
        try { await session.CommandAsync(command); }
        catch (Exception error) { Trace.WriteLine(error); }
        if (window.IsVisible) RefreshMedia();
    }

    private async void RefreshVolume()
    {
        if (IsIsland && !IsVolumePopupOpen) return;
        if (readingVolume || writingVolume || connectingVolume || likeControl.Changing || volume.IsMouseCaptureWithin) return;
        readingVolume = true;
        var revision = volumeRevision;
        int? value = null;
        try { value = await Task.Run(() => MusicVolume.Read()); }
        catch (Exception error) { Trace.WriteLine(error); }
        finally { readingVolume = false; }
        if (revision != volumeRevision || volume.IsMouseCaptureWithin) return;
        if (value.HasValue || !lastConfirmedVolume.HasValue || ++unavailableVolumeReads >= 2)
            DisplayVolume(value);
    }

    private async void ConnectVolume()
    {
        if (connectingVolume) return;
        connectingVolume = true;
        volumeRevision++;
        connectVolume.IsEnabled = false;
        connectVolume.Content = "Подключение…";
        int? actual = null;
        try { actual = await Task.Run(() => MusicVolume.Connect()); }
        catch (Exception error) { Trace.WriteLine(error); }
        finally
        {
            connectingVolume = false;
            connectVolume.Content = "Подключить громкость";
            connectVolume.IsEnabled = true;
            DisplayVolume(actual);
            if (!actual.HasValue) AutomationProperties.SetHelpText(connectVolume, "Откройте Яндекс Музыку и попробуйте подключиться ещё раз");
        }
    }

    private void SetVolumeFromPointer(MouseEventArgs args)
    {
        volume.Value = Math.Round(ValueAtPointer(volume, args));
    }

    private void DisplayVolume(int? actual)
    {
        lastConfirmedVolume = actual;
        unavailableVolumeReads = 0;
        bool offerConnection = !actual.HasValue && displayedTrack != null;
        connectVolume.Visibility = offerConnection ? Visibility.Visible : Visibility.Collapsed;
        volume.Visibility = volumeValue.Visibility = offerConnection ? Visibility.Collapsed : Visibility.Visible;
        volume.IsEnabled = actual.HasValue;
        AutomationProperties.SetHelpText(volume, actual.HasValue ? "" : "Откройте Яндекс Музыку");
        volumeValue.Text = actual.HasValue ? actual.Value + "%" : "–";
        speaker.Tag = actual == 0;
        // Keep the thumb in place if the accessible control temporarily disappears.
        if (!actual.HasValue) return;
        updatingSlider = true;
        try { volume.Value = actual.Value; }
        finally { updatingSlider = false; }
    }

    private async void RequestVolume(int value)
    {
        volumeRevision++;
        speaker.Tag = value == 0;
        volumeValue.Text = value + "%";
        pendingVolume = value;
        if (writingVolume) return;
        writingVolume = true;
        try
        {
            while (pendingVolume.HasValue)
            {
                // Coalesce pointer motion and repeat keys before touching the desktop player.
                await Task.Delay(35);
                var latest = pendingVolume.Value;
                pendingVolume = null;
                int? actual = null;
                try { actual = await Task.Run(() => MusicVolume.Write(latest)); }
                catch (Exception error) { Trace.WriteLine(error); }
                if (!pendingVolume.HasValue) DisplayVolume(actual);
            }
        }
        finally { writingVolume = false; }
    }

    public void Dispose()
    {
        hoverTimer.Stop();
        updateTimer.Stop();
        progressTimer.Stop();
        session.Changed -= OnSessionChanged;
        session.Dispose();
        tray.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X, Y; }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(NativePoint point, uint flags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint dpiX, out uint dpiY);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int w, int h, uint flags);
}
