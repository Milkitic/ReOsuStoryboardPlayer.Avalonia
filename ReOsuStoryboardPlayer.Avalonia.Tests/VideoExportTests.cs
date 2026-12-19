using System;
using System.Linq;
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
        Assert.Equal(Enum.GetValues<VideoEncoder>(), dialog.Encoders.Select(choice => choice.Encoder));
        dialog.End = "2027";
        Assert.Throws<ArgumentException>(() => dialog.CreateOptions("clip.mp4"));
        dialog.End = "1000";
        dialog.Fps = "59.5";
        Assert.Throws<ArgumentException>(() => dialog.CreateOptions("clip.mp4"));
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
