using Avalonia.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using ReOsuStoryboardPlayer.Avalonia.Models;
using ReOsuStoryboardPlayer.Avalonia.Services.Audio;
using ReOsuStoryboardPlayer.Avalonia.Services.Dialog;
using ReOsuStoryboardPlayer.Avalonia.Services.Export;
using ReOsuStoryboardPlayer.Avalonia.Services.Navigation;
using ReOsuStoryboardPlayer.Avalonia.Services.Render;
using ReOsuStoryboardPlayer.Avalonia.Services.Storyboards;
using ReOsuStoryboardPlayer.Avalonia.Services.Window;
using ReOsuStoryboardPlayer.Avalonia.Utils.MethodExtensions;
using ReOsuStoryboardPlayer.Avalonia.ViewModels.Dialogs.Export;
using System;
using System.ComponentModel;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;

namespace ReOsuStoryboardPlayer.Avalonia.ViewModels.Pages.Play;

public partial class PlayPageViewModel : PageViewModelBase
{
    private readonly IAudioManager audioManager;
    private readonly IDialogManager dialogManager;
    private readonly ILogger<PlayPageViewModel> logger;
    private readonly IStoryboardLoadDialog storyboardLoadDialog;
    private readonly IWindowManager windowManager;
    private readonly IPageNavigationManager navigation;
    private readonly IRenderManager renderManager;
    private readonly IVideoExporter exporter;
    public bool CanExportVideo => exporter != null;
    private readonly string homeWindowTitle;
    private bool resumeAfterScrub;
    private long lastScrubTickMs;

    [ObservableProperty]
    private IAudioPlayer audioPlayer;

    [ObservableProperty]
    private bool isControlPanelVisible = true;

    [ObservableProperty]
    private StoryboardInstance storyboardInstance;

    [ObservableProperty]
    private StoryboardPlayerSetting storyboardPlayerSetting;

    [ObservableProperty]
    private float storyboardPlayTime;

    public bool IsFullScreen => windowManager?.IsFullScreen ?? false;

    public string StoryboardHeadline
    {
        get
        {
            if (StoryboardInstance == null)
                return string.Empty;

            var info = StoryboardInstance.StoryboardInfo;
            var artist = info.Artist?.Trim();
            var title = info.Title?.Trim();
            if (!string.IsNullOrEmpty(artist) && !string.IsNullOrEmpty(title))
                return $"{artist} - {title}";
            return !string.IsNullOrEmpty(title) ? title : artist ?? string.Empty;
        }
    }

    public string StoryboardDifficulty => StoryboardInstance?.StoryboardInfo.DifficultyName?.Trim() ?? string.Empty;

    public string StoryboardCreator
    {
        get
        {
            var creator = StoryboardInstance?.StoryboardInfo.Creator?.Trim();
            return string.IsNullOrEmpty(creator) ? string.Empty : $"by {creator}";
        }
    }

    public bool HasStoryboardMetadata =>
        !string.IsNullOrEmpty(StoryboardDifficulty) || !string.IsNullOrEmpty(StoryboardCreator);

    public float PlaybackVolume
    {
        get => StoryboardPlayerSetting is { Muted: false } settings ? settings.Volume : 0;
        set
        {
            if (StoryboardPlayerSetting == null || value == PlaybackVolume)
                return;
            StoryboardPlayerSetting.Volume = Math.Clamp(value, 0f, 1f);
            StoryboardPlayerSetting.Muted = false;
            ApplyVolume();
        }
    }

    private void ApplyVolume()
    {
        if (AudioPlayer != null && StoryboardPlayerSetting != null)
            AudioPlayer.Volume = PlaybackVolume;
        OnPropertyChanged(nameof(PlaybackVolume));
    }

    partial void OnStoryboardPlayerSettingChanged(StoryboardPlayerSetting value) => ApplyVolume();

    public PlayPageViewModel(
        IDialogManager dialogManager,
        IStoryboardLoadDialog storyboardLoadDialog,
        ILogger<PlayPageViewModel> logger,
        IWindowManager windowManager,
        IAudioManager audioManager,
        IPageNavigationManager navigation,
        IRenderManager renderManager,
        IVideoExporter exporter = null)
    {
        this.dialogManager = dialogManager;
        this.storyboardLoadDialog = storyboardLoadDialog;
        this.logger = logger;
        this.windowManager = windowManager;
        this.audioManager = audioManager;
        this.navigation = navigation;
        this.renderManager = renderManager;
        this.exporter = exporter;
        homeWindowTitle = windowManager?.MainWindowTitle;
        if (windowManager != null)
            windowManager.PropertyChanged += OnWindowManagerPropertyChanged;
    }

    private void OnWindowManagerPropertyChanged(object sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(IWindowManager.IsFullScreen))
            OnPropertyChanged(nameof(IsFullScreen));
    }

    internal event Action PlaybackChanged;

    public override string Title => "主页";

    [ObservableProperty]
    public partial TimeSpan CurrentAudioTime { get; private set; }

    // Both the clock and the progress bar use the same sample of the audio clock.
    internal void RefreshPlaybackTime() => CurrentAudioTime = AudioPlayer?.CurrentTime ?? TimeSpan.Zero;

    partial void OnStoryboardInstanceChanged(StoryboardInstance value)
    {
        OnPropertyChanged(nameof(StoryboardHeadline));
        OnPropertyChanged(nameof(StoryboardDifficulty));
        OnPropertyChanged(nameof(StoryboardCreator));
        OnPropertyChanged(nameof(HasStoryboardMetadata));
        UpdateTitle();
    }

    partial void OnAudioPlayerChanged(IAudioPlayer oldValue, IAudioPlayer newValue)
    {
        if (oldValue != null)
            oldValue.PropertyChanged -= OnAudioPlayerPropertyChanged;
        if (newValue != null)
            newValue.PropertyChanged += OnAudioPlayerPropertyChanged;
        ApplyVolume();
        RefreshPlaybackTime();
        PlaybackChanged?.Invoke();
    }

    private void OnAudioPlayerPropertyChanged(object sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(IAudioPlayer.IsPlaying):
                UpdateTitle();
                PlaybackChanged?.Invoke();
                break;
        }
    }

    private void UpdateTitle()
    {
        if (windowManager == null)
            return;

        windowManager.MainWindowTitle =
            $"{(AudioPlayer?.IsPlaying ?? false ? "Playing" : "Paused")} {StoryboardInstance?.StoryboardInfo.BeatmapSetId} {StoryboardInstance?.StoryboardInfo.Artist} - {StoryboardInstance?.StoryboardInfo.Title} [{StoryboardInstance?.StoryboardInfo.DifficultyName}]";
    }

    [RelayCommand(AllowConcurrentExecutions = false)]
    private async Task LoadStoryboardInstance(CancellationToken token = default)
    {
        try
        {
            var instance = await storyboardLoadDialog.OpenLoaderDialog();
            if (instance is null || token.IsCancellationRequested)
                return;

            logger.LogInformationEx($"user loaded storyboard instance: {instance}");
            Stop();

            var oldAudioPlayer = AudioPlayer;
            AudioPlayer = await audioManager.LoadAudio(instance);
            logger.LogInformationEx("Begin dispose old audio player.");
            oldAudioPlayer?.Dispose();

            var oldInstance = StoryboardInstance;
            StoryboardInstance = instance;
            logger.LogInformationEx("Begin dispose old storyboard instance.");
            oldInstance.Dispose();

            StoryboardPlayTime = -(float) AudioPlayer.LeadIn.TotalMilliseconds;
        }
        catch (Exception e)
        {
            var msg = e.Message;
            logger.LogErrorEx(e, $"open storyboard dialog exception: {e.Message}");
            await dialogManager.ShowMessageDialog(msg, DialogMessageType.Error);
        }
    }

    [RelayCommand]
    private async Task ExportVideo()
    {
        var audio = AudioPlayer;
        if (exporter == null || StoryboardInstance == null || audio?.IsAvaliable != true)
            return;

        var resume = audio.IsPlaying;
        if (resume)
            audio.Pause();
        var dialog = new ExportDialogViewModel(exporter, StoryboardInstance, StoryboardPlayerSetting, audio.Duration);
        try
        {
            await dialogManager.ShowDialog(dialog);
        }
        finally
        {
            await dialog.CancelPendingExport();
            if (resume && audio == AudioPlayer)
                audio.Play();
        }
    }

    [RelayCommand]
    private void Play() => AudioPlayer?.Play();

    [RelayCommand]
    private void Pause() => AudioPlayer?.Pause();

    [RelayCommand]
    private void Stop() => AudioPlayer?.Stop();

    [RelayCommand]
    private async Task ReturnHome()
    {
        using var audio = AudioPlayer;
        using var storyboard = StoryboardInstance;
        Stop();
        AudioPlayer = null;
        StoryboardInstance = null;
        if (windowManager != null)
        {
            windowManager.PropertyChanged -= OnWindowManagerPropertyChanged;
            if (windowManager.IsFullScreen)
                CancelFullScreen();
            windowManager.MainWindowTitle = homeWindowTitle;
        }
        await navigation.TryPopPage();

        // Let the compositor finish any frame still reading the audio clock or textures.
        await renderManager.InvokeInRenderAsync(_ => { });
    }

    [RelayCommand]
    private void CancelFullScreen()
    {
        if (windowManager == null)
            return;
        windowManager.IsFullScreen = false;
        OnPropertyChanged(nameof(IsFullScreen));
    }

    [RelayCommand]
    private void ShowOrNotFullScreen()
    {
        if (windowManager == null)
            return;
        windowManager.IsFullScreen = !windowManager.IsFullScreen;
        OnPropertyChanged(nameof(IsFullScreen));
    }

    [RelayCommand]
    private void ShowOrHideControlPanel(PointerEventArgs e)
    {
        IsControlPanelVisible = !IsControlPanelVisible;
        if (e != null)
            e.Handled = true;
    }

    [RelayCommand]
    private void ToggleControlPanel() => IsControlPanelVisible = !IsControlPanelVisible;

    [RelayCommand]
    private void PlayOrPause()
    {
        if (AudioPlayer is null)
            return;
        if (!AudioPlayer.IsAvaliable)
            return;

        if (AudioPlayer.IsPlaying)
            Pause();
        else
            Play();
    }

    [RelayCommand]
    private void SkipBackward() => SkipBySeconds(-5);

    [RelayCommand]
    private void SkipForward() => SkipBySeconds(5);

    internal void SkipBySeconds(double deltaSeconds)
    {
        if (AudioPlayer is not { IsAvaliable: true } audio)
            return;

        var min = -audio.LeadIn;
        var max = audio.Duration;
        var target = audio.CurrentTime + TimeSpan.FromSeconds(deltaSeconds);
        if (target < min)
            target = min;
        else if (target > max)
            target = max;

        var wasPlaying = audio.IsPlaying;
        audio.Seek(target, !wasPlaying);
        CurrentAudioTime = target;
        PlaybackChanged?.Invoke();
    }

    internal void AdjustVolume(float delta)
    {
        if (StoryboardPlayerSetting == null)
            return;
        PlaybackVolume = Math.Clamp(PlaybackVolume + delta, 0f, 1f);
    }

    [RelayCommand]
    private void VolumeMuteOrNot()
    {
        if (AudioPlayer is null)
            return;
        if (!AudioPlayer.IsAvaliable)
            return;

        if (StoryboardPlayerSetting == null)
            return;
        var wasAudible = PlaybackVolume > 0;
        if (StoryboardPlayerSetting.Volume == 0)
            StoryboardPlayerSetting.Volume = 1;
        StoryboardPlayerSetting.Muted = wasAudible;
        ApplyVolume();
    }

    internal static bool TryParseJumpTime(string input, out TimeSpan result)
    {
        result = TimeSpan.Zero;
        if (string.IsNullOrWhiteSpace(input))
            return false;

        var text = input.Trim();
        var negative = text.StartsWith('-');
        if (negative || text.StartsWith('+'))
            text = text[1..].Trim();

        if (text.Contains(':'))
        {
            var parts = text.Split(':');
            if (parts.Length is < 2 or > 3)
                return false;

            int hours = 0;
            int minutes;
            double seconds;

            if (parts.Length == 3)
            {
                if (!int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out hours) || hours < 0)
                    return false;
                if (!int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out minutes) || minutes < 0)
                    return false;
                if (!double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out seconds) || seconds < 0 || !double.IsFinite(seconds))
                    return false;
            }
            else
            {
                if (!int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out minutes) || minutes < 0)
                    return false;
                if (!double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out seconds) || seconds < 0 || !double.IsFinite(seconds))
                    return false;
            }

            var parsed = TimeSpan.FromHours(hours) + TimeSpan.FromMinutes(minutes) + TimeSpan.FromSeconds(seconds);
            result = negative ? -parsed : parsed;
            return true;
        }

        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var ms) && double.IsFinite(ms))
        {
            result = TimeSpan.FromMilliseconds(negative ? -ms : ms);
            return true;
        }

        return false;
    }

    [RelayCommand]
    private void JumpToTime(string input)
    {
        if (AudioPlayer is not { IsAvaliable: true } audio)
            return;
        if (!TryParseJumpTime(input, out var time))
            return;

        var min = -audio.LeadIn;
        var max = audio.Duration;
        if (time < min)
            time = min;
        else if (time > max)
            time = max;

        var wasPlaying = audio.IsPlaying;
        audio.Seek(time, !wasPlaying);
        CurrentAudioTime = time;
        PlaybackChanged?.Invoke();
    }

    internal void BeginScrub(double fraction)
    {
        if (AudioPlayer is not { IsAvaliable: true } audio)
            return;

        resumeAfterScrub = audio.IsPlaying;
        if (resumeAfterScrub)
            audio.Pause();

        lastScrubTickMs = Environment.TickCount64;
        var time = FractionToTime(audio, fraction);
        audio.Seek(time, true);
        CurrentAudioTime = time;
        PlaybackChanged?.Invoke();
    }

    internal void UpdateScrub(double fraction)
    {
        if (AudioPlayer is not { IsAvaliable: true } audio)
            return;

        var time = FractionToTime(audio, fraction);
        CurrentAudioTime = time;

        // Throttle live audio/frame seeks while dragging so storyboard previews smoothly at ~30 Hz without audio glitches.
        var now = Environment.TickCount64;
        if (now - lastScrubTickMs < 33)
            return;

        lastScrubTickMs = now;
        audio.Seek(time, true);
        PlaybackChanged?.Invoke();
    }

    internal void EndScrub(double fraction)
    {
        if (AudioPlayer is not { IsAvaliable: true } audio)
            return;

        var shouldResume = resumeAfterScrub;
        resumeAfterScrub = false;

        var time = FractionToTime(audio, fraction);
        audio.Seek(time, !shouldResume);
        if (shouldResume && !audio.IsPlaying)
            audio.Play();

        CurrentAudioTime = time;
        PlaybackChanged?.Invoke();
    }

    internal void SeekToProgress(double fraction)
    {
        if (AudioPlayer is not { IsAvaliable: true } audio)
            return;

        var wasPlaying = audio.IsPlaying;
        var time = FractionToTime(audio, fraction);
        audio.Seek(time, !wasPlaying);
        CurrentAudioTime = time;
        PlaybackChanged?.Invoke();
    }

    private static TimeSpan FractionToTime(IAudioPlayer audio, double fraction) =>
        (audio.Duration + audio.LeadIn) * Math.Clamp(fraction, 0, 1) - audio.LeadIn;
}
