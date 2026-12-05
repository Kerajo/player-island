using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

internal static class PlayerDesign
{
    // All coordinates are in device-independent pixels. The window fits the
    // complete composition to the available work area with one shared transform.
    private sealed class Layout
    {
        public string Name;
        public Size Size;
        public Rect Header, Cover, Caption, Heart, Timeline, Transport, Volume;
        public Rect Disc = Rect.Empty;
        public bool Poster;
        public double TitleSize, PlaySize, TransportGap;
    }

    private static readonly Layout[] Designs =
    {
        new Layout
        {
            Name = "Обложка", Size = new Size(320, 518),
            Header = new Rect(22, 13, 274, 28), Cover = new Rect(24, 50, 270, 270),
            Caption = new Rect(22, 325, 223, 59), Heart = new Rect(256, 334, 40, 40),
            Timeline = new Rect(22, 389, 274, 28), Transport = new Rect(22, 418, 274, 58),
            Volume = new Rect(22, 482, 274, 27), TitleSize = 25, PlaySize = 56, TransportGap = 22
        },
        new Layout
        {
            Name = "Винил", Size = new Size(456, 250),
            Header = new Rect(18, 11, 418, 28), Disc = new Rect(16, 48, 184, 184),
            Cover = new Rect(54, 86, 108, 108), Caption = new Rect(217, 48, 170, 63),
            Heart = new Rect(397, 62, 38, 38), Timeline = new Rect(217, 122, 217, 27),
            Transport = new Rect(211, 152, 227, 45), Volume = new Rect(213, 207, 221, 27),
            TitleSize = 24, PlaySize = 44, TransportGap = 14
        },
        new Layout
        {
            Name = "Постер", Size = new Size(320, 432), Poster = true,
            Header = new Rect(17, 12, 284, 28), Cover = new Rect(0, 0, 318, 318),
            Caption = new Rect(20, 236, 225, 72), Heart = new Rect(257, 254, 40, 40),
            Timeline = new Rect(20, 321, 278, 27), Transport = new Rect(20, 349, 278, 45),
            Volume = new Rect(20, 397, 278, 25), TitleSize = 29, PlaySize = 44, TransportGap = 26
        },
        new Layout
        {
            Name = "Пульт", Size = new Size(392, 176),
            Header = new Rect(16, 7, 358, 25), Cover = new Rect(16, 38, 65, 65),
            Caption = new Rect(94, 36, 235, 65), Heart = new Rect(341, 50, 34, 34),
            Timeline = new Rect(16, 106, 358, 26), Transport = new Rect(11, 130, 157, 39),
            Volume = new Rect(183, 136, 191, 28), TitleSize = 21, PlaySize = 36, TransportGap = 4
        },
        new Layout
        {
            Name = "Player Island", Size = new Size(344, 194),
            Header = new Rect(284, 32, 40, 40), Cover = new Rect(20, 20, 64, 64),
            Caption = new Rect(96, 20, 176, 64), Heart = new Rect(20, 134, 40, 40),
            Timeline = new Rect(20, 94, 304, 30), Transport = new Rect(108, 134, 128, 40),
            Volume = new Rect(176, 96, 148, 32), TitleSize = 16, PlaySize = 40, TransportGap = 4
        }
    };

    public static readonly string[] Names = Designs.Select(design => design.Name).ToArray();
    public const int IslandIndex = 4;
    public static readonly Thickness ShadowMargin = new Thickness(32, 32, 32, 44);

    public static Size Apply(Window window, int index)
    {
        var layout = Designs[index >= 0 && index < Designs.Length ? index : 0];
        bool island = index == IslandIndex;
        window.Width = layout.Size.Width + (island ? ShadowMargin.Left + ShadowMargin.Right : 0);
        window.Height = layout.Size.Height + (island ? ShadowMargin.Top + ShadowMargin.Bottom : 0);
        var surface = (Canvas)window.FindName("LayoutSurface");
        surface.Width = layout.Size.Width - (island ? 0 : 2);
        surface.Height = layout.Size.Height - (island ? 0 : 2);
        Place(window, "IslandHighlights", island ? new Rect(layout.Size) : Rect.Empty);
        Place(window, "Speaker", island ? new Rect(284, 134, 40, 40) : Rect.Empty);

        Place(window, "PlayerHeader", layout.Header);
        Place(window, "OpenArtwork", layout.Cover);
        Place(window, "TrackCaption", layout.Caption);
        Place(window, "Like", layout.Heart);
        Place(window, "Timeline", layout.Timeline);
        Place(window, "Transport", layout.Transport);
        Place(window, "VolumeBar", layout.Volume);

        bool record = !layout.Disc.IsEmpty;
        var artwork = (Border)window.FindName("Artwork");
        artwork.CornerRadius = island ? new CornerRadius(12) : record ? new CornerRadius(layout.Cover.Width / 2) :
            layout.Poster ? new CornerRadius(21, 21, 0, 0) : new CornerRadius(10);
        artwork.BorderThickness = new Thickness(layout.Poster || island ? 0 : 1);
        artwork.BorderBrush = new SolidColorBrush(Color.FromArgb(island ? (byte)38 : (byte)26, 255, 255, 255));
        Place(window, "PosterShade", layout.Poster ? layout.Cover : Rect.Empty);
        Place(window, "VinylDisc", layout.Disc);
        Place(window, "RecordSpindle", record ? new Rect(layout.Cover.Left + layout.Cover.Width / 2 - 4,
            layout.Cover.Top + layout.Cover.Height / 2 - 4, 8, 8) : Rect.Empty);

        var title = (TextBlock)window.FindName("TrackTitle");
        title.FontSize = layout.TitleSize;
        var album = (TextBlock)window.FindName("AlbumContext");
        album.TextAlignment = record || index == 3 ? TextAlignment.Left : TextAlignment.Center;
        var play = (Button)window.FindName("PlayPause");
        play.Height = play.Width = layout.PlaySize;
        play.Margin = new Thickness(layout.TransportGap, 0, layout.TransportGap, 0);
        var sideSize = Math.Min(44, layout.Transport.Height);
        var previous = (Button)window.FindName("Previous");
        previous.Width = previous.Height = sideSize;
        var next = (Button)window.FindName("Next");
        next.Width = next.Height = sideSize;
        var open = (Button)window.FindName("OpenMusic");
        open.Width = open.Height = island ? 40 : Math.Min(27, layout.Header.Height);
        IslandStyle.Apply(window, island);
        if (record) title.FontFamily = new FontFamily("Georgia");
        return layout.Size;
    }

    private static void Place(Window window, string name, Rect frame)
    {
        var element = (FrameworkElement)window.FindName(name);
        element.Visibility = frame.IsEmpty ? Visibility.Collapsed : Visibility.Visible;
        if (frame.IsEmpty) return;
        Canvas.SetLeft(element, frame.Left);
        Canvas.SetTop(element, frame.Top);
        element.Width = frame.Width;
        element.Height = frame.Height;
    }
}
