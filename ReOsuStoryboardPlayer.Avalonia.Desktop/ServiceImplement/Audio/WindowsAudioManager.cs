using System;
using System.IO;
using System.Threading.Tasks;
using Injectio.Attributes;
using Microsoft.Extensions.Logging;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using ReOsuStoryboardPlayer.Avalonia.Models;
using ReOsuStoryboardPlayer.Avalonia.Services.Audio;
using ReOsuStoryboardPlayer.Avalonia.Services.Persistences;
using Period = ReOsuStoryboardPlayer.Avalonia.Models.StoryboardPlayerSetting.WASAPIPeriod;

namespace ReOsuStoryboardPlayer.Avalonia.Desktop.ServiceImplement.Audio;

[RegisterSingleton<IAudioManager>]
internal sealed class WindowsAudioManager(ILogger<WindowsAudioManager> logger, IPersistence persistence)
    : NAudioManager(logger, persistence)
{
    protected override Task<IAudioOutput> OpenOutputAsync(PlaybackSamples samples, StoryboardPlayerSetting settings) =>
        Task.FromResult<IAudioOutput>(new WasapiOutput(samples, settings.WindowsAudioPeriod));

    protected override Task<IAudioPlayer> OpenOtherFormatAsync(MemoryStream data, TimeSpan leadIn)
    {
        var reader = new StreamMediaFoundationReader(data);
        if (reader.Length > 0)
            return CreatePlayerAsync(reader, leadIn);

        // Some Media Foundation decoders (notably FLAC from a stream) report no duration.
        // Decode once in that case so both the timeline and the export range are seekable.
        using (reader)
        using (var pcm = new MemoryStream())
        {
            reader.CopyTo(pcm);
            return CreatePlayerAsync(new RawSourceWaveStream(pcm.GetBuffer(), 0, (int)pcm.Length, reader.WaveFormat), leadIn);
        }
    }

    private sealed class WasapiOutput : IAudioOutput
    {
        private readonly PlaybackSamples samples;
        private readonly VolumeSampleProvider gain;
        private readonly WasapiPlayer player;
        private EventHandler<StoppedEventArgs> stopped;

        public WasapiOutput(PlaybackSamples samples, Period period)
        {
            this.samples = samples;
            // Scale only this stream. WasapiPlayer.Volume would change the Windows mixer session.
            gain = new VolumeSampleProvider(samples);
            var builder = new WasapiPlayerBuilder().WithSharedMode().WithEventSync()
                .WithLatency(period == Period.Maximal ? 100 : 35);
            if (period == Period.Minimal)
                builder.WithLowLatency();
            player = builder.Build();
            try { player.Init(gain.ToWaveProvider()); }
            catch
            {
                player.Dispose();
                throw;
            }
        }

        public float Volume { set => gain.Volume = value; }
        public TimeSpan Elapsed => TimeSpan.FromSeconds((double)player.GetPosition() / player.OutputWaveFormat.AverageBytesPerSecond);

        public void Start(TimeSpan offset, Action<Exception> ended)
        {
            Stop();
            samples.Seek(offset);
            stopped = (_, e) => ended(e.Exception);
            player.PlaybackStopped += stopped;
            player.Play();
        }

        public void Stop()
        {
            player.PlaybackStopped -= stopped;
            stopped = null;
            player.Stop();
        }

        public void Dispose()
        {
            player.PlaybackStopped -= stopped;
            player.Dispose();
        }
    }
}
