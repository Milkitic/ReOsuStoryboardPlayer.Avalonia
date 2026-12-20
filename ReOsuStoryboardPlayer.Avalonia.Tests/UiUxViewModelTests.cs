using System;
using System.ComponentModel;
using Microsoft.Extensions.Logging.Abstractions;
using ReOsuStoryboardPlayer.Avalonia.Models;
using ReOsuStoryboardPlayer.Avalonia.Services.Audio;
using ReOsuStoryboardPlayer.Avalonia.Services.Storyboards;
using ReOsuStoryboardPlayer.Avalonia.UI.Controls;
using ReOsuStoryboardPlayer.Avalonia.ViewModels.Dialogs.Export;
using ReOsuStoryboardPlayer.Avalonia.ViewModels.Dialogs.OpenStoryboard;
using ReOsuStoryboardPlayer.Avalonia.ViewModels.Pages.Play;
using Xunit;

namespace ReOsuStoryboardPlayer.Avalonia.Tests;

public sealed class UiUxViewModelTests
{
    [Theory]
    [InlineData(0, 10000, 0, 0.0)]
    [InlineData(5000, 10000, 0, 0.5)]
    [InlineData(10000, 10000, 0, 1.0)]
    [InlineData(-2000, 8000, 2000, 0.0)]
    [InlineData(0, 8000, 2000, 0.2)]
    [InlineData(3000, 8000, 2000, 0.5)]
    public void SeekBarComputesFractionsWithLeadIn(double currentMs, double durationMs, double leadInMs, double expected)
    {
        var fraction = StoryboardSeekBar.ComputeFraction(
            TimeSpan.FromMilliseconds(currentMs),
            TimeSpan.FromMilliseconds(durationMs),
            TimeSpan.FromMilliseconds(leadInMs));

        Assert.Equal(expected, fraction, 4);
    }

    [Fact]
    public void SeekBarComputesTimeAndLeadInBoundary()
    {
        var duration = TimeSpan.FromSeconds(8);
        var leadIn = TimeSpan.FromSeconds(2);

        Assert.Equal(0.2, StoryboardSeekBar.ComputeLeadInFraction(duration, leadIn), 4);
        Assert.Equal(TimeSpan.Zero, StoryboardSeekBar.ComputeTime(0.2, duration, leadIn));
        Assert.Equal(TimeSpan.FromSeconds(-2), StoryboardSeekBar.ComputeTime(0, duration, leadIn));
        Assert.Equal(TimeSpan.FromSeconds(8), StoryboardSeekBar.ComputeTime(1, duration, leadIn));
    }

    [Theory]
    [InlineData(0, "00:00.000")]
    [InlineData(83500, "01:23.500")]
    [InlineData(-1500, "-00:01.500")]
    [InlineData(3661250, "1:01:01.250")]
    public void SeekBarFormatsTimestamps(double ms, string expected)
    {
        Assert.Equal(expected, StoryboardSeekBar.FormatTime(TimeSpan.FromMilliseconds(ms)));
    }

    [Theory]
    [InlineData("45000", 45000)]
    [InlineData("-1500", -1500)]
    [InlineData("01:23.5", 83500)]
    [InlineData("1:05", 65000)]
    [InlineData("-00:01.250", -1250)]
    [InlineData("1:02:03.5", 3723500)]
    public void PlayJumpTimeParsesMillisecondsAndFormattedClocks(string input, double expectedMs)
    {
        Assert.True(PlayPageViewModel.TryParseJumpTime(input, out var parsed));
        Assert.Equal(expectedMs, parsed.TotalMilliseconds, 1);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("abc")]
    [InlineData("1:2:3:4")]
    [InlineData("01:-05")]
    public void PlayJumpTimeRejectsInvalidInputs(string input)
    {
        Assert.False(PlayPageViewModel.TryParseJumpTime(input, out _));
    }

    [Fact]
    public void PlayScrubRestoresPlaybackStateAndSkipsWithinBounds()
    {
        var audio = new FakeAudioPlayer(TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(2))
        {
            IsPlaying = true,
            CurrentTime = TimeSpan.FromSeconds(10)
        };
        var vm = new PlayPageViewModel(null, null, null, null, null, null, null)
        {
            StoryboardPlayerSetting = new(),
            AudioPlayer = audio
        };

        vm.BeginScrub(0.5);
        Assert.False(audio.IsPlaying);

        vm.EndScrub(0.5);
        Assert.True(audio.IsPlaying);
        Assert.Equal(TimeSpan.FromSeconds(29), audio.CurrentTime);

        vm.SkipBySeconds(100);
        Assert.Equal(TimeSpan.FromSeconds(60), audio.CurrentTime);
        Assert.True(audio.IsPlaying);

        vm.SkipBySeconds(-200);
        Assert.Equal(TimeSpan.FromSeconds(-2), audio.CurrentTime);
    }

    [Fact]
    public void ExportPresetsAndSummaryUpdateReactively()
    {
        using var source = new StoryboardInstance(null,
            new() { Artist = "Artist", Title = "Song", BeatmapSetId = 42 }, null, [], null);
        var dialog = new ExportDialogViewModel(null, source, new(), TimeSpan.FromSeconds(10));

        Assert.True(dialog.Is1080p);
        Assert.True(dialog.Is60Fps);
        Assert.False(dialog.IsCustomRange);
        Assert.Contains("1920×1080 @ 60 fps", dialog.ExportSummary);
        Assert.Contains("600 frames", dialog.ExportSummary);
        Assert.DoesNotContain("·", dialog.ExportSummary);
        Assert.NotEmpty(dialog.EstimatedSizeText);

        dialog.ApplyResolutionPresetCommand.Execute("4K");
        Assert.True(dialog.Is4K);
        Assert.Equal("3840", dialog.Width);
        Assert.Equal("2160", dialog.Height);

        dialog.ApplyFpsPresetCommand.Execute("120");
        Assert.True(dialog.Is120Fps);
        Assert.Contains("1,200 frames", dialog.ExportSummary);

        dialog.Start = "2000";
        Assert.True(dialog.IsCustomRange);
        dialog.ResetFullRangeCommand.Execute(null);
        Assert.False(dialog.IsCustomRange);
        Assert.Equal("0", dialog.Start);
    }

    [Theory]
    [InlineData("559622", 559622)]
    [InlineData("https://osu.ppy.sh/beatmapsets/559622", 559622)]
    [InlineData("https://osu.ppy.sh/beatmapsets/559622#osu/1183910", 559622)]
    [InlineData("https://osu.ppy.sh/s/123456", 123456)]
    public void OpenStoryboardExtractsBeatmapSetId(string input, int expected)
    {
        Assert.True(OpenStoryboardDialogViewModel.TryExtractBeatmapSetId(input, out var id));
        Assert.Equal(expected, id);
    }

    [Fact]
    public void OpenStoryboardAutoDetectsUrlMode()
    {
        var vm = new OpenStoryboardDialogViewModel(NullLogger<OpenStoryboardDialogViewModel>.Instance, null, null);
        Assert.True(vm.IsLocalTab);

        vm.SelectUrlTabCommand.Execute(null);
        Assert.True(vm.IsUrlTab);
        Assert.True(vm.IsParseUrlMode);

        vm.ActiveUrl = "https://example.com/map.osz";
        Assert.True(vm.IsDownloadZipMode);
        Assert.Equal("https://example.com/map.osz", vm.DownloadUrl);

        vm.ActiveUrl = "https://osu.ppy.sh/beatmapsets/559622";
        Assert.True(vm.IsParseUrlMode);
        Assert.Equal("https://osu.ppy.sh/beatmapsets/559622", vm.ParseUrl);
    }

    [Theory]
    [InlineData("begin download url: https://example.com/a.osz", "Downloading beatmap archive…")]
    [InlineData("extracting zip stream", "Reading archive files…")]
    [InlineData("loaded audio track", "Preparing audio track…")]
    [InlineData("building sprite atlas", "Loading sprites and textures…")]
    [InlineData("parsing .osb commands", "Parsing storyboard commands…")]
    public void LoadingDialogInfersFriendlyStages(string logLine, string expectedStage)
    {
        Assert.Equal(expectedStage, LoadingDialogViewModel.InferStageTitle(logLine, "Loading storyboard…"));
    }

    [Theory]
    [InlineData(1920, 960, 260, false)]
    [InlineData(1600, 960, 120, false)]
    [InlineData(1040, 960, 120, true)]
    [InlineData(800, 960, 120, true)]
    [InlineData(390, 960, 120, true)]
    public void PerformanceOverlayOnlyOffsetsWhenTopHudOverlapsHorizontally(
        double viewportWidth, double topHudMaxWidth, double overlayRight, bool expectedOffset)
    {
        Assert.Equal(expectedOffset,
            ReOsuStoryboardPlayer.Avalonia.Views.Pages.Play.PlayPageView.ShouldOffsetPerformanceOverlay(
                viewportWidth, topHudMaxWidth, overlayRight));
    }

    private sealed class FakeAudioPlayer(TimeSpan duration, TimeSpan leadIn) : IAudioPlayer
    {
        public event PropertyChangedEventHandler PropertyChanged;
        public TimeSpan CurrentTime { get; set; }
        public float Volume { get; set; } = 1;
        public TimeSpan Duration { get; } = duration;
        public TimeSpan LeadIn { get; } = leadIn;
        public bool IsPlaying { get; set; }
        public bool IsAvaliable => true;

        public void Play()
        {
            IsPlaying = true;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsPlaying)));
        }

        public void Pause()
        {
            IsPlaying = false;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsPlaying)));
        }

        public void Stop() => Pause();

        public void Seek(TimeSpan timeSpan, bool pause)
        {
            CurrentTime = timeSpan;
            if (pause)
                Pause();
        }

        public void Dispose()
        {
        }
    }
}
