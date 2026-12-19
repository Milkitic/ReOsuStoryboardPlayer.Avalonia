using System;
using System.Runtime.InteropServices;
using FFmpeg.AutoGen.Abstractions;
using static FFmpeg.AutoGen.Bindings.DynamicallyLinked.DynamicallyLinkedBindings;

namespace ReOsuStoryboardPlayer.Avalonia.Desktop.ServiceImplement.Export;

internal static unsafe class MediaBuffer
{
    internal static int Check(int result, string operation)
    {
        if (result >= 0)
            return result;
        byte* error = stackalloc byte[256];
        var detail = av_strerror(result, error, 256) < 0
            ? result.ToString() : Marshal.PtrToStringUTF8((nint)error);
        throw new InvalidOperationException($"{operation}: {detail}");
    }

    internal static T* Require<T>(T* pointer) where T : unmanaged
        => pointer == null ? throw new OutOfMemoryException() : pointer;

    internal static void Free(AVFrame* frame) => av_frame_free(&frame);
    internal static void Free(AVPacket* packet) => av_packet_free(&packet);
    internal static void Free(AVCodecContext* codec) => avcodec_free_context(&codec);

    internal static AVFrame* VideoFrame(int width, int height, AVPixelFormat format)
    {
        var frame = Require(av_frame_alloc());
        frame->width = width;
        frame->height = height;
        frame->format = (int)format;
        frame->colorspace = format == AVPixelFormat.AV_PIX_FMT_BGRA
            ? AVColorSpace.AVCOL_SPC_RGB : AVColorSpace.AVCOL_SPC_BT709;
        frame->color_range = format == AVPixelFormat.AV_PIX_FMT_BGRA
            ? AVColorRange.AVCOL_RANGE_JPEG : AVColorRange.AVCOL_RANGE_MPEG;
        Allocate(frame);
        return frame;
    }

    internal static AVFrame* AudioFrame(int samples)
    {
        var frame = Require(av_frame_alloc());
        frame->nb_samples = samples;
        frame->sample_rate = AudioReader.SampleRate;
        frame->format = (int)AVSampleFormat.AV_SAMPLE_FMT_FLTP;
        av_channel_layout_default(&frame->ch_layout, 2);
        Allocate(frame);
        return frame;
    }

    private static void Allocate(AVFrame* frame)
    {
        var result = av_frame_get_buffer(frame, 0);
        if (result < 0)
        {
            Free(frame);
            Check(result, "Allocate frame");
        }
    }
}
