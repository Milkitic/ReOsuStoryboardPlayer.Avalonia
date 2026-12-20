using System;
using System.Diagnostics;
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
using ReOsuStoryboardPlayer.Avalonia.UI.Controls;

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
    public string StoryboardTitle => storyboard?.StoryboardInfo.DisplayName ?? string.Empty;
    public string AudioLabel => BrowserSave
        ? "Include original audio (AAC or Opus)"
        : "Include original audio (AAC, 192 kb/s)";
    public string[] Codecs { get; } = ["H.264", "H.265 (HEVC)"];
    public EncoderChoice[] Encoders { get; }
    public int FullDurationMs => durationMs;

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
    [ObservableProperty] public partial bool IsExporting { get; private set; }
    [ObservableProperty] public partial string ActiveEncoderName { get; private set; }
    [ObservableProperty] public partial string FrameProgressText { get; private set; }
    [ObservableProperty] public partial string SpeedAndEtaText { get; private set; }

    public bool IsConfiguring => !IsExporting && !Completed;
    public string PercentText => $"{Percent:F1}%";

    public bool Is720p => Width?.Trim() == "1280" && Height?.Trim() == "720";
    public bool Is1080p => Width?.Trim() == "1920" && Height?.Trim() == "1080";
    public bool Is1440p => Width?.Trim() == "2560" && Height?.Trim() == "1440";
    public bool Is4K => Width?.Trim() == "3840" && Height?.Trim() == "2160";
    public bool Is30Fps => Fps?.Trim() == "30";
    public bool Is60Fps => Fps?.Trim() == "60";
    public bool Is120Fps => Fps?.Trim() == "120";

    public bool IsCustomRange =>
        Start?.Trim() != "0" || End?.Trim() != durationMs.ToString(CultureInfo.InvariantCulture);

    public string RangeSummary
    {
        get
        {
            if (!TryInt(Start, out var startMs) || !TryInt(End, out var endMs) || startMs < 0 || endMs <= startMs)
                return "Invalid start/end range";

            var span = TimeSpan.FromMilliseconds(endMs - startMs);
            return $"{StoryboardSeekBar.FormatTime(TimeSpan.FromMilliseconds(startMs))} – {StoryboardSeekBar.FormatTime(TimeSpan.FromMilliseconds(endMs))} ({FormatCompactDuration(span)})";
        }
    }

    public string ExportSummary
    {
        get
        {
            if (!TryInt(Width, out var w) || !TryInt(Height, out var h) ||
                !TryInt(Fps, out var fps) || !TryInt(Start, out var s) || !TryInt(End, out var e) ||
                w <= 0 || h <= 0 || fps <= 0 || e <= s)
                return "Check video settings";

            var frames = ((long)(e - s) * fps + 999) / 1000;
            return $"{w}×{h} @ {fps} fps, {frames:N0} frames";
        }
    }

    public string EstimatedSizeText
    {
        get
        {
            if (!TryInt(Bitrate, out var kbps) || !TryInt(Start, out var s) || !TryInt(End, out var e) ||
                kbps <= 0 || e <= s)
                return string.Empty;

            var seconds = (e - s) / 1000.0;
            var totalKbps = kbps + (IncludeAudio ? 192.0 : 0.0);
            var megabytes = totalKbps * seconds / 8.0 / 1024.0;
            return megabytes >= 1024.0
                ? $"~{megabytes / 1024.0:F2} GB est."
                : $"~{Math.Max(0.1, megabytes):F1} MB est.";
        }
    }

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

    partial void OnWidthChanged(string value) => NotifyResolutionAndSummary();
    partial void OnHeightChanged(string value) => NotifyResolutionAndSummary();
    partial void OnFpsChanged(string value)
    {
        OnPropertyChanged(nameof(Is30Fps));
        OnPropertyChanged(nameof(Is60Fps));
        OnPropertyChanged(nameof(Is120Fps));
        OnPropertyChanged(nameof(ExportSummary));
    }

    partial void OnBitrateChanged(string value) => OnPropertyChanged(nameof(EstimatedSizeText));
    partial void OnIncludeAudioChanged(bool value) => OnPropertyChanged(nameof(EstimatedSizeText));

    partial void OnStartChanged(string value) => NotifyRangeAndSummary();
    partial void OnEndChanged(string value) => NotifyRangeAndSummary();
    partial void OnPercentChanged(double value) => OnPropertyChanged(nameof(PercentText));
    partial void OnCompletedChanged(bool value) => OnPropertyChanged(nameof(IsConfiguring));
    partial void OnIsExportingChanged(bool value) => OnPropertyChanged(nameof(IsConfiguring));

    private void NotifyResolutionAndSummary()
    {
        OnPropertyChanged(nameof(Is720p));
        OnPropertyChanged(nameof(Is1080p));
        OnPropertyChanged(nameof(Is1440p));
        OnPropertyChanged(nameof(Is4K));
        OnPropertyChanged(nameof(ExportSummary));
    }

    private void NotifyRangeAndSummary()
    {
        OnPropertyChanged(nameof(IsCustomRange));
        OnPropertyChanged(nameof(RangeSummary));
        OnPropertyChanged(nameof(ExportSummary));
        OnPropertyChanged(nameof(EstimatedSizeText));
    }

    [RelayCommand]
    private void ApplyResolutionPreset(string preset)
    {
        switch (preset)
        {
            case "720p":
                Width = "1280";
                Height = "720";
                break;
            case "1080p":
                Width = "1920";
                Height = "1080";
                break;
            case "1440p":
                Width = "2560";
                Height = "1440";
                break;
            case "4K":
                Width = "3840";
                Height = "2160";
                break;
        }
    }

    [RelayCommand]
    private void ApplyFpsPreset(string fpsValue)
    {
        if (!string.IsNullOrWhiteSpace(fpsValue))
            Fps = fpsValue;
    }

    [RelayCommand]
    private void ResetFullRange()
    {
        Start = "0";
        End = durationMs.ToString(CultureInfo.InvariantCulture);
    }

    [RelayCommand]
    private void ExportAgain()
    {
        if (IsExporting)
            return;
        Completed = false;
        Error = null;
        Percent = 0;
        Status = null;
        FrameProgressText = null;
        SpeedAndEtaText = null;
    }

    private static bool TryInt(string text, out int value) =>
        int.TryParse(text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);

    private static string FormatCompactDuration(TimeSpan duration)
    {
        if (duration.TotalHours >= 1)
            return duration.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture);
        if (duration.TotalMinutes >= 1)
            return $"{(int)duration.TotalMinutes}m {duration.Seconds:D2}s";
        return $"{duration.TotalSeconds:F1}s";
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
        ActiveEncoderName = Encoder?.Name ?? "Automatic";
        FrameProgressText = "Preparing storyboard…";
        SpeedAndEtaText = string.Empty;
        Status = "Preparing storyboard…";
        IsExporting = true;
        var stopwatch = Stopwatch.StartNew();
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
                Percent = value.Total > 0 ? Math.Clamp(value.Completed * 100d / value.Total, 0, 100) : 0;
                var name = Encoders.First(choice => choice.Encoder == value.Encoder).Name;
                ActiveEncoderName = name;
                FrameProgressText = $"{value.Completed:N0} / {value.Total:N0} frames";
                Status = $"{name} — {value.Completed:N0}/{value.Total:N0} frames ({Percent:F1}%)";

                var elapsedSeconds = stopwatch.Elapsed.TotalSeconds;
                if (elapsedSeconds >= 0.4 && value.Completed > 0)
                {
                    var encodeFps = value.Completed / elapsedSeconds;
                    var remainingFrames = Math.Max(0, value.Total - value.Completed);
                    var eta = TimeSpan.FromSeconds(remainingFrames / Math.Max(0.1, encodeFps));
                    SpeedAndEtaText = $"{encodeFps:F0} fps, ~{FormatCompactDuration(eta)} left";
                }
                else
                {
                    SpeedAndEtaText = "Encoding…";
                }
            });
            await exporter.ExportAsync(storyboard, settings, options, progress, token);
            Percent = 100;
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
        finally
        {
            IsExporting = false;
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
