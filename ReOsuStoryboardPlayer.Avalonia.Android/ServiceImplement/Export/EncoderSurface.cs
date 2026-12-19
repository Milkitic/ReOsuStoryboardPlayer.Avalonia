using System;
using System.Runtime.InteropServices;
using Android.Opengl;
using Android.Views;
using ReOsuStoryboardPlayer.Avalonia.Services.Export;
using SkiaSharp;
using static Android.Opengl.EGL14;

namespace ReOsuStoryboardPlayer.Avalonia.Android.ServiceImplement.Export;

// The codec's input queue is the EGL window. Nothing is attached to the activity's view hierarchy.
internal sealed partial class EncoderSurface : IDisposable
{
    private EGLDisplay display;
    private EGLContext context;
    private EGLSurface window;
    private GRGlInterface gl;
    private GRContext gpu;
    private GRBackendRenderTarget target;
    private SKSurface surface;

    [LibraryImport("libEGL.so", EntryPoint = "eglGetProcAddress", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint GetProcAddress(string name);

    public void Open(Surface input, VideoExportOptions options)
    {
        display = EglGetDisplay(EglDefaultDisplay);
        Check(EglInitialize(display, null, 0, null, 0));
        const int recordableAndroid = 0x3142;
        int[] attributes =
        [
            EglRedSize, 8, EglGreenSize, 8, EglBlueSize, 8, EglAlphaSize, 8,
            EglRenderableType, EglOpenglEs2Bit, EglSurfaceType, EglWindowBit, recordableAndroid, 1, EglNone
        ];
        var configs = new EGLConfig[1];
        int[] count = new int[1];
        Check(EglChooseConfig(display, attributes, 0, configs, 0, 1, count, 0) && count[0] > 0);
        using var config = configs[0];
        context = EglCreateContext(display, config, EglNoContext, [EglContextClientVersion, 2, EglNone], 0);
        window = EglCreateWindowSurface(display, config, input, [EglNone], 0);
        Check(EglMakeCurrent(display, window, window, context));
        // An interval of zero puts Android's BufferQueue in asynchronous mode, which can
        // discard earlier frames. MediaCodec consumes this queue independently of the display.
        Check(EglSwapInterval(display, 1));

        gl = GRGlInterface.CreateGles(GetProcAddress);
        gpu = gl == null ? null : GRContext.CreateGl(gl);
        const uint rgba8 = 0x8058;
        target = new GRBackendRenderTarget(options.Width, options.Height, 0, 0, new GRGlFramebufferInfo(0, rgba8));
        if (gpu != null)
            surface = SKSurface.Create(gpu, target, GRSurfaceOrigin.BottomLeft, SKColorType.Rgba8888);
        if (surface == null)
            throw new InvalidOperationException("Skia could not open the video encoder surface.");
    }

    public void Draw(OffscreenStoryboard scene, VideoExportOptions options, int frame)
    {
        scene.Draw(surface, options.Width, options.Height, options.TimeAt(frame));
        surface.Flush();
        Check(EGLExt.EglPresentationTimeANDROID(display, window, frame * 1_000_000_000L / options.FramesPerSecond));
        Check(EglSwapBuffers(display, window));
    }

    private static void Check(bool ok)
    {
        if (!ok)
            throw new InvalidOperationException($"Could not render to the Android encoder (EGL 0x{EglGetError():x}).");
    }

    public void Dispose()
    {
        surface?.Dispose();
        target?.Dispose();
        gpu?.Dispose();
        gl?.Dispose();
        if (display == null) return;
        EglMakeCurrent(display, EglNoSurface, EglNoSurface, EglNoContext);
        if (window != null) EglDestroySurface(display, window);
        if (context != null) EglDestroyContext(display, context);
        EglReleaseThread();
        EglTerminate(display);
        window?.Dispose();
        context?.Dispose();
        display.Dispose();
    }
}
