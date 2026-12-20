using System;
using Windows.Win32.Graphics.Direct3D11;
using Windows.Win32.Graphics.Dxgi.Common;
using FF = FFmpeg.AutoGen.Abstractions;
using static FFmpeg.AutoGen.Bindings.DynamicallyLinked.DynamicallyLinkedBindings;
using static ReOsuStoryboardPlayer.Avalonia.Desktop.ServiceImplement.Export.MediaBuffer;
using static Windows.Win32.Graphics.Direct3D11.D3D11_BIND_FLAG;
using static Windows.Win32.Graphics.Direct3D11.D3D11_VIDEO_PROCESSOR_NOMINAL_RANGE;

namespace ReOsuStoryboardPlayer.Avalonia.Desktop.ServiceImplement.Export;

// ANGLE and NVENC share FFmpeg's device and its immediate context on the export thread.
// ANGLE always draws to one RGB texture. Each blit targets a free NV12 texture from FFmpeg's pool.
internal sealed unsafe class D3D11VideoProcessor : IDisposable
{
    private ID3D11VideoDevice* video;
    private ID3D11VideoContext* context;
    private ID3D11Texture2D* texture;
    private ID3D11VideoProcessorEnumerator* enumerator;
    private ID3D11VideoProcessor* processor;
    private ID3D11VideoProcessorInputView* input;

    internal nint Device { get; private set; }
    internal nint Texture => (nint)texture;

    internal void Open(FF.AVCodecContext* codec)
    {
        // Select the NVIDIA adapter even when the display is attached to an integrated GPU.
        FF.AVDictionary* options = null;
        try
        {
            Check(av_dict_set(&options, "vendor_id", "0x10de", 0), "Select NVIDIA adapter");
            Check(av_hwdevice_ctx_create(&codec->hw_device_ctx, FF.AVHWDeviceType.AV_HWDEVICE_TYPE_D3D11VA,
                null, options, 0), "Create NVENC Direct3D 11 device");
        }
        finally { av_dict_free(&options); }

        // FFmpeg owns the device and both video interfaces until the codec context is freed.
        var device = (FF.AVD3D11VADeviceContext*)((FF.AVHWDeviceContext*)codec->hw_device_ctx->data)->hwctx;
        Device = (nint)device->device;
        video = (ID3D11VideoDevice*)device->video_device;
        context = (ID3D11VideoContext*)device->video_context;
        if (video == null || context == null)
            throw new InvalidOperationException("Direct3D video processing is unavailable.");

        codec->hw_frames_ctx = Require(av_hwframe_ctx_alloc(codec->hw_device_ctx));
        var pool = (FF.AVHWFramesContext*)codec->hw_frames_ctx->data;
        pool->format = codec->pix_fmt = FF.AVPixelFormat.AV_PIX_FMT_D3D11;
        pool->sw_format = FF.AVPixelFormat.AV_PIX_FMT_NV12;
        pool->width = codec->width;
        pool->height = codec->height;
        // The dynamic pool allocates individual textures, so output views never need an array slice.
        pool->initial_pool_size = 0;
        ((FF.AVD3D11VAFramesContext*)pool->hwctx)->BindFlags = (uint)D3D11_BIND_RENDER_TARGET;
        Check(av_hwframe_ctx_init(codec->hw_frames_ctx), "Create NV12 texture pool");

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
            OutputWidth = rgb.Width, OutputHeight = rgb.Height, OutputFrameRate = rate,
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
    }

    internal void Convert(FF.AVFrame* destination, int index)
    {
        if (destination->data[1] != null)
            throw new InvalidOperationException("Expected an individual Direct3D texture.");
        var desc = new D3D11_VIDEO_PROCESSOR_OUTPUT_VIEW_DESC
        {
            ViewDimension = D3D11_VPOV_DIMENSION.D3D11_VPOV_DIMENSION_TEXTURE2D
        };
        ID3D11VideoProcessorOutputView* output = null;
        video->CreateVideoProcessorOutputView((ID3D11Resource*)destination->data[0], enumerator, &desc, &output);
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
    }
}
