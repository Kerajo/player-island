using System;

internal sealed class PlaybackProgress
{
    private const double MaximumPredictionSeconds = 2;
    private const double SeekThresholdSeconds = 1.35;
    private double sampleTime, startPosition, rate, correction, correctionTime;

    public void Synchronize(double now, double position, double playbackRate, bool reset)
    {
        double predicted = PositionAt(now);
        double difference = position - predicted;
        bool snap = reset || rate <= 0 || playbackRate <= 0 ||
            now - sampleTime >= MaximumPredictionSeconds || Math.Abs(difference) >= SeekThresholdSeconds;
        sampleTime = now;
        rate = playbackRate;
        startPosition = snap ? position : predicted;
        correction = snap ? 0 : difference;
        // A small correction changes the speed briefly without moving the rail backwards.
        correctionTime = Math.Max(0.55, Math.Abs(correction) / (Math.Max(rate, 0.01) * 0.35));
    }

    public double PositionAt(double now)
    {
        double elapsed = Math.Max(0, Math.Min(now - sampleTime, MaximumPredictionSeconds));
        double fraction = correctionTime == 0 ? 0 : Math.Min(1, elapsed / correctionTime);
        return startPosition + rate * elapsed + correction * fraction;
    }

    public bool IsAdvancing(double now)
    {
        return rate > 0 && now - sampleTime < MaximumPredictionSeconds;
    }
}
