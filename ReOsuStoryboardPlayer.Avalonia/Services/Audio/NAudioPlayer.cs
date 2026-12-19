using System;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;

namespace ReOsuStoryboardPlayer.Avalonia.Services.Audio;

/// <summary>The device reports rendered time since Start, independent of decoder read-ahead.</summary>
public interface IAudioOutput : IDisposable
{
    TimeSpan Elapsed { get; }
    float Volume { set; }
    void Start(TimeSpan offset, Action<Exception> ended);
    void Stop();
}

public sealed class NAudioPlayer(IAudioOutput output, TimeSpan duration, TimeSpan leadIn,
    ILogger logger, IDisposable source = null) : ObservableObject, IAudioPlayer
{
    private readonly object gate = new();
    private TimeSpan origin, position;
    private int generation;
    private bool playing;
    private bool available = true;
    private float volume = 1;

    public TimeSpan Duration => duration;
    public TimeSpan LeadIn => leadIn;
    public bool IsPlaying { get => playing; private set => SetProperty(ref playing, value); }
    public bool IsAvaliable { get => available; private set => SetProperty(ref available, value); }

    public float Volume
    {
        get => volume;
        set
        {
            var next = float.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;
            if (!available || next == volume) return;
            output.Volume = next;
            SetProperty(ref volume, next);
        }
    }

    // The storyboard clock can be read on the compositor thread during a seek or page change.
    public TimeSpan CurrentTime
    {
        get
        {
            lock (gate)
            {
                if (playing)
                {
                    var now = origin + output.Elapsed;
                    // A device can reset its counter before the UI receives the end notification.
                    if (now > position)
                        position = now > Duration + LeadIn ? Duration + LeadIn : now;
                }
                return position - LeadIn;
            }
        }
    }

    public void Play()
    {
        lock (gate)
        {
            if (!available || playing) return;
            if (position >= Duration + LeadIn)
                position = TimeSpan.Zero;
            origin = position;
            var id = ++generation;
            output.Start(origin, error => Dispatcher.UIThread.Post(() => OnEnded(id, error)));
            IsPlaying = true;
        }
    }

    public void Pause()
    {
        lock (gate)
        {
            if (playing)
                Seek(CurrentTime, true);
        }
    }

    public void Stop() => Seek(-LeadIn, true);

    public void Seek(TimeSpan timeSpan, bool pause)
    {
        lock (gate)
        {
            if (!available) return;
            // Stop flushes queued samples, so a seek or pause cannot replay stale audio on resume.
            generation++;
            if (playing) output.Stop();
            position = TimeSpan.FromTicks(Math.Clamp(timeSpan.Ticks, -LeadIn.Ticks, Duration.Ticks)) + LeadIn;
            IsPlaying = false;
            if (!pause && timeSpan < Duration)
                Play();
        }
    }

    private void OnEnded(int id, Exception error)
    {
        lock (gate)
        {
            if (!available || generation != id || !playing) return;
            if (error == null)
                position = Duration + LeadIn;
            else
                logger.LogError(error, "Audio playback failed");
            IsPlaying = false;
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (!available) return;
            generation++;
            IsPlaying = false;
            IsAvaliable = false;
            try { output.Dispose(); }
            finally { source?.Dispose(); }
        }
    }
}
