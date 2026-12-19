using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Avalonia.Threading;
using Microsoft.Extensions.Logging.Abstractions;
using NAudio.Wave;
using ReOsuStoryboardPlayer.Avalonia.Models;
using ReOsuStoryboardPlayer.Avalonia.Services.Audio;
using ReOsuStoryboardPlayer.Avalonia.Services.Persistences;
using Xunit;

namespace ReOsuStoryboardPlayer.Avalonia.Tests;

public sealed class NAudioPlaybackTests
{
    [Fact]
    public void AReadCanStraddleTheLeadInAndSeekBackIntoIt()
    {
        short[] pcm = [16384, -16384, 8192, -8192, 4096, -4096];
        using var reader = new RawSourceWaveStream(new MemoryStream(MemoryMarshal.AsBytes(pcm.AsSpan()).ToArray()),
            new WaveFormat(8000, 16, 2));
        var samples = new PlaybackSamples(reader, TimeSpan.FromSeconds(2d / 8000));
        Assert.Equal(5, samples.TotalFrames);
        var result = new float[8];
        Assert.Equal(8, samples.Read(result));
        Assert.Equal([0, 0, 0, 0, .5f, -.5f, .25f, -.25f], result);
        Assert.Equal(2, samples.Read(result));
        Assert.Equal(.125f, result[0]);
        Assert.Equal(0, samples.Read(result));
        samples.Seek(TimeSpan.FromSeconds(1d / 8000));
        Assert.Equal(8, samples.Read(result));
        Assert.Equal([0, 0, .5f, -.5f, .25f, -.25f, .125f, -.125f], result);
        samples.Seek(TimeSpan.FromSeconds(3d / 8000));
        Assert.Equal(4, samples.Read(result));
        Assert.Equal(.25f, result[0]);
    }

    [Theory]
    [InlineData(8000, 48000)]
    [InlineData(48000, 44100)]
    [InlineData(44100, -1)]
    public void ResamplingKeepsTheTimelineAndClearsReadAheadWhenSeeking(int inputRate, int requestedRate)
    {
        var outputRate = requestedRate > 0 ? requestedRate : inputRate;
        var pcm = new short[inputRate];
        pcm.AsSpan(0, inputRate / 2).Fill(16384);
        pcm.AsSpan(inputRate / 2).Fill(-16384);
        using var reader = new RawSourceWaveStream(new MemoryStream(MemoryMarshal.AsBytes(pcm.AsSpan()).ToArray()),
            new WaveFormat(inputRate, 16, 1));
        var samples = new PlaybackSamples(reader, TimeSpan.FromSeconds(.25), requestedRate);
        Assert.Equal(outputRate, samples.WaveFormat.SampleRate);
        Assert.Equal(outputRate * 5 / 4, samples.TotalFrames);
        Assert.Equal(TimeSpan.FromSeconds(1), samples.Duration);
        Assert.Equal(TimeSpan.FromSeconds(.25), samples.LeadIn);

        var block = new float[512];
        samples.Seek(TimeSpan.FromSeconds(.4));
        Assert.Equal(block.Length, samples.Read(block));
        Assert.InRange(block[^1], .49f, .51f);
        samples.Seek(TimeSpan.FromSeconds(1));
        Assert.Equal(block.Length, samples.Read(block));
        Assert.InRange(block[^1], -.51f, -.49f);
        samples.Seek(TimeSpan.Zero);
        Assert.Equal(block.Length, samples.Read(block));
        Assert.All(block, sample => Assert.Equal(0, sample));
        var count = block.Length;
        int read;
        while ((read = samples.Read(block)) > 0) count += read;
        Assert.Equal(samples.TotalFrames, count);
    }

    [Fact]
    public void ClockFollowsRenderedAudioAndPauseFlushesQueuedSamples()
    {
        var device = new TestOutput();
        using var player = Create(device);
        Assert.Equal(TimeSpan.FromSeconds(-1), player.CurrentTime);
        player.Play();
        device.Elapsed = TimeSpan.FromSeconds(1.5);
        Assert.Equal(TimeSpan.FromSeconds(.5), player.CurrentTime);
        player.Pause();
        Assert.False(player.IsPlaying);
        Assert.Equal(TimeSpan.FromSeconds(.5), player.CurrentTime);
        player.Play();
        Assert.Equal(TimeSpan.FromSeconds(1.5), device.Offset);
        player.Seek(TimeSpan.FromSeconds(-.25), false);
        Assert.True(player.IsPlaying);
        Assert.Equal(TimeSpan.FromSeconds(.75), device.Offset);
        player.Seek(TimeSpan.FromDays(1), true);
        Assert.Equal(player.Duration, player.CurrentTime);
        player.Play();
        Assert.Equal(TimeSpan.Zero, device.Offset);
        player.Stop();
        Assert.Equal(-player.LeadIn, player.CurrentTime);
        player.Seek(TimeSpan.MinValue, true);
        Assert.Equal(-player.LeadIn, player.CurrentTime);
    }

    [Fact]
    public void AnOldDeviceCallbackCannotStopPlaybackAfterSeeking()
    {
        var device = new TestOutput();
        using var player = Create(device);
        var dispatcher = Dispatcher.UIThread;
        player.Play();
        var first = device.Ended;
        player.Seek(TimeSpan.FromSeconds(.3), false);
        first(null);
        dispatcher.RunJobs();
        Assert.True(player.IsPlaying);
        device.Ended(null);
        dispatcher.RunJobs();
        Assert.False(player.IsPlaying);
        Assert.Equal(player.Duration, player.CurrentTime);
        player.Play();
        Assert.Equal(-player.LeadIn, player.CurrentTime);
    }

    [Fact]
    public void VolumeIsPerPlayerAndDisposedDevicesAreNeverRestarted()
    {
        var device = new TestOutput();
        var player = Create(device);
        player.Volume = .4f;
        Assert.Equal(.4f, device.Volume);
        player.Volume = -1;
        Assert.Equal(0, device.Volume);
        player.Play();
        player.Dispose();
        player.Dispose();
        player.Play();
        Assert.Equal(1, device.Disposals);
        Assert.False(player.IsPlaying);
        Assert.False(player.IsAvaliable);
    }

    [Fact]
    public async Task LoaderOwnsInputStreamsAndExcludesLeadInFromDuration()
    {
        using var wave = new MemoryStream();
        using (var writer = new WaveFileWriter(wave, new WaveFormat(8000, 16, 1)))
            writer.Write(new byte[16000], 0, 16000);
        using var input = new MemoryStream(wave.ToArray());
        var manager = new TestManager();
        using var player = await manager.LoadAudio(input, .75);
        Assert.False(input.CanRead);
        Assert.Equal(TimeSpan.FromSeconds(1), player.Duration);
        Assert.Equal(TimeSpan.FromSeconds(-.75), player.CurrentTime);
        Assert.Equal(48000, manager.Source.WaveFormat.SampleRate);
        Assert.Equal(84000, manager.Source.TotalFrames);

        using var bad = new MemoryStream([0, 1]);
        await Assert.ThrowsAsync<InvalidDataException>(() => manager.LoadAudio(bad, 0));
        Assert.False(bad.CanRead);
    }

    private static NAudioPlayer Create(IAudioOutput device) =>
        new(device, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(1), NullLogger.Instance);

    private sealed class TestManager() : NAudioManager(NullLogger.Instance, new FilePersistence(null))
    {
        public PlaybackSamples Source { get; private set; }
        protected override Task<IAudioOutput> OpenOutputAsync(PlaybackSamples samples, StoryboardPlayerSetting settings)
        {
            Source = samples;
            return Task.FromResult<IAudioOutput>(new TestOutput());
        }
    }

    private sealed class TestOutput : IAudioOutput
    {
        public TimeSpan Elapsed { get; set; }
        public TimeSpan Offset { get; private set; }
        public float Volume { get; set; }
        public int Disposals { get; private set; }
        public Action<Exception> Ended { get; private set; }

        public void Start(TimeSpan offset, Action<Exception> ended)
        {
            Offset = offset;
            Ended = ended;
            Elapsed = TimeSpan.Zero;
        }

        public void Stop() => Elapsed = TimeSpan.Zero;
        public void Dispose() => Disposals++;
    }
}
