using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Messaging;
using ReOsuStoryboardPlayer.Avalonia.Utils;

namespace ReOsuStoryboardPlayer.Avalonia.ViewModels.Dialogs.OpenStoryboard;

public partial class LoadingDialogViewModel : DialogViewModelBase, IDisposable
{
    private readonly Stopwatch elapsed = new();
    private DispatcherTimer elapsedTimer;

    [ObservableProperty]
    private string message = "Initializing…";

    [ObservableProperty]
    private string stageTitle;

    [ObservableProperty]
    private string elapsedText = "00:00";

    private TaskCompletionSource waitForAttachedViewTokenSource = new();

    public LoadingDialogViewModel(string initialStage = "Loading storyboard…")
    {
        stageTitle = initialStage;
    }

    public override string DialogIdentifier { get; } =
        nameof(LoadingDialogViewModel) + DateTime.UtcNow.Ticks;

    public override string Title { get; } = "Loading Storyboard";

    public void Dispose()
    {
        StopTimer();
        CloseDialog();
    }

    public Task WaitForAttachedView()
    {
        return waitForAttachedViewTokenSource.Task;
    }

    public override void OnViewBeforeUnload(Control view)
    {
        base.OnViewBeforeUnload(view);
        StopTimer();
        WeakReferenceMessenger.Default.Unregister<EventBoardcastLoggerProvider.LogEntry>(this);
        waitForAttachedViewTokenSource = new TaskCompletionSource();
    }

    public override void OnViewAfterLoaded(Control view)
    {
        base.OnViewAfterLoaded(view);
        elapsed.Restart();
        elapsedTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        elapsedTimer.Tick += (_, _) =>
        {
            var t = elapsed.Elapsed;
            ElapsedText = t.TotalHours >= 1
                ? t.ToString(@"h\:mm\:ss")
                : t.ToString(@"mm\:ss");
        };
        elapsedTimer.Start();
        WeakReferenceMessenger.Default.Register<EventBoardcastLoggerProvider.LogEntry>(this, OnLogRecordRecv);
        waitForAttachedViewTokenSource?.TrySetResult();
    }

    private void StopTimer()
    {
        elapsedTimer?.Stop();
        elapsedTimer = null;
        elapsed.Stop();
    }

    internal static string InferStageTitle(string logRecord, string currentStage)
    {
        if (string.IsNullOrWhiteSpace(logRecord))
            return currentStage;

        if (logRecord.Contains("download", StringComparison.OrdinalIgnoreCase))
            return "Downloading beatmap archive…";
        if (logRecord.Contains("zip", StringComparison.OrdinalIgnoreCase) ||
            logRecord.Contains("archive", StringComparison.OrdinalIgnoreCase))
            return "Reading archive files…";
        if (logRecord.Contains("audio", StringComparison.OrdinalIgnoreCase))
            return "Preparing audio track…";
        if (logRecord.Contains("atlas", StringComparison.OrdinalIgnoreCase) ||
            logRecord.Contains("texture", StringComparison.OrdinalIgnoreCase) ||
            logRecord.Contains("sprite", StringComparison.OrdinalIgnoreCase) ||
            logRecord.Contains("image", StringComparison.OrdinalIgnoreCase))
            return "Loading sprites and textures…";
        if (logRecord.Contains("parse", StringComparison.OrdinalIgnoreCase) ||
            logRecord.Contains("storyboard", StringComparison.OrdinalIgnoreCase) ||
            logRecord.Contains(".osb", StringComparison.OrdinalIgnoreCase))
            return "Parsing storyboard commands…";

        return currentStage;
    }

    private void OnLogRecordRecv(object recipient, EventBoardcastLoggerProvider.LogEntry msg)
    {
        var record = msg.logRecord?.Trim();
        if (string.IsNullOrEmpty(record))
            return;

        if (Dispatcher.UIThread.CheckAccess())
        {
            ApplyLogRecord(record);
        }
        else
        {
            Dispatcher.UIThread.Post(() => ApplyLogRecord(record));
        }
    }

    private void ApplyLogRecord(string record)
    {
        Message = record;
        StageTitle = InferStageTitle(record, StageTitle);
    }
}
