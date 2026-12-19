using System;
using System.IO;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace ReOsuStoryboardPlayer.Avalonia.Services.Audio;

/// <summary>Seekable interleaved float samples, including silent lead-in. All frame numbers use the output rate.</summary>
public sealed class PlaybackSamples : ISampleProvider
{
    private readonly WaveStream reader;
    private readonly ISampleProvider decoder;
    private ISampleProvider samples;
    private readonly long leadFrames;
    private long position;

    public WaveFormat WaveFormat => samples.WaveFormat;
    public long TotalFrames { get; }
    public TimeSpan Duration => reader.TotalTime;
    public TimeSpan LeadIn => TimeSpan.FromSeconds((double)leadFrames / WaveFormat.SampleRate);

    internal PlaybackSamples(WaveStream reader, TimeSpan leadIn, int sampleRate = -1)
    {
        this.reader = reader;
        var format = reader.WaveFormat;
        if (format.Channels is < 1 or > 2 || format.SampleRate <= 0 || reader.Length <= 0)
            throw new InvalidDataException("Expected a mono or stereo audio track with a known duration.");

        decoder = reader.ToSampleProvider();
        samples = sampleRate is >= 8000 and <= 192000 && sampleRate != format.SampleRate
            ? new WdlResamplingSampleProvider(decoder, sampleRate)
            : decoder;
        leadFrames = (long)Math.Round(leadIn.TotalSeconds * WaveFormat.SampleRate);
        var frames = reader.Length / format.BlockAlign;
        TotalFrames = checked(leadFrames + (long)Math.Round(frames * (double)WaveFormat.SampleRate / format.SampleRate));
    }

    public void Seek(TimeSpan offset)
    {
        var rate = WaveFormat.SampleRate;
        position = Math.Clamp((long)Math.Round(offset.TotalSeconds * rate), 0, TotalFrames);
        var frame = (long)Math.Round(Math.Max(0, position - leadFrames) * (double)reader.WaveFormat.SampleRate / rate);
        var bytes = Math.Min(frame * reader.WaveFormat.BlockAlign, reader.Length);
        if (reader.Position != bytes)
            reader.Position = bytes;
        // The resampler has its own read-ahead, even when the decoder is already at the desired byte.
        if (samples != decoder)
            samples = new WdlResamplingSampleProvider(decoder, rate);
    }

    public int Read(Span<float> buffer)
    {
        var channels = WaveFormat.Channels;
        var frames = (int)Math.Min(buffer.Length / channels, TotalFrames - position);
        buffer = buffer[..(frames * channels)];
        var count = (int)Math.Clamp(leadFrames - position, 0, frames) * channels;
        buffer[..count].Clear();
        while (count < buffer.Length)
        {
            var read = samples.Read(buffer[count..]);
            if (read == 0) break;
            count += read;
        }
        position += count / channels;
        return count;
    }
}
