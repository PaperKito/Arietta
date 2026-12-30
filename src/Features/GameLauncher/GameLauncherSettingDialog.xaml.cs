using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Arietta.Core;
using Arietta.Features.Background;
using Arietta.Features.DynamicBackground;
using Arietta.Features.GameLauncher.GameUpdate;
using Arietta.Features.GamePacks;
using Arietta.Features.Screenshot;
using Arietta.Helpers;
using Arietta.Localization;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Windows.Storage.Pickers;

namespace Arietta.Features.GameLauncher;

[ObservableObject]
public sealed partial class GameLauncherSettingDialog : ContentDialog
{
    private readonly ILogger<GameLauncherSettingDialog> _logger = AppConfig.GetLogger<GameLauncherSettingDialog>();

    public static bool IsRepairRunning { get; private set; }

    private static GameLauncherSettingDialog? RepairDialog { get; set; }

    public static async Task<bool> ConfirmRepairExitAsync()
    {
        if (!GameUpdateSession.Current.IsRepair)
        {
            return true;
        }
        var root = Arietta.Features.ViewHost.MainWindow.Current?.Content?.XamlRoot;
        if (root is null)
        {
            return true;
        }
        var dialog = new Arietta.Features.ViewHost.CloseWindowDialog(repairExit: true) { XamlRoot = root };
        await dialog.ShowAsync();
        return dialog.Confirmed;
    }

    public static void CancelRepair()
    {
        GameUpdateSession.Current.Cancel();
    }

    private void CancelRepairCore()
    {
        try { _repairCts?.Cancel(); } catch { }
    }

    public GameLauncherSettingDialog(GameBiz biz, Action? onLaunchTierChanged = null, GameRegistry.GameEntry? entry = null)
    {
        CurrentGameBiz = biz;
        _entry = entry;
        _onLaunchTierChanged = onLaunchTierChanged;

        GameRegistry.GameEntry resolved = CurrentEntry;
        CurrentGameBizIcon = new GameSettingIcon
        {
            GameName = resolved.Name,
            GameIcon = new Uri(resolved.GameIconPath),
            ServerIcon = resolved.ServerIconPath is null ? null : new Uri(resolved.ServerIconPath),
            ServerCode = resolved.ServerCode,
        };
        this.InitializeComponent();

        var (baseW, baseH) = Arietta.Features.ViewHost.WindowSizeSettings.GetSize(Arietta.Features.ViewHost.WindowSizeTier.Small);
        var (winW, winH) = Arietta.Features.ViewHost.WindowSizeSettings.GetSize(Arietta.Features.ViewHost.WindowSizeSettings.Current);
        Grid_Root.Width = 800 * winW / (double)baseW;
        Grid_Root.Height = 480 * winH / (double)baseH;

        InitializeFromConfig();

        this.AddHandler(UIElement.PointerPressedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler(Dialog_PointerPressed), false);

        this.AddHandler(UIElement.KeyDownEvent, new Microsoft.UI.Xaml.Input.KeyEventHandler(Dialog_KeyDown), true);
        _ = InitializeLaunchTierAsync();
    }

    private readonly Action? _onLaunchTierChanged;

    public GameBiz CurrentGameBiz { get; private set; }

    private readonly GameRegistry.GameEntry? _entry;

    private GameRegistry.GameEntry CurrentEntry => _entry ?? GameRegistry.GetEntry(CurrentGameBiz);

    private GamePack? Pack => _entry?.Pack;

    private bool IsPack => Pack is not null;

    public Visibility LaunchArgumentsVisibility => IsPack ? Visibility.Collapsed : Visibility.Visible;

    public GameSettingIcon CurrentGameBizIcon { get; private set; } = new();

    public string? InstallPath { get; set => SetProperty(ref field, value); }
    public bool UninstallAndRepairEnabled { get; set => SetProperty(ref field, value); }

    public bool RepairEnabled { get; set => SetProperty(ref field, value); }
    public string? GameSize { get; set => SetProperty(ref field, value); }
    public string? UninstallError { get; set => SetProperty(ref field, value); }

    public string? LocateError { get => field; set { SetProperty(ref field, value); OnPropertyChanged(nameof(LocateErrorVisibility)); } }
    public Visibility LocateErrorVisibility => LocateError is null ? Visibility.Collapsed : Visibility.Visible;
    public bool EnableBannerAndPost
    {
        get => _enableBannerAndPost;
        set
        {
            if (SetProperty(ref _enableBannerAndPost, value))
            {

                GameNoticeSettings.SetShowBannerAndPost(value);
                OnPropertyChanged(nameof(BannerScaleUpVisibility));
                AnnouncementSettingChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    private bool _enableBannerAndPost;

    public bool EnableShowVersionPoster
    {
        get => _showVersionPoster;
        set
        {
            if (SetProperty(ref _showVersionPoster, value))
            {
                GameRegistry.SetDynBgSloganShown(CurrentGameBiz, value);
                ShowVersionPosterChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }
    private bool _showVersionPoster;

    public static event EventHandler? ShowVersionPosterChanged;

    public Visibility BannerScaleUpVisibility => EnableBannerAndPost ? Visibility.Visible : Visibility.Collapsed;

    public Visibility PosterToggleVisibility => CurrentEntry.Pack is null
        ? Visibility.Visible
        : Visibility.Collapsed;

    public int BannerScaleUpMode
    {
        get => _bannerScaleUpMode;
        set
        {
            if (SetProperty(ref _bannerScaleUpMode, value))
            {
                GameNoticeSettings.SetScaleUpOnHover(value == 0);
                AnnouncementSettingChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    private int _bannerScaleUpMode;

    public static event EventHandler? AnnouncementSettingChanged;

    public static void RaiseAnnouncementSettingChanged() => AnnouncementSettingChanged?.Invoke(null, EventArgs.Empty);

    private bool _enableCustomBg;
    public bool EnableCustomBg
    {
        get => _enableCustomBg;
        set
        {
            if (SetProperty(ref _enableCustomBg, value))
            {
                AppConfig.SetConfig(GameRegistry.GetEnableCustomBgConfigKey(CurrentEntry), value ? "1" : "0");

                BackgroundGallery.SetSelectedId(
                    CurrentGameBiz,
                    value && CustomBg is { Length: > 0 } ? Path.GetFileName(CustomBg) : null,
                    entry: CurrentEntry);
                CustomBackgroundChanged?.Invoke(this, CustomBg ?? "");

                RefreshCustomBgPreview();
            }
        }
    }
    public string? CustomBg
    {
        get => field;
        set
        {
            if (SetProperty(ref field, value))
            {

                RefreshCustomBgPreview();
            }
        }
    }

    private ImageSource? _customBgPreview;

    public ImageSource? CustomBgPreview { get => _customBgPreview; set => SetProperty(ref _customBgPreview, value); }

    public bool CustomBgPreviewIsVideo => !EnableCustomBg
        && CustomBg is { Length: > 0 } path
        && BackgroundGallery.IsVideoPath(path)
        && File.Exists(path);

    public bool CustomBgPreviewEmpty => !CustomBgPreviewIsVideo && CustomBgPreview is null;

    private void RefreshCustomBgPreview()
    {
        OnPropertyChanged(nameof(CustomBgPreviewIsVideo));
        OnPropertyChanged(nameof(CustomBgPreviewEmpty));
        if (CustomBgPreviewIsVideo)
        {
            CustomBgPreview = null;
            StartPreviewVideo(CustomBg!);
        }
        else
        {
            StopPreviewVideo();

            CustomBgPreview = EnableCustomBg ? null : BackgroundGallery.GetPreview(CustomBg, 800 * _qualityPercent / 100);
        }
        OnPropertyChanged(nameof(CustomBgPreviewEmpty));
    }

    private Windows.Media.Playback.MediaPlayer? _previewPlayer;
    private string? _previewPath;

    private void StartPreviewVideo(string path)
    {
        try
        {
            if (_previewPlayer is null)
            {
                _previewPlayer = new Windows.Media.Playback.MediaPlayer
                {
                    IsLoopingEnabled = true,
                    IsMuted = true,
                };
                Player_PreviewVideo.SetMediaPlayer(_previewPlayer);
            }

            if (!string.Equals(_previewPath, path, StringComparison.OrdinalIgnoreCase))
            {
                _previewPlayer.Source = Windows.Media.Core.MediaSource.CreateFromUri(new Uri(path));
                _previewPath = path;
            }
            UpdatePreviewVideoRenderScale();
            UpdatePreviewVideoPlayback();
        }
        catch { }
    }

    private void StopPreviewVideo()
    {
        try { _previewPlayer?.Pause(); } catch { }
    }

    private void UpdatePreviewVideoPlayback()
    {
        if (_previewPlayer?.Source is null)
        {
            return;
        }
        try
        {
            if (FlipView_Settings.SelectedIndex == 2)
            {
                UpdatePreviewVideoRenderScale();
                _previewPlayer.Play();
            }
            else
            {
                _previewPlayer.Pause();
            }
        }
        catch { }
    }

    private void Grid_BackgroundDragIn_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        ((Grid)sender).Height = e.NewSize.Width * 9 / 16;
        UpdatePreviewVideoRenderScale();
    }

    private void UpdatePreviewVideoRenderScale()
    {
        if (_qualityPercent >= 100)
        {
            Player_PreviewVideo.Width = double.NaN;
            Player_PreviewVideo.Height = double.NaN;
            Player_PreviewVideo.HorizontalAlignment = HorizontalAlignment.Stretch;
            Player_PreviewVideo.VerticalAlignment = VerticalAlignment.Stretch;
            Player_PreviewVideo.RenderTransform = null;
            return;
        }
        double scale = _qualityPercent / 100.0;
        double width = Grid_BackgroundDragIn.ActualWidth;
        double height = Grid_BackgroundDragIn.ActualHeight;
        if (width <= 0 || height <= 0)
        {

            return;
        }
        Player_PreviewVideo.Width = width * scale;
        Player_PreviewVideo.Height = height * scale;
        Player_PreviewVideo.HorizontalAlignment = HorizontalAlignment.Center;
        Player_PreviewVideo.VerticalAlignment = VerticalAlignment.Center;
        Player_PreviewVideo.RenderTransform = new Microsoft.UI.Xaml.Media.ScaleTransform { ScaleX = 1 / scale, ScaleY = 1 / scale };
        Player_PreviewVideo.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
    }

    private double _videoBgVolume;

    public double VideoBgVolume
    {
        get => _videoBgVolume;
        set
        {
            if (SetProperty(ref _videoBgVolume, value))
            {
                AppConfig.SetConfig(DynamicBackgroundStore.VolumeConfigKey, ((int)Math.Round(value)).ToString());
                DynamicBackgroundHost.Current?.SetVolume(value);
            }
        }
    }
    public string VideoBgVolumeButtonIcon { get; set => SetProperty(ref field, "\uE767"); }
    public string? ChangeBgError { get; set => SetProperty(ref field, value); }

    private int _fpsCapValue = 30;

    private bool FpsBoxHasFocus
    {
        get
        {
            if (Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(XamlRoot) is not DependencyObject focused)
            {
                return false;
            }
            for (DependencyObject? d = focused; d is not null; d = VisualTreeHelper.GetParent(d))
            {
                if (ReferenceEquals(d, Box_FpsCap))
                {
                    return true;
                }
            }
            return false;
        }
    }

    private void LeaveFpsBox()
    {

        FocusSink.Focus(FocusState.Programmatic);
    }

    private void Dialog_PointerPressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {

        for (DependencyObject? d = e.OriginalSource as DependencyObject; d is not null; d = VisualTreeHelper.GetParent(d))
        {
            if (ReferenceEquals(d, Box_FpsCap))
            {
                return;
            }
        }
        if (FpsBoxHasFocus)
        {
            LeaveFpsBox();
        }
    }

    private void Dialog_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {

        if (e.Key == Windows.System.VirtualKey.Enter && FpsBoxHasFocus)
        {
            LeaveFpsBox();
        }
    }

    private void Box_FpsCap_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {

        if (double.IsNaN(sender.Value))
        {
            sender.Value = _fpsCapValue;
            return;
        }
        _fpsCapValue = (int)Math.Round(sender.Value);
        WriteFpsCap(_fpsCapValue);
    }

    private void WriteFpsCap(int fps)
    {
        AppConfig.SetConfig(DynamicBackgroundStore.FpsCapConfigKey, fps.ToString());
        DynamicBackgroundHost.Current?.SetFpsCap(fps);
    }

    private int _qualityPercent = 100;

    public int BgQualityIndex
    {
        get => _qualityPercent switch { 75 => 1, 50 => 2, 25 => 3, _ => 0 };
        set
        {
            int pct = value switch { 1 => 75, 2 => 50, 3 => 25, _ => 100 };
            if (pct != _qualityPercent)
            {
                _qualityPercent = pct;
                AppConfig.SetConfig(DynamicBackgroundStore.QualityConfigKey, pct.ToString());
                DynamicBackgroundHost.Current?.SetQuality(pct);

                RefreshCustomBgPreview();
            }
        }
    }

    private bool _pauseOnGameRun;
    public bool PauseOnGameRun
    {
        get => _pauseOnGameRun;
        set
        {
            if (SetProperty(ref _pauseOnGameRun, value))
            {
                AppConfig.SetConfig(DynamicBackgroundStore.PauseOnGameConfigKey, value ? "1" : "0");
                DynamicBackgroundHost.Current?.RefreshGameRunningPause();
            }
        }
    }

    public string? StartGameArgument
    {
        get => field;
        set { if (SetProperty(ref field, value)) AppConfig.SetConfig(GameRegistry.GetStartGameArgumentConfigKey(CurrentGameBiz), string.IsNullOrWhiteSpace(value) ? null : value); }
    }

    private async Task InitializeLaunchTierAsync()
    {

        Button_RepairGame.IsEnabled = true;

        if (IsPack)
        {
            return;
        }
        try
        {
            string? dir = GameUpdateService.GetGameDir(CurrentGameBiz);
            if (dir is null)
            {
                return;
            }
            var options = await GameUpdateService.GetTierOptionsAsync(CurrentGameBiz);
            List<string> names = options is { Count: > 0 }
                ? options.Select(o => o.Name).ToList()
                : new List<string> { "SD", "HD", "UHD" }
                    .Where(n => Directory.Exists(Path.Combine(dir, "Client", "Content", n)))
                    .ToList();
            if (names.Count == 0)
            {

                return;
            }

            Segmented_LaunchTier.Items.Clear();
            foreach (string name in names)
            {
                Segmented_LaunchTier.Items.Add(new CommunityToolkit.WinUI.Controls.SegmentedItem
                {
                    Content = GameUpdateService.TierDisplayName(name),
                    Tag = name,
                });
            }
            string? saved = GameUpdateService.GetLaunchTier(CurrentGameBiz);
            int index = names.FindIndex(n => n.Equals(saved, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
            {

                index = names.FindLastIndex(n => Directory.Exists(Path.Combine(dir, "Client", "Content", n)));
            }
            if (index >= 0)
            {
                Segmented_LaunchTier.SelectedIndex = index;
            }

            Segmented_LaunchTier.SelectionChanged -= Segmented_LaunchTier_SelectionChanged;
            Segmented_LaunchTier.SelectionChanged += Segmented_LaunchTier_SelectionChanged;
            Panel_LaunchTier.Visibility = Visibility.Visible;
            UpdateRepairEnabledForTier();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Initialize launch tier {Biz}", CurrentGameBiz);
        }
    }

    private void Segmented_LaunchTier_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (Segmented_LaunchTier.SelectedItem is not CommunityToolkit.WinUI.Controls.SegmentedItem { Tag: string name })
        {
            return;
        }

        if (string.Equals(GameUpdateService.GetLaunchTier(CurrentGameBiz), name, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        UpdateRepairEnabledForTier();
        GameUpdateService.SetLaunchTier(CurrentGameBiz, name);
        _onLaunchTierChanged?.Invoke();
    }

    private void UpdateRepairEnabledForTier()
    {
        if (Panel_LaunchTier.Visibility != Visibility.Visible)
        {

            Button_RepairGame.IsEnabled = true;
            return;
        }
        bool installed = Segmented_LaunchTier.SelectedItem is CommunityToolkit.WinUI.Controls.SegmentedItem { Tag: string tier }
            && GameUpdateService.GetGameDir(CurrentGameBiz) is { } dir
            && GameUpdateService.GetInstalledTiers(dir).Any(t => string.Equals(t, tier, StringComparison.OrdinalIgnoreCase));
        Button_RepairGame.IsEnabled = installed;
    }

    private bool _enableThirdPartyTool;
    public bool EnableThirdPartyTool
    {
        get => _enableThirdPartyTool;
        set { if (SetProperty(ref _enableThirdPartyTool, value)) AppConfig.SetConfig(GameRegistry.GetEnableThirdPartyToolConfigKey(CurrentGameBiz), value ? "1" : "0"); }
    }
    public string? ThirdPartyToolPath { get; set => SetProperty(ref field, value); }


    private void InitializeFromConfig()
    {
        string? exePath;
        if (IsPack)
        {

            exePath = GameRegistry.GetConfiguredExePath(CurrentEntry);

            InstallPath = exePath;
        }
        else
        {
            string configKey = GameRegistry.GetExePathConfigKey(CurrentGameBiz);
            exePath = GameRegistry.GetConfiguredExePath(CurrentGameBiz);

            InstallPath = exePath ?? GameUpdateService.GetPersistedInstallDir(CurrentGameBiz);

            if (exePath is null && AppConfig.GetConfig(configKey) is not null)
            {
                AppConfig.SetConfig(configKey, null);
            }
        }

        UninstallAndRepairEnabled = exePath is not null && !IsPack;
        RepairEnabled = exePath is not null;
        _enableBannerAndPost = GameNoticeSettings.ShowBannerAndPost;
        OnPropertyChanged(nameof(EnableBannerAndPost));
        _showVersionPoster = GameRegistry.IsDynBgSloganShown(CurrentGameBiz);
        OnPropertyChanged(nameof(EnableShowVersionPoster));
        _bannerScaleUpMode = GameNoticeSettings.ScaleUpOnHover ? 0 : 1;
        OnPropertyChanged(nameof(BannerScaleUpMode));

        _qualityPercent = DynamicBackgroundStore.ParseQualityPercent(AppConfig.GetConfig(DynamicBackgroundStore.QualityConfigKey));
        OnPropertyChanged(nameof(BgQualityIndex));

        CustomBg = AppConfig.GetConfig(GameRegistry.GetCustomBgConfigKey(CurrentEntry));
        _enableCustomBg = AppConfig.GetConfig(GameRegistry.GetEnableCustomBgConfigKey(CurrentEntry)) switch
        {
            "0" => false,
            "1" => true,

            _ => CustomBg is { Length: > 0 } && File.Exists(CustomBg),
        };
        OnPropertyChanged(nameof(EnableCustomBg));

        RefreshCustomBgPreview();
        _videoBgVolume = DynamicBackgroundHost.GetConfiguredVolume();
        VideoBgVolumeButtonIcon = _videoBgVolume <= 0 ? "\uE74F" : "\uE767";
        OnPropertyChanged(nameof(VideoBgVolume));

        int fpsCap = int.TryParse(AppConfig.GetConfig(DynamicBackgroundStore.FpsCapConfigKey), out int v) ? v : 30;

        _fpsCapValue = fpsCap is >= 10 and <= 60 ? fpsCap : 30;
        Box_FpsCap.Value = _fpsCapValue;
        _pauseOnGameRun = AppConfig.GetConfig(DynamicBackgroundStore.PauseOnGameConfigKey) != "0";
        OnPropertyChanged(nameof(PauseOnGameRun));

        if (!IsPack)
        {
            StartGameArgument = AppConfig.GetConfig(GameRegistry.GetStartGameArgumentConfigKey(CurrentGameBiz));
            _enableThirdPartyTool = AppConfig.GetConfig(GameRegistry.GetEnableThirdPartyToolConfigKey(CurrentGameBiz)) == "1";
            OnPropertyChanged(nameof(EnableThirdPartyTool));
            ThirdPartyToolPath = AppConfig.GetConfig(GameRegistry.GetThirdPartyToolPathConfigKey(CurrentGameBiz));
        }
        if (exePath is not null)
        {
            _ = UpdateGameSizeAsync(exePath);
        }
    }


    private async Task UpdateGameSizeAsync(string exePath)
    {
        try
        {
            string? dir = Path.GetDirectoryName(exePath);
            if (dir is null || !Directory.Exists(dir))
            {
                return;
            }
            long size = await Task.Run(() => GetDirectorySize(new DirectoryInfo(dir)));
            GameSize = FormatSize(size);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Update game size");
        }
    }

    private static long GetDirectorySize(DirectoryInfo dir)
    {
        long size = 0;
        try
        {
            foreach (var file in dir.EnumerateFiles("*", SearchOption.AllDirectories))
            {
                size += file.Length;
            }
        }
        catch { }
        return size;
    }


    [RelayCommand]
    private async Task Close()
    {
        if (IsRepairRunning)
        {
            if (!await ShowRepairExitConfirmAsync())
            {
                return;
            }
            CancelRepair();
        }
        _allowClose = true;
        Hide();
    }

    private TaskCompletionSource<bool>? _repairExitTcs;
    private bool _allowClose;

    private void GameLauncherSettingDialog_Closed(ContentDialog sender, ContentDialogClosedEventArgs args)
        => StopPreviewVideo();

    private void GameLauncherSettingDialog_Closing(ContentDialog sender, ContentDialogClosingEventArgs args)
    {
        if (_allowClose || !IsRepairRunning)
        {
            return;
        }
        args.Cancel = true;
        if (_repairExitTcs is not null)
        {

            CloseRepairExitConfirm(false);
            return;
        }
        _ = HandleClosingRepairExitAsync();
    }

    private async Task HandleClosingRepairExitAsync()
    {
        if (!await ShowRepairExitConfirmAsync())
        {
            return;
        }
        CancelRepair();
        _allowClose = true;
        Hide();
    }

    private Task<bool> ShowRepairExitConfirmAsync()
    {
        if (_repairExitTcs is not null)
        {
            return _repairExitTcs.Task;
        }
        _repairExitTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Grid_RepairExitConfirm.Visibility = Visibility.Visible;
        Button_RepairExitConfirm.Focus(FocusState.Programmatic);
        return _repairExitTcs.Task;
    }

    private void CloseRepairExitConfirm(bool confirmed)
    {
        Grid_RepairExitConfirm.Visibility = Visibility.Collapsed;
        var tcs = _repairExitTcs;
        _repairExitTcs = null;
        tcs?.TrySetResult(confirmed);
    }

    private void Button_RepairExitConfirm_Click(object sender, RoutedEventArgs e) => CloseRepairExitConfirm(true);

    private void Button_RepairExitCancel_Click(object sender, RoutedEventArgs e) => CloseRepairExitConfirm(false);

    private void Grid_RepairExitConfirm_PointerPressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {

        if (ReferenceEquals(e.OriginalSource, Grid_RepairExitConfirm))
        {
            CloseRepairExitConfirm(false);
        }
    }

    [RelayCommand]
    private async Task LocateGame()
    {
        try
        {
            var picker = new FileOpenPicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(ViewHost.MainWindow.Current));
            picker.FileTypeFilter.Add(".exe");
            picker.SuggestedStartLocation = PickerLocationId.ComputerFolder;
            var file = await picker.PickSingleFileAsync();
            if (file is not null)
            {
                SetInstallPath(file.Path);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Locate game");
            InAppToast.MainWindow?.Error(ex);
        }
    }

    private void SetInstallPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return;
        }

        if (!IsPack && !GameRegistry.IsExePathMatchBiz(CurrentGameBiz, path))
        {
            LocateError = Lang.Instance.GameLauncherSettingDialog_WrongServerExe;
            return;
        }

        string exeName = Path.GetFileName(path);
        GameRegistry.GameEntry entry = CurrentEntry;
        if (!entry.ExeNames.Contains(exeName, StringComparer.OrdinalIgnoreCase))
        {
            LocateError = string.Format(Lang.Instance.GameLauncherSettingDialog_ExpectExe, string.Join(" / ", entry.ExeNames));
            return;
        }
        LocateError = null;
        if (Pack is { } pack)
        {

            Features.GamePacks.GamePackService.SetExePath(pack, path);
        }
        else
        {
            AppConfig.SetConfig(GameRegistry.GetExePathConfigKey(CurrentGameBiz), path);
            Arietta.Helpers.GameAutoSearch.WriteOfficialLedger(CurrentGameBiz, Path.GetDirectoryName(path));
        }
        InstallPath = path;
        UninstallAndRepairEnabled = !IsPack;
        RepairEnabled = true;
        UpdateRepairEnabledForTier();
        _ = UpdateGameSizeAsync(path);
    }

    [RelayCommand]
    private void ShowUninstallGameWarning()
    {
        try
        {
            UninstallError = null;
            if (GetInstallDir() is null)
            {
                return;
            }

            string dir = GetInstallDir()!;
            string[] shotDirs;
            try
            {
                shotDirs = Directory.GetDirectories(dir, "Screenshot*", SearchOption.AllDirectories);
            }
            catch
            {
                shotDirs = [];
            }
            SetUninstallScreenshotCount(shotDirs.Length == 0 ? 0 : ScreenshotService.EnumerateImages(shotDirs).Count);
            Grid_UninstallWarning.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Show uninstall game warning");
            UninstallError = ex.Message;
        }
    }

    [RelayCommand]
    private async Task UninstallGame()
    {
        try
        {
            UninstallError = null;
            string? dir = GetInstallDir();
            if (dir is null)
            {
                return;
            }
            if (GameProcessMonitor.IsRunning(CurrentGameBiz))
            {
                UninstallError = Lang.Instance.GameLauncherPage_GameIsRunning;
                return;
            }
            bool deleted = await Task.Run(() =>
            {
                if (!Directory.Exists(dir))
                {
                    return false;
                }

                foreach (string file in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
                {
                    try { File.SetAttributes(file, FileAttributes.Normal); } catch { }
                }
                Directory.Delete(dir, true);
                return true;
            });
            ClearInstallPathUi();
            InAppToast.MainWindow?.Success(deleted ? Lang.Instance.GameLauncherSettingDialog_Uninstalled : Lang.Instance.GameLauncherSettingDialog_PathRemoved);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Uninstall game {Biz}", CurrentGameBiz);
            UninstallError = ex.Message;
        }
    }

    [RelayCommand]
    private async Task BackupAndUninstall()
    {
        try
        {
            string? dir = GetInstallDir();
            if (dir is null)
            {
                return;
            }
            var picker = new FolderPicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(ViewHost.MainWindow.Current));
            picker.SuggestedStartLocation = PickerLocationId.PicturesLibrary;
            var folder = await picker.PickSingleFolderAsync();
            if (folder is null)
            {
                return;
            }
            string[] shotDirs = Directory.GetDirectories(dir, "Screenshot*", SearchOption.AllDirectories);
            await Task.Run(() => MoveScreenshots(shotDirs, Path.Combine(folder.Path, CurrentGameBiz.ToString())));
            await UninstallGame();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Backup and uninstall game {Biz}", CurrentGameBiz);
            UninstallError = ex.Message;
        }
    }

    private static void MoveScreenshots(string[] folders, string dest)
    {
        Directory.CreateDirectory(dest);
        foreach (string source in folders)
        {
            foreach (string file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            {
                string target = Path.Combine(dest, Path.GetFileName(file));
                if (!File.Exists(target))
                {
                    File.Move(file, target);
                }
            }
        }
    }

    private string? GetInstallDir()
    {
        string? dir = Path.GetDirectoryName(InstallPath);
        if (dir is null || !Directory.Exists(dir))
        {
            return null;
        }
        string full = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (full == Path.GetPathRoot(full)!.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
        {
            UninstallError = Lang.Instance.GameLauncherSettingDialog_CannotDeleteDriveRoot;
            return null;
        }
        return full;
    }

    private void ClearInstallPathUi()
    {
        if (Pack is { } pack)
        {
            Features.GamePacks.GamePackService.SetExePath(pack, null);
        }
        else
        {
            AppConfig.SetConfig(GameRegistry.GetExePathConfigKey(CurrentGameBiz), null);
            Arietta.Helpers.GameAutoSearch.WriteOfficialLedger(CurrentGameBiz, null);
        }
        InstallPath = null;
        UninstallAndRepairEnabled = false;
        RepairEnabled = false;
        GameSize = null;
        SetUninstallScreenshotCount(0);
        Grid_UninstallWarning.Visibility = Visibility.Collapsed;
    }

    private int _uninstallScreenshotCount;
    public Visibility UninstallScreenshotVisibility => _uninstallScreenshotCount > 0 ? Visibility.Visible : Visibility.Collapsed;
    public string UninstallScreenshotHint => string.Format(Lang.Instance.GameLauncherSettingDialog_ScreenshotsFound, _uninstallScreenshotCount);
    private void SetUninstallScreenshotCount(int count)
    {
        if (_uninstallScreenshotCount != count)
        {
            _uninstallScreenshotCount = count;
            OnPropertyChanged(nameof(UninstallScreenshotVisibility));
            OnPropertyChanged(nameof(UninstallScreenshotHint));
        }
    }

    private void OpenAndSelect(string? path, string logName)
    {
        try
        {
            if (path is { } p && File.Exists(p))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"/select,\"{p}\"",
                    UseShellExecute = true,
                });
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, logName);
        }
    }

    [RelayCommand]
    private void OpenInstalGameFolder() => OpenAndSelect(InstallPath, "Open install game folder");

    [RelayCommand]
    private void DeleteGameInstllPath()
    {
        ClearInstallPathUi();
    }

    private GameUpdateService.VerifyResult? _verifyResult;
    private System.Threading.CancellationTokenSource? _repairCts;
    private bool _repairBusy;

    [RelayCommand]
    private async Task RepairGame()
    {
        _logger.LogInformation("Repair requested {Biz}", CurrentGameBiz);
        Hide();

        await Task.Yield();

        var root = Arietta.Features.ViewHost.MainWindow.Current?.Content?.XamlRoot;
        if (root is not null)
        {
            try
            {
                var confirm = new Arietta.Features.ViewHost.CloseWindowDialog(repairConfirm: true) { XamlRoot = root };
                if (await confirm.ShowAsync() != ContentDialogResult.Primary || !confirm.Confirmed)
                {
                    _logger.LogInformation("Repair cancelled {Biz}", CurrentGameBiz);
                    return;
                }
            }
            catch (Exception ex)
            {

                _logger.LogWarning(ex, "Repair confirm dialog failed {Biz}, starting anyway", CurrentGameBiz);
            }
        }

        if (GameUpdateSession.Current.IsBusy)
        {
            _logger.LogWarning("Repair rejected: session busy {Biz}", CurrentGameBiz);
            InAppToast.MainWindow?.Warning(Lang.Instance.RepairConfirmDialog_Busy);
            return;
        }

        if (IsPack)
        {
            if (PackGameUpdateService.StartRepair(CurrentEntry))
            {
                return;
            }
            InAppToast.MainWindow?.Warning(Lang.Instance.RepairConfirmDialog_Busy);
            return;
        }
        if (GameUpdateService.GetGameDir(CurrentGameBiz) is not { } repairGameDir)
        {
            _logger.LogWarning("Repair rejected: no game dir {Biz}", CurrentGameBiz);
            InAppToast.MainWindow?.Warning(Lang.Instance.GameUpdate_NoGameDir);
            return;
        }
        if (GameUpdateService.GetInstalledTiers(repairGameDir).Count == 0)
        {

            _logger.LogWarning("Repair rejected: nothing installed {Biz}", CurrentGameBiz);
            InAppToast.MainWindow?.Warning(Lang.Instance.GameUpdate_NothingInstalled);
            return;
        }
        if (!GameUpdateSession.Current.StartRepair(CurrentGameBiz))
        {
            InAppToast.MainWindow?.Warning(Lang.Instance.RepairConfirmDialog_Busy);
        }
    }

    [RelayCommand]
    private async Task StartRepair()
    {
        if (_repairBusy || _verifyResult is not { CanRepair: true, Damaged.Count: > 0 } result)
        {
            return;
        }
        try
        {
            Button_StartRepairing.Visibility = Visibility.Collapsed;
            ProgressBar_Repair.Visibility = Visibility.Visible;
            ProgressBar_Repair.IsIndeterminate = true;
            Text_RepairStatus.Text = Lang.Instance.GameUpdate_Repairing;
            ShowRepairDetails(true);
            _repairBusy = true;
            IsRepairRunning = true;
            RepairDialog = this;
            _allowClose = false;
            _repairCts = new System.Threading.CancellationTokenSource();
            var progress = new Progress<GameDownloadProgress>(OnRepairProgress);
            await GameUpdateService.RepairAsync(CurrentGameBiz, result, progress, _repairCts.Token);
            InAppToast.MainWindow?.Success(string.Format(Lang.Instance.GameUpdate_RepairDone, result.Damaged.Count));
            ResetRepairUi();
        }
        catch (OperationCanceledException)
        {
            ResetRepairUi();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Repair game {Biz}", CurrentGameBiz);
            ShowRepairError(ex.Message);
        }
        finally
        {
            _repairBusy = false;
            _repairCts?.Dispose();
            _repairCts = null;
            IsRepairRunning = false;
            RepairDialog = null;
        }
    }

    private void OnRepairProgress(GameDownloadProgress p)
    {
        if (p.Phase == DownloadPhase.Verifying)
        {

            double percent = p.TotalBytes > 0 ? p.ReceivedBytes * 100.0 / p.TotalBytes : 0;
            ProgressBar_Repair.IsIndeterminate = false;
            ProgressBar_Repair.Value = percent;
            Text_RepairStatus.Text = string.Format(Lang.Instance.GameUpdate_Verifying, p.CompletedFiles, p.TotalFiles);
            Text_RepairPercent.Text = $"{percent:F0}%";
            Text_RepairBytes.Text = p.TotalBytes > 0
                ? $"{FormatSize(p.ReceivedBytes)} / {FormatSize(p.TotalBytes)}"
                : $"{p.CompletedFiles} / {p.TotalFiles}";
            Row_RepairSpeed.Visibility = Visibility.Collapsed;
            Row_RepairRemain.Visibility = Visibility.Collapsed;
        }
        else if (p.Phase is DownloadPhase.Applying or DownloadPhase.Patching)
        {
            double? ratio = p.OverallProgress;
            ProgressBar_Repair.IsIndeterminate = ratio is null;
            if (ratio is double value)
            {
                ProgressBar_Repair.Value = value * 100;
                Text_RepairPercent.Text = $"{value * 100:F0}%";
            }
            else
            {
                Text_RepairPercent.Text = "";
            }
            Text_RepairStatus.Text = Lang.Instance.GameUpdate_Applying;
            Text_RepairBytes.Text = $"{p.CompletedFiles} / {p.TotalFiles}";
            Text_RepairSpeed.Text = $"{FormatSize(p.SpeedBytesPerSec)}/s";
            Row_RepairSpeed.Visibility = p.SpeedBytesPerSec > 0 ? Visibility.Visible : Visibility.Collapsed;
            Row_RepairRemain.Visibility = Visibility.Collapsed;
        }
        else
        {
            double percent = p.TotalBytes > 0 ? p.ReceivedBytes * 100.0 / p.TotalBytes : 0;
            ProgressBar_Repair.IsIndeterminate = false;
            ProgressBar_Repair.Value = percent;
            Text_RepairStatus.Text = Lang.Instance.GameUpdate_Repairing;
            Text_RepairPercent.Text = $"{percent:F0}%";
            Text_RepairBytes.Text = $"{FormatSize(p.ReceivedBytes)} / {FormatSize(p.TotalBytes)}";
            Text_RepairSpeed.Text = $"{FormatSize(p.SpeedBytesPerSec)}/s";
            Row_RepairSpeed.Visibility = Visibility.Visible;
            long left = p.TotalBytes - p.ReceivedBytes;
            if (p.SpeedBytesPerSec > 0 && left > 0)
            {
                Text_RepairRemain.Text = FormatRemain(TimeSpan.FromSeconds((double)left / p.SpeedBytesPerSec));
                Row_RepairRemain.Visibility = Visibility.Visible;
            }
            else
            {
                Row_RepairRemain.Visibility = Visibility.Collapsed;
            }
        }
    }

    private static string FormatRemain(TimeSpan t)
    {
        return t.TotalHours >= 1
            ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}"
            : $"{t.Minutes:00}:{t.Seconds:00}";
    }

    private void ShowRepairDetails(bool visible)
    {
        Text_RepairPercent.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        Row_RepairSpeed.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        Row_RepairRemain.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (!visible)
        {
            Text_RepairPercent.Text = "";
            Text_RepairBytes.Text = "";
            Text_RepairSpeed.Text = "";
            Text_RepairRemain.Text = "";
        }
    }

    private async void Button_RepairCancel_Click(object sender, RoutedEventArgs e)
    {
        if (!IsRepairRunning)
        {

            ResetRepairUi();
            return;
        }
        if (!await ShowRepairExitConfirmAsync())
        {
            return;
        }
        CancelRepair();
    }

    private void StartRepairUi()
    {
        Button_RepairGame.Visibility = Visibility.Collapsed;
        Button_StartRepairing.Visibility = Visibility.Collapsed;
        TextBlock_RepairError.Visibility = Visibility.Collapsed;
        ProgressBar_Repair.Visibility = Visibility.Visible;
        ProgressBar_Repair.IsIndeterminate = true;
        Text_RepairStatus.Text = Lang.Instance.GameUpdate_Repairing;
        ShowRepairDetails(true);
        Text_RepairBytes.Text = "";
        Row_RepairSpeed.Visibility = Visibility.Collapsed;
        Row_RepairRemain.Visibility = Visibility.Collapsed;
        Panel_RepairProgress.Visibility = Visibility.Visible;
        IsRepairRunning = true;
        RepairDialog = this;
        _allowClose = false;
    }

    private void HideRepairProgress()
    {
        Panel_RepairProgress.Visibility = Visibility.Collapsed;
        Button_RepairGame.Visibility = RepairEnabled ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ResetRepairUi()
    {
        _verifyResult = null;
        HideRepairProgress();
    }

    private void ShowRepairError(string message)
    {
        Panel_RepairProgress.Visibility = Visibility.Collapsed;
        Button_StartRepairing.Visibility = Visibility.Collapsed;
        Button_RepairGame.Visibility = RepairEnabled ? Visibility.Visible : Visibility.Collapsed;
        TextBlock_RepairError.Text = message;
        TextBlock_RepairError.Visibility = Visibility.Visible;
    }

    private static string FormatSize(long bytes)
    {
        return bytes switch
        {
            >= 1L << 30 => $"{bytes / 1024.0 / 1024 / 1024:F2}GB",
            >= 1L << 20 => $"{bytes / 1024.0 / 1024:F2}MB",
            _ => $"{bytes / 1024.0:F2}KB",
        };
    }

    [RelayCommand]
    private async Task ChangeCustomBg()
    {
        try
        {
            var picker = new FileOpenPicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(ViewHost.MainWindow.Current));
            picker.FileTypeFilter.Add(".jpg");
            picker.FileTypeFilter.Add(".jpeg");
            picker.FileTypeFilter.Add(".png");
            picker.FileTypeFilter.Add(".webp");
            picker.FileTypeFilter.Add(".mp4");
            picker.FileTypeFilter.Add(".mkv");
            picker.FileTypeFilter.Add(".webm");
            picker.SuggestedStartLocation = PickerLocationId.PicturesLibrary;
            var file = await picker.PickSingleFileAsync();
            if (file is null)
            {
                return;
            }

            string target = Path.Combine(CustomBgFolder, CustomBgPrefix + Path.GetExtension(file.Name).ToLowerInvariant());
            BackgroundAccentService.Invalidate(target);
            await ApplyCustomBackgroundAsync(file.Path, Path.GetExtension(file.Name).ToLowerInvariant());
            ChangeBgError = null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Change custom background");
            ChangeBgError = ex.Message;
        }
    }

    private string CustomBgFolder => Pack is not null
        ? BackgroundGallery.GetFolder(CurrentGameBiz, CurrentEntry)
        : AppConfig.BackgroundFolder;

    private string CustomBgPrefix => Pack is not null ? "custom_bg" : $"custom_bg_{CurrentGameBiz}";

    private async Task<string> ApplyCustomBackgroundAsync(string source, string ext)
    {
        string target = await CopyBackgroundAsync(source, ext);
        AppConfig.SetConfig(GameRegistry.GetCustomBgConfigKey(CurrentEntry), target);
        CustomBg = target;

        RefreshCustomBgPreview();
        if (EnableCustomBg)
        {

            BackgroundGallery.SetSelectedId(CurrentGameBiz, Path.GetFileName(target), entry: CurrentEntry);
            CustomBackgroundChanged?.Invoke(this, target);
        }
        return target;
    }

    private async Task<string> CopyBackgroundAsync(string source, string ext)
    {
        string folder = CustomBgFolder;
        string prefix = CustomBgPrefix;
        return await Task.Run(() =>
        {
            string target = Path.Combine(folder, prefix + ext);
            Directory.CreateDirectory(folder);
            foreach (var old in Directory.GetFiles(folder, "custom_bg*"))
            {

                string name = Path.GetFileNameWithoutExtension(old);
                if (name == prefix || (CurrentGameBiz == GameBiz.WutheringWaves && name == "custom_bg"))
                {
                    try { File.Delete(old); } catch { }
                }
            }
            File.Copy(source, target, true);
            return target;
        });
    }

    public static event EventHandler<string>? CustomBackgroundChanged;

    [RelayCommand]
    private void OpenCustomBg() => OpenAndSelect(CustomBg, "Open custom background");

    [RelayCommand]
    private void DeleteCustomBg()
    {
        try
        {
            if (CustomBg is { } path && File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch { }
        AppConfig.SetConfig(GameRegistry.GetCustomBgConfigKey(CurrentEntry), null);
        CustomBg = null;
        if (EnableCustomBg)
        {

            EnableCustomBg = false;
        }
        else
        {
            BackgroundGallery.SetSelectedId(CurrentGameBiz, null, entry: CurrentEntry);
            CustomBackgroundChanged?.Invoke(this, "");
        }
    }

    [RelayCommand]
    private async Task ChangeThirdPartyPath()
    {
        try
        {
            var picker = new FileOpenPicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(ViewHost.MainWindow.Current));
            picker.FileTypeFilter.Add(".exe");
            picker.FileTypeFilter.Add(".bat");
            picker.SuggestedStartLocation = PickerLocationId.ComputerFolder;
            var file = await picker.PickSingleFileAsync();
            if (file is null)
            {
                return;
            }
            AppConfig.SetConfig(GameRegistry.GetThirdPartyToolPathConfigKey(CurrentGameBiz), file.Path);
            ThirdPartyToolPath = file.Path;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Change third party tool path");
            InAppToast.MainWindow?.Error(ex);
        }
    }

    [RelayCommand]
    private void OpenThirdPartyToolFolder() => OpenAndSelect(ThirdPartyToolPath, "Open third party tool folder");

    [RelayCommand]
    private void DeleteThirdPartyToolPath()
    {
        AppConfig.SetConfig(GameRegistry.GetThirdPartyToolPathConfigKey(CurrentGameBiz), null);
        ThirdPartyToolPath = null;
    }

    [RelayCommand]
    private void Mute()
    {
        VideoBgVolume = 0;
        VideoBgVolumeButtonIcon = "\uE74F";
    }


    private void NavigationView_ItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (args.InvokedItemContainer is NavigationViewItem item && item.Tag is string tag && int.TryParse(tag, out int target))
        {

            int steps = target - FlipView_Settings.SelectedIndex;
            if (steps > 0)
            {
                for (int i = 0; i < steps; i++)
                {
                    FlipView_Settings.SelectedIndex++;
                }
            }
            else
            {
                for (int i = 0; i < -steps; i++)
                {
                    FlipView_Settings.SelectedIndex--;
                }
            }
        }
    }

    private void FlipView_Settings_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (FlipView_Settings.SelectedIndex is int index && index >= 0
            && Nav_Settings.MenuItems[index] is NavigationViewItem item)
        {
            item.IsSelected = true;
        }
        UpdatePreviewVideoPlayback();
    }

    private void FlipView_Settings_Loaded(object sender, RoutedEventArgs e)
    {

        try
        {
            var grid = VisualTreeHelper.GetChild(FlipView_Settings, 0);
            int count = VisualTreeHelper.GetChildrenCount(grid);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(grid, i);
                if (child is Button button)
                {
                    button.IsHitTestVisible = false;
                    button.Opacity = 0;
                }
                else if (child is ScrollViewer scrollViewer)
                {
                    scrollViewer.PointerWheelChanged += (_, args) => args.Handled = true;
                }
            }
        }
        catch { }

        FlipView_Settings.SelectedIndex = 0;
    }

    private void Grid_BackgroundDragIn_DragOver(object sender, DragEventArgs e)
    {
        e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy;
        Tip_DragOverPreview.Opacity = 1;
    }

    private void Grid_BackgroundDragIn_DragLeave(object sender, DragEventArgs e)
        => Tip_DragOverPreview.Opacity = 0;

    private void Grid_BackgroundDragIn_PointerEntered(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        => Tip_DragOverPreview.Opacity = 1;

    private void Grid_BackgroundDragIn_PointerExited(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        => Tip_DragOverPreview.Opacity = 0;

    private async void Grid_BackgroundDragIn_Drop(object sender, DragEventArgs e)
    {
        Tip_DragOverPreview.Opacity = 0;
        try
        {
            var deferral = e.GetDeferral();
            var files = await e.DataView.GetStorageItemsAsync();
            deferral.Complete();
            if (files.Count > 0)
            {
                string ext = Path.GetExtension(files[0].Name).ToLowerInvariant();
                if (ext is ".jpg" or ".jpeg" or ".png" or ".webp" or ".mp4" or ".mkv" or ".webm")
                {
                    await ApplyCustomBackgroundAsync(files[0].Path, ext);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Drop custom background");
        }
    }
}

public class GameSettingIcon
{
    public Uri? GameIcon { get; set; }
    public Uri? ServerIcon { get; set; }
    public string ServerCode { get; set; } = "";
    public string GameName { get; set; } = "";
}
