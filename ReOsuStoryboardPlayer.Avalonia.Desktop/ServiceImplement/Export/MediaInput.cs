using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using FFmpeg.AutoGen.Abstractions;
using static FFmpeg.AutoGen.Bindings.DynamicallyLinked.DynamicallyLinkedBindings;
using static ReOsuStoryboardPlayer.Avalonia.Desktop.ServiceImplement.Export.MediaBuffer;

namespace ReOsuStoryboardPlayer.Avalonia.Desktop.ServiceImplement.Export;

// Read the same virtual file as the player, including audio inside an OSZ archive.
internal sealed unsafe class MediaInput : IDisposable
{
    private GCHandle handle;
    private AVIOContext* io;
    private AVFormatContext* format;

    internal AVFormatContext* Open(Stream stream)
    {
        handle = GCHandle.Alloc(stream);
        const int size = 32768;
        var buffer = Require((byte*)av_malloc(size));
        io = avio_alloc_context(buffer, size, 0, (void*)GCHandle.ToIntPtr(handle),
            new() { Pointer = (nint)(delegate* unmanaged[Cdecl]<void*, byte*, int, int>)&Read },
            default, new() { Pointer = (nint)(delegate* unmanaged[Cdecl]<void*, long, int, long>)&Seek });
        if (io == null)
        {
            av_free(buffer);
            throw new OutOfMemoryException();
        }

        var input = Require(avformat_alloc_context());
        input->pb = io;
        input->flags |= ffmpeg.AVFMT_FLAG_CUSTOM_IO;
        AVDictionary* options = null;
        try
        {
            // A beatmap audio file must never open another file or URL through a nested playlist.
            Check(av_dict_set(&options, "protocol_whitelist", "", 0), "Configure audio input");
            Check(av_dict_set(&options, "format_whitelist", "mp3,ogg,wav,flac,aac,mov,matroska,asf,aiff,wv", 0),
                "Configure audio formats");
            Check(avformat_open_input(&input, null, null, &options), "Open storyboard audio");
        }
        finally
        {
            format = input;
            av_dict_free(&options);
        }
        Check(avformat_find_stream_info(format, null), "Read storyboard audio");
        return format;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int Read(void* opaque, byte* buffer, int size)
    {
        try
        {
            var stream = (Stream)GCHandle.FromIntPtr((nint)opaque).Target;
            var read = stream.Read(new Span<byte>(buffer, size));
            return read == 0 ? ffmpeg.AVERROR_EOF : read;
        }
        catch { return ffmpeg.AVERROR_EXTERNAL; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static long Seek(void* opaque, long offset, int whence)
    {
        try
        {
            var stream = (Stream)GCHandle.FromIntPtr((nint)opaque).Target;
            return (whence & ffmpeg.AVSEEK_SIZE) != 0
                ? stream.Length : stream.Seek(offset, (SeekOrigin)(whence & ~ffmpeg.AVSEEK_FORCE));
        }
        catch { return ffmpeg.AVERROR_EXTERNAL; }
    }

    public void Dispose()
    {
        var input = format;
        avformat_close_input(&input);
        if (io != null)
        {
            var context = io;
            av_free(context->buffer);
            avio_context_free(&context);
        }
        if (handle.IsAllocated)
            handle.Free();
    }
}
