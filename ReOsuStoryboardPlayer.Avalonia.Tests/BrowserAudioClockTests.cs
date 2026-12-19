using System;
using System.Diagnostics;
using ReOsuStoryboardPlayer.Avalonia.Browser.ServiceImplement.Audio;
using Xunit;

namespace ReOsuStoryboardPlayer.Avalonia.Tests;

public class BrowserAudioClockTests
{
    private static readonly TimeSpan Duration = TimeSpan.FromMinutes(3);

    [Theory]
    [InlineData(120)]
    [InlineData(144)]
    public void FramesAdvanceBetweenDispatcherSamples(int refreshRate)
    {
        var clock = new BrowserAudioClock();
        var start = Stopwatch.Frequency;
        clock.Reset(10, true, start);

        var frame = clock.GetPosition(start + Stopwatch.Frequency / refreshRate, TimeSpan.Zero, Duration);
        Assert.Equal(10 + 1d / refreshRate, frame.TotalSeconds, precision: 5);
        Assert.Equal(TimeSpan.FromSeconds(10.25),
            clock.GetPosition(start + Stopwatch.Frequency / 4, TimeSpan.Zero, Duration));
    }

    [Fact]
    public void LateSampleCatchesUpWithoutMovingBackwards()
    {
        var clock = new BrowserAudioClock();
        var second = Stopwatch.Frequency;
        TimeSpan Read(long now) => clock.GetPosition(now, TimeSpan.Zero, Duration);

        clock.Reset(10, true, 0);
        clock.Synchronize(10.9, second);
        Assert.Equal(TimeSpan.FromSeconds(11), Read(second));
        Assert.Equal(TimeSpan.FromSeconds(11.9), Read(2 * second));
        clock.Synchronize(12.1, 2 * second);
        Assert.Equal(TimeSpan.FromSeconds(12.1), Read(2 * second));
    }

    [Fact]
    public void PauseSeekResumeAndStopReplaceThePlaybackBaseline()
    {
        var clock = new BrowserAudioClock();
        var second = Stopwatch.Frequency;
        TimeSpan Read(long now) => clock.GetPosition(now, TimeSpan.Zero, Duration);

        clock.Reset(10, true, 0);
        clock.Reset(12, false, 2 * second);
        clock.Synchronize(20, 3 * second);
        Assert.Equal(TimeSpan.FromSeconds(12), Read(5 * second));
        clock.Reset(42, false, 5 * second);
        Assert.Equal(TimeSpan.FromSeconds(42), Read(8 * second));
        clock.Reset(42, true, 8 * second);
        Assert.Equal(TimeSpan.FromSeconds(43), Read(9 * second));
        clock.Reset(3, true, 9 * second);
        Assert.Equal(TimeSpan.FromSeconds(4), Read(10 * second));
        clock.Reset(0, false, 10 * second);
        Assert.Equal(TimeSpan.Zero, Read(12 * second));
    }

    [Fact]
    public void PreservesNegativeLeadInAndStopsAtTheEndOfTheTrack()
    {
        var clock = new BrowserAudioClock();
        var leadIn = TimeSpan.FromSeconds(2);
        var second = Stopwatch.Frequency;
        clock.Reset(0, true, second);
        Assert.Equal(-leadIn, clock.GetPosition(second - 1, leadIn, Duration));
        Assert.Equal(TimeSpan.FromSeconds(-1), clock.GetPosition(2 * second, leadIn, Duration));
        Assert.Equal(Duration, clock.GetPosition(200 * second, leadIn, Duration));
    }
}
