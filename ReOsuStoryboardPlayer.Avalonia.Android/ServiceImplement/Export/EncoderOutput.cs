using System;
using Android.Media;
using Java.Nio;

namespace ReOsuStoryboardPlayer.Avalonia.Android.ServiceImplement.Export;

// MediaMuxer needs the actual output formats (including codec headers) before the first sample.
internal sealed class EncoderOutput(MediaCodec encoder, MediaMuxer muxer, int sampleRate = 0) : IDisposable
{
    private readonly MediaCodec.BufferInfo info = new();
    private int track = -1;
    private int skip;

    public bool Ready => track >= 0;
    public bool Ended { get; private set; }
    public int Samples { get; private set; }
    public int PrimingSamples { get; private set; }
    internal const int AacFrameSize = 1024;

    public bool Drain(long timeoutUs)
    {
        if (Ended) return false;
        var index = encoder.DequeueOutputBuffer(info, timeoutUs);
        if (index == (int)MediaCodecInfoState.OutputFormatChanged)
        {
            using var format = encoder.OutputFormat;
            if (sampleRate != 0)
            {
                // Android's built-in FDK AAC-LC encoders timestamp their two priming packets at zero
                // and one frame. They don't consistently expose the delay in the output format.
                var delay = OperatingSystem.IsAndroidVersionAtLeast(30) && format.ContainsKey(MediaFormat.KeyEncoderDelay)
                    ? format.GetInteger(MediaFormat.KeyEncoderDelay)
                    : encoder.Name is "c2.android.aac.encoder" or "OMX.google.aac.encoder" ? 2 * AacFrameSize : 0;
                skip = Math.Max(0, delay / AacFrameSize);
                PrimingSamples = skip * AacFrameSize;
            }
            track = muxer.AddTrack(format);
            return true;
        }
        if (index < 0)
            return index == (int)MediaCodecInfoState.OutputBuffersChanged;
        try
        {
            Ended = info.Flags.HasFlag(MediaCodecBufferFlags.EndOfStream);
            // The track format already contains the codec config.
            if (info.Size > 0 && !info.Flags.HasFlag(MediaCodecBufferFlags.CodecConfig))
            {
                if (sampleRate > 0)
                {
                    if (skip > 0)
                    {
                        skip--;
                        return true;
                    }
                    if (info.PresentationTimeUs < 0) return true;
                    info.PresentationTimeUs = Samples * 1_000_000L * AacFrameSize / sampleRate;
                }
                using var data = encoder.GetOutputBuffer(index);
                muxer.WriteSampleData(track, data, info);
                Samples++;
            }
            return true;
        }
        finally
        {
            encoder.ReleaseOutputBuffer(index, false);
        }
    }

    public void EndAt(long endUs)
    {
        // An explicit end timestamp also gives single-packet tracks a non-zero duration.
        using var empty = ByteBuffer.AllocateDirect(1);
        info.Set(0, 0, endUs, MediaCodecBufferFlags.EndOfStream);
        muxer.WriteSampleData(track, empty, info);
    }

    public void Dispose() => info.Dispose();
}
