using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Arietta.Core;
using Arietta.Features.CloudGame;
using Arietta.Features.Background;
using Arietta.Features.DynamicBackground;
using Arietta.Features.GameLauncher.GameUpdate;
using Arietta.Features.GamePacks;
using Arietta.Features.GachaLog;
using Arietta.Features.PlayTime;
using Arietta.Frameworks;
using Arietta.Helpers;
using Arietta.Localization;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Arietta.Features.GameLauncher;

public sealed partial class LauncherPage : PageBase
{

    private bool _syncingBackgroundIndex;

    private const string PlayIcon = "\uF5B0";
    private const string PauseIcon = "\uE62E";

    public List<BackgroundItem> BackgroundImages { get; private set => SetProperty(ref field, value); } = new();

    public int CurrentBackgroundImageIndex
    {
        get;
        set
        {
            if (SetProperty(ref field, value) && !_syncingBackgroundIndex)
            {
                ChangeBackgroundImageIndex(value);
            }
        }
    }

    public bool CanStopVideo { get; private set => SetProperty(ref field, value); }

    public string StartStopButtonIcon { get; private set => SetProperty(ref field, value); } = PauseIcon;


    public GameState GameState
    {
        get => field;
        private set
        {
            if (SetProperty(ref field, value))
            {
                OnPropertyChanged(nameof(LocateGameVisibility));
            }
        }
    }

    public Visibility LocateGameVisibility => GameState is GameState.InstallGame ? Visibility.Visible : Visibility.Collapsed;


    public string? RunningGameInfo { get; private set => SetProperty(ref field, value); }

    public string? RunningGameTime { get; private set => SetProperty(ref field, value); }

    public GameBiz CurrentGameBiz { get; private set => SetProperty(ref field, value); } = ViewHost.MainView.CurrentGameBiz;

    public string CurrentGameKey { get; private set => SetProperty(ref field, value); }
        = GameRegistry.KeyOf(ViewHost.MainView.CurrentGameEntry, ViewHost.MainView.CurrentGameBiz);

    public GamePack? CurrentPack { get; private set => SetProperty(ref field, value); } = ViewHost.MainView.CurrentGameEntry?.Pack;

    private GameUpdateService.GameUpdateState? _updateState;

    private bool _checkingUpdate;

    private bool _updateBusy => IsSessionActiveForCurrentEntry;

    private bool IsSessionActiveForCurrentEntry
    {
        get
        {
            var session = GameUpdateSession.Current;
            if (!session.IsBusy)
            {
                return false;
            }
            return CurrentGameKey != CurrentGameBiz.ToString()
                ? session.IsActiveFor(CurrentGameKey)
                : session.IsActiveFor(CurrentGameBiz);
        }
    }

    private static bool IsExternalGame => ViewHost.MainView.CurrentGameEntry?.IsExternal == true;

    private bool _updateSessionWasActive;

    private System.Timers.Timer? _updatePollTimer;

    public LauncherPage()
    {
        this.InitializeComponent();

        InitializeMainButtonState();
        InitializeBackgroundSwitcher();
        _ = RefreshUpdateStateAsync();
        ApplyPackMode();
    }


    private void MainView_GameChanged(object? sender, GameBiz biz)
    {
        CurrentGameBiz = biz;
        CurrentPack = ViewHost.MainView.CurrentGameEntry?.Pack;
        CurrentGameKey = GameRegistry.KeyOf(ViewHost.MainView.CurrentGameEntry, biz);
        RunningGameInfo = null;

        if (GameState is GameState.GameIsRunning && _runningKey is not null && _runningKey != CurrentGameKey)
        {
            StopRunningState();
        }

        InitializeMainButtonState();
        ApplyPackMode();

        BannerAndPost.CurrentGameBiz = biz;
        BannerAndPost.CurrentPack = ViewHost.MainView.CurrentGameEntry?.Pack;
        _ = BannerAndPost.ReloadAsync();

        EnterRunningStateIfGameRunning(biz);
        Button_PlayTime.Reload();
        if (!IsExternalGame)
        {
            GameAccountSwitcher.UpdateAccounts();
        }

        RefreshBriefingIcon();

        TryPrefetchBriefing();
        InitializeBackgroundSwitcher();
        _ = RefreshUpdateStateAsync();
    }

    private Features.GamePacks.GamePackLauncher.LaunchResult? LaunchPackGame()
    {
        try
        {
            var entry = ViewHost.MainView.CurrentGameEntry;
            Core.GamePack? pack = entry?.Pack;
            if (pack is null)
            {
                InAppToast.MainWindow?.Error(Lang.Instance.LauncherPage_StartGame);
                return null;
            }
            var result = Features.GamePacks.GamePackLauncher.Launch(pack);
            if (result.Error is { } error)
            {

                InAppToast.MainWindow?.ErrorSingle(error);
                return null;
            }
            return result;
        }
        catch (Exception ex)
        {
            InAppToast.MainWindow?.Error(ex, Lang.Instance.LauncherPage_StartGame);
            return null;
        }
    }

    private void RefreshBriefingIcon()
    {
        try
        {

            if (IsExternalGame && DailyBriefingPanel.SupportsPack(CurrentPack))
            {
                Image_BriefingIcon.Source = DailyBriefingPanel.IconSourceForPack(CurrentPack!);
                return;
            }
            Image_BriefingIcon.Source = DailyBriefingPanel.IconSource(CurrentGameBiz);
        }
        catch { }
    }


    private async void Button_DailyBriefing_Click(object sender, RoutedEventArgs e)
    {
        try
        {

            if (IsExternalGame && DailyBriefingPanel.SupportsPack(CurrentPack))
            {
                await DailyBriefingPanel.ShowPackAsync(Button_DailyBriefing, CurrentPack!);
                RefreshBriefingIcon();
                return;
            }

            await DailyBriefingPanel.ShowAsync(Button_DailyBriefing, CurrentGameBiz, GameAccountSwitcher.SelectAccount);

            RefreshBriefingIcon();
        }
        catch (Exception ex)
        {
            InAppToast.MainWindow?.Error(ex, Lang.Instance.DailyBriefing);
        }
    }

    private CloudGameLaunch? ResolveCloudGame()
    {
        if (!IsExternalGame)
        {
            return CurrentGameBiz == GameBiz.WutheringWaves
                ? new CloudGameLaunch(
                    CloudGameClient.CloudPlayPage,
                    Lang.Instance.CloudGame_WindowTitle,
                    "Assets/Image/Game/gameicon_cloudgame.ico",
                    CaptureHeaders: true)
                : null;
        }
        GamePack? pack = CurrentPack;
        GamePackCloudGame? cloud = pack?.CloudGame;
        if (pack is null || cloud is null || string.IsNullOrWhiteSpace(cloud.Url))
        {
            return null;
        }
        return new CloudGameLaunch(
            cloud.Url.Trim(),
            Lang.Instance.CloudGame_WindowTitle,
            pack.ResolveAssetPath(cloud.Icon) ?? "Assets/Image/Game/gameicon_cloudgame.ico",
            CaptureHeaders: false);
    }

    private void RefreshCloudGameIcon()
    {
        try
        {
            string? custom = null;
            if (IsExternalGame && CurrentPack is { CloudGame: { } cloud } pack)
            {
                custom = pack.ResolveAssetPath(cloud.ButtonIcon)
                    ?? pack.ResolveAssetPath(cloud.Icon);
            }
            Image_CloudGameIcon.Source = custom is not null
                ? new BitmapImage(new Uri(custom)) { CreateOptions = BitmapCreateOptions.IgnoreImageCache }
                : new BitmapImage(new Uri("ms-appx:///Assets/Image/Game/gameicon_cloudgame.png"));
        }
        catch
        {

        }
    }

    private void Button_CloudGamePlay_Click(object sender, RoutedEventArgs e)
    {
        if (ResolveCloudGame() is { } launch)
        {
            CloudGamePlayWindow.Open(launch);
        }
    }

    private void ApplyPackMode()
    {
        bool external = IsExternalGame;
        try
        {

            GameAccountSwitcher.Visibility = external && CurrentPack?.Capabilities.Accounts != true
                ? Visibility.Collapsed : Visibility.Visible;

            Button_DailyBriefing.Visibility = external && !DailyBriefingPanel.SupportsPack(CurrentPack)
                ? Visibility.Collapsed : Visibility.Visible;

            Button_CloudGamePlay.Visibility = ResolveCloudGame() is not null
                ? Visibility.Visible : Visibility.Collapsed;
            RefreshCloudGameIcon();

            Button_PlayTime.Visibility = Visibility.Visible;

            if (external)
            {
                Popup_PreDownloadProgress.IsOpen = false;
            }
        }
        catch { }
    }


    [RelayCommand]
    private void StartGame()
    {
        if (IsExternalGame)
        {

            if (LaunchPackGame() is not { } launched)
            {
                return;
            }
            string packKey = CurrentGameKey;
            if (launched.AnchorPid > 0)
            {
                GameLaunchAnchor.Set(packKey, launched.AnchorPid);
            }
            EnterRunningState(CurrentGameBiz, packKey);
            StartPackPlayTimeRecording(packKey, launched.GamePid, launched.AnchorPid);
            ApplyAfterLaunchWindowAction();
            return;
        }

        if (GameUpdateSession.Current.IsRepair || IsSessionActiveForCurrentEntry)
        {
            return;
        }

        var biz = CurrentGameBiz;

        string key = GameRegistry.KeyOf(ViewHost.MainView.CurrentGameEntry, biz);

        bool isGameExe = false;
        string? exe = GameRegistry.GetEnabledThirdPartyToolPath(biz);
        if (exe is null)
        {

            string? gameExe = GameRegistry.GetConfiguredExePath(biz);
            if (string.IsNullOrWhiteSpace(gameExe) || !File.Exists(gameExe))
            {

                _ = OpenLauncherSettingDialogAsync();
                return;
            }
            exe = gameExe;
            isGameExe = true;
        }
        try
        {
            Button_StartGame.GameCommand = null;
            var process = StartGameProcess(exe, biz, isGameExe);
            if (process != null)
            {

                GameLaunchAnchor.Set(key, process.Id);
                MonitorGameProcess(process, () =>
                {

                    GameProcessMonitor.NotifyProcessExited(biz);
                });

                EnterRunningState(biz, key);

                GameProcessMonitor.SetRunning(biz, true);
                StartPlayTimeRecording(key, process);

                ApplyAfterLaunchWindowAction();
            }
        }
        catch (Exception ex)
        {
            InAppToast.MainWindow?.Error(ex, Lang.Instance.LauncherPage_StartGame);
        }
        finally
        {
            if (GameState is not GameState.GameIsRunning)
            {
                Button_StartGame.GameCommand = StartGameCommand;
            }
        }
    }

    private static void ApplyAfterLaunchWindowAction()
    {
        try
        {
            if (AppConfig.GetConfig("StartGameWindowAction") == "Tray")
            {
                App.Current.MainWindow?.Hide();
            }
        }
        catch
        {

        }
    }

    private async Task ApplyAfterGameExitWindowActionAsync(Task playTimeRefresh)
    {
        try
        {
            string action = AppConfig.GetConfig("AfterGameExitWindowAction") ?? "Restore";
            if (action == "CloseLauncher")
            {

                await playTimeRefresh;
                App.Current.ExitApp();
            }
            else if (action != "KeepHidden")
            {
                App.Current.EnsureMainWindow();
            }
        }
        catch
        {

        }
    }


    [RelayCommand]
    private async Task OpenLauncherSettingDialogAsync()
    {

        void OnLaunchTierChanged()
        {

            var session = GameUpdateSession.Current;
            if (IsSessionActiveForCurrentEntry && session.Kind == GameUpdateService.UpdateKind.Predownload)
            {
                session.Cancel();
            }
            UpdateGameState();
            _ = RefreshUpdateStateAsync();
        }
        var dialog = new GameLauncherSettingDialog(CurrentGameBiz, onLaunchTierChanged: OnLaunchTierChanged,
            entry: ViewHost.MainView.CurrentGameEntry) { XamlRoot = this.XamlRoot };
        await dialog.ShowAsync();
        UpdateGameState();
    }


    protected override void OnLoaded()
    {
        SubscribeEvents();

        GameUpdateSession.Current.Changed += OnGameUpdateSessionChanged;
        ApplyUpdateSessionState();

        GameProcessMonitor.EnsureScanned();
        UpdateGameState();

        ApplyKnownUpdateState();

        EnterRunningStateIfGameRunning(CurrentGameBiz);
        RefreshBriefingIcon();
        InitializeBackgroundSwitcher();

        TryPrefetchBriefing();
    }

    private void TryPrefetchBriefing(GameBiz? biz = null)
    {
        var target = biz ?? CurrentGameBiz;
        try
        {

            if (IsExternalGame && DailyBriefingPanel.SupportsPack(CurrentPack))
            {
                GamePack? prefetchPack = CurrentPack;
                _ = DailyBriefingPanel.PrefetchPackAsync(prefetchPack!, () =>
                    DispatcherQueue.TryEnqueue(() =>
                    {

                        if (ReferenceEquals(CurrentPack, prefetchPack))
                        {
                            RefreshBriefingIcon();
                        }
                    }));
                return;
            }
            var account = GameAccountSwitcher.SelectAccount;
            if (account is null)
            {
                account = KrSdkAccountService.GetCurrentAccount(target);
                if (account is not null)
                {
                    KrSdkAccountStore.ApplyTo(target, account);
                }
            }
            _ = DailyBriefingPanel.PrefetchAsync(target, account);
        }
        catch { }
    }


    protected override void OnUnloaded()
    {
        UnsubscribeEvents();

        StopRunningState();

        GameUpdateSession.Current.Changed -= OnGameUpdateSessionChanged;
    }


    private bool _eventsSubscribed;

    private void SubscribeEvents()
    {
        if (_eventsSubscribed)
        {
            return;
        }
        _eventsSubscribed = true;
        ViewHost.MainView.GameChanged += MainView_GameChanged;
        BackgroundGallery.SelectionChanged += OnBackgroundSelectionChanged;
        DynamicBackgroundStore.Updated += OnDynamicBackgroundUpdated;
        StartUpdatePolling();
    }


    private void UnsubscribeEvents()
    {
        if (!_eventsSubscribed)
        {
            return;
        }
        _eventsSubscribed = false;
        ViewHost.MainView.GameChanged -= MainView_GameChanged;
        BackgroundGallery.SelectionChanged -= OnBackgroundSelectionChanged;
        DynamicBackgroundStore.Updated -= OnDynamicBackgroundUpdated;
        StopUpdatePolling();
    }

    private async void InitializeBackgroundSwitcher()
    {
        try
        {
            List<BackgroundItem> items = BackgroundGallery.GetItems(CurrentGameBiz, ViewHost.MainView.CurrentGameEntry);
            BackgroundImages = items;
            var current = BackgroundGallery.Resolve(CurrentGameBiz, ViewHost.MainView.CurrentGameEntry);
            int index = BackgroundImages.FindIndex(x => x.Id == current?.Id);
            if (index < 0)
            {
                index = 0;
            }
            _syncingBackgroundIndex = true;
            CurrentBackgroundImageIndex = index;
            _syncingBackgroundIndex = false;

            PipsPager_SwitchBackgroundImage.NumberOfPages = Math.Max(1, BackgroundImages.Count);
            UpdateVideoControls();

            Border_SwitchBackgroundImage.Visibility = BackgroundImages.Count > 1
                ? Visibility.Visible
                : Visibility.Collapsed;

            if (await BackgroundGallery.EnsureVideoThumbnailsAsync(items))
            {
                BackgroundImages = new List<BackgroundItem>(items);
            }
        }
        catch (Exception ex)
        {
            InAppToast.MainWindow?.Error(ex);
        }
    }

    private void ChangeBackgroundImageIndex(int index)
    {
        try
        {
            if (index < 0 || index >= BackgroundImages.Count)
            {
                return;
            }
            BackgroundGallery.SetSelectedId(CurrentGameBiz, BackgroundImages[index].Id,
                entry: ViewHost.MainView.CurrentGameEntry);
        }
        catch { }
    }

    private void OnBackgroundSelectionChanged(object? sender, GameBiz biz)
    {
        if (biz.GetBaseBiz() != CurrentGameBiz.GetBaseBiz())
        {
            return;
        }
        if (DispatcherQueue.HasThreadAccess)
        {
            InitializeBackgroundSwitcher();
        }
        else
        {
            DispatcherQueue.TryEnqueue(InitializeBackgroundSwitcher);
        }
    }


    private void OnDynamicBackgroundUpdated(object? sender, GameBiz biz) => OnBackgroundSelectionChanged(sender, biz);

    private void UpdateVideoControls()
    {
        var host = DynamicBackgroundHost.Current;
        CanStopVideo = BackgroundGallery.Resolve(CurrentGameBiz, ViewHost.MainView.CurrentGameEntry)?.IsVideo == true;
        StartStopButtonIcon = host?.IsPaused == true ? PlayIcon : PauseIcon;
    }


    private void Border_SwitchBackgroundImage_PointerEntered(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        Border_SwitchBackgroundImage.Opacity = 1;
    }


    private void Border_SwitchBackgroundImage_PointerExited(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        Border_SwitchBackgroundImage.Opacity = 0;
    }


    private int _switchBackgroundTotalDelta;

    private void Border_SwitchBackgroundImage_PointerWheelChanged(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        int delta = e.GetCurrentPoint(this).Properties.MouseWheelDelta;
        _switchBackgroundTotalDelta += delta;
        if (_switchBackgroundTotalDelta <= -120)
        {
            CurrentBackgroundImageIndex++;
            _switchBackgroundTotalDelta = 0;
        }
        else if (_switchBackgroundTotalDelta >= 120)
        {
            CurrentBackgroundImageIndex--;
            _switchBackgroundTotalDelta = 0;
        }
    }


    private void Button_PlayPauseBackground_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            DynamicBackgroundHost.Current?.TogglePause();
            UpdateVideoControls();
        }
        catch (Exception ex)
        {
            InAppToast.MainWindow?.Error(ex);
        }
    }


    private void GridView_Backgrounds_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is BackgroundItem item)
        {
            BackgroundGallery.SetSelectedId(CurrentGameBiz, item.Id,
                entry: ViewHost.MainView.CurrentGameEntry);
        }
    }


    private void Button_OpenBackgroundFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {

            string folder = BackgroundGallery.GetFolder(CurrentGameBiz, ViewHost.MainView.CurrentGameEntry);
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{folder}\"",
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            InAppToast.MainWindow?.Error(ex);
        }
    }

    private async void Button_CopyBackground_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string? path = BackgroundGallery.Resolve(CurrentGameBiz, ViewHost.MainView.CurrentGameEntry)?.FilePath;
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                InAppToast.MainWindow?.Warning(Lang.Instance.Background_AddFailed);
                return;
            }
            var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(path);
            var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
            package.SetStorageItems(new[] { file });
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
            InAppToast.MainWindow?.Success(Lang.Instance.Common_Copy);
        }
        catch (Exception ex)
        {
            InAppToast.MainWindow?.Error(ex, Lang.Instance.Common_Copy);
        }
    }


    private async void Button_SaveBackgroundAs_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string? path = BackgroundGallery.Resolve(CurrentGameBiz, ViewHost.MainView.CurrentGameEntry)?.FilePath;
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                InAppToast.MainWindow?.Warning(Lang.Instance.Background_AddFailed);
                return;
            }
            string ext = Path.GetExtension(path);
            var picker = new Windows.Storage.Pickers.FileSavePicker
            {
                SuggestedFileName = Path.GetFileNameWithoutExtension(path),
            };
            WinRT.Interop.InitializeWithWindow.Initialize(
                picker, WinRT.Interop.WindowNative.GetWindowHandle(ViewHost.MainWindow.Current));
            picker.FileTypeChoices.Add(ext.TrimStart('.').ToUpperInvariant(), new List<string> { ext });
            var target = await picker.PickSaveFileAsync();
            if (target is null)
            {
                return;
            }
            File.Copy(path, target.Path, true);
            InAppToast.MainWindow?.Success(Lang.Instance.ImageViewWindow2_SaveAs);
        }
        catch (Exception ex)
        {
            InAppToast.MainWindow?.Error(ex, Lang.Instance.ImageViewWindow2_SaveAs);
        }
    }

    private void RootGrid_DragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy;
            Border_BackgroundDragIn.Opacity = 1;
        }
    }


    private void RootGrid_DragLeave(object sender, DragEventArgs e)
    {
        Border_BackgroundDragIn.Opacity = 0;
    }


    private async void RootGrid_Drop(object sender, DragEventArgs e)
    {
        Border_BackgroundDragIn.Opacity = 0;
        try
        {
            var deferral = e.GetDeferral();
            var files = await e.DataView.GetStorageItemsAsync();
            deferral.Complete();
            if (files.Count == 0 || !BackgroundGallery.IsSupportedFile(files[0].Name))
            {
                return;
            }
            await AddAndSelectBackgroundAsync(files[0].Path);
        }
        catch (Exception ex)
        {
            InAppToast.MainWindow?.Error(ex, Lang.Instance.Background_AddFailed);
        }
    }

    private async Task AddAndSelectBackgroundAsync(string sourcePath)
    {
        var entry = ViewHost.MainView.CurrentGameEntry;
        string name = await BackgroundGallery.AddFileAsync(sourcePath, CurrentGameBiz, entry);

        BackgroundAccentService.Invalidate(Path.Combine(BackgroundGallery.GetFolder(CurrentGameBiz, entry), name));

        AppConfig.SetConfig(entry is not null
            ? GameRegistry.GetEnableCustomBgConfigKey(entry)
            : GameRegistry.GetEnableCustomBgConfigKey(CurrentGameBiz), "1");
        BackgroundGallery.SetSelectedId(CurrentGameBiz, name, entry: entry);
    }

    private void InitializeMainButtonState()
    {
        if (IsSessionActiveForCurrentEntry)
        {
            _checkingUpdate = false;
            _updateSessionWasActive = true;
            RenderUpdateSession(GameUpdateSession.Current);
            return;
        }

        if (HasNoConfiguredExe())
        {
            _checkingUpdate = false;
            _updateState = null;

            Button_PreDownload.Visibility = Visibility.Collapsed;
            Popup_PreDownloadProgress.IsOpen = false;
            UpdateGameState();
            return;
        }
        if (ApplyKnownUpdateState())
        {
            _checkingUpdate = false;
            UpdateGameState();
            return;
        }
        _checkingUpdate = true;
        GameState = GameState.CheckingUpdate;
        Button_StartGame.GameCommand = null;

        Button_PreDownload.Visibility = Visibility.Collapsed;
        Popup_PreDownloadProgress.IsOpen = false;
    }

    private bool HasNoConfiguredExe()
    {

        string? exe = (IsExternalGame ? null : GameRegistry.GetEnabledThirdPartyToolPath(CurrentGameBiz))
                      ?? GameRegistry.GetConfiguredExePath(ViewHost.MainView.CurrentGameEntry);
        return string.IsNullOrWhiteSpace(exe) || !File.Exists(exe);
    }

    private bool ApplyKnownUpdateState()
    {
        var biz = CurrentGameBiz;

        if (IsExternalGame)
        {
            var packState = PackGameUpdateService.GetCachedState(CurrentGameKey);
            _updateState = packState;
            if (packState is null)
            {
                return false;
            }
            RenderUpdateState();
            return true;
        }
        var known = GameUpdateService.GetCachedState(biz) ?? GameUpdateService.GetPersistedUpdateHint(biz);
        _updateState = known;
        if (known is null)
        {
            return false;
        }
        RenderUpdateState();
        return true;
    }

    private void LeaveCheckingState()
    {
        if (!_checkingUpdate)
        {
            return;
        }
        _checkingUpdate = false;
        UpdateGameState();
    }

    private async Task RefreshUpdateStateAsync()
    {
        var biz = CurrentGameBiz;
        string keyAtStart = CurrentGameKey;

        if (HasNoConfiguredExe())
        {
            LeaveCheckingState();
            return;
        }
        try
        {
            GameUpdateService.GameUpdateState? state;
            if (IsExternalGame)
            {
                var entry = ViewHost.MainView.CurrentGameEntry;
                state = entry?.Pack is null ? null : await PackGameUpdateService.GetStateAsync(entry);
            }
            else
            {
                state = await GameUpdateService.GetStateAsync(biz);
            }

            if (keyAtStart != CurrentGameKey || IsSessionActiveForCurrentEntry)
            {
                return;
            }
            _updateState = state;

            LeaveCheckingState();
            RenderUpdateState();
        }
        catch (Exception ex)
        {

            LeaveCheckingState();
            AppConfig.GetLogger<LauncherPage>().LogWarning(ex, "Failed to check game update {Biz}", biz);
        }
    }

    private void StartUpdatePolling()
    {
        if (_updatePollTimer is not null)
        {
            return;
        }
        _updatePollTimer = new System.Timers.Timer(TimeSpan.FromMinutes(5).TotalMilliseconds) { AutoReset = true };
        _updatePollTimer.Elapsed += OnUpdatePollElapsed;
        _updatePollTimer.Start();
    }


    private void StopUpdatePolling()
    {
        if (_updatePollTimer is null)
        {
            return;
        }
        _updatePollTimer.Stop();
        _updatePollTimer.Elapsed -= OnUpdatePollElapsed;
        _updatePollTimer.Dispose();
        _updatePollTimer = null;
    }


    private void OnUpdatePollElapsed(object? sender, System.Timers.ElapsedEventArgs e)
    {

        DispatcherQueue.TryEnqueue(() =>
        {
            if (IsSessionActiveForCurrentEntry)
            {
                return;
            }
            _ = RefreshUpdateStateAsync();
        });
    }

    private void OnGameUpdateSessionChanged(object? sender, EventArgs e)
    {
        if (DispatcherQueue.HasThreadAccess)
        {
            ApplyUpdateSessionState();
        }
        else
        {
            DispatcherQueue.TryEnqueue(ApplyUpdateSessionState);
        }
    }

    private void ApplyUpdateSessionState()
    {
        var session = GameUpdateSession.Current;
        if (!IsSessionActiveForCurrentEntry)
        {
            if (_updateSessionWasActive)
            {
                _updateSessionWasActive = false;

                GameUpdateService.InvalidateStateCache(CurrentGameBiz);
                if (IsExternalGame)
                {

                    PackGameUpdateService.InvalidateStateCache(CurrentGameKey);
                }

                if (GameState is GameState.Installing)
                {
                    Button_StartGame.ResetInstallState();
                    Button_StartGame.GameCommand = StartGameCommand;
                }
                UpdateGameState();

                RenderUpdateState();
                _ = RefreshUpdateStateAsync();
                return;
            }
            RenderUpdateState();
            return;
        }
        _updateSessionWasActive = true;
        RenderUpdateSession(session);
    }

    private void RenderUpdateSession(GameUpdateSession session)
    {

        _checkingUpdate = false;

        if (session.IsPausing)
        {
            Button_StartGame.ShowPausing();
            Popup_PreDownloadProgress.IsOpen = false;
            if (session.Kind == GameUpdateService.UpdateKind.Predownload)
            {
                Button_PreDownload.Visibility = Visibility.Visible;
                Button_PreDownload.IsEnabled = true;
                Text_PreDownload.Text = Lang.Instance.GameUpdate_Pausing;
                ToolTipService.SetToolTip(Button_PreDownload, null);
            }
            return;
        }

        if (session.Kind == GameUpdateService.UpdateKind.Update)
        {

            Button_PreDownload.Visibility = Visibility.Collapsed;
            Popup_PreDownloadProgress.IsOpen = false;
            if (GameState is not GameState.Installing)
            {
                GameState = GameState.Installing;
                Button_StartGame.ResetInstallState();
                Button_StartGame.GameCommand = PauseGameUpdateCommand;
            }
            if (session.LastProgress is { } p)
            {
                Button_StartGame.UpdateGameInstallProgress(p);
            }
            return;
        }

        Button_PreDownload.Visibility = Visibility.Visible;
        Button_PreDownload.IsEnabled = true;
        Button_StartGame.GameCommand = StartGameCommand;
        Text_PreDownload.Text = session.IsApplying
            ? Lang.Instance.GameUpdate_Applying
            : $"{session.ProgressValue / 10.0:0}%";
        ToolTipService.SetToolTip(Button_PreDownload, null);
        UpdatePreDownloadPopup(session);
    }


    private void RenderUpdateState()
    {

        if (_checkingUpdate)
        {
            return;
        }
        var state = _updateState;
        if (state is not { HasUpdate: true } || state.TargetVersion is null)
        {
            Button_PreDownload.Visibility = Visibility.Collapsed;
            Popup_PreDownloadProgress.IsOpen = false;
            ApplyUpdateStateToMainButton();
            return;
        }

        if (IsSessionActiveForCurrentEntry)
        {
            RenderUpdateSession(GameUpdateSession.Current);
            return;
        }

        var pre = state.Preload ?? state;
        var preKind = state.Preload is null
            ? state.Kind
            : GameUpdateService.UpdateKind.Predownload;

        Popup_PreDownloadProgress.IsOpen = false;
        Button_PreDownload.IsEnabled = true;

        Text_PreDownload.Text = pre.HasStagedProgress
            ? Lang.Instance.GameUpdate_ContinuePredownload
            : Lang.Instance.GameUpdate_PredownloadButton;
        ToolTipService.SetToolTip(Button_PreDownload, Lang.Instance.GameUpdate_PredownloadButton);

        if (preKind == GameUpdateService.UpdateKind.Update)
        {
            Button_PreDownload.Visibility = Visibility.Collapsed;
            ApplyUpdateStateToMainButton();
            return;
        }

        if (preKind == GameUpdateService.UpdateKind.Predownload && IsSelectedTierMissing())
        {
            Button_PreDownload.Visibility = Visibility.Collapsed;
            Popup_PreDownloadProgress.IsOpen = false;
            ApplyUpdateStateToMainButton();
            return;
        }

        bool done = pre.PredownloadedCount > 0
            && pre.Plan is { Count: > 0 }
            && pre.PredownloadedCount >= pre.Plan.Count;
        Button_PreDownload.Visibility = Visibility.Visible;
        if (done)
        {

            Button_PreDownload.IsEnabled = false;
            Text_PreDownload.Text = Lang.Instance.GameUpdate_PredownloadFinished;
            ToolTipService.SetToolTip(Button_PreDownload, string.Format(Lang.Instance.GameUpdate_PredownloadDone, pre.TargetVersion));
        }
        ApplyUpdateStateToMainButton();
    }

    private bool IsSelectedTierMissing()
    {
        if (CurrentGameBiz is not (GameBiz.WutheringWaves or GameBiz.WutheringWavesGlobal or GameBiz.WutheringWavesBilibili)
            || GameRegistry.GetEnabledThirdPartyToolPath(CurrentGameBiz) is not null

            || _updateState is { HasUpdate: true, Kind: GameUpdateService.UpdateKind.Update }
            || GameUpdateService.GetLaunchTier(CurrentGameBiz) is not { } tier
            || GameUpdateService.GetGameDir(CurrentGameBiz) is not { } dir)
        {
            return false;
        }
        return !GameUpdateService.GetInstalledTiers(dir).Any(t => t.Equals(tier, StringComparison.OrdinalIgnoreCase));
    }

    [RelayCommand]
    private async Task InstallTier()
    {
        var biz = CurrentGameBiz;
        if (GameUpdateService.GetLaunchTier(biz) is not { } tier || GameUpdateSession.Current.IsBusy)
        {
            return;
        }
        if (GameUpdateService.GetGameDir(biz) is not { } gameDir)
        {
            return;
        }
        var options = await GameUpdateService.GetTierOptionsAsync(biz);
        if (options is not { Count: > 0 })
        {
            InAppToast.MainWindow?.Warning(Lang.Instance.GameUpdate_ErrNoManifest);
            return;
        }
        GameUpdateService.GameTierOption OptionOf(string name) =>
            options.FirstOrDefault(o => o.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? options[0];

        long RequiredFor(string dir, string name) =>
            GameUpdateService.GetMissingBytesForTier(NormalizeInstallDir(biz, dir), OptionOf(name));

        AppConfig.GetLogger<LauncherPage>().LogInformation(
            "InstallTier {Biz}: tier={Tier} need={Need} dir={Dir} installed=[{Installed}]",
            biz, tier, RequiredFor(gameDir, tier), gameDir,
            string.Join(",", GameUpdateService.GetInstalledTiers(gameDir)));
        var dialog = new InstallGameDialog(biz, null, RequiredFor(gameDir, tier), options, null, gameDir,
            addTierMode: true, preferredTier: tier, missingBytesFactory: RequiredFor)
        {
            XamlRoot = this.XamlRoot,
        };
        await dialog.ShowAsync();
        if (!dialog.Confirmed)
        {
            return;
        }
        string chosen = dialog.SelectedTier ?? tier;
        string targetDir = NormalizeInstallDir(biz, dialog.InstallationPath);

        if (dialog.TotalBytes <= 0)
        {
            GameUpdateService.SetLaunchTier(biz, chosen);
            UpdateGameState();
            return;
        }

        if (GameUpdateService.HasGameBody(targetDir))
        {
            if (!GameUpdateSession.Current.StartTierSwitch(biz, chosen, dialog.TotalBytes, targetDir))
            {

                InAppToast.MainWindow?.Warning(Lang.Instance.GameUpdate_SessionBusy);
                return;
            }

            if (!chosen.Equals(tier, StringComparison.OrdinalIgnoreCase))
            {
                GameUpdateService.SetLaunchTier(biz, chosen);
            }
            return;
        }

        try
        {
            var state = await GameUpdateService.GetInstallStateAsync(biz, freshCopy: true);
            if (state is not { TargetVersion: not null })
            {
                InAppToast.MainWindow?.Warning(Lang.Instance.GameUpdate_ErrNoManifest);
                return;
            }
            BeginFreshInstall(biz, dialog, state);
        }
        catch (Exception ex)
        {
            AppConfig.GetLogger<LauncherPage>().LogError(ex, "Failed to install game copy {Biz}", biz);
            InAppToast.MainWindow?.Error(ex, Lang.Instance.LauncherPage_InstallGame);
        }
    }

    private void ApplyUpdateStateToMainButton()
    {
        if (_updateBusy || GameState is GameState.GameIsRunning or GameState.InstallGame or GameState.Installing)
        {
            return;
        }

        if (_updateState is { HasUpdate: true, Kind: GameUpdateService.UpdateKind.Update })
        {
            GameState = GameState.UpdateGame;
            Button_StartGame.GameCommand = UpdateGameCommand;
        }
        else
        {
            if (GameState is GameState.UpdateGame)
            {
                GameState = GameState.StartGame;
            }
            if (IsSelectedTierMissing())
            {
                GameState = GameState.InstallGame;
                Button_StartGame.IsResumeInstall = false;
                Button_StartGame.GameCommand = InstallTierCommand;
            }
            else
            {

                Button_StartGame.GameCommand = GameState is GameState.InstallGame ? InstallGameCommand : StartGameCommand;
            }
        }
    }

    [RelayCommand]
    private void UpdateGame()
    {
        if (_updateState is not { HasUpdate: true, Kind: GameUpdateService.UpdateKind.Update } || GameUpdateSession.Current.IsBusy)
        {
            return;
        }
        _ = RunUpdateActionAsync(GameUpdateService.UpdateKind.Update);
    }

    [RelayCommand]
    private void PauseGameUpdate()
    {
        GameUpdateSession.Current.Cancel();
    }

    private async void Button_PreDownload_Click(object sender, RoutedEventArgs e)
    {

        if (_updateState is not { HasUpdate: true } s
            || (s.Kind != GameUpdateService.UpdateKind.Predownload && s.Preload is null))
        {
            return;
        }

        if (GameUpdateSession.Current.IsBusy)
        {
            GameUpdateSession.Current.Cancel();
            return;
        }
        await RunUpdateActionAsync(GameUpdateService.UpdateKind.Predownload);
    }

    private void Button_PreDownload_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        var session = GameUpdateSession.Current;
        if (!IsSessionActiveForCurrentEntry)
        {
            return;
        }
        UpdatePreDownloadPopup(session);
        Popup_PreDownloadProgress.IsOpen = true;
    }


    private void Button_PreDownload_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        Popup_PreDownloadProgress.IsOpen = false;
    }

    private void UpdatePreDownloadPopup(GameUpdateSession session)
    {
        var p = session.LastProgress;
        if (session.IsApplying || p is { Phase: DownloadPhase.Verifying or DownloadPhase.Applying or DownloadPhase.Patching })
        {

            Popup_PreDownloadStatus.Text = session.ProgressText ?? "";
            bool showThroughput = p is { Phase: DownloadPhase.Applying or DownloadPhase.Patching } && p.TotalBytes > 0;
            Popup_PreDownloadBytesRow.Visibility = showThroughput ? Visibility.Visible : Visibility.Collapsed;
            Popup_PreDownloadSpeedRow.Visibility = showThroughput ? Visibility.Visible : Visibility.Collapsed;
            Popup_PreDownloadRemainRow.Visibility = Visibility.Collapsed;
            if (showThroughput)
            {
                Popup_PreDownloadBytes.Text = $"{GameUpdateSession.FormatSize(p!.ReceivedBytes)} / {GameUpdateSession.FormatSize(p.TotalBytes)}";
                Popup_PreDownloadSpeed.Text = $"{GameUpdateSession.FormatSize(p.SpeedBytesPerSec)}/s";
            }
            return;
        }
        Popup_PreDownloadStatus.Text = string.Format(Lang.Instance.GameUpdate_Predownloading, session.TargetVersion);
        Popup_PreDownloadBytes.Text = $"{GameUpdateSession.FormatSize(session.ReceivedBytes)} / {GameUpdateSession.FormatSize(session.TotalBytes)}";
        Popup_PreDownloadBytesRow.Visibility = Visibility.Visible;
        long speed = p?.SpeedBytesPerSec ?? 0;
        Popup_PreDownloadSpeed.Text = $"{GameUpdateSession.FormatSize(speed)}/s";
        Popup_PreDownloadSpeedRow.Visibility = Visibility.Visible;

        if (speed > 0 && session.TotalBytes > session.ReceivedBytes)
        {
            var remain = TimeSpan.FromSeconds((session.TotalBytes - session.ReceivedBytes) / (double)speed);
            Popup_PreDownloadRemain.Text = $"{(int)remain.TotalHours}h {remain.Minutes}m";
            Popup_PreDownloadRemainRow.Visibility = Visibility.Visible;
        }
        else
        {
            Popup_PreDownloadRemainRow.Visibility = Visibility.Collapsed;
        }
    }


    private async Task RunUpdateActionAsync(GameUpdateService.UpdateKind kind)
    {

        if (IsExternalGame)
        {
            await RunPackUpdateActionAsync(kind);
            return;
        }
        var state = _updateState;

        if (state is { TargetVersion: not null, Target: null, TierName: null })
        {
            await RefreshUpdateStateAsync();
            state = _updateState;
        }

        if (state is null || state.TargetVersion is null || (state.Target is null && state.TierName is null))
        {
            return;
        }
        var biz = CurrentGameBiz;
        if (GameUpdateService.GetGameDir(biz) is null)
        {
            InAppToast.MainWindow?.Warning(Lang.Instance.GameUpdate_NoGameDir);
            return;
        }

        if (kind == GameUpdateService.UpdateKind.Update
            && !await SpaceCheckDialog.EnsureSpaceAsync(biz, state!, this.XamlRoot))
        {
            return;
        }

        AppConfig.GetLogger<LauncherPage>().LogInformation(
            "Update action {Kind} {Biz}: tier={Tier} target={Target} total={Total} disk={Disk}",
            kind, biz, state.TierName, state.TargetVersion, state.TotalBytes, state.RequiredDiskSpace);
        if (kind == GameUpdateService.UpdateKind.Predownload)
        {

            if (!state.HasStagedProgress)
            {
                var confirm = new PreDownloadDialog(biz, state)
                {
                    XamlRoot = this.XamlRoot,
                };
                if (await confirm.ShowAsync() != ContentDialogResult.None || !confirm.Confirmed)
                {
                    return;
                }

                state = state.WithScope(confirm.SelectedScope);
                GameUpdateService.SavePredownloadScope(biz, state.TargetVersion!, confirm.SelectedScope);
            }
            else
            {
                string scope = GameUpdateService.ResolvePredownloadScope(biz, state.TargetVersion!, state.LitePlanInfo is not null);
                state = state.WithScope(scope);
            }
        }

        GameUpdateSession.Current.Start(biz, state);
    }

    private async Task RunPackUpdateActionAsync(GameUpdateService.UpdateKind kind)
    {
        var state = _updateState;
        if (state is null || state.TargetVersion is null || state.PlanInfo is null)
        {
            return;
        }

        if (kind == GameUpdateService.UpdateKind.Predownload && state.Preload is { } preState)
        {
            state = preState;
        }
        var entry = ViewHost.MainView.CurrentGameEntry;
        if (entry?.Pack is null || GameUpdateSession.Current.IsBusy)
        {
            return;
        }

        string? gameDir = GameRegistry.GetConfiguredExePath(entry) is { } exe
            ? Path.GetDirectoryName(exe)
            : null;
        if (!await SpaceCheckDialog.EnsureSpaceAsync(gameDir, state, this.XamlRoot))
        {
            return;
        }
        if (kind == GameUpdateService.UpdateKind.Predownload)
        {

            if (!state.HasStagedProgress)
            {
                var confirm = new PreDownloadDialog(CurrentGameBiz, state, gameDir)
                {
                    XamlRoot = this.XamlRoot,
                };
                if (await confirm.ShowAsync() != ContentDialogResult.None || !confirm.Confirmed)
                {
                    return;
                }
                state = state.WithScope(confirm.SelectedScope);
            }
            if (!PackGameUpdateService.StartPredownload(entry, state))
            {
                InAppToast.MainWindow?.Warning(Lang.Instance.GameUpdate_SessionBusy);
            }
            return;
        }

        if (!PackGameUpdateService.StartUpdate(entry, state))
        {
            InAppToast.MainWindow?.Warning(Lang.Instance.GameUpdate_SessionBusy);
        }
    }

    private string? _lastInstallDir;

    [RelayCommand]
    private async Task InstallGameAsync()
    {
        if (GameUpdateSession.Current.IsBusy)
        {
            return;
        }

        if (IsExternalGame)
        {
            await InstallPackGameAsync();
            return;
        }
        var biz = CurrentGameBiz;
        try
        {

            var state = await GameUpdateService.GetInstallStateAsync(biz);
            if (state is not { TargetVersion: not null })
            {
                InAppToast.MainWindow?.Warning(Lang.Instance.GameUpdate_ErrNoManifest);
                return;
            }

            string? persisted = GameUpdateService.GetPersistedInstallDir(biz);
            if (persisted is not null
                && Directory.Exists(Path.Combine(persisted, "predownload", state.TargetVersion)))
            {

                StartInstallSession(biz, state, persisted, GameUpdateService.GetInstallTier(biz));
                return;
            }

            var tiers = await GameUpdateService.GetTierOptionsAsync(biz);
            var dialog = new InstallGameDialog(biz, state.PlanInfo!, state.TotalBytes, tiers,
                name => GameUpdateService.BuildTierPlanAsync(biz, name), persisted ?? _lastInstallDir)
            {
                XamlRoot = this.XamlRoot,
            };

            await dialog.ShowAsync();
            if (!dialog.Confirmed)
            {
                return;
            }

            BeginFreshInstall(biz, dialog, state);
        }
        catch (Exception ex)
        {
            AppConfig.GetLogger<LauncherPage>().LogError(ex, "Failed to install game {Biz}", biz);
            InAppToast.MainWindow?.Error(ex, Lang.Instance.LauncherPage_InstallGame);
        }
    }

    private static string NormalizeInstallDir(GameBiz biz, string dir)
    {
        var entry = GameRegistry.GetEntry(biz);
        return entry.DirHint is { } hint && !dir.Contains(hint, StringComparison.OrdinalIgnoreCase)
            ? Path.Combine(dir, entry.DefaultInstallDirName)
            : dir;
    }

    private void BeginFreshInstall(GameBiz biz, InstallGameDialog dialog, GameUpdateService.GameUpdateState state)
    {
        string dir = NormalizeInstallDir(biz, dialog.InstallationPath);
        _lastInstallDir = dir;

        AppConfig.SetConfig(GameRegistry.GetInstallDirConfigKey(biz), dir);
        string? tier = dialog.SelectedTier;
        GameUpdateService.SetInstallTier(biz, tier);
        if (tier is not null && dialog.TotalBytes != state.TotalBytes)
        {
            state = new GameUpdateService.GameUpdateState
            {
                Kind = state.Kind,
                LocalVersion = state.LocalVersion,
                Target = state.Target,
                TargetVersion = state.TargetVersion,
                Changelog = state.Changelog,
                TotalBytes = dialog.TotalBytes,
            };
        }
        StartInstallSession(biz, state, dir, tier);
    }

    private void StartInstallSession(GameBiz biz, GameUpdateService.GameUpdateState state, string dir, string? tier = null)
    {
        GameUpdateSession.Current.StartInstall(biz, state, dir, tier);
        Button_StartGame.ResetInstallState();
        GameState = GameState.Installing;
        Button_StartGame.GameCommand = PauseGameUpdateCommand;
    }

    private async Task InstallPackGameAsync()
    {
        var entry = ViewHost.MainView.CurrentGameEntry;
        if (entry?.Pack is null)
        {
            return;
        }
        try
        {
            var (state, plan) = await PackGameUpdateService.GetInstallStateAsync(entry);
            if (state.TargetVersion is null || plan.Files.Count == 0)
            {
                InAppToast.MainWindow?.Warning(Lang.Instance.GameUpdate_ErrNoManifest);
                return;
            }

            string? persisted = PackGameUpdateService.GetPersistedInstallDir(entry.Key);
            if (persisted is not null
                && Directory.Exists(Path.Combine(persisted, "predownload", state.TargetVersion)))
            {
                StartPackInstallSession(entry, state, persisted);
                return;
            }

            var dialog = new InstallGameDialog(CurrentGameBiz, plan, state.TotalBytes, null, null,
                persisted ?? _lastInstallDir)
            {
                XamlRoot = this.XamlRoot,
            };
            await dialog.ShowAsync();
            if (!dialog.Confirmed)
            {
                return;
            }
            string dir = dialog.InstallationPath;
            _lastInstallDir = dir;
            PackGameUpdateService.SetPersistedInstallDir(entry.Key, dir);
            StartPackInstallSession(entry, state, dir);
        }
        catch (Exception ex)
        {
            AppConfig.GetLogger<LauncherPage>().LogError(ex, "Failed to install pack game {Key}", entry.Key);
            InAppToast.MainWindow?.Error(ex, Lang.Instance.LauncherPage_InstallGame);
        }
    }

    private void StartPackInstallSession(GameRegistry.GameEntry entry, GameUpdateService.GameUpdateState state, string dir)
    {
        if (!PackGameUpdateService.StartInstall(entry, state, dir))
        {
            InAppToast.MainWindow?.Warning(Lang.Instance.GameUpdate_SessionBusy);
            return;
        }
        Button_StartGame.ResetInstallState();
        GameState = GameState.Installing;
        Button_StartGame.GameCommand = PauseGameUpdateCommand;
    }

    private async void Hyperlink_LocateGame_Click(object sender, RoutedEventArgs e)
    {
        var biz = CurrentGameBiz;
        try
        {
            var picker = new Windows.Storage.Pickers.FolderPicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker,
                WinRT.Interop.WindowNative.GetWindowHandle(ViewHost.MainWindow.Current));
            picker.SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.ComputerFolder;
            var folder = await picker.PickSingleFolderAsync();
            if (folder is null)
            {
                return;
            }

            string? exe = FindGameExeInDir(biz, folder.Path, 3);
            if (exe is null || !GameRegistry.IsExePathMatchBiz(biz, exe))
            {
                InAppToast.MainWindow?.Warning(string.Format(
                    Lang.Instance.GameLauncherSettingDialog_ExpectExe,
                    string.Join(" / ", GameRegistry.GetEntry(biz).ExeNames)));
                return;
            }

            AppConfig.SetConfig(GameRegistry.GetExePathConfigKey(biz), exe);
            AppConfig.SetConfig(GameRegistry.GetInstallDirConfigKey(biz), Path.GetDirectoryName(exe));
            Arietta.Helpers.GameAutoSearch.WriteOfficialLedger(biz, Path.GetDirectoryName(exe));
            UpdateGameState();
        }
        catch (Exception ex)
        {
            AppConfig.GetLogger<LauncherPage>().LogError(ex, "Failed to locate game {Biz}", biz);
            InAppToast.MainWindow?.Error(ex, Lang.Instance.InstallGameDialog_LocateGame);
        }
    }

    private static string? FindGameExeInDir(GameBiz biz, string dir, int depth)
    {
        foreach (string name in GameRegistry.GetEntry(biz).ExeNames)
        {
            string path = Path.Combine(dir, name);
            if (File.Exists(path))
            {
                return path;
            }
        }
        if (depth <= 0)
        {
            return null;
        }
        try
        {
            foreach (string sub in Directory.EnumerateDirectories(dir))
            {
                string? found = FindGameExeInDir(biz, sub, depth - 1);
                if (found is not null)
                {
                    return found;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {

        }
        return null;
    }

    private void UpdateGameState()
    {

        if (_checkingUpdate)
        {
            return;
        }

        if (IsSessionActiveForCurrentEntry)
        {
            return;
        }

        if (_updateBusy)
        {
            return;
        }

        if (GameState is GameState.GameIsRunning)
        {
            return;
        }

        string? exe = (IsExternalGame ? null : GameRegistry.GetEnabledThirdPartyToolPath(CurrentGameBiz))
                      ?? GameRegistry.GetConfiguredExePath(ViewHost.MainView.CurrentGameEntry);
        if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
        {

            var currentEntry = ViewHost.MainView.CurrentGameEntry;
            Button_StartGame.IsResumeInstall = IsExternalGame && currentEntry is not null
                ? PackGameUpdateService.HasResumableInstall(currentEntry)
                : GameUpdateService.HasResumableInstall(CurrentGameBiz);
            GameState = GameState.InstallGame;
            Button_StartGame.GameCommand = InstallGameCommand;
            RunningGameInfo = null;
        }
        else
        {
            GameState = GameState.StartGame;
            RunningGameInfo = null;
        }
        ApplyUpdateStateToMainButton();
    }

    private Process? _runningProcess;

    private DateTime? _runningStart;

    private System.Timers.Timer? _runningTimer;

    private readonly object _runningGate = new();

    private GameBiz? _runningBiz;

    private string? _runningKey;

    private DateTime _runningEnteredAt;

    private DateTime _nextRunningProbe;

    private bool _runningAdopted;

    private DateTime? _missingSince;

    private static readonly TimeSpan RunningProbeTimeout = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan RunningMissGrace = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan RunningVacuumWindow = TimeSpan.FromSeconds(60);

    private readonly PlayTimeRecordService _recordService = PlayTimeRecordService.Create();

    private void EnterRunningState(GameBiz biz, string key)
    {
        GameState = GameState.GameIsRunning;
        Button_StartGame.GameCommand = null!;
        RunningGameInfo = null;
        RunningGameTime = null;
        lock (_runningGate)
        {
            _runningBiz = biz;
            _runningKey = key;
            _runningStart = null;
            _runningAdopted = false;
            _missingSince = null;
        }
        _runningEnteredAt = DateTime.Now;
        _nextRunningProbe = DateTime.MinValue;
        AppConfig.GetLogger<LauncherPage>().LogInformation("Enter running state: {key}", key);
        if (_runningTimer is null)
        {

            _runningTimer = new System.Timers.Timer(1000);
            _runningTimer.Elapsed += (_, _) => UpdateRunningTime();
        }
        _runningTimer.Start();
        UpdateRunningTime();
    }

    private void ExitRunningState()
    {
        GameBiz? biz = _runningBiz;
        string? key = _runningKey;
        long enteredAtMs = new DateTimeOffset(_runningEnteredAt).ToUnixTimeMilliseconds();
        StopRunningState();
        Button_StartGame.GameCommand = StartGameCommand;
        UpdateGameState();

        if (biz is { } playing && playing != GameBiz.External)
        {
            GameProcessMonitor.SetRunning(playing, false);
        }

        if (key is not null)
        {
            GameLaunchAnchor.Clear(key);
        }

        Task playTimeRefresh = key is not null ? RefreshPlayTimeAsync(key, enteredAtMs) : Task.CompletedTask;

        GameAccountSwitcher.UpdateAccounts();

        _ = ApplyAfterGameExitWindowActionAsync(playTimeRefresh);
    }

    private void StopRunningState()
    {
        _runningTimer?.Stop();
        lock (_runningGate)
        {
            ReleaseRunningProcess();
            _runningBiz = null;
            _runningKey = null;
            _runningStart = null;
            _runningAdopted = false;
            _missingSince = null;
        }
        RunningGameTime = null;
        RunningGameInfo = null;

        GameState = GameState.StartGame;
        Button_StartGame.GameCommand = StartGameCommand;
    }

    private void EnterRunningStateIfGameRunning(GameBiz biz)
    {
        if (_updateBusy || GameState is GameState.GameIsRunning)
        {
            return;
        }

        GameRegistry.GameEntry? entry = biz == GameBiz.External
            ? (ViewHost.MainView.CurrentGameEntry is { IsExternal: true } current ? current : null)
            : GameRegistry.FindEntry(biz.ToString());
        string key = GameRegistry.KeyOf(entry, biz);
        using Process? running = _recordService.FindRunningClient(key);
        if (running is null)
        {
            return;
        }
        if (!PlayTimeRecordService.HasOwnStartRecord(key, running.Id))
        {

            bool restarted = false;
            try
            {
                restarted = PlayTimeRecordService.IsOwnRestartedSession(key, running.Id, running.StartTime);
            }
            catch
            {

            }
            if (restarted)
            {
                AppConfig.GetLogger<LauncherPage>().LogInformation(
                    "Game process of {key} (pid {pid}) is a restarted session, retake running state and re-attach logger", key, running.Id);
                EnterRunningState(biz, key);
                _ = _recordService.StartProcessToLogAsync(key, running.Id);
                return;
            }

            AppConfig.GetLogger<LauncherPage>().LogInformation("Game process of {key} (pid {pid}) has no Start record yet, will retry takeover", key, running.Id);

            if (biz == GameBiz.External && GameLaunchAnchor.Get(key) <= 0)
            {
                return;
            }
            _ = RetryEnterRunningStateAsync(biz, key, running.Id);
            return;
        }
        EnterRunningState(biz, key);

        _ = _recordService.StartProcessToLogAsync(key, running.Id);
    }

    private async Task RetryEnterRunningStateAsync(GameBiz biz, string key, int pid)
    {
        for (int i = 0; i < 17; i++)
        {
            await Task.Delay(2000);

            if (GameState is GameState.GameIsRunning || _updateBusy || key != CurrentGameKey)
            {
                return;
            }
            if (!PlayTimeRecordService.HasOwnStartRecord(key, pid))
            {
                continue;
            }
            DispatcherQueue.TryEnqueue(() => EnterRunningStateIfGameRunning(biz));
            return;
        }
    }

    private void UpdateRunningTime()
    {
        string? key;
        Process? tracked;
        DateTime? start;
        lock (_runningGate)
        {
            key = _runningKey;
            tracked = _runningProcess;
            start = _runningStart;
        }
        if (key is not { } target)
        {
            return;
        }
        bool exited = tracked is not null && HasExited(tracked);
        if (exited)
        {

            lock (_runningGate)
            {
                ReleaseRunningProcess();
            }
            _nextRunningProbe = DateTime.MinValue;
        }
        else if (DateTime.Now < _nextRunningProbe)
        {

            if (start is { } s)
            {

                string text = TimeSpanToString(DateTime.Now - s);
                DispatcherQueue.TryEnqueue(() => RunningGameTime = text);
            }
            return;
        }
        bool missing;
        lock (_runningGate)
        {
            missing = _missingSince is not null;
        }

        _nextRunningProbe = DateTime.Now.AddSeconds(missing || exited ? 1 : 2);
        Process? client = _recordService.FindRunningClient(target);
        if (client is not null)
        {
            if (!exited && tracked is not null && client.Id == tracked.Id)
            {

                client.Dispose();
                lock (_runningGate)
                {
                    _runningAdopted = true;
                    _missingSince = null;
                }
            }
            else
            {
                AdoptRunningProcess(target, client);
            }
            return;
        }
        DateTime missFrom;
        bool adopted;
        bool firstMiss;
        lock (_runningGate)
        {
            firstMiss = _missingSince is null;
            _missingSince ??= DateTime.Now;
            missFrom = _missingSince.Value;
            adopted = _runningAdopted;
        }
        if (firstMiss)
        {

            AppConfig.GetLogger<LauncherPage>().LogWarning("Game process of {key} not found yet (adopted={adopted})", target, adopted);
        }

        bool anchorAlive = IsLaunchAnchorAlive(target);
        bool waitingTooLong = DateTime.Now - _runningEnteredAt >= RunningProbeTimeout && !anchorAlive;
        bool waitingHardCap = DateTime.Now - _runningEnteredAt >= TimeSpan.FromMinutes(10);
        bool ended = exited && DateTime.Now - _runningEnteredAt > RunningVacuumWindow
            || (adopted
                ? DateTime.Now - missFrom >= RunningMissGrace
                : waitingTooLong || waitingHardCap);
        if (ended)
        {
            DispatcherQueue.TryEnqueue(ExitRunningState);
        }
    }

    private void AdoptRunningProcess(string key, Process client)
    {
        string? info = null;
        string? timeText = null;
        int adoptedPid = 0;
        DateTime adoptedStart = default;
        bool wasAdopted;
        lock (_runningGate)
        {
            if (_runningKey != key)
            {

                client.Dispose();
                return;
            }

            wasAdopted = _runningAdopted;
            _runningProcess?.Dispose();
            _runningProcess = client;
            _runningAdopted = true;
            _missingSince = null;
            try
            {

                DateTime start = TryGetProcessStartTime(client) ?? _runningEnteredAt;
                _runningStart = _runningStart is { } earlier && earlier < start ? earlier : start;
                if (_runningStart is { } s)
                {
                    timeText = TimeSpanToString(DateTime.Now - s);
                }
                adoptedPid = client.Id;
                adoptedStart = start;
                info = $"{client.ProcessName}.exe ({client.Id})";
                AppConfig.GetLogger<LauncherPage>().LogInformation("Adopted game process: {key}, {name} ({pid}), started at {start}", key, client.ProcessName, client.Id, start);
            }
            catch
            {

            }
        }

        if (wasAdopted && adoptedPid > 0 && PlayTimeRecordService.IsOwnRestartedSession(key, adoptedPid, adoptedStart))
        {
            AppConfig.GetLogger<LauncherPage>().LogInformation(
                "Game process of {key} restarted as pid {pid}, re-attach playtime logger", key, adoptedPid);
            _ = _recordService.StartProcessToLogAsync(key, adoptedPid);
        }
        DispatcherQueue.TryEnqueue(() =>
        {
            RunningGameInfo = info ?? RunningGameInfo;
            if (timeText is not null)
            {
                RunningGameTime = timeText;
            }
        });
    }

    private void ReleaseRunningProcess()
    {
        _runningProcess?.Dispose();
        _runningProcess = null;
    }


    private static bool HasExited(Process process)
    {
        try
        {
            return process.HasExited;
        }
        catch
        {

            return ProcessImage.GetPath(process) is null;
        }
    }

    private static bool IsLaunchAnchorAlive(string key)
    {
        int pid = GameLaunchAnchor.Get(key);
        if (pid <= 0)
        {
            return false;
        }
        try
        {
            using var process = Process.GetProcessById(pid);
            return !HasExited(process);
        }
        catch
        {
            return false;
        }
    }

    private static DateTime? TryGetProcessStartTime(Process process)
    {
        try
        {
            return process.StartTime;
        }
        catch
        {
            return null;
        }
    }

    private static string TimeSpanToString(TimeSpan value)
    {
        return $"{value.Days * 24 + value.Hours:D2}:{value.Minutes:D2}:{value.Seconds:D2}";
    }

    private void StartPackPlayTimeRecording(string key, int gamePid, int anchorPid)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                var service = PlayTimeRecordService.Create();
                if (gamePid > 0)
                {
                    await service.StartProcessToLogAsync(key, gamePid);
                }
                else
                {
                    await service.StartProcessToLogAsync(key, anchorPid: anchorPid > 0 ? anchorPid : null);
                }
            }
            catch (Exception ex)
            {
                AppConfig.GetLogger<LauncherPage>().LogError(ex, "Start pack play time recording: {key}", key);
            }
        });
    }

    private void StartPlayTimeRecording(string key, Process? launchedProcess)
    {

        int? launchedPid = null;
        string? launchedName = null;
        try
        {
            if (launchedProcess is not null)
            {
                launchedPid = launchedProcess.Id;
                launchedName = launchedProcess.ProcessName;
            }
        }
        catch
        {
            launchedPid = null;
            launchedName = null;
        }
        _ = Task.Run(async () =>
        {
            try
            {
                var service = PlayTimeRecordService.Create();
                if (launchedPid is { } pid && launchedName is { } name)
                {
                    await service.StartProcessToLogAsync(key, pid, name);
                }
                else
                {

                    await service.StartProcessToLogAsync(key);
                }
            }
            catch (Exception ex)
            {
                AppConfig.GetLogger<LauncherPage>().LogError(ex, "Start play time recording: {key}", key);
            }
        });
    }

    private async Task RefreshPlayTimeAsync(string key, long enteredAtMs)
    {
        try
        {
            for (int i = 0; i < 20; i++)
            {
                await Task.Delay(500);
                if (PlayTimeRecordService.HasStatsRecord(key, enteredAtMs))
                {
                    break;
                }
            }
        }
        catch
        {

        }
        Button_PlayTime.Reload();
    }

    private Process? StartGameProcess(string exePath, GameBiz biz, bool isGameExe)
    {
        string args = AppConfig.GetConfig(GameRegistry.GetStartGameArgumentConfigKey(biz)) ?? "";

        if (isGameExe
            && biz is GameBiz.WutheringWaves or GameBiz.WutheringWavesGlobal or GameBiz.WutheringWavesBilibili
            && !args.Contains("krqlv", StringComparison.OrdinalIgnoreCase)
            && Path.GetDirectoryName(exePath) is { } gameDir)
        {
            var installed = GameUpdateService.GetInstalledTiers(gameDir);
            string? pref = GameUpdateService.GetLaunchTier(biz);
            string lv = (installed.FirstOrDefault(t => t.Equals(pref, StringComparison.OrdinalIgnoreCase))
                         ?? installed.FirstOrDefault() ?? "HD").ToLowerInvariant();
            args = string.IsNullOrEmpty(args) ? $"-krqlv={lv}" : $"{args} -krqlv={lv}";
        }
        var startInfo = new ProcessStartInfo
        {
            FileName = exePath,
            WorkingDirectory = Path.GetDirectoryName(exePath)!,
            UseShellExecute = true,
            Arguments = args,
        };
        return Process.Start(startInfo);
    }

    private void MonitorGameProcess(Process process, Action onExited)
    {
        var dispatcherQueue = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        process.EnableRaisingEvents = true;
        process.Exited += (_, _) => dispatcherQueue.TryEnqueue(() => onExited());

        _ = Task.Run(async () =>
        {
            try
            {
                await process.WaitForExitAsync();
                dispatcherQueue.TryEnqueue(() => onExited());
            }
            catch { }
        });
    }

}
