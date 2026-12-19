using System;
using System.IO;
using NAudio.Wave;

namespace ReOsuStoryboardPlayer.Avalonia.Services.Audio;

/// <summary>Seekable, interleaved float samples. Frame zero is the beginning of the silent lead-in.</summary>
public sealed class PlaybackSamples : ISampleProvider
{
    private readonly WaveStream reader;
    private readonly ISampleProvider samples;
    private readonly long leadFrames;
    private long silence;

    public WaveFormat WaveFormat => samples.WaveFormat;
    public long TotalFrames { get; }
    public TimeSpan Duration => reader.TotalTime;
    public TimeSpan LeadIn => TimeSpan.FromSeconds((double)leadFrames / WaveFormat.SampleRate);

    internal PlaybackSamples(WaveStream reader, TimeSpan leadIn)
    {
        this.reader = reader;
        if (reader.WaveFormat.Channels is < 1 or > 2 || reader.WaveFormat.SampleRate <= 0 || reader.Length <= 0)
            throw new InvalidDataException("Expected a mono or stereo audio track with a known duration.");

        samples = reader.ToSampleProvider();
        leadFrames = (long)Math.Round(leadIn.TotalSeconds * WaveFormat.SampleRate);
        TotalFrames = checked(leadFrames + reader.Length / reader.WaveFormat.BlockAlign);
        silence = leadFrames * WaveFormat.Channels;
    }

    public void Seek(TimeSpan offset)
    {
        var frame = Math.Clamp((long)Math.Round(offset.TotalSeconds * WaveFormat.SampleRate), 0, TotalFrames);
        silence = Math.Max(0, leadFrames - frame) * WaveFormat.Channels;
        var position = Math.Max(0, frame - leadFrames) * reader.WaveFormat.BlockAlign;
        if (reader.Position != position)
            reader.Position = position;
    }

    public int Read(Span<float> buffer)
    {
        buffer = buffer[..(buffer.Length - buffer.Length % WaveFormat.Channels)];
        var count = (int)Math.Min(silence, buffer.Length);
        buffer[..count].Clear();
        silence -= count;
        while (count < buffer.Length)
        {
            var read = samples.Read(buffer[count..]);
            if (read == 0) break;
            count += read;
        }
        return count;
    }
}
