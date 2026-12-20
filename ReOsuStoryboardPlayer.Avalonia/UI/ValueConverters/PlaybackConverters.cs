using System;
using Avalonia.Data.Converters;
using Avalonia.Media;
using FluentIcons.Common;

namespace ReOsuStoryboardPlayer.Avalonia.UI.ValueConverters;

public static class PlaybackConverters
{
    private static readonly IBrush PlayingBrush = new SolidColorBrush(Color.FromRgb(0x6C, 0xCB, 0x5F));
    private static readonly IBrush PausedBrush = new SolidColorBrush(Color.FromRgb(0xFC, 0xC4, 0x19));

    public static readonly FuncValueConverter<bool, string> StatusText =
        new(playing => playing ? "Playing" : "Paused");

    public static readonly FuncValueConverter<bool, IBrush> StatusBrush =
        new(playing => playing ? PlayingBrush : PausedBrush);

    public static readonly FuncValueConverter<bool, Symbol> StatusIcon =
        new(playing => playing ? Symbol.Play : Symbol.Pause);

    public static readonly FuncValueConverter<bool, Symbol> PlayPauseIcon =
        new(playing => playing ? Symbol.Pause : Symbol.Play);

    public static readonly FuncValueConverter<bool, string> PlayPauseToolTip =
        new(playing => playing ? "Pause (Space)" : "Play (Space)");

    public static readonly FuncValueConverter<float, Symbol> VolumeIcon =
        new(volume => volume <= 0f ? Symbol.SpeakerMute : volume < 0.5f ? Symbol.Speaker1 : Symbol.Speaker2);

    public static readonly FuncValueConverter<float, string> VolumePercentText =
        new(volume => $"{Math.Round(Math.Clamp(volume, 0f, 1f) * 100f):0}%");

    public static readonly FuncValueConverter<bool, Symbol> FullScreenIcon =
        new(fullScreen => fullScreen ? Symbol.FullScreenMinimize : Symbol.FullScreenMaximize);

    public static readonly FuncValueConverter<bool, string> FullScreenToolTip =
        new(fullScreen => fullScreen ? "Exit fullscreen (F / Esc)" : "Fullscreen (F)");
}
