using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Android.Media;
using ReOsuStoryboardPlayer.Avalonia.Android.ServiceImplement.Audio;
using ReOsuStoryboardPlayer.Avalonia.Services.Export;

namespace ReOsuStoryboardPlayer.Avalonia.Android.ServiceImplement.Export;

internal sealed class AacEncoder : IDisposable
{
    private const string Mime = "audio/mp4a-latm";
    private readonly AndroidPcmReader reader = new();
    private MediaCodec encoder;
    private EncoderOutput output;
    private long samples, total, durationUs;
    private int sampleRate;
    private byte[] block;
    private Upsampler upsampler;
    private bool inputEnded;

    public void Prepare(MediaMuxer muxer, string path, VideoExportOptions options, CancellationToken token)
    {
        reader.Open(path, options.StartMs);
        // For low-rate sources one AAC block can last over 100 ms. Upsample so a short
        // clip still contains audible audio after decoder startup.
        sampleRate = reader.SampleRate;
        if (sampleRate < 32_000)
        {
            sampleRate = 48_000;
            upsampler = new Upsampler(reader, sampleRate);
        }
        durationUs = (options.EndMs - options.StartMs) * 1000L;
        total = (durationUs * sampleRate + 999_999) / 1_000_000;
        block = new byte[EncoderOutput.AacFrameSize * reader.FrameSize];
        using var format = MediaFormat.CreateAudioFormat(Mime, sampleRate, reader.Channels);
        format.SetInteger(MediaFormat.KeyAacProfile, (int)MediaCodecProfileType.Aacobjectlc);
        format.SetInteger(MediaFormat.KeyBitRate, 192_000);
        encoder = MediaCodec.CreateEncoderByType(Mime);
        encoder.Configure(format, null, null, MediaCodecConfigFlags.Encode);
        encoder.Start();
        output = new EncoderOutput(encoder, muxer, sampleRate);
        // Stop at the format change so video can register its track before we write any AAC packets.
        Pump(0, false, token);
    }

    public void WriteUntil(int frames, int fps, CancellationToken token) =>
        Pump(Math.Min(total, (long)frames * sampleRate / fps), false, token);

    public void Finish(CancellationToken token)
    {
        Pump(total, true, token);
        if (output.Samples == 0)
            throw new InvalidOperationException("The AAC encoder returned no audio samples.");
        output.EndAt(durationUs);
    }

    private void Pump(long until, bool flush, CancellationToken token)
    {
        var lastProgress = Stopwatch.GetTimestamp();
        while (!output.Ready || samples < until || (flush && !output.Ended))
        {
            token.ThrowIfCancellationRequested();
            if (output.Drain(inputEnded ? 10_000 : 0))
            {
                lastProgress = Stopwatch.GetTimestamp();
                continue;
            }
            var index = inputEnded ? -1 : encoder.DequeueInputBuffer(10_000);
            if (index < 0)
            {
                if (Stopwatch.GetElapsedTime(lastProgress).TotalSeconds > 15)
                    throw new TimeoutException("The AAC encoder stopped responding.");
                continue;
            }

            using var buffer = encoder.GetInputBuffer(index);
            // Feed complete AAC blocks including the encoder's delay, without reading past the clip.
            const int frameSize = EncoderOutput.AacFrameSize;
            var padded = (total + frameSize - 1) / frameSize * frameSize + output.PrimingSamples;
            var size = (int)Math.Min(Math.Min(block.Length, buffer.Capacity()), (padded - samples) * reader.FrameSize);
            size -= size % reader.FrameSize;
            inputEnded = size == 0;
            if (!inputEnded)
            {
                var remaining = Math.Max(0, total - samples) * reader.FrameSize;
                var count = (int)Math.Min(remaining, size);
                var length = upsampler?.Read(block, count, token) ?? reader.Read(block, count, token);
                Array.Clear(block, length, size - length);
                buffer.Put(block, 0, size);
            }
            encoder.QueueInputBuffer(index, 0, size, samples * 1_000_000L / sampleRate,
                inputEnded ? MediaCodecBufferFlags.EndOfStream : MediaCodecBufferFlags.None);
            samples += size / reader.FrameSize;
            lastProgress = Stopwatch.GetTimestamp();
        }
    }

    private sealed class Upsampler(AndroidPcmReader source, int outputRate)
    {
        private readonly byte[] pcm = new byte[1024 * source.FrameSize];
        private readonly short[] previous = new short[source.Channels];
        private int offset, length, phase;

        public int Read(byte[] target, int count, CancellationToken token)
        {
            var result = MemoryMarshal.Cast<byte, short>(target.AsSpan(0, count));
            var samples = MemoryMarshal.Cast<byte, short>(pcm);
            for (var i = 0; i < result.Length; i += source.Channels)
            {
                if (offset == length)
                {
                    length = source.Read(pcm, pcm.Length, token) / sizeof(short);
                    offset = 0;
                    if (length == 0) return i * sizeof(short);
                }

                for (var c = 0; c < source.Channels; c++)
                {
                    var delta = samples[offset + c] - previous[c];
                    result[i + c] = (short)(previous[c] + delta * (long)phase / outputRate);
                }
                phase += source.SampleRate;
                if (phase >= outputRate)
                {
                    phase -= outputRate;
                    samples.Slice(offset, source.Channels).CopyTo(previous);
                    offset += source.Channels;
                }
            }
            return count;
        }
    }

    public void Dispose()
    {
        output?.Dispose();
        encoder?.Release();
        encoder?.Dispose();
        reader.Dispose();
    }
}
