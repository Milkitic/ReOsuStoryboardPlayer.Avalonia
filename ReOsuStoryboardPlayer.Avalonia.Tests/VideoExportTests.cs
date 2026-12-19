using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ReOsuStoryboardPlayer.Avalonia.Models;
using ReOsuStoryboardPlayer.Avalonia.Services.Export;
using ReOsuStoryboardPlayer.Avalonia.Services.Storyboards;
using ReOsuStoryboardPlayer.Avalonia.ViewModels.Dialogs.Export;
using ReOsuStoryboardPlayer.Avalonia.ViewModels.Pages.Play;
using ReOsuStoryboardPlayer.Core.Base;
using Xunit;

namespace ReOsuStoryboardPlayer.Avalonia.Tests;

public sealed class VideoExportTests
{
    private static VideoExportOptions Options => new("clip.mp4", 1280, 720, 60, 8000,
        123, 1123, VideoCodec.H264, VideoEncoder.Automatic, true);

    [Theory]
    [InlineData(1, 60, 1)]
    [InlineData(1000, 60, 60)]
    [InlineData(1001, 60, 61)]
    [InlineData(3_600_000, 239, 860_400)]
    public void ClockSamplesTheHalfOpenRangeWithoutAccumulatingRounding(int duration, int fps, int frames)
    {
        var options = Options with { EndMs = Options.StartMs + duration, FramesPerSecond = fps };
        options.Validate();
        Assert.Equal(frames, options.FrameCount);
        Assert.Equal(options.StartMs, options.TimeAt(0));
        Assert.True(options.TimeAt(frames - 1) < options.EndMs);
        Assert.True(options.TimeAt(frames) >= options.EndMs);
    }

    [Fact]
    public void RejectsInvalidRequestsBeforeStartingNativeCode()
    {
        VideoExportOptions[] invalid =
        [
            Options with { Width = 1279 }, Options with { Height = 0 }, Options with { Height = 8194 },
            Options with { FramesPerSecond = 0 }, Options with { FramesPerSecond = 241 },
            Options with { StartMs = -1 }, Options with { EndMs = Options.StartMs },
            Options with { VideoKbps = int.MaxValue }, Options with { VideoKbps = -1 },
            Options with { Encoder = (VideoEncoder)999 }, Options with { Codec = (VideoCodec)999 },
            Options with { OutputPath = "clip.avi" }, Options with { OutputPath = null }
        ];
        foreach (var request in invalid)
            Assert.Throws<ArgumentException>(request.Validate);
    }

    [Fact]
    public void DialogUsesSongLengthAndIgnoresGeneratedBackground()
    {
        using var source = new StoryboardInstance(null, default, null,
            [new StoryboardBackgroundObject { ImageFilePath = "bg.jpg", FrameEndTime = int.MaxValue - 2857 }], null);
        var dialog = new ExportDialogViewModel(null, source, new(), TimeSpan.FromMilliseconds(2025.2));
        var options = dialog.CreateOptions("clip.mp4");
        Assert.Equal(2026, options.EndMs);
        Assert.True(options.IncludeAudio);
        Assert.Equal(VideoEncoder.Automatic, options.Encoder);
        Assert.Equal(Enum.GetValues<VideoEncoder>().Except([VideoEncoder.Hardware]),
            dialog.Encoders.Select(choice => choice.Encoder));
        dialog.End = "2027";
        Assert.Throws<ArgumentException>(() => dialog.CreateOptions("clip.mp4"));
        dialog.End = "1000";
        dialog.Fps = "59.5";
        Assert.Throws<ArgumentException>(() => dialog.CreateOptions("clip.mp4"));
    }

    [Theory]
    [InlineData(VideoExportTarget.Browser)]
    [InlineData(VideoExportTarget.StorageFile)]
    public void PortableTargetsOfferOnlyPortableEncoders(VideoExportTarget target)
    {
        using var source = new StoryboardInstance(null, new() { Title = "A/B", Artist = "A:B" }, null, [], null);
        var dialog = new ExportDialogViewModel(new TestExporter(target), source, new(), TimeSpan.FromSeconds(5));
        var options = dialog.CreateOptions("out.mp4");
        Assert.Equal((1280, 720, 30, 8000), (options.Width, options.Height, options.FramesPerSecond, options.VideoKbps));
        Assert.Equal([VideoEncoder.Automatic, VideoEncoder.Hardware, VideoEncoder.Software],
            dialog.Encoders.Select(choice => choice.Encoder));
        Assert.Equal(target == VideoExportTarget.Browser ? "[0]A_B - A_B.mp4" : null, dialog.OutputPath);
    }

    [Fact]
    public async Task BrowserPickerCancellationKeepsTheOptionsForRetry()
    {
        using var source = new StoryboardInstance(null, default, null, [], null);
        var exporter = new TestExporter(VideoExportTarget.Browser);
        var dialog = new ExportDialogViewModel(exporter, source, new(), TimeSpan.FromSeconds(5));
        dialog.OutputPath = "clip.mp4";
        dialog.Start = "200";
        await dialog.ExportCommand.ExecuteAsync(null);
        Assert.Null(dialog.Error);
        Assert.False(dialog.Completed);
        Assert.Equal(200, exporter.Request.StartMs);
        Assert.Equal("clip.mp4", exporter.Request.OutputPath);
        await dialog.CancelPendingExport();
    }

    private sealed class TestExporter(VideoExportTarget target) : IVideoExporter
    {
        public VideoExportTarget Target => target;
        public VideoExportOptions Request { get; private set; }

        public Task ExportAsync(StoryboardInstance storyboard, StoryboardPlayerSetting settings,
            VideoExportOptions options, IProgress<VideoExportProgress> progress, CancellationToken cancellationToken)
        {
            Request = options;
            throw new OperationCanceledException();
        }
    }

    [Fact]
    public void ExportIsHiddenWithoutAPlatformService()
    {
        var player = new PlayPageViewModel(null, null, null, null, null, null, null);
        Assert.False(player.CanExportVideo);
        var settings = new StoryboardPlayerSetting();
        Assert.False(settings.UseWidescreen(false));
        Assert.True(settings.UseWidescreen(true));
        settings.WideScreenOption = WideScreenOption.ForceNormal;
        Assert.False(settings.UseWidescreen(true));
        settings.WideScreenOption = WideScreenOption.ForceWideScreen;
        Assert.True(settings.UseWidescreen(false));
    }
}
