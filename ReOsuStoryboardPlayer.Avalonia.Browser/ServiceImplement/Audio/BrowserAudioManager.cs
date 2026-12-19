using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.JavaScript;
using System.Threading.Tasks;
using Injectio.Attributes;
using Microsoft.Extensions.Logging;
using ReOsuStoryboardPlayer.Avalonia.Models;
using ReOsuStoryboardPlayer.Avalonia.Services.Audio;
using ReOsuStoryboardPlayer.Avalonia.Services.Persistences;

namespace ReOsuStoryboardPlayer.Avalonia.Browser.ServiceImplement.Audio;

[RegisterSingleton<IAudioManager>]
public sealed class BrowserAudioManager(ILogger<BrowserAudioManager> logger, IPersistence persistence)
    : NAudioManager(logger, persistence)
{
    protected override async Task<IAudioOutput> OpenOutputAsync(PlaybackSamples samples, StoryboardPlayerSetting settings)
    {
        var channels = samples.WaveFormat.Channels;
        var buffer = new float[8192 * channels];
        var frames = checked((int)samples.TotalFrames);
        var output = WebAudioInterop.Create(channels, samples.WaveFormat.SampleRate, frames);
        try
        {
            // Only one block crosses the WASM boundary at a time. Let the app paint while loading.
            var lastYield = Stopwatch.GetTimestamp();
            for (var offset = 0; offset < frames;)
            {
                var count = samples.Read(buffer.AsSpan(0, Math.Min(8192, frames - offset) * channels));
                if (count == 0) break;
                WebAudioInterop.Write(output, MemoryMarshal.AsBytes(buffer.AsSpan(0, count)), offset);
                offset += count / channels;
                if (Stopwatch.GetElapsedTime(lastYield).TotalMilliseconds >= 20)
                {
                    await Task.Delay(1);
                    lastYield = Stopwatch.GetTimestamp();
                }
            }
            return new WebAudioOutput(output);
        }
        catch
        {
            output.Dispose();
            throw;
        }
    }

    protected override async Task<IAudioPlayer> OpenOtherFormatAsync(MemoryStream data, TimeSpan leadIn)
    {
        // Preserve the browser's own codecs (e.g. AAC) for formats outside the shared decoder.
        using (data)
        {
            var output = await WebAudioInterop.Decode(data.ToArray(), leadIn.TotalSeconds);
            var duration = TimeSpan.FromSeconds(output.GetPropertyAsDouble("duration"));
            return new NAudioPlayer(new WebAudioOutput(output), duration, leadIn, logger);
        }
    }

    private sealed class WebAudioOutput(JSObject output) : IAudioOutput
    {
        public float Volume { set => WebAudioInterop.SetVolume(output, value); }
        public TimeSpan Elapsed => TimeSpan.FromSeconds(WebAudioInterop.Elapsed(output));

        public void Start(TimeSpan offset, Action<Exception> ended) =>
            WebAudioInterop.Start(output, offset.TotalSeconds,
                error => ended(string.IsNullOrEmpty(error) ? null : new InvalidOperationException(error)));

        public void Stop() => WebAudioInterop.Stop(output);

        public void Dispose()
        {
            WebAudioInterop.Close(output);
            output.Dispose();
        }
    }
}
