using System;
using System.IO;
using System.Threading;
using FFmpeg.AutoGen.Abstractions;
using static FFmpeg.AutoGen.Bindings.DynamicallyLinked.DynamicallyLinkedBindings;
using static ReOsuStoryboardPlayer.Avalonia.Desktop.ServiceImplement.Export.MediaBuffer;

namespace ReOsuStoryboardPlayer.Avalonia.Desktop.ServiceImplement.Export;

internal sealed unsafe class AudioReader : IDisposable
{
    internal const int SampleRate = 48_000;
    private readonly MediaInput input = new();
    private AVFormatContext* format;
    private AVCodecContext* decoder;
    private int streamIndex;
    private AVPacket* packet;
    private AVFrame* decoded;
    private AVFrame* converted;
    private SwrContext* resampler;
    private int offset, count, capacity;
    private long skip;
    private bool drained;

    internal void Open(Stream source, int startMs)
    {
        format = input.Open(source);
        AVCodec* codec = null;
        streamIndex = Check(av_find_best_stream(format, AVMediaType.AVMEDIA_TYPE_AUDIO, -1, -1, &codec, 0),
            "Find audio stream");
        decoder = Require(avcodec_alloc_context3(codec));
        var stream = format->streams[streamIndex];
        Check(avcodec_parameters_to_context(decoder, stream->codecpar), "Read audio format");
        decoder->pkt_timebase = stream->time_base;
        Check(avcodec_open2(decoder, codec, null), "Open audio decoder");
        packet = Require(av_packet_alloc());
        decoded = Require(av_frame_alloc());
        resampler = Require(swr_alloc());
        capacity = 4096;
        converted = AudioFrame(capacity);
        // Count actual resampled samples, including decoder delay compensation. Packet seeks
        // alone do not give sample-accurate starts for MP3 and other compressed sources.
        skip = startMs * (SampleRate / 1000L);
    }

    internal void Fill(AVFrame* frame, CancellationToken token)
    {
        Check(av_frame_make_writable(frame), "Prepare audio frame");
        var written = 0;
        while (written < frame->nb_samples)
        {
            token.ThrowIfCancellationRequested();
            if (offset == count && !ConvertNext(token))
            {
                // Storyboard events can continue beyond the song.
                Check(av_samples_set_silence(frame->extended_data, written, frame->nb_samples - written,
                    2, AVSampleFormat.AV_SAMPLE_FMT_FLTP), "Pad audio");
                break;
            }
            var skipped = (int)Math.Min(skip, count - offset);
            skip -= skipped;
            offset += skipped;
            var length = Math.Min(count - offset, frame->nb_samples - written);
            if (length == 0)
                continue;
            Check(av_samples_copy(frame->extended_data, converted->extended_data, written, offset, length,
                2, AVSampleFormat.AV_SAMPLE_FMT_FLTP), "Copy audio samples");
            offset += length;
            written += length;
        }
    }

    private bool ConvertNext(CancellationToken token)
    {
        offset = 0;
        count = 0;
        while (count == 0 && !drained)
        {
            var hasInput = Decode(token);
            // PCM can specify only a channel count. Match the layout inferred by the resampler.
            if (hasInput && decoded->ch_layout.order == AVChannelOrder.AV_CHANNEL_ORDER_UNSPEC)
                av_channel_layout_default(&decoded->ch_layout, decoded->ch_layout.nb_channels);
            if (swr_is_initialized(resampler) == 0)
            {
                if (!hasInput)
                    throw new InvalidDataException("The audio stream contains no samples.");
                Check(swr_config_frame(resampler, converted, decoded), "Configure audio conversion");
                Check(swr_init(resampler), "Start audio conversion");
            }

            var required = Check(swr_get_out_samples(resampler, hasInput ? decoded->nb_samples : 0),
                "Measure audio conversion");
            if (required > capacity)
            {
                var next = AudioFrame(required);
                Free(converted);
                converted = next;
                capacity = required;
            }
            // The frame API also checks for format changes before reading the input planes.
            converted->nb_samples = capacity;
            Check(swr_convert_frame(resampler, converted, hasInput ? decoded : null), "Resample audio");
            count = converted->nb_samples;
            drained = !hasInput && count == 0;
        }
        return count != 0;
    }

    private bool Decode(CancellationToken token)
    {
        while (true)
        {
            var result = avcodec_receive_frame(decoder, decoded);
            if (result == ffmpeg.AVERROR_EOF)
                return false;
            if (result != ffmpeg.AVERROR(ffmpeg.EAGAIN))
            {
                Check(result, "Decode audio");
                return true;
            }

            while (true)
            {
                token.ThrowIfCancellationRequested();
                result = av_read_frame(format, packet);
                if (result == ffmpeg.AVERROR_EOF)
                {
                    Check(avcodec_send_packet(decoder, null), "Finish audio decoding");
                    break;
                }
                Check(result, "Read audio packet");
                if (packet->stream_index == streamIndex)
                {
                    Check(avcodec_send_packet(decoder, packet), "Submit audio packet");
                    av_packet_unref(packet);
                    break;
                }
                av_packet_unref(packet);
            }
        }
    }

    public void Dispose()
    {
        var swr = resampler;
        swr_free(&swr);
        Free(converted);
        Free(decoded);
        Free(packet);
        Free(decoder);
        input.Dispose();
    }
}
