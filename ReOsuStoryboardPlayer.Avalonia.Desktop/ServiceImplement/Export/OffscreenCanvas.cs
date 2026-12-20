using System;
using System.Runtime.InteropServices;
using Avalonia.OpenGL.Egl;
using Microsoft.Extensions.Logging;
using ReOsuStoryboardPlayer.Avalonia.Services.Export;
using SkiaSharp;

namespace ReOsuStoryboardPlayer.Avalonia.Desktop.ServiceImplement.Export;

// Keep ANGLE and Skia on the export thread. No swapchain or window is involved.
internal sealed partial class OffscreenCanvas : IDisposable
{
    private nint deviceContext;
    private nint angleDevice;
    private EglDisplay display;
    private EglContext context;
    private EglSurface pbuffer;
    private GRBackendRenderTarget target;
    private IDisposable current;
    private GRGlInterface gl;
    private GRContext gpu;
    private SKSurface surface;
    private SKImageInfo info;
    private nint pixels;
    private int stride;

    [LibraryImport("av_libglesv2", EntryPoint = "EGL_GetProcAddress", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint GetProcAddress(string name);

    [LibraryImport("user32")]
    private static partial nint GetDC(nint hwnd);

    [LibraryImport("user32")]
    private static partial int ReleaseDC(nint hwnd, nint dc);

    internal unsafe void CreateDirect(D3D11VideoProcessor processor, VideoExportOptions options)
    {
        const int d3d11DeviceAngle = 0x33A1, platformDeviceExt = 0x313F, d3dTextureAngle = 0x33A3, none = 0x3038;
        var create = (delegate* unmanaged[Stdcall]<int, nint, nint*, nint>)GetProcAddress("eglCreateDeviceANGLE");
        if (create == null || GetProcAddress("eglReleaseDeviceANGLE") == 0)
            throw new InvalidOperationException("ANGLE cannot import a Direct3D device.");
        angleDevice = create(d3d11DeviceAngle, processor.Device, null);
        if (angleDevice == 0)
            throw new InvalidOperationException("ANGLE could not open the NVENC device.");
        OpenDisplay(platformDeviceExt, angleDevice, [none]);
        pbuffer = display.CreatePBufferFromClientBuffer(d3dTextureAngle, processor.Texture, [none])
            ?? throw new InvalidOperationException("Cannot draw to the Direct3D texture.");
        OpenSkia();
        info = new SKImageInfo(options.Width, options.Height);
        // ANGLE's pbuffer wraps the texture directly. Its first row is the top row for D3D11.
        const uint rgba8 = 0x8058;
        target = new GRBackendRenderTarget(info.Width, info.Height, 0, 0, new GRGlFramebufferInfo(0, rgba8));
        surface = SKSurface.Create(gpu, target, GRSurfaceOrigin.TopLeft, SKColorType.Rgba8888)
            ?? throw new InvalidOperationException("Skia could not open the Direct3D render target.");
    }

    private void OpenDisplay(int platform, nint handle, int[] attributes)
    {
        display = new EglDisplay(new EglDisplayCreationOptions
        {
            Egl = new EglInterface(GetProcAddress),
            PlatformType = platform,
            PlatformDisplay = handle,
            PlatformDisplayAttrs = attributes,
            AllowPbufferOnlyConfigs = true
        });
        context = display.CreateContext(new EglContextOptions());
    }

    private void OpenSkia()
    {
        current = pbuffer == null ? context.MakeCurrent() : context.MakeCurrent(pbuffer);
        gl = GRGlInterface.CreateGles(GetProcAddress);
        gpu = gl == null ? null : GRContext.CreateGl(gl);
        if (gpu == null)
            throw new InvalidOperationException("Cannot create the offscreen Skia context.");
    }

    internal void CreateReadback(VideoExportOptions options, nint pixels, int stride, ILogger logger)
    {
        this.pixels = pixels;
        this.stride = stride;
        info = new SKImageInfo(options.Width, options.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        try
        {
            // A distinct native display keeps eglTerminate isolated from the player's ANGLE context.
            deviceContext = GetDC(0);
            if (deviceContext == 0)
                throw new InvalidOperationException("Cannot allocate an offscreen device context.");
            const int platformAngle = 0x3202, angleType = 0x3203, d3d11 = 0x3208, none = 0x3038;
            OpenDisplay(platformAngle, deviceContext, [angleType, d3d11, none]);
            OpenSkia();
            surface = SKSurface.Create(gpu, false, info);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Cannot create offscreen GPU surface, using Skia raster rendering");
        }
        if (surface == null)
        {
            ReleaseGpu();
            surface = SKSurface.Create(info, pixels, stride)
                ?? throw new InvalidOperationException("Cannot create offscreen drawing surface.");
        }
        logger.LogInformation("Offscreen export renderer: {Renderer}", gpu != null ? "ANGLE" : "Skia raster");
    }

    internal void Render(OffscreenStoryboard storyboard, double timeMs)
    {
        storyboard.Draw(surface, info.Width, info.Height, timeMs);
        if (pbuffer != null)
        {
            // Submit the commands in order, without waiting for a CPU copy of the frame.
            surface.Flush();
            return;
        }
        // ReadPixels waits for this frame. On a raster surface Skia already drew into the encoder buffer.
        if (gpu != null && !surface.ReadPixels(info, pixels, stride, 0, 0))
            throw new InvalidOperationException("Cannot read the offscreen frame.");
    }

    private unsafe void ReleaseGpu()
    {
        target?.Dispose();
        gpu?.Dispose();
        gl?.Dispose();
        current?.Dispose();
        pbuffer?.Dispose();
        context?.Dispose();
        display?.Dispose();
        if (angleDevice != 0)
        {
            var release = (delegate* unmanaged[Stdcall]<nint, uint>)GetProcAddress("eglReleaseDeviceANGLE");
            release(angleDevice);
            angleDevice = 0;
        }
        if (deviceContext != 0)
            ReleaseDC(0, deviceContext);
        deviceContext = 0;
        gpu = null;
        gl = null;
        current = null;
        context = null;
        display = null;
    }

    public void Dispose()
    {
        surface?.Dispose();
        ReleaseGpu();
    }
}
