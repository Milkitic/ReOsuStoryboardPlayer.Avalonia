using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using ReOsuStoryboardPlayer.Avalonia.Models;
using ReOsuStoryboardPlayer.Avalonia.Services.Dialog;
using ReOsuStoryboardPlayer.Avalonia.Services.Storyboards;
using ReOsuStoryboardPlayer.Avalonia.Utils.MethodExtensions;
using ReOsuStoryboardPlayer.Avalonia.Utils.SimpleFileSystem.Impl.AvaloniaStorageProvider;
using ReOsuStoryboardPlayer.Avalonia.Utils.SimpleFileSystem.Impl.Zip;

namespace ReOsuStoryboardPlayer.Avalonia.ViewModels.Dialogs.OpenStoryboard;

public partial class OpenStoryboardDialogViewModel(
    ILogger<OpenStoryboardDialogViewModel> logger,
    StoryboardLoader storyboardLoader,
    IDialogManager dialogManager) : DialogViewModelBase
{
    private static readonly Regex BeatmapSetUrlRegex =
        new(@"(?:beatmapsets|s)/(\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex PureDigitsRegex =
        new(@"^\d+$", RegexOptions.Compiled);

    [ObservableProperty]
    private StoryboardInstance downloadInstance;

    [ObservableProperty]
    private string downloadUrl;

    [ObservableProperty]
    private StoryboardInstance folderLoadInstance;

    [ObservableProperty]
    private bool loadFromUrl;

    [ObservableProperty]
    private OpenStoryboardMethods openMethod = OpenStoryboardMethods.OpenLocalZipFile;

    [ObservableProperty]
    private StoryboardInstance parseInstance;

    [ObservableProperty]
    private string parseUrl;

    [ObservableProperty]
    private StoryboardInstance selectedStoryboardInstance;

    [ObservableProperty]
    private StoryboardInstance zipLoadInstance;

    [ObservableProperty]
    public partial string Error { get; private set; }

    [ObservableProperty]
    public partial bool IsBusy { get; private set; }

    public override string DialogIdentifier => nameof(OpenStoryboardDialogViewModel);

    public override string Title => "Open Storyboard";

    public bool IsLocalTab =>
        OpenMethod is OpenStoryboardMethods.OpenLocalZipFile or OpenStoryboardMethods.OpenLocalBeatmapFolder;

    public bool IsUrlTab =>
        OpenMethod is OpenStoryboardMethods.ParseUrl or OpenStoryboardMethods.DownloadZipFile;

    public bool IsParseUrlMode => OpenMethod == OpenStoryboardMethods.ParseUrl;

    public bool IsDownloadZipMode => OpenMethod == OpenStoryboardMethods.DownloadZipFile;

    public string ActiveUrl
    {
        get => IsDownloadZipMode ? DownloadUrl : ParseUrl;
        set
        {
            Error = null;
            var trimmed = value?.Trim();
            if (!string.IsNullOrEmpty(trimmed))
            {
                if (TryExtractBeatmapSetId(trimmed, out _))
                {
                    if (OpenMethod != OpenStoryboardMethods.ParseUrl)
                        OpenMethod = OpenStoryboardMethods.ParseUrl;
                }
                else if (LooksLikeDirectArchiveUrl(trimmed))
                {
                    if (OpenMethod != OpenStoryboardMethods.DownloadZipFile)
                        OpenMethod = OpenStoryboardMethods.DownloadZipFile;
                }
            }

            if (IsDownloadZipMode)
                DownloadUrl = value;
            else
                ParseUrl = value;

            OnPropertyChanged();
            OnPropertyChanged(nameof(CanSubmitUrl));
        }
    }

    public bool CanSubmitUrl => !IsBusy && !string.IsNullOrWhiteSpace(ActiveUrl);

    public string UrlInputLabel => IsDownloadZipMode
        ? "Direct archive URL (.osz / .zip)"
        : "osu! Beatmap URL or BeatmapSet ID";

    public string UrlPlaceholder => IsDownloadZipMode
        ? "https://example.com/beatmap.osz"
        : "https://osu.ppy.sh/beatmapsets/559622 or 559622";

    public string UrlHelperText => IsDownloadZipMode
        ? "Direct HTTP(S) .osz or .zip link"
        : "osu.ppy.sh link or BeatmapSet ID (via Sayobot)";

    partial void OnOpenMethodChanged(OpenStoryboardMethods value)
    {
        Error = null;
        OnPropertyChanged(nameof(IsLocalTab));
        OnPropertyChanged(nameof(IsUrlTab));
        OnPropertyChanged(nameof(IsParseUrlMode));
        OnPropertyChanged(nameof(IsDownloadZipMode));
        OnPropertyChanged(nameof(ActiveUrl));
        OnPropertyChanged(nameof(CanSubmitUrl));
        OnPropertyChanged(nameof(UrlInputLabel));
        OnPropertyChanged(nameof(UrlPlaceholder));
        OnPropertyChanged(nameof(UrlHelperText));
    }

    partial void OnIsBusyChanged(bool value) => OnPropertyChanged(nameof(CanSubmitUrl));

    internal static bool TryExtractBeatmapSetId(string input, out int beatmapSetId)
    {
        beatmapSetId = 0;
        if (string.IsNullOrWhiteSpace(input))
            return false;

        var trimmed = input.Trim();
        if (PureDigitsRegex.IsMatch(trimmed) && int.TryParse(trimmed, out beatmapSetId) && beatmapSetId > 0)
            return true;

        var match = BeatmapSetUrlRegex.Match(trimmed);
        return match.Success && int.TryParse(match.Groups[1].Value, out beatmapSetId) && beatmapSetId > 0;
    }

    internal static bool LooksLikeDirectArchiveUrl(string input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return false;

        var trimmed = input.Trim();
        if (!trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return false;

        if (TryExtractBeatmapSetId(trimmed, out _))
            return false;

        return trimmed.Contains(".osz", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Contains(".zip", StringComparison.OrdinalIgnoreCase);
    }

    [RelayCommand]
    private void SelectLocalTab()
    {
        if (!IsLocalTab)
            OpenMethod = OpenStoryboardMethods.OpenLocalZipFile;
    }

    [RelayCommand]
    private void SelectUrlTab()
    {
        if (!IsUrlTab)
            OpenMethod = OpenStoryboardMethods.ParseUrl;
    }

    [RelayCommand]
    private void SelectParseUrlMode() => OpenMethod = OpenStoryboardMethods.ParseUrl;

    [RelayCommand]
    private void SelectDownloadZipMode() => OpenMethod = OpenStoryboardMethods.DownloadZipFile;

    [RelayCommand]
    private async Task PasteUrl()
    {
        try
        {
            var clipboard = (Application.Current as App)?.TopLevel?.Clipboard;
            if (clipboard is null)
                return;

            var text = await clipboard.TryGetTextAsync();
            if (!string.IsNullOrWhiteSpace(text))
                ActiveUrl = text.Trim();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not read clipboard text.");
        }
    }

    [RelayCommand]
    private async Task OpenZipFromLocalFileSystem(CancellationToken cancellationToken)
    {
        if (IsBusy)
            return;

        Error = null;
        OpenMethod = OpenStoryboardMethods.OpenLocalZipFile;

        var topLevel = (Application.Current as App)?.TopLevel;
        if (topLevel is null)
        {
            logger.LogErrorEx("TopLevel is null");
            Error = "Unable to open the system file picker.";
            return;
        }

        var storageProvider = topLevel.StorageProvider;
        IsBusy = true;
        try
        {
            using var file = (await storageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Select .osz or .zip beatmap archive",
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType("Beatmap archive (*.osz, *.zip)") { Patterns = ["*.osz", "*.zip"] },
                    new FilePickerFileType("osu! beatmap (*.osz)") { Patterns = ["*.osz"] },
                    new FilePickerFileType("ZIP archive (*.zip)") { Patterns = ["*.zip"] }
                ]
            })).FirstOrDefault();

            if (file is null || cancellationToken.IsCancellationRequested)
                return;

            await LoadLocalZipFileAsync(file, cancellationToken);
        }
        catch (Exception e)
        {
            logger.LogErrorEx(e, $"can't load storyboard from local .zip:{e.Message}");
            Error = $"Could not load archive: {e.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void SwitchMethod(string methodName)
    {
        OpenMethod = Enum.TryParse<OpenStoryboardMethods>(methodName, true, out var d) ? d : OpenMethod;
        logger.LogInformationEx($"current OpenMethod: {OpenMethod}");
    }

    [RelayCommand]
    private async Task OpenFolderFromLocalFileSystem(CancellationToken cancellationToken)
    {
        if (IsBusy)
            return;

        Error = null;
        OpenMethod = OpenStoryboardMethods.OpenLocalBeatmapFolder;

        var topLevel = (Application.Current as App)?.TopLevel;
        if (topLevel is null)
        {
            logger.LogErrorEx("TopLevel is null");
            Error = "Unable to open the system folder picker.";
            return;
        }

        var storageProvider = topLevel.StorageProvider;
        IsBusy = true;
        try
        {
            var folder = (await storageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                AllowMultiple = false,
                Title = "Select beatmap folder"
            })).FirstOrDefault();

            if (folder is null || cancellationToken.IsCancellationRequested)
                return;

            await LoadLocalFolderAsync(folder, cancellationToken);
        }
        catch (Exception e)
        {
            logger.LogErrorEx(e, $"can't load storyboard from local folder:{e.Message}");
            Error = $"Could not load beatmap folder: {e.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    internal async Task LoadDroppedItemAsync(IStorageItem item, CancellationToken cancellationToken = default)
    {
        if (IsBusy || item is null)
            return;

        Error = null;
        IsBusy = true;
        try
        {
            if (item is IStorageFolder folder)
            {
                OpenMethod = OpenStoryboardMethods.OpenLocalBeatmapFolder;
                await LoadLocalFolderAsync(folder, cancellationToken);
            }
            else if (item is IStorageFile file)
            {
                if (!file.Name.EndsWith(".osz", StringComparison.OrdinalIgnoreCase) &&
                    !file.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    Error = "Please drop a .osz/.zip archive or an unpacked beatmap folder.";
                    return;
                }

                OpenMethod = OpenStoryboardMethods.OpenLocalZipFile;
                await LoadLocalZipFileAsync(file, cancellationToken);
            }
        }
        catch (Exception e)
        {
            logger.LogErrorEx(e, $"can't load dropped storyboard:{e.Message}");
            Error = $"Could not load dropped item: {e.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task LoadLocalZipFileAsync(IStorageFile file, CancellationToken cancellationToken)
    {
        using var loadingDialog = new LoadingDialogViewModel("Reading beatmap archive…");
        dialogManager.ShowDialog(loadingDialog).NoWait();
        await loadingDialog.WaitForAttachedView();

        using var fs = await file.OpenReadAsync();
        using var ms = new MemoryStream();
        await fs.CopyToAsync(ms, cancellationToken);
        if (cancellationToken.IsCancellationRequested)
            return;

        var dir = await ZipFileSystemBuilder.LoadFromZipFileBytes(ms.ToArray());
        if (cancellationToken.IsCancellationRequested)
            return;

        var instance = await storyboardLoader.LoadStoryboard(dir);
        if (cancellationToken.IsCancellationRequested)
        {
            instance?.Dispose();
            return;
        }

        ZipLoadInstance = instance;
        SelectedStoryboardInstance = instance;
        CloseDialog();
    }

    private async Task LoadLocalFolderAsync(IStorageFolder folder, CancellationToken cancellationToken)
    {
        using var loadingDialog = new LoadingDialogViewModel("Scanning beatmap folder…");
        dialogManager.ShowDialog(loadingDialog).NoWait();
        await loadingDialog.WaitForAttachedView();

        var dir = await AvaloniaStorageProviderFileSystemBuilder.LoadFromAvaloniaStorageFolder(folder);
        if (cancellationToken.IsCancellationRequested)
            return;

        var instance = await storyboardLoader.LoadStoryboard(dir);
        if (cancellationToken.IsCancellationRequested)
        {
            instance?.Dispose();
            return;
        }

        FolderLoadInstance = instance;
        SelectedStoryboardInstance = instance;
        CloseDialog();
    }

    [RelayCommand]
    private async Task Comfirm(CancellationToken cancellationToken)
    {
        if (IsBusy)
            return;

        Error = null;
        logger.LogInformationEx($"current open method: {OpenMethod}");
        IsBusy = true;
        try
        {
            if (OpenMethod == OpenStoryboardMethods.ParseUrl)
            {
                if (!await TryLoadFromParsingBeatmapUrl(ParseUrl))
                    return;

                SelectedStoryboardInstance = ParseInstance;
            }
            else if (OpenMethod == OpenStoryboardMethods.DownloadZipFile)
            {
                if (!await LoadFromDownloadingZipUrl(DownloadUrl))
                    return;

                SelectedStoryboardInstance = DownloadInstance;
            }
            else if (OpenMethod == OpenStoryboardMethods.OpenLocalBeatmapFolder)
            {
                if (FolderLoadInstance is null)
                {
                    Error = "Select a local beatmap folder first.";
                    return;
                }

                SelectedStoryboardInstance = FolderLoadInstance;
            }
            else if (OpenMethod == OpenStoryboardMethods.OpenLocalZipFile)
            {
                if (ZipLoadInstance is null)
                {
                    Error = "Select a local .osz or .zip file first.";
                    return;
                }

                SelectedStoryboardInstance = ZipLoadInstance;
            }

            CloseDialog();
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task<byte[]> DownloadFile(string dlUrl)
    {
        using var httpClient = new HttpClient();
        var startTime = DateTime.Now;
        logger.LogInformationEx($"begin download url: {dlUrl}");
        var bytes = await httpClient.GetByteArrayAsync(dlUrl);
        var downloadTime = DateTime.Now;
        logger.LogInformationEx($"download done, cost time: {(downloadTime - startTime).TotalMilliseconds:F2}ms");
        return bytes;
    }

    private async Task<bool> LoadFromDownloadingZipUrl(string dlUrl)
    {
        if (string.IsNullOrWhiteSpace(dlUrl) || !Uri.TryCreate(dlUrl.Trim(), UriKind.Absolute, out _))
        {
            Error = "Enter a valid http:// or https:// URL to a .zip or .osz archive.";
            return false;
        }

        try
        {
            using var loadingDialog = new LoadingDialogViewModel("Downloading archive…");
            dialogManager.ShowDialog(loadingDialog).NoWait();
            await loadingDialog.WaitForAttachedView();

            var zipFileBytes = await DownloadFile(dlUrl.Trim());
            var dir = await ZipFileSystemBuilder.LoadFromZipFileBytes(zipFileBytes);
            var instance = await storyboardLoader.LoadStoryboard(dir);

            DownloadInstance = instance;
            return true;
        }
        catch (Exception e)
        {
            logger.LogErrorEx(e, $"can't load storyboard from .zip/.osz download:{dlUrl} {e.Message}");
            Error = $"Download or parsing failed: {e.Message}";
            return false;
        }
    }

    private async Task<bool> TryLoadFromParsingBeatmapUrl(string beatmapUrl)
    {
        if (!TryExtractBeatmapSetId(beatmapUrl, out var beatmapSetId))
        {
            logger.LogErrorEx($"beatmapset can't be matched: {beatmapUrl}");
            Error = "Enter an osu! beatmapset URL (e.g. https://osu.ppy.sh/beatmapsets/559622) or numeric BeatmapSet ID.";
            return false;
        }

        try
        {
            using var loadingDialog = new LoadingDialogViewModel($"Downloading beatmap #{beatmapSetId}…");
            dialogManager.ShowDialog(loadingDialog).NoWait();
            await loadingDialog.WaitForAttachedView();

            byte[] zipFileBytes;
            try
            {
                zipFileBytes = await DownloadFile($"https://dl.sayobot.cn/beatmaps/download/full/{beatmapSetId}");
            }
            catch (Exception primaryEx)
            {
                logger.LogWarning(primaryEx, $"Primary sayobot mirror failed for {beatmapSetId}, trying fallback mirror.");
                try
                {
                    zipFileBytes = await DownloadFile($"https://txy1.sayobot.cn/download/osz/{beatmapSetId}");
                }
                catch (Exception fallbackEx)
                {
                    logger.LogErrorEx(fallbackEx,
                        $"sayobot can't download beatmap directly, please try other ways:{beatmapUrl} {fallbackEx.Message}");
                    Error = "Could not download beatmap from Sayobot mirror. Try a direct archive URL or local file.";
                    return false;
                }
            }

            var dir = await ZipFileSystemBuilder.LoadFromZipFileBytes(zipFileBytes);
            var instance = await storyboardLoader.LoadStoryboard(dir);

            ParseInstance = instance;
            return true;
        }
        catch (Exception e)
        {
            logger.LogErrorEx(e, $"can't load storyboard from parsing url:{beatmapUrl} {e.Message}");
            Error = $"Could not load beatmap #{beatmapSetId}: {e.Message}";
            return false;
        }
    }

    [RelayCommand]
    private void Close()
    {
        if (!IsBusy)
            CloseDialog();
    }
}
