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
    private IStorageFile outputFile;
    private bool closing;

    public override string DialogIdentifier => nameof(ExportDialogViewModel);
    public override string Title => "Export MP4";
    public bool BrowserSave => exporter?.Target == VideoExportTarget.Browser;
    public string AudioLabel => BrowserSave
        ? "Include original audio (AAC or Opus)"
        : "Include original audio (AAC, 192 kb/s)";
    public string[] Codecs { get; } = ["H.264", "H.265 (HEVC)"];
    public EncoderChoice[] Encoders { get; }

    [ObservableProperty] public partial string Width { get; set; } = "1920";
    [ObservableProperty] public partial string Height { get; set; } = "1080";
    [ObservableProperty] public partial string Fps { get; set; } = "60";
    [ObservableProperty] public partial string Bitrate { get; set; } = "60000";
    [ObservableProperty] public partial string Start { get; set; } = "0";
    [ObservableProperty] public partial string End { get; set; }
    [ObservableProperty] public partial int CodecIndex { get; set; }
    [ObservableProperty] public partial EncoderChoice Encoder { get; set; }
    [ObservableProperty] public partial bool IncludeAudio { get; set; } = true;
    [ObservableProperty] public partial string OutputPath { get; set; }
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
        if (exporter?.Target is VideoExportTarget.Browser or VideoExportTarget.StorageFile)
        {
            Width = "1280";
            Height = "720";
            Fps = "30";
            Bitrate = "8000";
            Encoders =
            [
                new(VideoEncoder.Automatic, "Automatic"),
                new(VideoEncoder.Hardware, BrowserSave ? "Prefer hardware" : "Hardware"),
                new(VideoEncoder.Software, BrowserSave ? "Prefer software" : "Software (CPU)")
            ];
            if (BrowserSave)
                OutputPath = SuggestedName();
        }
        else
        {
            Encoders =
            [
                new(VideoEncoder.Automatic, "Automatic"),
                new(VideoEncoder.Nvidia, "NVIDIA NVENC"),
                new(VideoEncoder.Amd, "AMD AMF"),
                new(VideoEncoder.Intel, "Intel Quick Sync"),
                new(VideoEncoder.Direct3D12, "Direct3D 12 Video"),
                new(VideoEncoder.MediaFoundation, "Windows Media Foundation"),
                new(VideoEncoder.Software, "Software (CPU)")
            ];
        }
        Encoder = Encoders[0];
        durationMs = VideoExportOptions.FullDurationMs(storyboard, duration);
        End = durationMs.ToString(CultureInfo.InvariantCulture);
    }

    private string SuggestedName()
    {
        var name = storyboard.StoryboardInfo.DisplayName;
        foreach (var invalid in Path.GetInvalidFileNameChars().Concat("<>:\"/\\|?*"))
            name = name.Replace(invalid, '_');
        return name + ".mp4";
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
            var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Export MP4",
                SuggestedFileName = Path.GetFileName(OutputPath) ?? SuggestedName(),
                // Android appends DefaultExtension even when the suggested name already contains it.
                DefaultExtension = exporter.Target == VideoExportTarget.StorageFile ? null : "mp4",
                FileTypeChoices = [new FilePickerFileType("MP4 video") { Patterns = ["*.mp4"], MimeTypes = ["video/mp4"] }],
                ShowOverwritePrompt = true
            });
            if (file == null)
                return;
            try
            {
                if (closing)
                    return;
                var path = exporter.Target == VideoExportTarget.StorageFile ? file.Name : file.TryGetLocalPath();
                if (path == null || !path.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Choose a file with the .mp4 extension.");
                outputFile?.Dispose();
                outputFile = file;
                file = null;
                OutputPath = path;
            }
            finally
            {
                file?.Dispose();
            }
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
            if (!BrowserSave && OutputPath == null)
                await Browse();
            if ((!BrowserSave && OutputPath == null) || token.IsCancellationRequested)
                return;
            options = options with { OutputPath = OutputPath, OutputFile = outputFile };
            options.Validate();
            var progress = new Progress<VideoExportProgress>(value =>
            {
                if (!ExportCommand.IsRunning || token.IsCancellationRequested)
                    return;
                Percent = value.Completed * 100d / value.Total;
                var name = Encoders.First(choice => choice.Encoder == value.Encoder).Name;
                Status = $"{name}  ·  {value.Completed:N0} / {value.Total:N0} frames  ·  {Percent:F1}%";
            });
            await exporter.ExportAsync(storyboard, settings, options, progress, token);
            Completed = true;
        }
        catch (OperationCanceledException)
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

    internal async Task CancelPendingExport()
    {
        closing = true;
        ExportCommand.Cancel();
        await (ExportCommand.ExecutionTask ?? Task.CompletedTask);
        outputFile?.Dispose();
        outputFile = null;
    }
}
