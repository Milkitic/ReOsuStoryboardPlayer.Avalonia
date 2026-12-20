using System;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DialogHostAvalonia;
using ReOsuStoryboardPlayer.Avalonia.UI.Controls;
using ReOsuStoryboardPlayer.Avalonia.ViewModels.Pages.Play;

namespace ReOsuStoryboardPlayer.Avalonia.Views.Pages.Play;

public partial class PlayPageView : PageViewBase
{
    private const double TopHudClearanceOffset = 72;
    private const double TopHudHorizontalMargin = 12;
    private const double OverlayHorizontalGap = 12;

    // Keep control updates independent of the compositor, including uncapped playback.
    private readonly DispatcherTimer transportTimer = new() { Interval = TimeSpan.FromSeconds(1d / 30) };
    private PlayPageViewModel activePlayer;
    private TopLevel attachedTopLevel;
    private bool hasPositionedOverlay;

    public PlayPageView()
    {
        InitializeComponent();

        transportTimer.Tick += (_, _) =>
        {
            if (!SeekBar.IsScrubbing)
                activePlayer?.RefreshPlaybackTime();
        };

        SeekBar.ScrubStarted += fraction => activePlayer?.BeginScrub(fraction);
        SeekBar.ScrubMoved += fraction => activePlayer?.UpdateScrub(fraction);
        SeekBar.ScrubCompleted += fraction => activePlayer?.EndScrub(fraction);
        SeekBar.StepRequested += delta => activePlayer?.SkipBySeconds(delta);

        Player.PerformanceOverlayBoundsChanged += () => UpdatePerformanceOverlayPosition(animate: hasPositionedOverlay);
        SizeChanged += (_, _) => UpdatePerformanceOverlayPosition(animate: false);
        TopHud.SizeChanged += (_, _) => UpdatePerformanceOverlayPosition(animate: false);

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        PropertyChanged += (_, args) =>
        {
            if (args.Property == IsVisibleProperty)
                UpdateFrameSource();
        };
        DataContextChanged += (_, _) =>
        {
            hasPositionedOverlay = false;
            UpdateFrameSource();
        };
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        AttachTopLevelInput();
        UpdateFrameSource();
        UpdatePerformanceOverlayPosition(animate: false);
        Focus();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        DetachTopLevelInput();
        UpdateFrameSource();
    }

    private void AttachTopLevelInput()
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (attachedTopLevel == topLevel)
            return;

        DetachTopLevelInput();
        attachedTopLevel = topLevel;
        if (attachedTopLevel != null)
            attachedTopLevel.KeyDown += OnTopLevelKeyDown;
    }

    private void DetachTopLevelInput()
    {
        if (attachedTopLevel != null)
        {
            attachedTopLevel.KeyDown -= OnTopLevelKeyDown;
            attachedTopLevel = null;
        }
    }

    private bool IsDialogOpen()
    {
        var host = this.FindAncestorOfType<DialogHost>();
        return host?.IsOpen == true;
    }

    private void OnTopLevelKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Handled || activePlayer == null || !IsLoaded || !IsVisible || IsDialogOpen() || TimeJumpButton.Flyout?.IsOpen == true)
            return;

        // Never hijack typing inside text inputs or slider arrow adjustments.
        var focused = attachedTopLevel?.FocusManager?.GetFocusedElement();
        if (e.Source is TextBox || focused is TextBox)
            return;
        if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down && (e.Source is Slider || focused is Slider))
            return;
        if (e.Key == Key.Space && (e.Source is Button || focused is Button))
            return;

        var step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 1d : 5d;
        switch (e.Key)
        {
            case Key.Space:
            case Key.K:
                activePlayer.PlayOrPauseCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Left:
                activePlayer.SkipBySeconds(-step);
                e.Handled = true;
                break;
            case Key.Right:
                activePlayer.SkipBySeconds(step);
                e.Handled = true;
                break;
            case Key.Up:
                activePlayer.AdjustVolume(0.05f);
                e.Handled = true;
                break;
            case Key.Down:
                activePlayer.AdjustVolume(-0.05f);
                e.Handled = true;
                break;
            case Key.M:
                activePlayer.VolumeMuteOrNotCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.F:
                activePlayer.ShowOrNotFullScreenCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.H:
                activePlayer.ToggleControlPanelCommand.Execute(null);
                e.Handled = true;
                break;
        }
    }

    private void OnJumpFlyoutOpened(object sender, EventArgs e)
    {
        if (activePlayer != null)
            JumpToInput.Text = StoryboardSeekBar.FormatTime(activePlayer.CurrentAudioTime);
        JumpToInput.Focus();
        JumpToInput.SelectAll();
    }

    private void OnJumpInputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            CommitJumpInput();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            TimeJumpButton.Flyout?.Hide();
            e.Handled = true;
        }
    }

    private void OnJumpGoClicked(object sender, RoutedEventArgs e) => CommitJumpInput();

    private void CommitJumpInput()
    {
        if (activePlayer == null)
            return;
        activePlayer.JumpToTimeCommand.Execute(JumpToInput.Text);
        TimeJumpButton.Flyout?.Hide();
    }

    private void OnJumpStartClicked(object sender, RoutedEventArgs e)
    {
        activePlayer?.JumpToTimeCommand.Execute("0");
        TimeJumpButton.Flyout?.Hide();
    }

    private void OnJumpMinus10Clicked(object sender, RoutedEventArgs e)
    {
        activePlayer?.SkipBySeconds(-10);
        if (activePlayer != null)
            JumpToInput.Text = StoryboardSeekBar.FormatTime(activePlayer.CurrentAudioTime);
    }

    private void OnJumpPlus10Clicked(object sender, RoutedEventArgs e)
    {
        activePlayer?.SkipBySeconds(10);
        if (activePlayer != null)
            JumpToInput.Text = StoryboardSeekBar.FormatTime(activePlayer.CurrentAudioTime);
    }

    private void UpdateFrameSource()
    {
        var model = IsLoaded && IsVisible ? DataContext as PlayPageViewModel : null;
        if (activePlayer == model)
            return;

        if (activePlayer != null)
        {
            activePlayer.PlaybackChanged -= OnPlaybackChanged;
            activePlayer.PropertyChanged -= OnPlayerViewModelPropertyChanged;
        }

        activePlayer = model;
        transportTimer.Stop();
        if (model == null)
        {
            Player.Suspend();
            Player.SetPerformanceOverlayTopOffset(0, animate: false);
            return;
        }

        model.PlaybackChanged += OnPlaybackChanged;
        model.PropertyChanged += OnPlayerViewModelPropertyChanged;
        RefreshFrame();
    }

    private void OnPlayerViewModelPropertyChanged(object sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlayPageViewModel.IsControlPanelVisible))
            UpdateTransport();
    }

    private void OnPlaybackChanged()
    {
        if (Dispatcher.CheckAccess())
            RefreshFrame();
        else
            Dispatcher.Post(RefreshFrame);
    }

    private void RefreshFrame()
    {
        if (activePlayer == null)
            return;

        Player.RefreshFrame();
        UpdateTransport();
    }

    private void UpdateTransport()
    {
        var hudVisible = activePlayer is { IsControlPanelVisible: true };
        UpdatePerformanceOverlayPosition(animate: hasPositionedOverlay);

        transportTimer.IsEnabled = hudVisible && activePlayer.AudioPlayer?.IsPlaying == true;
        if (hudVisible && !SeekBar.IsScrubbing)
            activePlayer.RefreshPlaybackTime();
    }

    internal static bool ShouldOffsetPerformanceOverlay(double viewportWidth, double topHudMaxWidth, double overlayRightEdge)
    {
        if (viewportWidth <= 0 || overlayRightEdge <= 0)
            return false;

        var topHudWidth = Math.Min(topHudMaxWidth, Math.Max(0, viewportWidth - TopHudHorizontalMargin * 2));
        var topHudLeft = (viewportWidth - topHudWidth) / 2;
        return topHudLeft < overlayRightEdge + OverlayHorizontalGap;
    }

    private void UpdatePerformanceOverlayPosition(bool animate)
    {
        var hudVisible = (activePlayer ?? DataContext as PlayPageViewModel) is { IsControlPanelVisible: true };
        var viewportWidth = Bounds.Width;
        var overlayRight = Player.PerformanceOverlayRightEdge;
        var topHudMaxWidth = double.IsFinite(TopHud.MaxWidth) ? TopHud.MaxWidth : 960;

        var needsOffset = hudVisible && ShouldOffsetPerformanceOverlay(viewportWidth, topHudMaxWidth, overlayRight);
        Player.SetPerformanceOverlayTopOffset(needsOffset ? TopHudClearanceOffset : 0, animate: animate);
        if (viewportWidth > 0 && overlayRight > 0)
            hasPositionedOverlay = true;
    }
}
