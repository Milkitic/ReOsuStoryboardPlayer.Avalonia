using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices.JavaScript;
using System.Threading;
using System.Threading.Tasks;
using Injectio.Attributes;
using ReOsuStoryboardPlayer.Avalonia.Models;
using ReOsuStoryboardPlayer.Avalonia.Services.Export;
using ReOsuStoryboardPlayer.Avalonia.Services.Storyboards;
using ReOsuStoryboardPlayer.Avalonia.Utils.SimpleFileSystem;
using SkiaSharp;

namespace ReOsuStoryboardPlayer.Avalonia.Browser.ServiceImplement.Export;

[RegisterSingleton<IVideoExporter>]
public sealed partial class BrowserVideoExporter(StoryboardLoader loader) : IVideoExporter
{
    public VideoExportTarget Target => VideoExportTarget.Browser;

    public async Task ExportAsync(StoryboardInstance storyboard, StoryboardPlayerSetting settings,
        VideoExportOptions options, IProgress<VideoExportProgress> progress, CancellationToken cancellationToken)
    {
        options.Validate();
        cancellationToken.ThrowIfCancellationRequested();
        var acceleration = options.Encoder switch
        {
            VideoEncoder.Automatic => "no-preference",
            VideoEncoder.Hardware => "prefer-hardware",
            VideoEncoder.Software => "prefer-software",
            _ => throw new ArgumentException("Choose an available browser encoder.")
        };
        // The native save picker must open in the click handler, before the first asynchronous load.
        using var job = await Create(options.OutputPath, options.Width, options.Height, options.FramesPerSecond,
            options.VideoKbps * 1000, options.StartMs, options.EndMs, options.Codec == VideoCodec.Hevc, acceleration);
        if (job == null)
            throw new OperationCanceledException();

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (options.IncludeAudio)
            {
                using var stream = await SimpleIO.OpenRead(storyboard.FileSystemFolder, storyboard.Info.audio_file_path);
                using var audio = new MemoryStream();
                await stream.CopyToAsync(audio, cancellationToken);
                CopyData(job, audio.GetBuffer().AsSpan(0, (int)audio.Length));
                await AddAudio(job);
            }

            using var scene = await loader.LoadForExport(storyboard, settings.FilterQuality, settings.AntiAliasing,
                settings.UseWidescreen(storyboard.Info.IsWidescreenStoryboard), cancellationToken);
            using var bitmap = new SKBitmap(options.Width, options.Height, SKColorType.Rgba8888, SKAlphaType.Opaque);
            using var surface = SKSurface.Create(bitmap.Info, bitmap.GetPixels(), bitmap.RowBytes)
                ?? throw new InvalidOperationException("Cannot allocate a video frame. Try a smaller resolution.");

            await Start(job);
            var total = options.FrameCount;
            var lastProgress = Stopwatch.GetTimestamp();
            for (var frame = 0; frame < total; frame++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                scene.Draw(surface, options.Width, options.Height, options.TimeAt(frame));
                CopyData(job, bitmap.GetPixelSpan());
                await AddFrame(job, frame);
                if (Stopwatch.GetElapsedTime(lastProgress).TotalMilliseconds >= 50 || frame + 1 == total)
                {
                    progress.Report(new(options.Encoder, frame + 1, total));
                    // A fast encoder can resolve promises continuously. Let input and painting run too.
                    await Task.Delay(1, cancellationToken);
                    lastProgress = Stopwatch.GetTimestamp();
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
            await Finish(job);
        }
        catch
        {
            await Abort(job);
            throw;
        }
    }

    [JSImport("create", "videoExport")]
    private static partial Task<JSObject> Create(string name, int width, int height, int fps, int bitrate,
        int startMs, int endMs, bool hevc, string acceleration);

    // A WebAssembly memory view is only valid during a synchronous JS call.
    [JSImport("copyData", "videoExport")]
    private static partial void CopyData(JSObject job, [JSMarshalAs<JSType.MemoryView>] Span<byte> data);

    [JSImport("addAudio", "videoExport")]
    private static partial Task AddAudio(JSObject job);

    [JSImport("start", "videoExport")]
    private static partial Task Start(JSObject job);

    [JSImport("addFrame", "videoExport")]
    private static partial Task AddFrame(JSObject job, int frame);

    [JSImport("finish", "videoExport")]
    private static partial Task Finish(JSObject job);

    [JSImport("abort", "videoExport")]
    private static partial Task Abort(JSObject job);
}
