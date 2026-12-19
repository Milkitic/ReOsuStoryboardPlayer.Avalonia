using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using Android.Media;
using Java.Nio;

namespace ReOsuStoryboardPlayer.Avalonia.Android.ServiceImplement.Audio;

// Pull interleaved 16-bit PCM from a local media file. MediaExtractor needs random access.
internal sealed class AndroidPcmReader : IDisposable
{
    private readonly MediaExtractor extractor = new();
    private readonly MediaCodec.BufferInfo info = new();
    private MediaCodec decoder;
    private ByteBuffer raw;
    private bool inputEnded, outputEnded;
    private long skipBytes;
    private byte[] block = [];
    private int offset, available;

    public int SampleRate { get; private set; }
    public int Channels { get; private set; }
    public int FrameSize => Channels * sizeof(short);

    public void Open(string path, int startMs)
    {
        extractor.SetDataSource(path);
        for (var i = 0; i < extractor.TrackCount; i++)
        {
            using var format = extractor.GetTrackFormat(i);
            var mime = format.GetString(MediaFormat.KeyMime);
            if (mime?.StartsWith("audio/", StringComparison.Ordinal) != true)
                continue;

            extractor.SelectTrack(i);
            SampleRate = format.GetInteger(MediaFormat.KeySampleRate);
            Channels = format.GetInteger(MediaFormat.KeyChannelCount);
            if (Channels is < 1 or > 2 || SampleRate <= 0)
                throw new InvalidDataException("Only mono and stereo music tracks are supported.");
            // MP3 extractors can jump past the requested sample even with PreviousSync.
            // Trim the decoded PCM so playback and the first exported frame use the same origin.
            skipBytes = (startMs * (long)SampleRate + 500) / 1000 * FrameSize;
            if (mime == "audio/raw")
            {
                ValidatePcm(format);
                raw = ByteBuffer.AllocateDirect(256 * 1024);
            }
            else
            {
                decoder = MediaCodec.CreateDecoderByType(mime);
                decoder.Configure(format, null, null, MediaCodecConfigFlags.None);
                decoder.Start();
            }
            return;
        }
        throw new InvalidDataException("No audio track was found.");
    }

    public int Read(byte[] target, int count, CancellationToken token)
    {
        var written = 0;
        while (written < count)
        {
            token.ThrowIfCancellationRequested();
            if (available == 0)
            {
                if (outputEnded) break;
                ReadBlock(token);
                continue;
            }
            var length = Math.Min(available, count - written);
            Array.Copy(block, offset, target, written, length);
            offset += length;
            available -= length;
            written += length;
        }
        return written;
    }

    private void ReadBlock(CancellationToken token)
    {
        if (raw != null)
        {
            raw.Clear();
            var size = extractor.ReadSampleData(raw, 0);
            if (size < 0)
            {
                outputEnded = true;
                return;
            }
            CopyBlock(raw, 0, size);
            extractor.Advance();
            return;
        }

        var lastInput = Stopwatch.GetTimestamp();
        while (!outputEnded && available == 0)
        {
            token.ThrowIfCancellationRequested();
            var input = inputEnded ? -1 : decoder.DequeueInputBuffer(0);
            if (input >= 0)
            {
                using var buffer = decoder.GetInputBuffer(input);
                var size = extractor.ReadSampleData(buffer, 0);
                inputEnded = size < 0;
                decoder.QueueInputBuffer(input, 0, Math.Max(size, 0), inputEnded ? 0 : extractor.SampleTime,
                    inputEnded ? MediaCodecBufferFlags.EndOfStream : MediaCodecBufferFlags.None);
                if (!inputEnded) extractor.Advance();
                lastInput = Stopwatch.GetTimestamp();
            }

            var index = decoder.DequeueOutputBuffer(info, input >= 0 ? 0 : 10_000);
            if (index == (int)MediaCodecInfoState.OutputFormatChanged)
            {
                using var format = decoder.OutputFormat;
                ValidatePcm(format);
            }
            else if (index >= 0)
            {
                try
                {
                    outputEnded = info.Flags.HasFlag(MediaCodecBufferFlags.EndOfStream);
                    if (info.Size > 0)
                    {
                        using var buffer = decoder.GetOutputBuffer(index);
                        CopyBlock(buffer, info.Offset, info.Size);
                    }
                }
                finally { decoder.ReleaseOutputBuffer(index, false); }
            }
            else if (Stopwatch.GetElapsedTime(lastInput).TotalSeconds > 15)
                throw new TimeoutException("The audio decoder stopped responding.");
        }
    }

    private void CopyBlock(ByteBuffer source, int position, int size)
    {
        var skip = (int)Math.Min(skipBytes, size);
        skipBytes -= skip;
        size -= skip;
        if (size == 0) return;
        if (block.Length < size) block = new byte[size];
        source.Position(position + skip);
        source.Get(block, 0, size);
        offset = 0;
        available = size;
    }

    private void ValidatePcm(MediaFormat format)
    {
        if (format.GetInteger(MediaFormat.KeySampleRate) != SampleRate ||
            format.GetInteger(MediaFormat.KeyChannelCount) != Channels ||
            (format.ContainsKey(MediaFormat.KeyPcmEncoding) &&
             format.GetInteger(MediaFormat.KeyPcmEncoding) != (int)Encoding.Pcm16bit))
            throw new InvalidDataException("The audio decoder returned an unsupported PCM format.");
    }

    public void Dispose()
    {
        decoder?.Release();
        decoder?.Dispose();
        raw?.Dispose();
        info.Dispose();
        extractor.Release();
        extractor.Dispose();
    }
}
