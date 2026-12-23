using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Arietta.Core;
using Arietta.Features.GameLauncher.GameUpdate;
using Arietta.Localization;
using System;
using System.IO;

namespace Arietta.Features.GameLauncher;

[ObservableObject]
public sealed partial class PreDownloadDialog : ContentDialog
{
    public PreDownloadDialog(GameBiz biz, GameUpdateService.GameUpdateState state, string? gameDir = null)
    {

        _isWuwa = biz.GetBaseBiz() == GameBiz.WutheringWaves;
        _biz = biz;
        _state = state;
        _gameDir = gameDir ?? GameUpdateService.GetGameDir(biz);
        _fullTotal = state.TotalBytes;
        _fullRequired = state.RequiredDiskSpace > 0 ? state.RequiredDiskSpace : state.TotalBytes;
        _litePlan = _isWuwa ? state.LitePlanInfo : null;
        _finalBytes = _isWuwa ? state.FinalBytes : 0;
        _fullFinalBytes = _isWuwa ? state.FullFinalBytes : 0;
        _stagedBytes = state.PredownloadedBytes;
        _hasStaged = state.HasStagedProgress;

        TitleText = Lang.Instance.GameUpdate_PredownloadTitle;
        VersionText = state.TargetVersion ?? "";

        TierNameText = !_isWuwa || state.TierName is null
            || string.Equals(state.TierName, "default", StringComparison.OrdinalIgnoreCase)
            ? "" : GameUpdateService.TierDisplayName(state.TierName);

        StartButtonText = _hasStaged
            ? Lang.Instance.GameUpdate_ContinuePredownload
            : Lang.Instance.GameUpdate_PredownloadButton;

        InitializeComponent();

        _scope = _litePlan is not null ? "lite" : "full";
        RefreshScope();
        RefreshSpace();
    }

    private readonly bool _isWuwa;
    private readonly GameBiz _biz;
    private readonly GameUpdateService.GameUpdateState _state;
    private readonly string? _gameDir;
    private readonly long _fullTotal;
    private long _fullRequired;
    private GameUpdateService.DownloadPlan? _litePlan;
    private readonly long _finalBytes;
    private readonly long _fullFinalBytes;
    private readonly long _stagedBytes;
    private readonly bool _hasStaged;

    private string _scope = "full";

    public bool Confirmed { get; private set; }

    public string SelectedScope => _scope;

    public string TitleText { get; }
    public string VersionText { get; }
    public string TierNameText { get; }
    public string StartButtonText { get; }

    public Visibility TierVisible => TierNameText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ScopeVisible => _litePlan is not null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility FinalVisible => _finalBytes > 0 || _fullFinalBytes > 0 ? Visibility.Visible : Visibility.Collapsed;

    public Visibility DownloadVisible => _isWuwa ? Visibility.Visible : Visibility.Collapsed;
    public Visibility StagedVisible => _stagedBytes > 0 ? Visibility.Visible : Visibility.Collapsed;

    public Visibility StagingDriveVisible => _isWuwa && _state.PlanInfo is not null
        ? Visibility.Visible : Visibility.Collapsed;

    public string SizeLabelText => _isWuwa || _fullRequired > 0
        ? Lang.Instance.GameUpdate_SpaceRequired
        : Lang.Instance.GameUpdate_PackageSize;

    private long CurrentDisplay => _scope == "lite" && _litePlan is not null
        ? (_litePlan.DisplayBytes > 0 ? _litePlan.DisplayBytes : _litePlan.TotalBytes)
        : _fullTotal;
    private long CurrentRequired => _scope == "lite" && _litePlan is not null
        ? (_litePlan.RequiredDiskSpace > 0 ? _litePlan.RequiredDiskSpace : _litePlan.TotalBytes)
        : _fullRequired;

    public string DownloadSizeText => GameUpdateSession.FormatSize(Math.Max(0, CurrentDisplay - _stagedBytes));
    public string RequiredSizeText => GameUpdateSession.FormatSize(Math.Max(0, CurrentRequired - _stagedBytes));
    public string StagedSizeText => GameUpdateSession.FormatSize(_stagedBytes);

    public string FinalSizeText
    {
        get
        {
            long bytes = _scope == "full" && _fullFinalBytes > 0 ? _fullFinalBytes : _finalBytes;
            return GameUpdateSession.FormatSize(bytes);
        }
    }
    public string FullSizeText => GameUpdateSession.FormatSize(_fullTotal);
    public string LiteSizeText => _litePlan is null ? "--"
        : GameUpdateSession.FormatSize(_litePlan.DisplayBytes > 0 ? _litePlan.DisplayBytes : _litePlan.TotalBytes);

    private static Brush ResourceBrush(string key, Windows.UI.Color fallback)
    {

        if (Application.Current?.Resources.TryGetValue(key, out object value) == true && value is Brush brush)
        {
            return brush;
        }
        return new SolidColorBrush(fallback);
    }

    public string AvailableSpaceText { get; private set => SetProperty(ref field, value); } = "--";
    public Brush AvailableBrush { get; private set => SetProperty(ref field, value); }
        = ResourceBrush("TextFillColorPrimaryBrush", Microsoft.UI.Colors.White);
    public string? ErrorMessage { get; private set => SetProperty(ref field, value); }
    public bool CanStart => ErrorMessage is null;

    [RelayCommand]
    private void StartPredownload()
    {
        Confirmed = true;
        Hide();
    }

    [RelayCommand]
    private void Close() => Hide();

    private void Full_Click(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e) => Select("full");
    private void Lite_Click(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e) => Select("lite");

    private void Select(string scope)
    {

        if (_hasStaged || _scope == scope)
        {
            return;
        }
        _scope = scope;
        RefreshScope();
        RefreshSpace();
    }

    private async void Button_ChooseStagingDrive_Click(object sender, RoutedEventArgs e)
    {
        Button_ChooseStagingDrive.IsEnabled = false;
        try
        {
            string? target = await SpaceCheckDialog.PickAndMoveStagingAsync(_biz, _state);
            if (target is null)
            {
                return;
            }
            _fullRequired = Math.Max(0, GameUpdateService.ComputeGameDiskRequiredForPlan(
                _biz, _state.TargetVersion, _state.PlanInfo, _state.RequiredDiskSpace));
            if (_litePlan is not null)
            {
                long liteExtra = GameUpdateService.ComputeGameDiskRequiredForPlan(
                    _biz, _state.TargetVersion, _litePlan, _litePlan.RequiredDiskSpace);
                _litePlan = _litePlan with { RequiredDiskSpace = Math.Max(0, liteExtra) };
            }
            ErrorMessage = null;
            OnPropertyChanged(nameof(RequiredSizeText));
            RefreshScope();
            RefreshSpace();
        }
        catch (Exception ex)
        {
            ErrorMessage = $"{Lang.Instance.Common_Error}：{ex.Message}";
        }
        finally
        {
            Button_ChooseStagingDrive.IsEnabled = true;
        }
    }

    private void RefreshScope()
    {
        OnPropertyChanged(nameof(DownloadSizeText));
        OnPropertyChanged(nameof(RequiredSizeText));
        OnPropertyChanged(nameof(FinalSizeText));

        bool full = _scope == "full";
        var accent = ResourceBrush("AccentTextFillColorPrimaryBrush", Microsoft.UI.Colors.Teal);
        var idle = ResourceBrush("ControlStrokeColorDefaultBrush", Microsoft.UI.Colors.Gray);
        CardFull.BorderBrush = full ? accent : idle;
        CardLite.BorderBrush = full ? idle : accent;
        CardFull.BorderThickness = full ? new Thickness(2) : new Thickness(1);
        CardLite.BorderThickness = full ? new Thickness(1) : new Thickness(2);
    }

    private void RefreshSpace()
    {
        string? error = null;
        string available = "--";
        Brush brush = ResourceBrush("TextFillColorPrimaryBrush", Microsoft.UI.Colors.White);
        if (_gameDir is not null)
        {
            try
            {
                var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(_gameDir))!);
                if (drive.IsReady)
                {
                    available = GameUpdateSession.FormatSize(drive.AvailableFreeSpace);
                    long budget = Math.Max(0, CurrentRequired - _stagedBytes)
                        + SpaceCheckDialog.SafetyReserveBytes;
                    if (drive.AvailableFreeSpace < budget)
                    {
                        error = Lang.Instance.InstallGameDialog_InsufficientSpace;
                        brush = ResourceBrush("SystemFillColorCautionBrush", Microsoft.UI.Colors.Orange);
                    }
                }
            }
            catch (Exception)
            {

            }
        }
        AvailableSpaceText = available;
        AvailableBrush = brush;
        ErrorMessage = error;
        OnPropertyChanged(nameof(CanStart));
    }
}
