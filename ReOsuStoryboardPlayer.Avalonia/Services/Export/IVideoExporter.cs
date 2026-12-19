using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ReOsuStoryboardPlayer.Avalonia.Models;
using ReOsuStoryboardPlayer.Avalonia.Services.Storyboards;
using ReOsuStoryboardPlayer.Core.Base;

namespace ReOsuStoryboardPlayer.Avalonia.Services.Export;

public interface IVideoExporter
{
    Task ExportAsync(StoryboardInstance storyboard, StoryboardPlayerSetting settings,
        VideoExportOptions options, IProgress<VideoExportProgress> progress, CancellationToken cancellationToken);
}

public enum VideoCodec { H264, Hevc }

public enum VideoEncoder { Automatic, Nvidia, Amd, Intel, Direct3D12, MediaFoundation, Software }

public readonly record struct VideoExportProgress(VideoEncoder Encoder, int Completed, int Total);

public sealed record VideoExportOptions(
    string OutputPath,
    int Width, int Height, int FramesPerSecond, int VideoKbps,
    int StartMs, int EndMs, VideoCodec Codec, VideoEncoder Encoder, bool IncludeAudio)
{
    public static int FullDurationMs(StoryboardInstance storyboard, TimeSpan duration)
    {
        // Generated backgrounds can extend to int.MaxValue. Real events include their last millisecond.
        var lastEvent = storyboard.ObjectList
            .Where(obj => obj is not StoryboardBackgroundObject && obj.FrameEndTime < int.MaxValue)
            .Select(obj => obj.FrameEndTime).DefaultIfEmpty().Max();
        return Math.Max((int)Math.Ceiling(duration.TotalMilliseconds), lastEvent + 1);
    }

    // Sample [start, end) directly from the frame number. Never accumulate a rounded frame interval.
    public int FrameCount => checked((int)(((long)(EndMs - StartMs) * FramesPerSecond + 999) / 1000));
    public double TimeAt(int frame) => StartMs + frame * 1000d / FramesPerSecond;

    public void Validate()
    {
        ValidateParameters();
        if (string.IsNullOrWhiteSpace(OutputPath) || !OutputPath.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose an MP4 file to save.");
    }

    internal void ValidateParameters()
    {
        if (Width is < 64 or > 8192 || Height is < 64 or > 8192 || (Width | Height) % 2 != 0)
            throw new ArgumentException("Width and height must be even numbers from 64 to 8192.");
        if (FramesPerSecond is < 1 or > 240)
            throw new ArgumentException("Frame rate must be between 1 and 240 fps.");
        if (VideoKbps is < 100 or > 500_000)
            throw new ArgumentException("Video bitrate must be between 100 and 500,000 kb/s.");
        if (StartMs < 0 || EndMs <= StartMs)
            throw new ArgumentException("Start must be at least 0 ms and end must be later than start.");
        if (!Enum.IsDefined(Codec) || !Enum.IsDefined(Encoder))
            throw new ArgumentException("Select a codec and an encoder.");
    }
}
