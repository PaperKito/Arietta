using Arietta.Core;
using Arietta.Features.GameLauncher.GameUpdate;
using Arietta.Localization;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using WinRT.Interop;

namespace Arietta.Features.GameLauncher;

public sealed class SpaceCheckConfig
{
    public double AvailableGB { get; set; } = 59.49;

    public double DownloadGB { get; set; } = 62.523;

    public double UnzipGB { get; set; } = 8.344;

    public bool ForceShow { get; set; } = true;

    public double RequiredGB => DownloadGB + UnzipGB;

    public bool Enough => AvailableGB >= RequiredGB;
}

public sealed partial class SpaceCheckDialog : ContentDialog
{

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private readonly bool _realMode;
    private readonly long _downloadBytes;

    private readonly long _checkBytes;
    private readonly long _requiredBytes;
    private long _currentRequiredBytes;
    private long _currentCheckBytes;
    private readonly string _gameDir = "";
    private readonly GameBiz? _biz;
    private readonly GameUpdateService.GameUpdateState? _state;

    public bool SpaceSatisfied { get; private set; }

    public SpaceCheckDialog()
    {
        InitializeComponent();
        Render(LoadConfig());
    }

    public SpaceCheckDialog(long downloadBytes, long requiredBytes, string gameDir, long checkBytes = 0,
        GameBiz? biz = null, GameUpdateService.GameUpdateState? state = null)
    {
        _realMode = true;
        _downloadBytes = downloadBytes;
        _requiredBytes = requiredBytes;
        _checkBytes = checkBytes > 0 ? checkBytes : requiredBytes;
        _currentRequiredBytes = _requiredBytes;
        _currentCheckBytes = _checkBytes;
        _gameDir = gameDir;
        _biz = biz;
        _state = state;
        InitializeComponent();
        RenderBytes(downloadBytes, requiredBytes, ReadAvailableBytes());

        if (_realMode && _biz is not null && _state?.PlanInfo is not null)
        {
            Button_MoveStaging.Visibility = Visibility.Visible;
        }
    }

    internal const long SafetyReserveBytes = 1L * 1024 * 1024 * 1024;

    public static Task<bool> EnsureSpaceAsync(GameBiz biz, GameUpdateService.GameUpdateState state, XamlRoot xamlRoot)
        => EnsureSpaceAsync(GameUpdateService.GetGameDir(biz), state, xamlRoot, biz);

    public static async Task<bool> EnsureSpaceAsync(string? gameDir, GameUpdateService.GameUpdateState state, XamlRoot xamlRoot, GameBiz? biz = null)
    {
        if (gameDir is null)
        {
            return true;
        }

        long download = state.TotalBytes;
        long peak = state.RequiredDiskSpace > 0 ? state.RequiredDiskSpace : download;

        long staged = biz is not null && GameUpdateService.GetStagingRoot(biz.Value) is not null
            ? 0
            : Math.Min(peak, StagedBytesOnDisk(gameDir));
        long displayDownload = Math.Max(0, download - staged);
        long displayRequired = Math.Max(0, peak - staged);

        long check = displayRequired + SafetyReserveBytes;
        long? available = ReadAvailableBytes(gameDir);
        if (available is null || available >= check)
        {

            return true;
        }
        var dialog = new SpaceCheckDialog(displayDownload, displayRequired, gameDir, check, biz, state)
        {
            XamlRoot = xamlRoot,
        };
        await dialog.ShowAsync();
        return dialog.SpaceSatisfied;
    }

    private static long StagedBytesOnDisk(string gameDir)
    {
        try
        {
            string root = Path.Combine(gameDir, "predownload");
            if (!Directory.Exists(root))
            {
                return 0;
            }
            long total = 0;
            foreach (FileInfo file in new DirectoryInfo(root).EnumerateFiles("*", SearchOption.AllDirectories))
            {
                total += file.Length;
            }
            return total;
        }
        catch (Exception)
        {

            return 0;
        }
    }

    public static bool HasSimConfig()
    {
        string baseDir = AppContext.BaseDirectory;
        return File.Exists(Path.Combine(baseDir, "space-sim.json"))
            || File.Exists(Path.GetFullPath(Path.Combine(baseDir, "..", "sim.json")));
    }

    public static SpaceCheckConfig LoadConfig()
    {
        string baseDir = AppContext.BaseDirectory;
        string[] candidates =
        [
            Path.Combine(baseDir, "space-sim.json"),
            Path.GetFullPath(Path.Combine(baseDir, "..", "sim.json")),
        ];
        foreach (string path in candidates)
        {
            try
            {
                if (!File.Exists(path))
                {
                    continue;
                }
                var cfg = JsonSerializer.Deserialize<SpaceCheckConfig>(File.ReadAllText(path), JsonOptions);
                if (cfg is not null)
                {
                    return cfg;
                }
            }
            catch (Exception ex)
            {
                AppConfig.GetLogger<SpaceCheckDialog>().LogWarning(ex, "Failed to read space check config {Path}", path);
            }
        }
        return new SpaceCheckConfig();
    }


    private static long Bytes(double gb) => (long)(gb * 1024L * 1024L * 1024L);


    private static long? ReadAvailableBytes(string gameDir)
    {
        try
        {
            string? root = Path.GetPathRoot(Path.GetFullPath(gameDir));
            if (root is null)
            {
                return null;
            }
            var drive = new DriveInfo(root);
            return drive.IsReady ? drive.AvailableFreeSpace : null;
        }
        catch (Exception)
        {
            return null;
        }
    }


    private long? ReadAvailableBytes() => ReadAvailableBytes(_gameDir);


    private void Render(SpaceCheckConfig cfg)
        => RenderBytes(Bytes(cfg.DownloadGB), Bytes(cfg.RequiredGB), Bytes(cfg.AvailableGB));


    private void RenderBytes(long download, long required, long? available)
    {
        Text_Download.Text = GameUpdateSession.FormatSize(download);

        Grid_ActualRequired.Visibility = required > download ? Visibility.Visible : Visibility.Collapsed;
        Text_Required.Text = GameUpdateSession.FormatSize(required);
        Text_Available.Text = available is long a ? GameUpdateSession.FormatSize(a) : "--";

        long threshold = _realMode && _checkBytes > 0 ? _checkBytes : required;
        long shortBytes = Math.Max(0, threshold - (available ?? 0));
        Text_Error.Text = available >= threshold
            ? Lang.Instance.SpaceCheck_Enough
            : string.Format(Lang.Instance.SpaceCheck_Short, GameUpdateSession.FormatSize(shortBytes));
    }

    public static async Task<string?> PickAndMoveStagingAsync(
        GameBiz biz, GameUpdateService.GameUpdateState state)
    {
        if (state.TargetVersion is null || state.PlanInfo is null)
        {
            return null;
        }
        var window = (App.Current as App)?.MainWindow;
        if (window is null)
        {
            return null;
        }
        var picker = new Windows.Storage.Pickers.FolderPicker();
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(window));
        picker.FileTypeFilter.Add("*");
        var folder = await picker.PickSingleFolderAsync();
        if (folder is null)
        {
            return null;
        }
        var plan = (state.SelectedScope == "lite" ? state.LitePlanInfo : null) ?? state.PlanInfo;
        if (plan is null)
        {
            return null;
        }

        long need = GameUpdateService.EstimateStagingDriveBytes(plan);
        var targetDrive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder.Path))!);
        if (!targetDrive.IsReady || targetDrive.AvailableFreeSpace < need)
        {
            throw new InvalidOperationException(string.Format(
                Lang.Instance.SpaceCheck_StagingDriveShort, GameUpdateSession.FormatSize(need)));
        }
        await GameUpdateService.MoveStagingAsync(biz, state.TargetVersion, plan, folder.Path);
        return folder.Path;
    }

    private async void Button_MoveStaging_Click(object sender, RoutedEventArgs e)
    {
        if (_biz is null || _state is null)
        {
            return;
        }
        try
        {
            Text_Error.Text = Lang.Instance.SpaceCheck_MovingStaging;
            Button_MoveStaging.IsEnabled = false;
            string? target = await PickAndMoveStagingAsync(_biz.Value, _state);
            if (target is null)
            {
                RenderBytes(_downloadBytes, _currentRequiredBytes, ReadAvailableBytes());
                return;
            }

            long newRequired = Math.Max(0, GameUpdateService.ComputeGameDiskRequired(_biz.Value, _state));
            _currentRequiredBytes = newRequired;
            _currentCheckBytes = newRequired + SafetyReserveBytes;
            long? available = ReadAvailableBytes();
            if (available >= _currentCheckBytes)
            {
                SpaceSatisfied = true;
                Hide();
                return;
            }
            RenderBytes(_downloadBytes, newRequired, available);
        }
        catch (Exception ex)
        {
            Text_Error.Text = $"{Lang.Instance.Common_Error}：{ex.Message}";
        }
        finally
        {
            Button_MoveStaging.IsEnabled = true;
        }
    }

    private void Retry_Click(object sender, RoutedEventArgs e)
    {
        if (_realMode)
        {
            long? available = ReadAvailableBytes();
            if (available >= _currentCheckBytes)
            {
                SpaceSatisfied = true;
                Hide();
                return;
            }
            RenderBytes(_downloadBytes, _currentRequiredBytes, available);
            return;
        }
        var cfg = LoadConfig();
        if (cfg.Enough)
        {
            Hide();
            return;
        }
        Render(cfg);
    }


    private void Close_Click(object sender, RoutedEventArgs e) => Hide();

}
