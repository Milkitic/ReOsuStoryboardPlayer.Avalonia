using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
    [InlineData(VideoCodec.H264, true)]
    [InlineData(VideoCodec.H264, false)]
    [InlineData(VideoCodec.Hevc, true)]
    public async Task ExportFromArchiveProducesAPlayableClipWithoutAWindow(VideoCodec codec, bool audio)
    {
        using var source = await LoadSource();
        var exporter = new WindowsVideoExporter(loader, NullLogger<WindowsVideoExporter>.Instance);
        var options = Options with { Codec = codec, IncludeAudio = audio };
        await exporter.ExportAsync(source, settings, options, null, default);
        AssertStreams(options);
        Assert.Single(directory.GetFiles());
    }

    public static IEnumerable<object[]> HardwareCases()
    {
        (string Flag, VideoEncoder Encoder)[] devices =
        [
            ("NVENC", VideoEncoder.Nvidia), ("QSV", VideoEncoder.Intel), ("AMF", VideoEncoder.Amd),
            ("MF", VideoEncoder.MediaFoundation), ("D3D12", VideoEncoder.Direct3D12)
        ];
        foreach (var (flag, encoder) in devices)
        {
            if (Environment.GetEnvironmentVariable($"REOSU_TEST_{flag}") != "1") continue;
            yield return [encoder, VideoCodec.H264];
            yield return [encoder, VideoCodec.Hevc];
        }
    }

    private sealed class HardwareTheoryAttribute : TheoryAttribute
    {
        public HardwareTheoryAttribute()
        {
            if (!HardwareCases().Any())
                Skip = "Set REOSU_TEST_NVENC, REOSU_TEST_QSV, REOSU_TEST_AMF, REOSU_TEST_MF or REOSU_TEST_D3D12 to 1.";
        }
    }

    [HardwareTheory]
    [MemberData(nameof(HardwareCases))]
    public async Task HardwareEncoderPreservesFrameOrderOrientationAndBt709(VideoEncoder encoder, VideoCodec codec)
    {
        using var source = await LoadSource();
        var options = Options with
        {
            // 360 requires a 368-line backing texture on the Quick Sync path.
            Encoder = encoder, Codec = codec, Width = 640, Height = 360, FramesPerSecond = 60, VideoKbps = 5000
        };
        using (var scene = await loader.LoadForExport(source, StoryboardFilterQuality.Low, false, false, default))
        using (var video = VideoTrack.Open(scene, options, encoder, NullLogger.Instance))
        {
            // A valid MP4 alone would also pass on the slower compatibility path.
            Assert.True(video.UsesGpuConversion);
            unsafe
            {
                Assert.Equal(encoder switch
                {
                    VideoEncoder.Intel => AVPixelFormat.AV_PIX_FMT_QSV,
                    VideoEncoder.Direct3D12 => AVPixelFormat.AV_PIX_FMT_D3D12,
                    _ => AVPixelFormat.AV_PIX_FMT_D3D11
                }, video.Context->pix_fmt);
            }
        }

        // Reopen the device, then inspect what the decoder actually receives, including delayed frames.
        var exporter = new WindowsVideoExporter(loader, NullLogger<WindowsVideoExporter>.Instance);
        await exporter.ExportAsync(source, settings, options, null, default);
        AssertStreams(options);
    }

    private static unsafe void AssertFrames(AVFormatContext* input, int expected)
    {
        var parameters = input->streams[0]->codecpar;
        var codec = avcodec_find_decoder(parameters->codec_id);
        Assert.True(codec != null);
        var decoder = avcodec_alloc_context3(codec);
        var packet = av_packet_alloc();
        var frame = av_frame_alloc();
        try
        {
            Assert.True(decoder != null && packet != null && frame != null);
            Assert.True(avcodec_parameters_to_context(decoder, parameters) >= 0);
            Assert.True(avcodec_open2(decoder, codec, null) >= 0);
            var count = 0;
            while (true)
            {
                var end = av_read_frame(input, packet) < 0;
                if (end || packet->stream_index == 0)
                {
                    Assert.True(avcodec_send_packet(decoder, end ? null : packet) >= 0);
                    int status;
                    while ((status = avcodec_receive_frame(decoder, frame)) == 0)
                    {
                        AssertFrame(frame, count < expected / 2);
                        count++;
                    }
                    Assert.Equal(end ? ffmpeg.AVERROR_EOF : ffmpeg.AVERROR(ffmpeg.EAGAIN), status);
                }
                av_packet_unref(packet);
                if (end) break;
            }
            Assert.Equal(expected, count);
        }
        finally
        {
            av_frame_free(&frame);
            av_packet_free(&packet);
            avcodec_free_context(&decoder);
        }
    }

    private static unsafe void AssertFrame(AVFrame* frame, bool red)
    {
        Assert.Equal((int)AVPixelFormat.AV_PIX_FMT_YUV420P, frame->format);
        var x = frame->width / 2;
        var y = frame->height / 2;
        var (luma, u, v) = red ? (63, 102, 240) : (32, 240, 118);
        Assert.InRange((int)frame->data[0][y * frame->linesize[0] + x], luma - 4, luma + 4);
        Assert.InRange((int)frame->data[1][y / 2 * frame->linesize[1] + x / 2], u - 4, u + 4);
        Assert.InRange((int)frame->data[2][y / 2 * frame->linesize[2] + x / 2], v - 4, v + 4);
        // A white marker above the central square distinguishes the GL and D3D origins.
        Assert.InRange((int)frame->data[0][y / 2 * frame->linesize[0] + x], 231, 239);
        Assert.InRange((int)frame->data[0][3 * y / 2 * frame->linesize[0] + x], 12, 20);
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
            Assert.Equal(options.Codec == VideoCodec.H264 ? AVCodecID.AV_CODEC_ID_H264 : AVCodecID.AV_CODEC_ID_HEVC,
                video->codecpar->codec_id);
            Assert.Equal(options.Width, video->codecpar->width);
            Assert.Equal(options.Height, video->codecpar->height);
            Assert.Equal(options.FrameCount, video->nb_frames);
            Assert.Equal(0, video->start_time);
            var milliseconds = new AVRational { num = 1, den = 1000 };
            Assert.Equal(200, av_rescale_q(video->duration, video->time_base, milliseconds));
            AssertFrames(input, options.FrameCount);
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
                osb.Write("[Events]\nSprite,Foreground,Centre,\"box.png\",320,240\n S,0,0,400,20\n C,0,0,199,255,0,0\n C,0,200,400,0,0,255\nSprite,Foreground,Centre,\"box.png\",320,120\n S,0,0,400,4\n"u8);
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
