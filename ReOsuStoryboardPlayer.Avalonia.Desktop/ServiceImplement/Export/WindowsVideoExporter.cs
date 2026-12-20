using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using ReOsuStoryboardPlayer.Avalonia.Models;
using ReOsuStoryboardPlayer.Avalonia.Services.Export;
using ReOsuStoryboardPlayer.Avalonia.Services.Storyboards;
using ReOsuStoryboardPlayer.Avalonia.Utils.SimpleFileSystem;

namespace ReOsuStoryboardPlayer.Avalonia.Desktop.ServiceImplement.Export;

internal sealed class WindowsVideoExporter(StoryboardLoader loader, ILogger<WindowsVideoExporter> logger) : IVideoExporter
{
    public VideoExportTarget Target => VideoExportTarget.LocalPath;

    private static readonly VideoEncoder[] AutomaticOrder =
    [
        VideoEncoder.Nvidia, VideoEncoder.Amd, VideoEncoder.Intel,
        VideoEncoder.MediaFoundation, VideoEncoder.Direct3D12, VideoEncoder.Software
    ];

    public Task ExportAsync(StoryboardInstance storyboard, StoryboardPlayerSetting settings,
        VideoExportOptions options, IProgress<VideoExportProgress> progress, CancellationToken cancellationToken)
    {
        options.Validate();
        var quality = settings.FilterQuality;
        var antialias = settings.AntiAliasing;
        var wide = settings.UseWidescreen(storyboard.Info.IsWidescreenStoryboard);
        var output = Path.GetFullPath(options.OutputPath);
        var overwrite = File.Exists(output);
        var temporary = Path.Combine(Path.GetDirectoryName(output)!, $".{Guid.NewGuid():N}.mp4");
        return Task.Run(async () =>
        {
            using var scene = await loader.LoadForExport(storyboard, quality, antialias, wide, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            using var audio = options.IncludeAudio
                ? await SimpleIO.OpenRead(storyboard.FileSystemFolder, storyboard.Info.audio_file_path)
                : null;
            try
            {
                Render(scene, audio, options, temporary, progress, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                // Only replace the chosen destination once the trailer and pending writes have succeeded.
                File.Move(temporary, output, overwrite);
            }
            catch
            {
                try { File.Delete(temporary); }
                catch (Exception ex) { logger.LogWarning(ex, "Could not remove partial export {Path}", temporary); }
                throw;
            }
        }, cancellationToken);
    }

    private void Render(OffscreenStoryboard scene, Stream audio, VideoExportOptions options, string path,
        IProgress<VideoExportProgress> progress, CancellationToken token)
    {
        using var reader = audio == null ? null : new AudioReader();
        reader?.Open(audio, options.StartMs);
        var total = options.FrameCount;
        foreach (var encoder in options.Encoder == VideoEncoder.Automatic ? AutomaticOrder : [options.Encoder])
        {
            token.ThrowIfCancellationRequested();
            VideoTrack track;
            try
            {
                // A registered codec can still fail to open on this adapter, driver or resolution.
                track = VideoTrack.Open(scene, options, encoder, logger);
            }
            catch (InvalidOperationException ex) when (encoder != VideoEncoder.Software)
            {
                if (options.Encoder != VideoEncoder.Automatic)
                {
                    logger.LogWarning(ex, "Cannot start the selected {Encoder} encoder", encoder);
                    throw new InvalidOperationException("The selected hardware encoder could not start with these settings. " +
                        "Check the graphics driver or try Automatic.", ex);
                }
                logger.LogInformation(ex, "Skipping unavailable {Encoder} encoder", encoder);
                continue;
            }

            using var video = track;
            using var writer = new Mp4Writer();
            writer.Open(path, video, reader != null);
            progress?.Report(new(encoder, 0, total));
            var lastProgress = Stopwatch.GetTimestamp();
            for (var index = 0; index < total; index++)
            {
                token.ThrowIfCancellationRequested();
                // Opening the track already submitted frame zero to verify the encoder.
                if (index != 0)
                    video.Submit(scene, index, options.TimeAt(index));
                writer.DrainVideo(video);
                if (reader != null)
                    writer.WriteAudio(reader, index + 1, options, token);
                if (index + 1 < total && Stopwatch.GetElapsedTime(lastProgress).TotalMilliseconds >= 100)
                {
                    progress?.Report(new(encoder, index + 1, total));
                    lastProgress = Stopwatch.GetTimestamp();
                }
            }
            writer.Finish(video);
            progress?.Report(new(encoder, total, total));
            return;
        }
    }
}
