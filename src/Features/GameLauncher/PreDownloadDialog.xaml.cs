using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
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

        _gameDir = gameDir ?? GameUpdateService.GetGameDir(biz);
        _totalBytes = state.TotalBytes;
        _requiredBytes = state.RequiredDiskSpace;
        _stagedBytes = state.PredownloadedBytes;
        TitleText = string.Format(Lang.Instance.GameUpdate_PredownloadTitle, state.TargetVersion);

        TierNameText = state.TierName is null || string.Equals(state.TierName, "default", StringComparison.OrdinalIgnoreCase)
            ? ""
            : GameUpdateService.TierDisplayName(state.TierName);

        SizeLabel = _requiredBytes > 0 ? Lang.Instance.GameUpdate_SpaceRequired : Lang.Instance.GameUpdate_PackageSize;
        PackageSizeText = GameUpdateSession.FormatSize(_requiredBytes > 0 ? _requiredBytes : _totalBytes);
        PredownloadedSizeText = GameUpdateSession.FormatSize(_stagedBytes);
        StartButtonText = state.HasStagedProgress
            ? Lang.Instance.GameUpdate_ContinuePredownload
            : Lang.Instance.GameUpdate_PredownloadButton;
        InitializeComponent();
        RefreshSpace();
    }

    private readonly string? _gameDir;
    private readonly long _totalBytes;
    private readonly long _requiredBytes;
    private readonly long _stagedBytes;

    public bool Confirmed { get; private set; }

    public string TitleText { get; }
    public string SizeLabel { get; }
    public string PackageSizeText { get; }
    public string PredownloadedSizeText { get; }
    public string StartButtonText { get; }
    public string TierNameText { get; }
    public Visibility TierVisible => TierNameText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility StagedVisible => _stagedBytes > 0 ? Visibility.Visible : Visibility.Collapsed;
    public string AvailableSpaceText { get; private set => SetProperty(ref field, value); } = "--";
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

    private void RefreshSpace()
    {
        string? error = null;
        string available = "--";
        if (_gameDir is not null)
        {
            try
            {
                var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(_gameDir))!);
                if (drive.IsReady)
                {
                    available = GameUpdateSession.FormatSize(drive.AvailableFreeSpace);
                    long budget = Math.Max(0, (_requiredBytes > 0 ? _requiredBytes : _totalBytes) - _stagedBytes
                        + SpaceCheckDialog.SafetyReserveBytes);
                    if (drive.AvailableFreeSpace < budget)
                    {
                        error = Lang.Instance.InstallGameDialog_InsufficientSpace;
                    }
                }
            }
            catch (Exception)
            {

            }
        }
        AvailableSpaceText = available;
        ErrorMessage = error;
        OnPropertyChanged(nameof(CanStart));
    }
}
