using System;
using System.Diagnostics;

namespace ReOsuStoryboardPlayer.Avalonia.Browser.ServiceImplement.Audio;

internal sealed class BrowserAudioClock
{
    // Publish the position and its timestamp together so a render worker cannot
    // combine a new seek position with the previous playback interval.
    private sealed record Sample(TimeSpan Position, long? Timestamp, TimeSpan Minimum = default)
    {
        public TimeSpan At(long now)
        {
            var time = Position;
            if (Timestamp is { } start && now > start)
                time += Stopwatch.GetElapsedTime(start, now);

            return time < Minimum ? Minimum : time;
        }
    }

    private volatile Sample sample = new(TimeSpan.Zero, null);

    public void Reset(double seconds, bool playing, long timestamp)
    {
        sample = new Sample(TimeSpan.FromSeconds(seconds), playing ? timestamp : null);
    }

    public void Synchronize(double seconds, long timestamp)
    {
        var current = sample;
        if (current.Timestamp == null)
            return;

        // Web Audio advances in blocks. A late sample can briefly trail our
        // estimate. Let it catch up without moving the storyboard backwards.
        sample = new Sample(TimeSpan.FromSeconds(seconds), timestamp, current.At(timestamp));
    }

    public TimeSpan GetPosition(long now, TimeSpan leadIn, TimeSpan duration)
    {
        var position = sample.At(now) - leadIn;
        return position > duration ? duration : position;
    }
}
