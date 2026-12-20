using System;
using System.Collections.Generic;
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
    private D3D12VideoBridge bridge;
    private Queue<nint> pendingTextures;
    private SwsContext* converter;
    private AVFrame* pixels;
    private AVFrame* yuv;
    private AVFrame* hardware;
    internal AVCodecContext* Context { get; private set; }

    internal bool UsesGpuConversion => processor != null;

    internal static VideoTrack Open(OffscreenStoryboard scene, VideoExportOptions options, VideoEncoder encoder, ILogger logger)
    {
        try { return Create(scene, options, encoder, logger, direct: true); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogInformation(ex, "GPU conversion unavailable, retrying {Encoder} with software conversion", encoder);
        }
        return Create(scene, options, encoder, logger, direct: false);
    }

    private static VideoTrack Create(OffscreenStoryboard scene, VideoExportOptions options, VideoEncoder encoder,
        ILogger logger, bool direct)
    {
        var video = new VideoTrack();
        try
        {
            video.Initialize(options, encoder, logger, direct);
            // Some drivers validate the actual input surface only on the first submission.
            // Keep that frame in the encoder, before committing to an MP4 stream or reading audio.
            video.Submit(scene, 0, options.StartMs);
            if (direct)
                logger.LogInformation("Offscreen export renderer: ANGLE, Direct3D 11 NV12, {Encoder}", encoder);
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
        var format = encoder == VideoEncoder.Software && (hevc || !direct)
            ? AVPixelFormat.AV_PIX_FMT_YUV420P : AVPixelFormat.AV_PIX_FMT_NV12;
        context->pix_fmt = format;
        switch (encoder)
        {
            case VideoEncoder.MediaFoundation:
                Check(av_opt_set_int(context->priv_data, "hw_encoding", 1, 0), "Enable Windows hardware encoding");
                break;
            case VideoEncoder.Direct3D12:
                InitializeDirect3D(context, direct);
                hardware = Require(av_frame_alloc());
                break;
            case VideoEncoder.Software:
                Check(av_opt_set(context->priv_data, "preset", "veryfast", 0), "Configure software encoder");
                break;
        }
        if (direct)
        {
            processor = new D3D11VideoProcessor();
            processor.Open(context, encoder);
            if (encoder == VideoEncoder.Direct3D12)
            {
                bridge = new D3D12VideoBridge();
                bridge.Open(context, processor);
            }
            else if (encoder == VideoEncoder.Software)
            {
                // x264 accepts NV12 natively. x265 needs separate U and V planes.
                yuv = VideoFrame(options.Width, options.Height, format);
                if (hevc)
                {
                    converter = Require(sws_alloc_context());
                    pixels = VideoFrame(options.Width, options.Height, AVPixelFormat.AV_PIX_FMT_NV12);
                }
            }
            else
                processor.Attach(context, encoder == VideoEncoder.Intel);
            canvas.CreateDirect(processor, options);
            if (encoder == VideoEncoder.Intel)
                hardware = Require(av_frame_alloc());
            if (encoder == VideoEncoder.MediaFoundation)
                pendingTextures = new();
        }
        Check(avcodec_open2(context, codec, null), $"Start {encoder} encoder");
        if (direct) return;
        converter = Require(sws_alloc_context());
        pixels = VideoFrame(options.Width, options.Height, AVPixelFormat.AV_PIX_FMT_BGRA);
        yuv = VideoFrame(options.Width, options.Height, format);
        canvas.CreateReadback(options, (nint)pixels->data[0], pixels->linesize[0], logger);
    }

    internal void Submit(OffscreenStoryboard scene, int index, double timeMs)
    {
        canvas.Render(scene, timeMs);
        var frame = Convert(index);
        frame->pts = index;
        frame->duration = 1;
        Check(avcodec_send_frame(Context, frame), "Submit video frame");
        // MF wraps the DXGI texture in a sample and may release the AVFrame before the
        // asynchronous transform finishes. Keep the pool entry reserved until its packet arrives.
        pendingTextures?.Enqueue((nint)Require(av_buffer_ref(frame->buf[0])));
    }

    internal void PacketReceived()
    {
        if (pendingTextures != null && pendingTextures.TryDequeue(out var address))
        {
            var buffer = (AVBufferRef*)address;
            av_buffer_unref(&buffer);
        }
    }

    // D3D12VA only accepts hardware surfaces.
    private static void InitializeDirect3D(AVCodecContext* context, bool shared)
    {
        Check(av_hwdevice_ctx_create(&context->hw_device_ctx, AVHWDeviceType.AV_HWDEVICE_TYPE_D3D12VA,
            null, null, 0), "Create Direct3D 12 device");
        context->hw_frames_ctx = Require(av_hwframe_ctx_alloc(context->hw_device_ctx));
        var pool = (AVHWFramesContext*)context->hw_frames_ctx->data;
        pool->format = context->pix_fmt = AVPixelFormat.AV_PIX_FMT_D3D12;
        pool->sw_format = AVPixelFormat.AV_PIX_FMT_NV12;
        pool->width = context->width;
        pool->height = context->height;
        if (shared) D3D12VideoBridge.Share(pool);
        Check(av_hwframe_ctx_init(context->hw_frames_ctx), "Prepare Direct3D 12 frames");
    }

    private AVFrame* Convert(int index)
    {
        if (Context->pix_fmt == AVPixelFormat.AV_PIX_FMT_D3D12)
        {
            av_frame_unref(hardware);
            Check(av_hwframe_get_buffer(Context->hw_frames_ctx, hardware, 0), "Allocate Direct3D 12 frame");
            if (bridge != null)
                bridge.Convert(hardware, processor, index);
            else
                Check(av_hwframe_transfer_data(hardware, Scale(), 0), "Upload Direct3D 12 frame");
            return hardware;
        }

        if (processor == null)
            return Scale();

        var texture = processor.Convert(index);
        if (Context->pix_fmt == AVPixelFormat.AV_PIX_FMT_D3D11)
            return texture;
        if (Context->pix_fmt == AVPixelFormat.AV_PIX_FMT_QSV)
        {
            av_frame_unref(hardware);
            hardware->hw_frames_ctx = Require(av_buffer_ref(Context->hw_frames_ctx));
            hardware->format = (int)Context->pix_fmt;
            Check(av_hwframe_map(hardware, texture, D3D11VideoProcessor.MapFlags), "Map Quick Sync input");
            hardware->width = Context->width;
            hardware->height = Context->height;
            return hardware;
        }

        // Software encoders still need system memory. Download 1.5 bytes/pixel instead of BGRA's 4.
        var readback = pixels == null ? yuv : pixels;
        Check(av_frame_make_writable(readback), "Prepare NV12 readback");
        Check(av_hwframe_transfer_data(readback, texture, 0), "Read NV12 frame");
        return converter == null ? yuv : Scale();
    }

    private AVFrame* Scale()
    {
        Check(av_frame_make_writable(yuv), "Prepare video frame");
        Check(sws_scale_frame(converter, yuv, pixels), "Convert storyboard colors");
        return yuv;
    }

    public void Dispose()
    {
        // ANGLE borrows the texture and FFmpeg device. Tear down the EGL display before releasing either.
        canvas.Dispose();
        Free(Context);
        while (pendingTextures?.Count > 0) PacketReceived();
        Free(hardware);
        bridge?.Dispose();
        processor?.Dispose();
        Free(yuv);
        Free(pixels);
        var sws = converter;
        sws_free_context(&sws);
    }
}
