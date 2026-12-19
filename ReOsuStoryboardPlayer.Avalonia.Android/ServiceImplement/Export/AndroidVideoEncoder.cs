using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using Android.Media;
using Android.Views;
using Microsoft.Extensions.Logging;
using ReOsuStoryboardPlayer.Avalonia.Services.Export;
using VideoEncoder = ReOsuStoryboardPlayer.Avalonia.Services.Export.VideoEncoder;

namespace ReOsuStoryboardPlayer.Avalonia.Android.ServiceImplement.Export;

internal sealed class AndroidVideoEncoder : IDisposable
{
    private readonly EncoderSurface surface = new();
    private MediaCodec encoder;
    private Surface input;
    private VideoEncoder kind;

    public static AndroidVideoEncoder Open(VideoExportOptions options, ILogger logger)
    {
        var mime = options.Codec == VideoCodec.H264 ? "video/avc" : "video/hevc";
        using var format = MediaFormat.CreateVideoFormat(mime, options.Width, options.Height);
        format.SetInteger(MediaFormat.KeyColorFormat, (int)MediaCodecCapabilities.Formatsurface);
        format.SetInteger(MediaFormat.KeyBitRate, options.VideoKbps * 1000);
        format.SetInteger(MediaFormat.KeyFrameRate, options.FramesPerSecond);
        format.SetInteger(MediaFormat.KeyIFrameInterval, 2);

        using var list = new MediaCodecList(MediaCodecListKind.RegularCodecs);
        var candidates = list.GetCodecInfos()
            .Where(info => info.IsEncoder && info.GetSupportedTypes().Contains(mime))
            .Select(info => (info.Name, Kind: Classify(info)))
            .Where(item => options.Encoder == VideoEncoder.Automatic || options.Encoder == item.Kind)
            .OrderBy(item => item.Kind == VideoEncoder.Software);
        foreach (var item in candidates)
        {
            var video = new AndroidVideoEncoder { kind = item.Kind };
            try
            {
                video.encoder = MediaCodec.CreateByCodecName(item.Name);
                video.encoder.Configure(format, null, null, MediaCodecConfigFlags.Encode);
                video.input = video.encoder.CreateInputSurface();
                video.encoder.Start();
                video.surface.Open(video.input, options);
                logger.LogInformation("Exporting with Android video encoder {Name}", item.Name);
                return video;
            }
            catch (Exception e) when (e is Java.Lang.Exception or InvalidOperationException)
            {
                logger.LogWarning(e, "Cannot use Android video encoder {Name}", item.Name);
                video.Dispose();
            }
        }
        throw new InvalidOperationException("No Android encoder could start with these settings. Try automatic H.264 at 720p.");
    }

    private static VideoEncoder Classify(MediaCodecInfo info)
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(29))
            return info.IsHardwareAccelerated ? VideoEncoder.Hardware : VideoEncoder.Software;
        var name = info.Name;
        return name.StartsWith("OMX.google.", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("c2.android.", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("c2.google.", StringComparison.OrdinalIgnoreCase)
            ? VideoEncoder.Software : VideoEncoder.Hardware;
    }

    public void Write(MediaMuxer muxer, OffscreenStoryboard scene, AacEncoder audio, VideoExportOptions options,
        IProgress<VideoExportProgress> progress, CancellationToken token)
    {
        using var output = new EncoderOutput(encoder, muxer);
        var started = false;
        var total = options.FrameCount;
        var lastReport = Stopwatch.GetTimestamp();
        progress.Report(new(kind, 0, total));
        for (var frame = 0; frame < total; frame++)
        {
            token.ThrowIfCancellationRequested();
            surface.Draw(scene, options, frame);
            Drain(false);
            if (started)
                audio?.WriteUntil(frame + 1, options.FramesPerSecond, token);
            if (Stopwatch.GetElapsedTime(lastReport).TotalMilliseconds >= 100 || frame + 1 == total)
            {
                progress.Report(new(kind, frame + 1, total));
                lastReport = Stopwatch.GetTimestamp();
            }
        }
        encoder.SignalEndOfInputStream();
        Drain(true);
        if (!started || output.Samples != total)
            throw new InvalidOperationException($"The video encoder produced {output.Samples} of {total} frames.");
        output.EndAt(total * 1_000_000L / options.FramesPerSecond);
        audio?.Finish(token);
        muxer.Stop();

        void Drain(bool flush)
        {
            var lastProgress = Stopwatch.GetTimestamp();
            while (!output.Ended)
            {
                token.ThrowIfCancellationRequested();
                if (!output.Drain(flush ? 10_000 : 0))
                {
                    if (!flush) break;
                    if (Stopwatch.GetElapsedTime(lastProgress).TotalSeconds > 15)
                        throw new TimeoutException("The video encoder stopped responding.");
                    continue;
                }
                if (output.Ready && !started)
                {
                    muxer.Start();
                    started = true;
                }
                lastProgress = Stopwatch.GetTimestamp();
            }
        }
    }

    public void Dispose()
    {
        surface.Dispose();
        input?.Release();
        input?.Dispose();
        encoder?.Release();
        encoder?.Dispose();
    }
}
