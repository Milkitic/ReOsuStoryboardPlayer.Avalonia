using System;
using System.IO;
using System.IO.Compression;
using System.Threading;
using System.Threading.Tasks;
using FFmpeg.AutoGen.Abstractions;
using Microsoft.Extensions.Logging.Abstractions;
using ReOsuStoryboardPlayer.Avalonia.Desktop.ServiceImplement.Export;
using ReOsuStoryboardPlayer.Avalonia.Models;
using ReOsuStoryboardPlayer.Avalonia.Services.Export;
using ReOsuStoryboardPlayer.Avalonia.Services.Storyboards;
using ReOsuStoryboardPlayer.Avalonia.Utils.SimpleFileSystem.Impl.Zip;
using SkiaSharp;
using Xunit;
using static FFmpeg.AutoGen.Bindings.DynamicallyLinked.DynamicallyLinkedBindings;

namespace ReOsuStoryboardPlayer.Avalonia.Desktop.Tests;

public sealed class Mp4ExportTests : IDisposable
{
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("ReOsuExport-");
    private readonly StoryboardLoader loader = new(NullLogger<StoryboardLoader>.Instance, null, null, null, null);
    private readonly StoryboardPlayerSetting settings = new();
    private VideoExportOptions Options => new(Path.Combine(directory.FullName, "测试 clip.mp4"), 320, 240,
        30, 1000, 100, 300, VideoCodec.H264, VideoEncoder.Software, true);

    public void Dispose() => directory.Delete(true);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExportFromArchiveProducesAPlayableClipWithoutAWindow(bool audio)
    {
        using var source = await LoadSource();
        var exporter = new WindowsVideoExporter(loader, NullLogger<WindowsVideoExporter>.Instance);
        var options = Options with { IncludeAudio = audio };
        await exporter.ExportAsync(source, settings, options, null, default);
        AssertStreams(options);
        Assert.Single(directory.GetFiles());
    }

    private static unsafe void AssertStreams(VideoExportOptions options)
    {
        AVFormatContext* input = null;
        Assert.True(avformat_open_input(&input, options.OutputPath, null, null) >= 0);
        try
        {
            Assert.True(avformat_find_stream_info(input, null) >= 0);
            Assert.Equal(options.IncludeAudio ? 2u : 1u, input->nb_streams);
            var video = input->streams[0];
            Assert.Equal(AVCodecID.AV_CODEC_ID_H264, video->codecpar->codec_id);
            Assert.Equal(options.Width, video->codecpar->width);
            Assert.Equal(options.Height, video->codecpar->height);
            Assert.Equal(options.FrameCount, video->nb_frames);
            Assert.Equal(0, video->start_time);
            var milliseconds = new AVRational { num = 1, den = 1000 };
            Assert.Equal(200, av_rescale_q(video->duration, video->time_base, milliseconds));
            if (options.IncludeAudio)
            {
                var audio = input->streams[1];
                Assert.Equal(AVCodecID.AV_CODEC_ID_AAC, audio->codecpar->codec_id);
                Assert.Equal(48000, audio->codecpar->sample_rate);
                Assert.Equal(0, audio->start_time);
                Assert.Equal(200, av_rescale_q(audio->duration, audio->time_base, milliseconds));
            }
        }
        finally
        {
            avformat_close_input(&input);
        }
    }

    [Fact]
    public async Task CancellingAfterTheHeaderPreservesTheDestinationAndRemovesPartialOutput()
    {
        using var source = await LoadSource();
        var exporter = new WindowsVideoExporter(loader, NullLogger<WindowsVideoExporter>.Instance);
        using var cancellation = new CancellationTokenSource();
        File.WriteAllText(Options.OutputPath, "original");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => exporter.ExportAsync(source, settings, Options,
            new CancelOnProgress(cancellation), cancellation.Token));
        Assert.Equal("original", File.ReadAllText(Options.OutputPath));
        Assert.Single(directory.GetFiles());
    }

    private sealed class CancelOnProgress(CancellationTokenSource cancellation) : IProgress<VideoExportProgress>
    {
        public void Report(VideoExportProgress value) => cancellation.Cancel();
    }

    [Fact]
    public async Task OffscreenRendererSamplesTheRequestedTimeAndCanReopenTheSource()
    {
        using var source = await LoadSource();
        using var surface = SKSurface.Create(new SKImageInfo(320, 240));
        for (var pass = 0; pass < 2; pass++)
        {
            using var scene = await loader.LoadForExport(source, StoryboardFilterQuality.Low, false, false, default);
            scene.Draw(surface, 320, 240, 100);
            using var first = surface.PeekPixels();
            Assert.Equal(SKColors.Red, first.GetPixelColor(160, 120));
            scene.Draw(surface, 320, 240, 200);
            using var second = surface.PeekPixels();
            Assert.Equal(SKColors.Blue, second.GetPixelColor(160, 120));
        }
    }

    private async Task<StoryboardInstance> LoadSource()
    {
        using var data = new MemoryStream();
        using (var zip = new ZipArchive(data, ZipArchiveMode.Create, true))
        {
            using (var osu = zip.CreateEntry("Test [Normal].osu").Open())
                osu.Write("osu file format v14\n\n[General]\nAudioFilename: song.wav\nMode: 0\n\n[Events]\n"u8);
            using (var osb = zip.CreateEntry("scene.osb").Open())
                osb.Write("[Events]\nSprite,Foreground,Centre,\"box.png\",320,240\n S,0,0,400,20\n C,0,0,199,255,0,0\n C,0,200,400,0,0,255\n"u8);
            using (var image = zip.CreateEntry("box.png").Open())
            using (var surface = SKSurface.Create(new SKImageInfo(8, 8)))
            {
                surface.Canvas.Clear(SKColors.White);
                using var snapshot = surface.Snapshot();
                using var png = snapshot.Encode(SKEncodedImageFormat.Png, 100);
                png.SaveTo(image);
            }
            // 250 ms of mono PCM at 8 kHz. The last 50 ms of the clip needs silence padding.
            using var wave = new BinaryWriter(zip.CreateEntry("song.wav").Open());
            wave.Write("RIFF"u8);
            wave.Write(4036);
            wave.Write("WAVEfmt "u8);
            wave.Write(16);
            wave.Write((short)1);
            wave.Write((short)1);
            wave.Write(8000);
            wave.Write(16000);
            wave.Write((short)2);
            wave.Write((short)16);
            wave.Write("data"u8);
            wave.Write(4000);
            for (var i = 0; i < 2000; i++)
                wave.Write((short)(10000 * Math.Sin(i * 0.3)));
        }
        var folder = await ZipFileSystemBuilder.LoadFromZipFileBytes(data.ToArray());
        var info = await BeatmapFolderInfoEx.Parse(folder, "", null, settings);
        var objects = await StoryboardParserHelper.GetStoryboardObjects(folder, info.osb_file_path);
        return new StoryboardInstance(folder, default, info, objects, null);
    }
}
