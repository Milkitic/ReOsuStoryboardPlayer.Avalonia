using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Android.Media;
using Injectio.Attributes;
using Microsoft.Extensions.Logging;
using ReOsuStoryboardPlayer.Avalonia.Models;
using ReOsuStoryboardPlayer.Avalonia.Services.Export;
using ReOsuStoryboardPlayer.Avalonia.Services.Storyboards;
using ReOsuStoryboardPlayer.Avalonia.Utils.SimpleFileSystem;

namespace ReOsuStoryboardPlayer.Avalonia.Android.ServiceImplement.Export;

[RegisterSingleton<IVideoExporter>]
public sealed class AndroidVideoExporter(StoryboardLoader loader, ILogger<AndroidVideoExporter> logger) : IVideoExporter
{
    public VideoExportTarget Target => VideoExportTarget.StorageFile;

    public Task ExportAsync(StoryboardInstance storyboard, StoryboardPlayerSetting settings, VideoExportOptions options,
        IProgress<VideoExportProgress> progress, CancellationToken cancellationToken)
    {
        options.Validate();
        var destination = options.OutputFile ?? throw new ArgumentException("Choose an MP4 document to save.");
        var wide = settings.UseWidescreen(storyboard.Info.IsWidescreenStoryboard);
        var quality = settings.FilterQuality;
        var antialias = settings.AntiAliasing;
        return Task.Run(async () =>
        {
            var cache = global::Android.App.Application.Context.CacheDir.AbsolutePath;
            var temp = Path.Combine(cache, $"{Guid.NewGuid():N}.mp4");
            var song = options.IncludeAudio ? Path.ChangeExtension(temp, ".audio") : null;
            try
            {
                if (song != null)
                {
                    using var music = await SimpleIO.OpenRead(storyboard.FileSystemFolder, storyboard.Info.audio_file_path);
                    await using var file = File.Create(song);
                    await music.CopyToAsync(file, cancellationToken);
                }

                using var scene = await loader.LoadForExport(storyboard, quality, antialias, wide, cancellationToken);
                // Keep EGL and all drawing on this worker until the encoder surface has been released.
                Render(scene, options, song, temp, progress, cancellationToken);

                // The provider may be a non-seekable stream. Only open it after the trailer is complete.
                cancellationToken.ThrowIfCancellationRequested();
                await using var source = File.OpenRead(temp);
                await using var target = await destination.OpenWriteAsync();
                if (target.CanSeek)
                    target.SetLength(0);
                await source.CopyToAsync(target);
                await target.FlushAsync();
            }
            finally
            {
                DeleteTemp(temp);
                if (song != null) DeleteTemp(song);
            }
        }, cancellationToken);
    }

    private void Render(OffscreenStoryboard scene, VideoExportOptions options, string song, string path,
        IProgress<VideoExportProgress> progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var muxer = new MediaMuxer(path, MuxerOutputType.Mpeg4);
        try
        {
            using var audio = song == null ? null : new AacEncoder();
            audio?.Prepare(muxer, song, options, token);
            using var video = AndroidVideoEncoder.Open(options, logger);
            video.Write(muxer, scene, audio, options, progress, token);
        }
        finally { muxer.Release(); }
    }

    private void DeleteTemp(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) { logger.LogWarning(ex, "Could not remove temporary export {Path}", path); }
    }
}
