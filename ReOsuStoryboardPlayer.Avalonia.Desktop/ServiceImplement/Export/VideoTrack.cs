using System;
using FFmpeg.AutoGen.Abstractions;
using Microsoft.Extensions.Logging;
using ReOsuStoryboardPlayer.Avalonia.Services.Export;
using static FFmpeg.AutoGen.Bindings.DynamicallyLinked.DynamicallyLinkedBindings;
using static ReOsuStoryboardPlayer.Avalonia.Desktop.ServiceImplement.Export.MediaBuffer;

namespace ReOsuStoryboardPlayer.Avalonia.Desktop.ServiceImplement.Export;

internal sealed unsafe class VideoTrack : IDisposable
{
    private readonly OffscreenCanvas canvas = new();
    private D3D11VideoProcessor processor;
    private SwsContext* converter;
    private AVFrame* pixels;
    private AVFrame* yuv;
    private AVFrame* hardware;
    internal AVCodecContext* Context { get; private set; }

    internal static VideoTrack Open(VideoExportOptions options, VideoEncoder encoder, ILogger logger)
    {
        if (encoder == VideoEncoder.Nvidia)
        {
            try { return Create(options, encoder, logger, direct: true); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                logger.LogInformation(ex, "Direct3D 11 export unavailable, retrying NVENC with system memory");
            }
        }
        return Create(options, encoder, logger, direct: false);
    }

    private static VideoTrack Create(VideoExportOptions options, VideoEncoder encoder, ILogger logger, bool direct)
    {
        var video = new VideoTrack();
        try
        {
            video.Initialize(options, encoder, logger, direct);
            return video;
        }
        catch
        {
            video.Dispose();
            throw;
        }
    }

    private void Initialize(VideoExportOptions options, VideoEncoder encoder, ILogger logger, bool direct)
    {
        var hevc = options.Codec == VideoCodec.Hevc;
        var name = encoder switch
        {
            VideoEncoder.Nvidia => hevc ? "hevc_nvenc" : "h264_nvenc",
            VideoEncoder.Amd => hevc ? "hevc_amf" : "h264_amf",
            VideoEncoder.Intel => hevc ? "hevc_qsv" : "h264_qsv",
            VideoEncoder.Direct3D12 => hevc ? "hevc_d3d12va" : "h264_d3d12va",
            VideoEncoder.MediaFoundation => hevc ? "hevc_mf" : "h264_mf",
            VideoEncoder.Software => hevc ? "libx265" : "libx264",
            _ => throw new ArgumentOutOfRangeException(nameof(encoder))
        };

        var codec = avcodec_find_encoder_by_name(name);
        if (codec == null)
            throw new InvalidOperationException($"{encoder} does not support this codec in this build.");
        var context = Context = Require(avcodec_alloc_context3(codec));
        context->width = options.Width;
        context->height = options.Height;
        context->bit_rate = options.VideoKbps * 1000L;
        context->time_base = new AVRational { num = 1, den = options.FramesPerSecond };
        context->framerate = new AVRational { num = options.FramesPerSecond, den = 1 };
        context->gop_size = options.FramesPerSecond * 2;
        context->max_b_frames = 0;
        context->colorspace = AVColorSpace.AVCOL_SPC_BT709;
        context->color_range = AVColorRange.AVCOL_RANGE_MPEG;
        context->flags |= ffmpeg.AV_CODEC_FLAG_GLOBAL_HEADER;
        var format = encoder == VideoEncoder.Software ? AVPixelFormat.AV_PIX_FMT_YUV420P : AVPixelFormat.AV_PIX_FMT_NV12;
        context->pix_fmt = format;
        switch (encoder)
        {
            case VideoEncoder.Nvidia when direct:
                processor = new D3D11VideoProcessor();
                processor.Open(context);
                canvas.CreateDirect(processor, options);
                hardware = Require(av_frame_alloc());
                // Probe the whole blit before opening the MP4 so an unsupported adapter can fall back.
                Convert(0);
                break;
            case VideoEncoder.MediaFoundation:
                Check(av_opt_set_int(context->priv_data, "hw_encoding", 1, 0), "Enable Windows hardware encoding");
                break;
            case VideoEncoder.Direct3D12:
                InitializeDirect3D(context);
                hardware = Require(av_frame_alloc());
                break;
            case VideoEncoder.Software:
                Check(av_opt_set(context->priv_data, "preset", "veryfast", 0), "Configure software encoder");
                break;
        }
        Check(avcodec_open2(context, codec, null), $"Start {encoder} encoder");
        if (direct)
        {
            logger.LogInformation("Offscreen export renderer: ANGLE, Direct3D 11 NV12, NVENC");
            return;
        }
        converter = Require(sws_alloc_context());
        pixels = VideoFrame(options.Width, options.Height, AVPixelFormat.AV_PIX_FMT_BGRA);
        yuv = VideoFrame(options.Width, options.Height, format);
        canvas.CreateReadback(options, (nint)pixels->data[0], pixels->linesize[0], logger);
    }

    internal void Render(OffscreenStoryboard storyboard, double timeMs) => canvas.Render(storyboard, timeMs);

    // D3D12VA only accepts hardware surfaces.
    private static void InitializeDirect3D(AVCodecContext* context)
    {
        Check(av_hwdevice_ctx_create(&context->hw_device_ctx, AVHWDeviceType.AV_HWDEVICE_TYPE_D3D12VA,
            null, null, 0), "Create Direct3D 12 device");
        context->hw_frames_ctx = Require(av_hwframe_ctx_alloc(context->hw_device_ctx));
        var pool = (AVHWFramesContext*)context->hw_frames_ctx->data;
        pool->format = context->pix_fmt = AVPixelFormat.AV_PIX_FMT_D3D12;
        pool->sw_format = AVPixelFormat.AV_PIX_FMT_NV12;
        pool->width = context->width;
        pool->height = context->height;
        Check(av_hwframe_ctx_init(context->hw_frames_ctx), "Prepare Direct3D 12 frames");
    }

    internal AVFrame* Convert(int index)
    {
        if (processor == null)
        {
            Check(av_frame_make_writable(yuv), "Prepare video frame");
            Check(sws_scale_frame(converter, yuv, pixels), "Convert storyboard colors");
        }
        var frame = yuv;
        if (hardware != null)
        {
            av_frame_unref(hardware);
            Check(av_hwframe_get_buffer(Context->hw_frames_ctx, hardware, 0), "Allocate Direct3D frame");
            if (processor != null)
                processor.Convert(hardware, index);
            else
                Check(av_hwframe_transfer_data(hardware, yuv, 0), "Upload Direct3D 12 frame");
            frame = hardware;
        }
        frame->pts = index;
        frame->duration = 1;
        return frame;
    }

    public void Dispose()
    {
        // ANGLE borrows the texture and FFmpeg device. Tear down the EGL display before releasing either.
        canvas.Dispose();
        processor?.Dispose();
        Free(Context);
        Free(hardware);
        Free(yuv);
        Free(pixels);
        var sws = converter;
        sws_free_context(&sws);
    }
}
