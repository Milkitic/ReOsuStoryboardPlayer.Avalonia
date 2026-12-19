using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Android.Media;
using Injectio.Attributes;
using Microsoft.Extensions.Logging;
using NAudio.Wave;
using ReOsuStoryboardPlayer.Avalonia.Models;
using ReOsuStoryboardPlayer.Avalonia.Services.Audio;
using ReOsuStoryboardPlayer.Avalonia.Services.Persistences;

namespace ReOsuStoryboardPlayer.Avalonia.Android.ServiceImplement.Audio;

[RegisterSingleton<IAudioManager>]
public sealed class AndroidAudioManager(ILogger<AndroidAudioManager> logger, IPersistence persistence)
    : NAudioManager(logger, persistence)
{
    protected override Task<IAudioOutput> OpenOutputAsync(PlaybackSamples samples, StoryboardPlayerSetting settings) =>
        Task.FromResult<IAudioOutput>(new AndroidOutput(samples));

    protected override Task<IAudioPlayer> OpenOtherFormatAsync(MemoryStream data, TimeSpan leadIn)
    {
        // Use the same system codecs as MP4 export for AAC and other device-specific formats.
        using (data)
        using (var decoder = new AndroidPcmReader())
        {
            var cache = global::Android.App.Application.Context.CacheDir.AbsolutePath;
            var path = Path.Combine(cache, $"{Guid.NewGuid():N}.audio");
            try
            {
                using (var file = File.Create(path)) data.WriteTo(file);
                decoder.Open(path, 0);
            }
            finally { File.Delete(path); }

            using var pcm = new MemoryStream();
            var buffer = new byte[64 * 1024];
            int read;
            while ((read = decoder.Read(buffer, buffer.Length, default)) != 0)
                pcm.Write(buffer, 0, read);
            var format = new WaveFormat(decoder.SampleRate, 16, decoder.Channels);
            return CreatePlayerAsync(new RawSourceWaveStream(pcm.GetBuffer(), 0, (int)pcm.Length, format), leadIn);
        }
    }

    private sealed class AndroidOutput : IAudioOutput
    {
        private readonly PlaybackSamples samples;
        private readonly AudioTrack track;
        private readonly float[] buffer;
        private readonly ManualResetEvent stop = new(false);
        private Thread worker;

        public AndroidOutput(PlaybackSamples samples)
        {
            this.samples = samples;
            var rate = samples.WaveFormat.SampleRate;
            var channels = samples.WaveFormat.Channels;
            var mask = channels == 1 ? ChannelOut.Mono : ChannelOut.Stereo;
            var minimum = AudioTrack.GetMinBufferSize(rate, mask, Encoding.PcmFloat);
            if (minimum <= 0)
                throw new InvalidOperationException($"AudioTrack cannot play {channels} channels at {rate} Hz.");

            using var formatBuilder = new AudioFormat.Builder();
            using var format = formatBuilder.SetEncoding(Encoding.PcmFloat).SetSampleRate(rate).SetChannelMask(mask).Build();
            using var attributesBuilder = new AudioAttributes.Builder();
            using var attributes = attributesBuilder.SetUsage(AudioUsageKind.Media).SetContentType(AudioContentType.Music).Build();
            using var builder = new AudioTrack.Builder();
            track = builder.SetAudioAttributes(attributes).SetAudioFormat(format).SetTransferMode(AudioTrackMode.Stream)
                .SetBufferSizeInBytes(Math.Max(minimum, rate / 20 * channels * sizeof(float))).Build();
            buffer = new float[track.BufferSizeInFrames * channels];
        }

        public float Volume { set => track.SetVolume(value); }
        public TimeSpan Elapsed => TimeSpan.FromSeconds((double)(uint)track.PlaybackHeadPosition / samples.WaveFormat.SampleRate);

        public void Start(TimeSpan offset, Action<Exception> ended)
        {
            Stop();
            stop.Reset();
            track.Play();
            worker = new Thread(() => Pump(offset, ended)) { IsBackground = true, Name = "Storyboard audio" };
            worker.Start();
        }

        private void Pump(TimeSpan offset, Action<Exception> ended)
        {
            try
            {
                samples.Seek(offset);
                long frames = 0;
                while (!stop.WaitOne(0))
                {
                    var count = samples.Read(buffer);
                    if (count == 0) break;
                    frames += count / samples.WaveFormat.Channels;
                    // Even a seek into the last few samples has to reach the device's start threshold.
                    if (count < buffer.Length)
                        buffer.AsSpan(count).Clear();
                    for (var sent = 0; sent < buffer.Length;)
                    {
                        if (stop.WaitOne(0)) return;
                        var written = track.Write(buffer, sent, buffer.Length - sent, WriteMode.NonBlocking);
                        if (written < 0)
                            throw new IOException($"AudioTrack write failed ({written}).");
                        if (written == 0 && stop.WaitOne(5)) return;
                        sent += written;
                    }
                }
                // All samples are queued. Only signal completion once the last one has played.
                while ((uint)track.PlaybackHeadPosition < frames)
                    if (stop.WaitOne(5)) return;
                track.Pause();
                ended(null);
            }
            catch (Exception error)
            {
                ended(error);
            }
        }

        public void Stop()
        {
            if (worker == null) return;
            stop.Set();
            worker.Join();
            worker = null;
            track.Pause();
            track.Flush();
        }

        public void Dispose()
        {
            Stop();
            stop.Dispose();
            track.Release();
            track.Dispose();
        }
    }
}
