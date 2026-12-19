using System;
using System.Runtime.InteropServices.JavaScript;
using System.Threading.Tasks;

namespace ReOsuStoryboardPlayer.Avalonia.Browser.ServiceImplement.Audio;

internal static partial class WebAudioInterop
{
    [JSImport("create", "webAudio")]
    public static partial JSObject Create(int channels, int sampleRate, int frames);

    [JSImport("write", "webAudio")]
    public static partial void Write(JSObject output, [JSMarshalAs<JSType.MemoryView>] Span<byte> pcm, int offset);

    [JSImport("decode", "webAudio")]
    public static partial Task<JSObject> Decode(byte[] encoded, double leadIn);

    [JSImport("start", "webAudio")]
    public static partial void Start(JSObject output, double offset,
        [JSMarshalAs<JSType.Function<JSType.String>>] Action<string> ended);

    [JSImport("elapsed", "webAudio")]
    public static partial double Elapsed(JSObject output);

    [JSImport("setVolume", "webAudio")]
    public static partial void SetVolume(JSObject output, float value);

    [JSImport("stop", "webAudio")]
    public static partial void Stop(JSObject output);

    [JSImport("close", "webAudio")]
    public static partial void Close(JSObject output);
}
