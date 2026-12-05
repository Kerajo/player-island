using System;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

internal sealed class TrackLikeControl
{
    private readonly Button button;
    private readonly Path heart;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private TrackSnapshot track;
    private bool? liked, requested;
    private bool reading, writeFailed, toggleUnknown;
    private int trackRevision, readRevision;
    private long nextReadAt;
    public bool Changing { get; private set; }

    public TrackLikeControl(Button button, Path heart)
    {
        this.button = button;
        this.heart = heart;
        button.Click += (sender, args) => Toggle();
        Render();
    }

    public async void Update(TrackSnapshot current)
    {
        if (current == null ? track != null : !current.IsSameTrack(track))
        {
            trackRevision++;
            readRevision++;
            liked = null;
            requested = null;
            toggleUnknown = false;
            writeFailed = false;
            track = current;
            nextReadAt = 0;
            Render();
        }
        if (track == null || reading || Changing || clock.ElapsedMilliseconds < nextReadAt) return;
        var expected = track;
        int started = readRevision;
        reading = true;
        nextReadAt = clock.ElapsedMilliseconds + 400;
        try
        {
            bool? value = await Task.Run(() => MusicLikes.Read(expected));
            if (started != readRevision || !value.HasValue) return;
            liked = value;
            writeFailed = false;
            Render();
        }
        catch (Exception error) { Trace.WriteLine(error); }
        finally
        {
            reading = false;
            if (started != readRevision && !Changing && button.IsVisible) Update(track);
        }
    }

    private void Toggle()
    {
        if (track == null) return;
        if (!Changing && !liked.HasValue) toggleUnknown = true;
        requested = !(requested ?? liked ?? false);
        readRevision++;
        writeFailed = false;
        Render();
        if (!Changing) Save();
    }

    private async void Save()
    {
        Changing = true;
        try
        {
            while (requested.HasValue)
            {
                var expected = track;
                int generation = trackRevision;
                bool target = requested.Value;
                bool resolveBeforeToggle = toggleUnknown;
                toggleUnknown = false;
                bool? result = null;
                try
                {
                    result = await Task.Run(() => MusicLikes.Set(expected, resolveBeforeToggle ? (bool?)null : target));
                }
                catch (Exception error) { Trace.WriteLine(error); }
                if (generation != trackRevision) continue;
                liked = result;
                if (resolveBeforeToggle)
                {
                    // During the first read, the requested value only represents the parity of clicks.
                    requested = result.HasValue && requested != target ? (bool?)!result.Value : null;
                    writeFailed = !result.HasValue;
                    continue;
                }
                if (requested == target || requested == result)
                {
                    writeFailed = requested != result;
                    requested = null;
                }
            }
        }
        finally
        {
            Changing = false;
            nextReadAt = 0;
            Render();
        }
    }

    private void Render()
    {
        bool filled = liked == true && requested != false;
        button.Tag = filled;
        heart.Stroke = Brushes.White;
        heart.Fill = filled ? Brushes.White : Brushes.Transparent;
        button.IsEnabled = track != null;
        string label = track == null ? "Включите трек в Яндекс Музыке" :
            requested.HasValue ? "Сохраняем отметку…" :
            writeFailed ? "Проверьте окно Яндекс Музыки и повторите" :
            !liked.HasValue ? "Переключить отметку «Мне нравится»" :
            filled ? "Убрать из «Мне нравится»" : "Добавить в «Мне нравится»";
        AutomationProperties.SetName(button, label);
    }
}
