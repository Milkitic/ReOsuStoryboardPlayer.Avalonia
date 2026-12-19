using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using NAudio.Vorbis;
using NAudio.Wave;
using NLayer.NAudioSupport;
using ReOsuStoryboardPlayer.Avalonia.Models;
using ReOsuStoryboardPlayer.Avalonia.Services.Persistences;

namespace ReOsuStoryboardPlayer.Avalonia.Services.Audio;

public abstract class NAudioManager(ILogger logger, IPersistence persistence) : IAudioManager
{
    public async Task<IAudioPlayer> LoadAudio(Stream stream, double prependLeadInSeconds)
    {
        // Archive entries and browser file handles may only support sequential, asynchronous reads.
        // Keep the compressed data independent of the storyboard so seeks never touch the archive.
        var data = new MemoryStream();
        try
        {
            using (stream)
                await stream.CopyToAsync(data);
            data.Position = 0;
            var leadIn = TimeSpan.FromSeconds(Math.Max(0, prependLeadInSeconds));
            return OperatingSystem.IsBrowser()
                ? await OpenAsync(data, leadIn)
                : await Task.Run(() => OpenAsync(data, leadIn));
        }
        catch
        {
            data.Dispose();
            throw;
        }
    }

    private Task<IAudioPlayer> OpenAsync(MemoryStream data, TimeSpan leadIn)
    {
        var header = data.GetBuffer().AsSpan(0, (int)data.Length);
        if (header.Length < 12)
            throw new InvalidDataException("The audio file is empty or incomplete.");

        WaveStream reader;
        if (header.StartsWith("RIFF"u8) && header[8..].StartsWith("WAVE"u8))
            reader = new WaveFileReader(data);
        else if (header.StartsWith("OggS"u8) && header[..Math.Min(header.Length, 128)].IndexOf("vorbis"u8) >= 0)
            reader = new VorbisWaveReader(data, true);
        else if (header.StartsWith("ID3"u8) ||
                 (header[0] == 0xFF && (header[1] & 0xE0) == 0xE0 && (header[1] & 6) != 0))
            reader = new ManagedMpegStream(data, true);
        else
            return OpenOtherFormatAsync(data, leadIn);
        return CreatePlayerAsync(reader, leadIn);
    }

    protected virtual Task<IAudioPlayer> OpenOtherFormatAsync(MemoryStream data, TimeSpan leadIn) =>
        throw new InvalidDataException("Unsupported music format. Try MP3, Ogg Vorbis or WAV.");

    protected async Task<IAudioPlayer> CreatePlayerAsync(WaveStream reader, TimeSpan leadIn)
    {
        try
        {
            var settings = await persistence.Load();
            var samples = new PlaybackSamples(reader, leadIn, settings.AudioSampleRate);
            var output = await OpenOutputAsync(samples, settings);
            return new NAudioPlayer(output, samples.Duration, samples.LeadIn, logger, reader);
        }
        catch
        {
            reader.Dispose();
            throw;
        }
    }

    protected abstract Task<IAudioOutput> OpenOutputAsync(PlaybackSamples samples, StoryboardPlayerSetting settings);
}
