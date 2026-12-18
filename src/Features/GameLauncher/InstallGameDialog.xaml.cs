using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.WinUI.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Arietta.Core;
using Arietta.Features.GameLauncher.GameUpdate;
using Arietta.Helpers;
using Arietta.Localization;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage.Pickers;

namespace Arietta.Features.GameLauncher;

[ObservableObject]
public sealed partial class InstallGameDialog : ContentDialog
{

    public delegate Task<GameUpdate.GameUpdateService.DownloadPlan?> TierPlanFactory(string tierName);

    public delegate long MissingBytesFactory(string installDir, string tierName);

    public InstallGameDialog(GameBiz biz, GameUpdate.GameUpdateService.DownloadPlan? plan, long totalBytes,
        List<GameUpdate.GameUpdateService.GameTierOption>? tiers, TierPlanFactory? tierPlanFactory, string? initialPath,
        bool addTierMode = false, string? preferredTier = null, MissingBytesFactory? missingBytesFactory = null)
    {
        _biz = biz;
        _plan = plan;
        _addTierMode = addTierMode;
        _missingBytesFactory = missingBytesFactory;
        TotalBytes = totalBytes;

        TitleText = addTierMode
            ? Lang.Instance.LauncherPage_InstallGame
            : Lang.Instance.InstallGameDialog_SelectInstallationPath;
        InstallationPath = initialPath ?? "";

        HardLinkVisibility = !addTierMode ? Visibility.Visible : Visibility.Collapsed;
        _tierPlanFactory = tierPlanFactory;
        TierVisibility = tiers is { Count: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        InitializeComponent();
        _ready = true;
        if (tiers is { Count: > 0 })
        {

            foreach (var tier in tiers)
            {
                _tierSizes[tier.Name] = tier.SizeBytes;
                Segmented_Tier.Items.Add(new SegmentedItem { Content = GameUpdateService.TierDisplayName(tier.Name), Tag = tier.Name });
            }
            SelectedTier = preferredTier is not null
                && tiers.Any(t => t.Name.Equals(preferredTier, StringComparison.OrdinalIgnoreCase))
                ? preferredTier
                : tiers.FirstOrDefault(t => t.Name.Equals("HD", StringComparison.OrdinalIgnoreCase))?.Name ?? tiers[0].Name;
            Segmented_Tier.SelectedIndex = tiers.FindIndex(t => t.Name.Equals(SelectedTier, StringComparison.OrdinalIgnoreCase));
            Segmented_Tier.SelectionChanged += Segmented_Tier_SelectionChanged;
            _ = ApplyTierAsync();
        }
        RefreshSpace();
    }

    private readonly GameBiz _biz;
    private readonly bool _addTierMode;
    private readonly MissingBytesFactory? _missingBytesFactory;

    private bool _ready;

    private GameUpdate.GameUpdateService.DownloadPlan? _plan;
    private readonly TierPlanFactory? _tierPlanFactory;

    private readonly Dictionary<string, long> _tierSizes = new();

    private int _tierGen;

    private long _linkedBytes;

    private bool _estimateDone;

    private CancellationTokenSource? _estimateCts;

    public bool Confirmed { get; private set; }

    public string? SelectedTier { get; private set; }

    public Visibility TierVisibility { get; private set; }

    public string TitleText { get; }

    public long TotalBytes { get; private set; }

    public string RequiredBytesText { get; private set => SetProperty(ref field, value); } = "";

    public string HardLinkAfterBytesText { get; private set => SetProperty(ref field, value); } = "--";

    public string? HardLinkEstimateText { get; private set => SetProperty(ref field, value); }

    public string InstallationPath
    {
        get => field;
        set
        {
            SetProperty(ref field, value);
            RefreshSpace();

            if (_missingBytesFactory is not null && _ready)
            {
                _ = ApplyTierAsync();
            }
            else
            {
                _ = RecomputeEstimateAsync();
            }
        }
    }

    public string AvailableSpaceText { get; private set => SetProperty(ref field, value); } = "--";

    public bool CanStart => ErrorMessage is null;

    public string? ErrorMessage { get; private set => SetProperty(ref field, value); }

    public Visibility HardLinkVisibility { get; private set; }

    [RelayCommand]
    private async Task ChangeInstallationPathAsync()
    {
        var picker = new Windows.Storage.Pickers.FolderPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker,
            WinRT.Interop.WindowNative.GetWindowHandle(ViewHost.MainWindow.Current));
        picker.SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.ComputerFolder;
        var folder = await picker.PickSingleFolderAsync();
        if (folder is not null)
        {
            InstallationPath = folder.Path;
        }
    }

    [RelayCommand]
    private void StartInstallation()
    {
        Confirmed = true;
        Hide();
    }

    [RelayCommand]
    private void Close()
    {
        Hide();
    }

    private void RefreshSpace()
    {
        string? error = null;
        string available = "--";
        if (!string.IsNullOrWhiteSpace(InstallationPath))
        {
            try
            {
                var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(InstallationPath))!);
                if (drive.IsReady)
                {
                    available = GameUpdateSession.FormatSize(drive.AvailableFreeSpace);
                    long required = TotalBytes - _linkedBytes;
                    if (drive.AvailableFreeSpace < required)
                    {
                        error = Lang.Instance.InstallGameDialog_InsufficientSpace;
                    }
                }
            }
            catch (Exception)
            {

            }
        }
        else
        {
            error = Lang.Instance.InstallGameDialog_SelectInstallationPath;
        }
        AvailableSpaceText = available;
        RequiredBytesText = GameUpdateSession.FormatSize(TotalBytes);

        HardLinkAfterBytesText = _estimateDone
            ? GameUpdateSession.FormatSize(TotalBytes - _linkedBytes)
            : "---------";

        string spaceDesc = _plan?.HasZipPackages == true
            ? Lang.Instance.InstallGameDialog_SpaceDesc
            : Lang.Instance.InstallGameDialog_SpaceDescDirect;
        HardLinkEstimateText = _linkedBytes > 0
            ? spaceDesc + "\n" + string.Format(Lang.Instance.InstallGameDialog_HardLinkEstimateDesc,
                GameUpdateSession.FormatSize(TotalBytes - _linkedBytes))
            : spaceDesc;
        ErrorMessage = error;

        OnPropertyChanged(nameof(CanStart));
    }

    private async Task RecomputeEstimateAsync()
    {
        _estimateCts?.Cancel();
        var cts = _estimateCts = new CancellationTokenSource();
        _linkedBytes = 0;
        _estimateDone = false;
        RefreshSpace();

        if (_addTierMode || _plan is not { } plan)
        {
            return;
        }
        string path = InstallationPath;
        if (!string.IsNullOrWhiteSpace(path))
        {
            var progress = new Progress<long>(v =>
            {
                if (!cts.IsCancellationRequested)
                {
                    _linkedBytes = v;
                    RefreshSpace();
                }
            });
            try
            {
                await Task.Run(() => GameUpdateService.EstimateHardLinkBytes(_biz, plan, path, progress, cts.Token), cts.Token);
                _estimateDone = true;
                RefreshSpace();
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task ApplyTierAsync()
    {
        if (Segmented_Tier.SelectedItem is not SegmentedItem { Tag: string name })
        {
            return;
        }
        SelectedTier = name;
        int gen = ++_tierGen;

        if (_missingBytesFactory is not null)
        {
            TotalBytes = _missingBytesFactory(InstallationPath, name);
            RefreshSpace();
            return;
        }
        if (_tierSizes.TryGetValue(name, out var size) && size > 0)
        {
            TotalBytes = size;
            RefreshSpace();
        }
        if (_tierPlanFactory is null)
        {
            return;
        }
        var plan = await _tierPlanFactory(name);
        if (gen != _tierGen || plan is null)
        {
            return;
        }
        _plan = plan;
        TotalBytes = plan.TotalBytes;
        RefreshSpace();
        await RecomputeEstimateAsync();
    }

    private async void Segmented_Tier_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        await ApplyTierAsync();
    }
}
