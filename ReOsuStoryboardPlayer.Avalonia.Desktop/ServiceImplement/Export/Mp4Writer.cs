using System;
using System.Threading;
using FFmpeg.AutoGen.Abstractions;
using ReOsuStoryboardPlayer.Avalonia.Services.Export;
using static FFmpeg.AutoGen.Bindings.DynamicallyLinked.DynamicallyLinkedBindings;
using static ReOsuStoryboardPlayer.Avalonia.Desktop.ServiceImplement.Export.MediaBuffer;

namespace ReOsuStoryboardPlayer.Avalonia.Desktop.ServiceImplement.Export;

internal sealed unsafe class Mp4Writer : IDisposable
{
    private AVFormatContext* output;
    private AVStream* videoStream;
    private AVStream* audioStream;
    private AVPacket* packet;
    private AVCodecContext* audio;
    private AVFrame* samples;
    private long audioPosition;

    internal void Open(string path, VideoTrack video, bool includeAudio)
    {
        AVFormatContext* context = null;
        Check(avformat_alloc_output_context2(&context, null, "mp4", path), "Create MP4");
        output = context;
        packet = Require(av_packet_alloc());
        videoStream = AddStream(video.Context);
        videoStream->avg_frame_rate = video.Context->framerate;
        if (includeAudio)
        {
            var codec = avcodec_find_encoder_by_name("aac");
            if (codec == null)
                throw new InvalidOperationException("The AAC encoder is unavailable.");
            audio = Require(avcodec_alloc_context3(codec));
            audio->bit_rate = 192_000;
            audio->sample_rate = AudioReader.SampleRate;
            audio->time_base = new AVRational { num = 1, den = audio->sample_rate };
            audio->sample_fmt = AVSampleFormat.AV_SAMPLE_FMT_FLTP;
            av_channel_layout_default(&audio->ch_layout, 2);
            audio->flags |= ffmpeg.AV_CODEC_FLAG_GLOBAL_HEADER;
            Check(avcodec_open2(audio, codec, null), "Start AAC encoder");
            audioStream = AddStream(audio);
            samples = AudioFrame(audio->frame_size);
        }
        Check(avio_open(&output->pb, path, ffmpeg.AVIO_FLAG_WRITE), "Open MP4 output");
        Check(avformat_write_header(output, null), "Write MP4 header");
    }

    private AVStream* AddStream(AVCodecContext* codec)
    {
        var stream = Require(avformat_new_stream(output, null));
        stream->time_base = codec->time_base;
        Check(avcodec_parameters_from_context(stream->codecpar, codec), "Configure MP4 stream");
        return stream;
    }

    internal void DrainVideo(VideoTrack video) => Drain(video.Context, videoStream, video);

    internal void WriteAudio(AudioReader reader, int completed, VideoExportOptions options, CancellationToken token)
    {
        // Keep interleaving bounded even for multi-hour exports. Trim the last AAC input to the clip.
        var end = (options.EndMs - options.StartMs) * (AudioReader.SampleRate / 1000L);
        var target = Math.Min(end, (long)completed * AudioReader.SampleRate / options.FramesPerSecond);
        while (audioPosition < target)
        {
            samples->nb_samples = (int)Math.Min(end - audioPosition, audio->frame_size);
            reader.Fill(samples, token);
            samples->pts = audioPosition;
            samples->duration = samples->nb_samples;
            Check(avcodec_send_frame(audio, samples), "Submit audio frame");
            Drain(audio, audioStream);
            audioPosition += samples->nb_samples;
        }
    }

    internal void Finish(VideoTrack video)
    {
        Check(avcodec_send_frame(video.Context, null), "Flush video encoder");
        DrainVideo(video);
        if (audio != null)
        {
            Check(avcodec_send_frame(audio, null), "Flush audio encoder");
            Drain(audio, audioStream);
        }
        Check(av_write_trailer(output), "Finish MP4");
        Check(avio_closep(&output->pb), "Close MP4");
    }

    private void Drain(AVCodecContext* codec, AVStream* stream, VideoTrack video = null)
    {
        while (true)
        {
            var result = avcodec_receive_packet(codec, packet);
            if (result == ffmpeg.AVERROR(ffmpeg.EAGAIN) || result == ffmpeg.AVERROR_EOF)
                break;
            Check(result, "Encode frame");
            video?.PacketReceived();
            if (stream == videoStream && packet->duration <= 0)
                packet->duration = 1;
            av_packet_rescale_ts(packet, codec->time_base, stream->time_base);
            packet->stream_index = stream->index;
            Check(av_interleaved_write_frame(output, packet), "Write MP4 packet");
        }
    }

    public void Dispose()
    {
        if (output != null)
        {
            if (output->pb != null)
                avio_closep(&output->pb);
            avformat_free_context(output);
        }
        Free(packet);
        Free(samples);
        Free(audio);
    }
}
