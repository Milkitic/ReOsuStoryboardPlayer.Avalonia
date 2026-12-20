using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Direct3D11;
using Windows.Win32.Graphics.Direct3D12;
using FF = FFmpeg.AutoGen.Abstractions;

namespace ReOsuStoryboardPlayer.Avalonia.Desktop.ServiceImplement.Export;

// ANGLE draws on D3D11. Import the encoder's NV12 surfaces into that device once per pool entry.
// Each texture has its own fence shared between the video processor and FFmpeg's D3D12 encode queue.
internal sealed unsafe class D3D12VideoBridge : IDisposable
{
    // FFmpeg.AutoGen 9.0.1.1 omits the D3D12VA structs. Only the public prefixes from
    // libavutil/hwcontext_d3d12va.h are needed here. The device context starts with ID3D12Device*.
    [StructLayout(LayoutKind.Sequential)]
    private struct FramesContext
    {
        public int Format;
        public D3D12_RESOURCE_FLAGS ResourceFlags;
        public D3D12_HEAP_FLAGS HeapFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Frame
    {
        public ID3D12Resource* Texture;
        public int Subresource;
        public ID3D12Fence* Fence;
        public nint Event;
        public ulong Value;
    }

    private struct Surface
    {
        public ID3D11Texture2D* Texture;
        public ID3D11Fence* Fence;
    }

    private ID3D11Device5* device;
    private ID3D11DeviceContext4* context;
    private ID3D12Device* encoder;
    private readonly Dictionary<nint, Surface> surfaces = new();

    internal static void Share(FF.AVHWFramesContext* pool)
    {
        var frames = (FramesContext*)pool->hwctx;
        frames->ResourceFlags |= D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET |
                                 D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_SIMULTANEOUS_ACCESS;
        frames->HeapFlags |= D3D12_HEAP_FLAGS.D3D12_HEAP_FLAG_SHARED;
    }

    internal void Open(FF.AVCodecContext* codec, D3D11VideoProcessor processor)
    {
        encoder = *(ID3D12Device**)((FF.AVHWDeviceContext*)codec->hw_device_ctx->data)->hwctx;
        ((ID3D11Device*)processor.Device)->QueryInterface(out ID3D11Device5* local).ThrowOnFailure();
        device = local;
        ID3D11DeviceContext* immediate;
        device->GetImmediateContext(&immediate);
        try
        {
            immediate->QueryInterface(out ID3D11DeviceContext4* copy).ThrowOnFailure();
            context = copy;
        }
        finally { immediate->Release(); }
    }

    internal void Convert(FF.AVFrame* destination, D3D11VideoProcessor processor, int index)
    {
        var frame = (Frame*)destination->data[0];
        if (frame == null || destination->buf[0] == null || destination->buf[0]->size < (ulong)sizeof(Frame) ||
            frame->Subresource != 0 || frame->Fence == null || frame->Texture == null)
            throw new InvalidOperationException("Unsupported D3D12VA frame layout.");

        if (!surfaces.TryGetValue((nint)frame, out var surface))
        {
            surface = Import(frame);
            surfaces.Add((nint)frame, surface);
        }
        if (frame->Value != 0)
            context->Wait(surface.Fence, frame->Value);
        processor.Blit((ID3D11Resource*)surface.Texture, index);
        context->Signal(surface.Fence, frame->Value + 1);
        frame->Value++;
        context->Flush();
    }

    private Surface Import(Frame* frame)
    {
        // A fresh FFmpeg texture comes with an unused, private fence. Replace it with a
        // shareable one before either queue sees it. Ownership passes to the AVFrame.
        if (frame->Value != 0)
            throw new InvalidOperationException("Expected a new Direct3D 12 texture.");
        Surface surface = default;
        var iid = typeof(ID3D12Fence).GUID;
        ID3D12Fence* shared = null;
        encoder->CreateFence(0, D3D12_FENCE_FLAGS.D3D12_FENCE_FLAG_SHARED, &iid, (void**)&shared);
        try
        {
            var textureHandle = ShareHandle(frame->Texture);
            iid = typeof(ID3D11Texture2D).GUID;
            try { device->OpenSharedResource1(textureHandle, &iid, (void**)&surface.Texture); }
            finally { PInvoke.CloseHandle(textureHandle); }
            var fenceHandle = ShareHandle(shared);
            iid = typeof(ID3D11Fence).GUID;
            try { device->OpenSharedFence(fenceHandle, &iid, (void**)&surface.Fence); }
            finally { PInvoke.CloseHandle(fenceHandle); }
            frame->Fence->Release();
            frame->Fence = shared;
            return surface;
        }
        catch
        {
            if (surface.Texture != null) surface.Texture->Release();
            shared->Release();
            throw;
        }
    }

    private HANDLE ShareHandle(void* resource)
    {
        HANDLE handle;
        encoder->CreateSharedHandle((ID3D12DeviceChild*)resource, null,
            (uint)GENERIC_ACCESS_RIGHTS.GENERIC_ALL, default, &handle);
        return handle;
    }

    public void Dispose()
    {
        foreach (var surface in surfaces.Values)
        {
            surface.Texture->Release();
            surface.Fence->Release();
        }
        if (context != null) context->Release();
        if (device != null) device->Release();
    }
}
