using System;
using ReOsuStoryboardPlayer.Avalonia.Services.Export;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Direct3D11;
using Windows.Win32.Graphics.Dxgi.Common;
using FF = FFmpeg.AutoGen.Abstractions;
using static FFmpeg.AutoGen.Bindings.DynamicallyLinked.DynamicallyLinkedBindings;
using static ReOsuStoryboardPlayer.Avalonia.Desktop.ServiceImplement.Export.MediaBuffer;
using static Windows.Win32.Graphics.Direct3D11.D3D11_BIND_FLAG;
using static Windows.Win32.Graphics.Direct3D11.D3D11_VIDEO_PROCESSOR_NOMINAL_RANGE;

namespace ReOsuStoryboardPlayer.Avalonia.Desktop.ServiceImplement.Export;

// ANGLE and the video processor share FFmpeg's device and immediate context on the export thread.
// ANGLE always draws to one RGB texture. Each blit targets a free NV12 texture from FFmpeg's pool.
internal sealed unsafe class D3D11VideoProcessor : IDisposable
{
    private ID3D11VideoDevice* video;
    private ID3D11VideoContext* context;
    private ID3D11Texture2D* texture;
    private ID3D11VideoProcessorEnumerator* enumerator;
    private ID3D11VideoProcessor* processor;
    private ID3D11VideoProcessorInputView* input;
    private FF.AVBufferRef* deviceRef;
    private FF.AVBufferRef* frames;
    private FF.AVFrame* result;

    internal nint Device { get; private set; }
    internal nint Texture => (nint)texture;

    internal void Open(FF.AVCodecContext* codec, VideoEncoder encoder)
    {
        // On hybrid systems the encoder may live on a different adapter than the display.
        var vendor = encoder switch
        {
            VideoEncoder.Nvidia => "0x10de",
            VideoEncoder.Intel => "0x8086",
            VideoEncoder.Amd => "0x1002",
            _ => null
        };
        FF.AVDictionary* options = null;
        try
        {
            if (vendor != null)
                Check(av_dict_set(&options, "vendor_id", vendor, 0), "Select encoding adapter");
            fixed (FF.AVBufferRef** slot = &deviceRef)
                Check(av_hwdevice_ctx_create(slot, FF.AVHWDeviceType.AV_HWDEVICE_TYPE_D3D11VA,
                    null, options, 0), "Create Direct3D 11 device");
        }
        finally { av_dict_free(&options); }

        // FFmpeg owns the device and both video interfaces for the lifetime of deviceRef.
        var device = (FF.AVD3D11VADeviceContext*)((FF.AVHWDeviceContext*)deviceRef->data)->hwctx;
        Device = (nint)device->device;
        video = (ID3D11VideoDevice*)device->video_device;
        context = (ID3D11VideoContext*)device->video_context;
        if (video == null || context == null)
            throw new InvalidOperationException("Direct3D video processing is unavailable.");

        // Quick Sync needs aligned backing textures and a separate visible crop.
        var width = encoder == VideoEncoder.Intel ? (codec->width + 15) & ~15 : codec->width;
        var height = encoder == VideoEncoder.Intel ? (codec->height + 15) & ~15 : codec->height;
        if (encoder != VideoEncoder.Direct3D12)
            CreatePool(width, height);

        var rgb = new D3D11_TEXTURE2D_DESC
        {
            Width = (uint)codec->width, Height = (uint)codec->height,
            Format = DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM,
            MipLevels = 1, ArraySize = 1, SampleDesc = new() { Count = 1 },
            BindFlags = D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE
        };
        fixed (ID3D11Texture2D** result = &texture)
            ((ID3D11Device*)Device)->CreateTexture2D(&rgb, null, result);

        var rate = new DXGI_RATIONAL { Numerator = (uint)codec->framerate.num, Denominator = (uint)codec->framerate.den };
        var content = new D3D11_VIDEO_PROCESSOR_CONTENT_DESC
        {
            InputWidth = rgb.Width, InputHeight = rgb.Height, InputFrameRate = rate,
            OutputWidth = (uint)width, OutputHeight = (uint)height, OutputFrameRate = rate,
            InputFrameFormat = D3D11_VIDEO_FRAME_FORMAT.D3D11_VIDEO_FRAME_FORMAT_PROGRESSIVE,
            Usage = D3D11_VIDEO_USAGE.D3D11_VIDEO_USAGE_OPTIMAL_SPEED
        };
        fixed (ID3D11VideoProcessorEnumerator** result = &enumerator)
            video->CreateVideoProcessorEnumerator(&content, result);
        fixed (ID3D11VideoProcessor** result = &processor)
            video->CreateVideoProcessor(enumerator, 0, result);
        var desc = new D3D11_VIDEO_PROCESSOR_INPUT_VIEW_DESC
        {
            ViewDimension = D3D11_VPIV_DIMENSION.D3D11_VPIV_DIMENSION_TEXTURE2D
        };
        fixed (ID3D11VideoProcessorInputView** result = &input)
            video->CreateVideoProcessorInputView((ID3D11Resource*)texture, enumerator, &desc, result);

        // Match the software converter's full RGB to limited BT.709 conversion. Disable driver enhancements.
        var full = new D3D11_VIDEO_PROCESSOR_COLOR_SPACE { Nominal_Range = (byte)D3D11_VIDEO_PROCESSOR_NOMINAL_RANGE_0_255 };
        var limited = new D3D11_VIDEO_PROCESSOR_COLOR_SPACE
        {
            YCbCr_Matrix = true, Nominal_Range = (byte)D3D11_VIDEO_PROCESSOR_NOMINAL_RANGE_16_235
        };
        context->VideoProcessorSetStreamAutoProcessingMode(processor, 0, false);
        context->VideoProcessorSetStreamColorSpace(processor, 0, &full);
        context->VideoProcessorSetOutputColorSpace(processor, &limited);
        if (width != codec->width || height != codec->height)
        {
            var rect = new RECT { right = codec->width, bottom = codec->height };
            context->VideoProcessorSetStreamDestRect(processor, 0, true, &rect);
        }
    }

    private void CreatePool(int width, int height)
    {
        frames = Require(av_hwframe_ctx_alloc(deviceRef));
        var pool = (FF.AVHWFramesContext*)frames->data;
        pool->format = FF.AVPixelFormat.AV_PIX_FMT_D3D11;
        pool->sw_format = FF.AVPixelFormat.AV_PIX_FMT_NV12;
        pool->width = width;
        pool->height = height;
        // The dynamic pool allocates individual textures, so output views never need an array slice.
        pool->initial_pool_size = 0;
        ((FF.AVD3D11VAFramesContext*)pool->hwctx)->BindFlags = (uint)D3D11_BIND_RENDER_TARGET;
        Check(av_hwframe_ctx_init(frames), "Create NV12 texture pool");
        result = Require(av_frame_alloc());
    }

    internal void Attach(FF.AVCodecContext* codec, bool quickSync)
    {
        if (quickSync)
        {
            codec->pix_fmt = FF.AVPixelFormat.AV_PIX_FMT_QSV;
            Check(av_hwdevice_ctx_create_derived(&codec->hw_device_ctx, FF.AVHWDeviceType.AV_HWDEVICE_TYPE_QSV,
                deviceRef, 0), "Create Quick Sync device");
            Check(av_hwframe_ctx_create_derived(&codec->hw_frames_ctx, codec->pix_fmt, codec->hw_device_ctx,
                frames, MapFlags), "Map D3D11 textures to Quick Sync");
        }
        else
        {
            codec->pix_fmt = FF.AVPixelFormat.AV_PIX_FMT_D3D11;
            codec->hw_device_ctx = Require(av_buffer_ref(deviceRef));
            codec->hw_frames_ctx = Require(av_buffer_ref(frames));
        }
    }

    internal const int MapFlags = (int)(FF.AvHwframeMap.AV_HWFRAME_MAP_READ | FF.AvHwframeMap.AV_HWFRAME_MAP_DIRECT);

    internal FF.AVFrame* Convert(int index)
    {
        var destination = result;
        av_frame_unref(destination);
        Check(av_hwframe_get_buffer(frames, destination, 0), "Allocate NV12 texture");
        if (destination->data[1] != null)
            throw new InvalidOperationException("Expected an individual Direct3D texture.");
        Blit((ID3D11Resource*)destination->data[0], index);
        return destination;
    }

    internal void Blit(ID3D11Resource* texture, int index)
    {
        var desc = new D3D11_VIDEO_PROCESSOR_OUTPUT_VIEW_DESC
        {
            ViewDimension = D3D11_VPOV_DIMENSION.D3D11_VPOV_DIMENSION_TEXTURE2D
        };
        ID3D11VideoProcessorOutputView* output = null;
        video->CreateVideoProcessorOutputView(texture, enumerator, &desc, &output);
        try
        {
            var stream = new D3D11_VIDEO_PROCESSOR_STREAM { Enable = true, pInputSurface = input };
            context->VideoProcessorBlt(processor, output, (uint)index, 1, &stream);
        }
        finally { output->Release(); }
    }

    public void Dispose()
    {
        if (input != null) input->Release();
        if (processor != null) processor->Release();
        if (enumerator != null) enumerator->Release();
        if (texture != null) texture->Release();
        Free(result);
        fixed (FF.AVBufferRef** slot = &frames) av_buffer_unref(slot);
        fixed (FF.AVBufferRef** slot = &deviceRef) av_buffer_unref(slot);
    }
}
