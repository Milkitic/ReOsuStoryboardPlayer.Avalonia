using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ReOsuStoryboardPlayer.Avalonia.Models;
using ReOsuStoryboardPlayer.Avalonia.Services.Export;
using ReOsuStoryboardPlayer.Avalonia.Services.Storyboards;
using ReOsuStoryboardPlayer.Core.Base;

namespace ReOsuStoryboardPlayer.Avalonia.ViewModels.Dialogs.Export;

public sealed record EncoderChoice(VideoEncoder Encoder, string Name)
{
    public override string ToString() => Name;
}

public sealed partial class ExportDialogViewModel : DialogViewModelBase
{
    private readonly IVideoExporter exporter;
    private readonly StoryboardInstance storyboard;
    private readonly StoryboardPlayerSetting settings;
    private readonly int durationMs;

    public override string DialogIdentifier => nameof(ExportDialogViewModel);
    public override string Title => "Export MP4";
    public string[] Codecs { get; } = ["H.264", "H.265 (HEVC)"];
    public EncoderChoice[] Encoders { get; } =
    [
        new(VideoEncoder.Automatic, "Automatic"),
        new(VideoEncoder.Nvidia, "NVIDIA NVENC"),
        new(VideoEncoder.Amd, "AMD AMF"),
        new(VideoEncoder.Intel, "Intel Quick Sync"),
        new(VideoEncoder.Direct3D12, "Direct3D 12 Video"),
        new(VideoEncoder.MediaFoundation, "Windows Media Foundation"),
        new(VideoEncoder.Software, "Software (CPU)")
    ];

    [ObservableProperty] public partial string Width { get; set; } = "1920";
    [ObservableProperty] public partial string Height { get; set; } = "1080";
    [ObservableProperty] public partial string Fps { get; set; } = "60";
    [ObservableProperty] public partial string Bitrate { get; set; } = "60000";
    [ObservableProperty] public partial string Start { get; set; } = "0";
    [ObservableProperty] public partial string End { get; set; }
    [ObservableProperty] public partial int CodecIndex { get; set; }
    [ObservableProperty] public partial EncoderChoice Encoder { get; set; }
    [ObservableProperty] public partial bool IncludeAudio { get; set; } = true;
    [ObservableProperty] public partial string OutputPath { get; private set; }
    [ObservableProperty] public partial string Error { get; private set; }
    [ObservableProperty] public partial string Status { get; private set; }
    [ObservableProperty] public partial double Percent { get; private set; }
    [ObservableProperty] public partial bool Completed { get; private set; }

    public ExportDialogViewModel(IVideoExporter exporter, StoryboardInstance storyboard, StoryboardPlayerSetting settings,
        TimeSpan duration)
    {
        this.exporter = exporter;
        this.storyboard = storyboard;
        this.settings = settings;
        Encoder = Encoders[0];
        // Generated backgrounds can extend to int.MaxValue. Only real events can extend the song.
        var lastEvent = storyboard.ObjectList
            .Where(obj => obj is not StoryboardBackgroundObject && obj.FrameEndTime < int.MaxValue)
            .Select(obj => obj.FrameEndTime).DefaultIfEmpty().Max();
        durationMs = Math.Max((int)Math.Ceiling(duration.TotalMilliseconds), lastEvent + 1);
        End = durationMs.ToString(CultureInfo.InvariantCulture);
    }

    [RelayCommand]
    private async Task Browse()
    {
        Error = null;
        try
        {
            var storage = (Application.Current as App)?.TopLevel?.StorageProvider;
            if (storage?.CanSave != true)
                throw new InvalidOperationException("A save dialog is unavailable on this device.");
            var name = storyboard.StoryboardInfo.DisplayName;
            foreach (var invalid in Path.GetInvalidFileNameChars())
                name = name.Replace(invalid, '_');
            using var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Export MP4",
                SuggestedFileName = Path.GetFileName(OutputPath) ?? name + ".mp4",
                DefaultExtension = "mp4",
                FileTypeChoices = [new FilePickerFileType("MP4 video") { Patterns = ["*.mp4"] }],
                ShowOverwritePrompt = true
            });
            if (file == null)
                return;
            var path = file.TryGetLocalPath();
            if (path == null || !path.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Choose a local file with the .mp4 extension.");
            OutputPath = path;
        }
        catch (Exception ex)
        {
            Error = ex.Message;
        }
    }

    internal VideoExportOptions CreateOptions(string path)
    {
        static int Number(string text, string label) =>
            int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
                ? value : throw new ArgumentException($"{label} must be a whole number.");

        var options = new VideoExportOptions(path, Number(Width, "Width"), Number(Height, "Height"),
            Number(Fps, "Frame rate"), Number(Bitrate, "Bitrate"), Number(Start, "Start"), Number(End, "End"),
            (VideoCodec)CodecIndex, Encoder?.Encoder ?? VideoEncoder.Automatic, IncludeAudio);
        options.ValidateParameters();
        if (options.EndMs > durationMs)
            throw new ArgumentException($"End cannot exceed the storyboard length of {durationMs} ms.");
        return options;
    }

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task Export(CancellationToken token)
    {
        Error = null;
        Percent = 0;
        Status = "Preparing storyboard…";
        try
        {
            var options = CreateOptions(OutputPath);
            if (OutputPath == null)
                await Browse();
            if (OutputPath == null || token.IsCancellationRequested)
                return;
            var progress = new Progress<VideoExportProgress>(value =>
            {
                if (!ExportCommand.IsRunning || token.IsCancellationRequested)
                    return;
                Percent = value.Completed * 100d / value.Total;
                var name = Encoders.First(choice => choice.Encoder == value.Encoder).Name;
                Status = $"{name}  ·  {value.Completed:N0} / {value.Total:N0} frames  ·  {Percent:F1}%";
            });
            await exporter.ExportAsync(storyboard, settings, options with { OutputPath = OutputPath }, progress, token);
            Completed = true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Leave the settings available for another export.
        }
        catch (Exception ex)
        {
            Error = ex.Message;
        }
    }

    [RelayCommand]
    private void Close()
    {
        if (!ExportCommand.IsRunning)
            CloseDialog();
    }

    public override void OnViewBeforeUnload(Control view) => ExportCommand.Cancel();

    internal Task CancelPendingExport()
    {
        ExportCommand.Cancel();
        return ExportCommand.ExecutionTask ?? Task.CompletedTask;
    }
}
