using System;
using System.Runtime.InteropServices;
using Avalonia.OpenGL.Egl;
using Microsoft.Extensions.Logging;
using ReOsuStoryboardPlayer.Avalonia.Services.Export;
using SkiaSharp;

namespace ReOsuStoryboardPlayer.Avalonia.Desktop.ServiceImplement.Export;

// Keep ANGLE, Skia and the readback on one worker thread. No swapchain or window is involved.
internal sealed partial class OffscreenCanvas : IDisposable
{
    private nint deviceContext;
    private EglDisplay display;
    private EglContext context;
    private IDisposable current;
    private GRGlInterface gl;
    private GRContext gpu;
    private SKSurface surface;
    private SKImageInfo info;

    [LibraryImport("av_libglesv2", EntryPoint = "EGL_GetProcAddress", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint GetProcAddress(string name);

    [LibraryImport("user32")]
    private static partial nint GetDC(nint hwnd);

    [LibraryImport("user32")]
    private static partial int ReleaseDC(nint hwnd, nint dc);

    internal void Create(VideoTrack video, VideoExportOptions options, ILogger logger)
    {
        info = new SKImageInfo(options.Width, options.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        try
        {
            // A distinct native display keeps eglTerminate isolated from the player's ANGLE context.
            deviceContext = GetDC(0);
            if (deviceContext == 0)
                throw new InvalidOperationException("Cannot allocate an offscreen device context.");
            const int platformAngle = 0x3202, angleType = 0x3203, d3d11 = 0x3208, none = 0x3038;
            display = new EglDisplay(new EglDisplayCreationOptions
            {
                Egl = new EglInterface(GetProcAddress),
                PlatformType = platformAngle,
                PlatformDisplay = deviceContext,
                PlatformDisplayAttrs = [angleType, d3d11, none],
                AllowPbufferOnlyConfigs = true
            });
            context = display.CreateContext(new EglContextOptions());
            current = context.MakeCurrent();
            gl = GRGlInterface.CreateGles(GetProcAddress);
            if (gl != null)
                gpu = GRContext.CreateGl(gl);
            if (gpu != null)
                surface = SKSurface.Create(gpu, false, info);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Cannot create offscreen GPU surface, using Skia raster rendering");
        }
        if (surface == null)
        {
            ReleaseGpu();
            surface = SKSurface.Create(info, video.Pixels, video.Stride)
                ?? throw new InvalidOperationException("Cannot create offscreen drawing surface.");
        }
        logger.LogInformation("Offscreen export renderer: {Renderer}", gpu != null ? "ANGLE" : "Skia raster");
    }

    internal void Render(OffscreenStoryboard storyboard, VideoTrack video, double timeMs)
    {
        storyboard.Draw(surface, info.Width, info.Height, timeMs);
        // ReadPixels waits for this frame. On a raster surface Skia already drew into the encoder buffer.
        if (gpu != null && !surface.ReadPixels(info, video.Pixels, video.Stride, 0, 0))
            throw new InvalidOperationException("Cannot read the offscreen frame.");
    }

    private void ReleaseGpu()
    {
        gpu?.Dispose();
        gl?.Dispose();
        current?.Dispose();
        context?.Dispose();
        display?.Dispose();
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
