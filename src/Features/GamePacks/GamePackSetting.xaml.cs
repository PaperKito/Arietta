using Arietta.Core;
using Arietta.Frameworks;
using Arietta.Helpers;
using Arietta.Localization;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace Arietta.Features.GamePacks;

public sealed partial class GamePackSetting : PageBase
{

    public ObservableCollection<PackRow> Rows { get; } = new();

    public string IndexUrlText => PackUpdateService.IndexUrl;


    public Visibility EmptyVisibility => Rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    private static readonly HashSet<string> _searched = new();

    private Dictionary<string, PackUpdateService.PackIndexEntry> _catalog = new();

    private static string PackGroupKey(GamePack pack)
        => string.IsNullOrEmpty(pack.GroupId) ? pack.Id : pack.GroupId;


    public GamePackSetting()
    {
        InitializeComponent();
    }


    protected override void OnLoaded()
    {
        _ = ReloadAsync();

        _ = CheckUpdatesAsync(silent: true);
    }


    private async Task ReloadAsync()
    {
        GamePackService.Reload();

        Dictionary<string, List<GamePack>> installed = GamePackService.Packs
            .Where(p => p.IsValid)
            .GroupBy(PackGroupKey)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var rows = new List<PackRow>();
        foreach (KeyValuePair<string, List<GamePack>> group in installed)
        {
            PackUpdateService.PackIndexEntry? entry = _catalog.GetValueOrDefault(group.Key);
            PackUpdateService.PackUpdate? update = entry is not null
                && PackUpdateService.IsNewer(entry.EffectiveVersion, GamePackService.EffectiveVersion(group.Value[0]))
                ? new PackUpdateService.PackUpdate(group.Value[0], entry)
                : null;
            var row = PackRow.FromPacks(group.Value, update, entry);
            await LoadIconAsync(row);
            rows.Add(row);
        }

        foreach (PackUpdateService.PackIndexEntry entry in _catalog.Values.Where(e => !installed.ContainsKey(e.Id)))
        {
            var row = PackRow.FromEntry(entry);
            await LoadIconAsync(row);
            rows.Add(row);
        }
        Rows.Clear();
        foreach (PackRow row in rows)
        {
            Rows.Add(row);
        }
        OnPropertyChanged(nameof(EmptyVisibility));

        List<GamePack> missing = GamePackService.Packs
            .Where(p => p.IsValid && p.ExePath is null && p.MarkerDirs.Length > 0 && !_searched.Contains(p.Id))
            .ToList();
        if (missing.Count > 0)
        {
            _ = AutoFindAsync(missing);
        }
    }


    private async Task AutoFindAsync(List<GamePack> packs)
    {
        foreach (GamePack pack in packs)
        {
            _searched.Add(pack.Id);
            GamePack found = pack;
            string? exe = await Task.Run(() => GamePackService.SearchExe(found, null));
            if (!string.IsNullOrEmpty(exe))
            {
                GamePackService.SetExePath(pack, exe);
                AppConfig.GetLogger("GamePack").LogInformation("Auto found exe for {Id}: {Exe}", pack.Id, exe);
            }
        }
        await ReloadAsync();
    }


    private static async Task LoadIconAsync(PackRow row)
    {

        if (row.Pack is { IsValid: true } pack
            && !string.IsNullOrEmpty(pack.Icon)
            && File.Exists(pack.IconPath)
            && await TrySetIconAsync(row, pack.IconPath))
        {
            return;
        }

        if (row.Entry is not null
            && await PackIconService.GetIconPathAsync(row.Entry) is { } cached
            && await TrySetIconAsync(row, cached))
        {
            return;
        }
    }

    private static async Task<bool> TrySetIconAsync(PackRow row, string path)
    {
        try
        {
            var bitmap = new BitmapImage();
            using var stream = File.OpenRead(path);
            await bitmap.SetSourceAsync(stream.AsRandomAccessStream());
            row.Icon = bitmap;
            row.IconVisibility = Visibility.Collapsed;
            return true;
        }
        catch (Exception ex)
        {
            AppConfig.GetLogger("GamePack").LogWarning(ex, "Cannot load pack icon {Path}", path);
            return false;
        }
    }

    private async Task InstallEntryAsync(PackUpdateService.PackIndexEntry entry, string? displayName = null)
    {
        GamePack? pack = GamePackService.Packs.FirstOrDefault(
            p => p.IsValid && string.Equals(PackGroupKey(p), entry.Id, StringComparison.Ordinal));
        if (pack is not null && !PackUpdateService.IsNewer(entry.EffectiveVersion, GamePackService.EffectiveVersion(pack)))
        {
            InAppToast.MainWindow?.InformationSingle(Lang.Instance.GamePackPage_UpToDate);
            return;
        }

        string packName = displayName ?? pack?.DisplayName ?? entry.DisplayName;
        var update = new PackUpdateService.PackUpdate(pack, entry);
        try
        {
            await PackUpdateService.UpdateAsync(update, progress: null);

            if (!GamePackService.Packs.Any(p => p.IsValid
                && string.Equals(PackGroupKey(p), entry.Id, StringComparison.Ordinal)))
            {
                throw new InvalidDataException("包已下载，但宿主无法识别其内容（验签或清单无效）。");
            }
            InAppToast.MainWindow?.SuccessSingle(
                packName,
                pack is null
                    ? $"v{entry.EffectiveVersion}"
                    : $"v{GamePackService.EffectiveVersion(pack) ?? "1"} → v{entry.EffectiveVersion}");
            await ReloadAsync();
        }
        catch (OperationCanceledException)
        {

        }
        catch (Exception ex)
        {
            AppConfig.GetLogger("GamePack").LogWarning(ex, "Pack install failed: {Id}", entry.Id);
            InAppToast.MainWindow?.ErrorSingle(Lang.Instance.GamePackPage_UpdateFailed, ex.Message);
        }
    }


    private void Enabled_Toggled(object sender, RoutedEventArgs e)
    {

        GamePack? pack = (sender as FrameworkElement)?.DataContext is PackRow row
            ? row.Pack
            : (sender as FrameworkElement)?.Tag as GamePack;
        if (pack is null)
        {
            return;
        }
        bool on = (sender as ToggleSwitch)?.IsOn ?? true;
        if (GamePackService.IsEnabled(pack) == on)
        {
            return;
        }
        GamePackService.SetEnabled(pack, on);
        AppConfig.GetLogger("GamePack").LogInformation("Pack {Id} enabled={On}", pack.Id, on);
    }


    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        int actions = await CheckUpdatesAsync(silent: false);
        if (actions == 0)
        {
            InAppToast.MainWindow?.InformationSingle(Lang.Instance.GamePackPage_UpToDate);
        }

    }

    private async Task<int> CheckUpdatesAsync(bool silent)
    {
        try
        {

            if (!silent)
            {
                PackUpdateCheckService.InvalidateCatalog();
            }
            IReadOnlyList<PackUpdateService.PackIndexEntry> catalog = await PackUpdateCheckService.GetCatalogAsync();
            _catalog = catalog.ToDictionary(e => e.Id, e => e, StringComparer.Ordinal);
            await ReloadAsync();
            Dictionary<string, GamePack> installed = GamePackService.Packs
                .Where(p => p.IsValid)
                .GroupBy(PackGroupKey)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            return _catalog.Values.Count(e =>
                !installed.TryGetValue(e.Id, out GamePack? pack)
                || PackUpdateService.IsNewer(e.EffectiveVersion, GamePackService.EffectiveVersion(pack)));
        }
        catch (Exception ex)
        {
            AppConfig.GetLogger("GamePack").LogWarning(ex, "Pack update check failed");
            if (!silent)
            {
                InAppToast.MainWindow?.ErrorSingle(ex, Lang.Instance.GamePackPage_CheckUpdates);
            }
            return 0;
        }
    }


    private async void Update_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not PackRow row || row.Entry is null)
        {
            return;
        }
        GamePack? pack = row.Pack;
        if (pack is not null && !PackUpdateService.IsNewer(row.Entry.EffectiveVersion, GamePackService.EffectiveVersion(pack)))
        {
            return;
        }
        if (pack is not null)
        {

            var window = new PackUpdateWindow(new PackUpdateService.PackUpdate(pack, row.Entry), row.Name);
            window.Closed += (_, _) =>
            {

                DispatcherQueue.TryEnqueue(() => _ = ReloadAsync());
            };
            window.Activate();
        }
        else
        {

            await InstallEntryAsync(row.Entry, row.Name);
        }
    }

    private void Import_Click(object sender, RoutedEventArgs e) => ShowImportPanel(true);

    private void ImportPanel_Tapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e) => ShowImportPanel(false);

    private void ImportCard_Tapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e) => e.Handled = true;

    private void ShowImportPanel(bool show)
    {
        ImportPanel.IsPaneOpen = show;
        if (show)
        {
            ImportDropZone.Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"];
        }
    }


    private async void PickImportFile_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker,
            WinRT.Interop.WindowNative.GetWindowHandle(ViewHost.MainWindow.Current));
        picker.FileTypeFilter.Add(".zip");
        StorageFile? file = await picker.PickSingleFileAsync();
        if (file is not null && await ImportZipAsync(file.Path))
        {
            ShowImportPanel(false);
        }
    }


    private void ImportDropZone_DragOver(object sender, DragEventArgs e)
    {
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = Lang.Instance.GamePackPage_Import;
        e.DragUIOverride.IsContentVisible = true;

        ImportDropZone.Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["AccentFillColorDefaultBrush"];
        e.Handled = true;
    }


    private void ImportDropZone_DragLeave(object sender, DragEventArgs e)
    {
        ImportDropZone.Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"];
    }


    private async void ImportDropZone_Drop(object sender, DragEventArgs e)
    {
        ImportDropZone.Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"];
        if (!e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            return;
        }
        IReadOnlyList<IStorageItem>? items = await e.DataView.GetStorageItemsAsync();
        StorageFile? zip = items?.OfType<StorageFile>()
            .FirstOrDefault(f => f.FileType.Equals(".zip", StringComparison.OrdinalIgnoreCase));
        if (zip is not null && await ImportZipAsync(zip.Path))
        {
            ShowImportPanel(false);
        }
    }

    private async Task<bool> ImportZipAsync(string zipPath)
    {
        try
        {
            string id = await PackUpdateService.InstallZipAsync(zipPath);
            InAppToast.MainWindow?.SuccessSingle(Lang.Instance.GamePackPage_Imported, id);
            await ReloadAsync();
            return true;
        }
        catch (Exception ex)
        {
            AppConfig.GetLogger("GamePack").LogWarning(ex, "Pack import failed: {Zip}", zipPath);
            InAppToast.MainWindow?.ErrorSingle(ex, Lang.Instance.GamePackPage_ImportFailed);
            return false;
        }
    }


    private void Page_DragOver(object sender, DragEventArgs e)
    {
        e.AcceptedOperation = DataPackageOperation.Copy;

        e.DragUIOverride.Caption = Lang.Instance.GamePackPage_Import;
        e.DragUIOverride.IsContentVisible = true;
        e.Handled = true;
    }


    private async void Page_Drop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            return;
        }
        IReadOnlyList<IStorageItem>? items = await e.DataView.GetStorageItemsAsync();
        StorageFile? zip = items?.OfType<StorageFile>()
            .FirstOrDefault(f => f.FileType.Equals(".zip", StringComparison.OrdinalIgnoreCase));
        if (zip is not null)
        {
            await ImportZipAsync(zip.Path);
        }
    }


}

public sealed class PackRow
{

    private PackRow(string name, string version, string? author)
    {
        Name = name;
        Initial = name.Length > 0 ? name[..1] : "?";
        Version = version;
        Author = author ?? "-";
    }

    public static PackRow FromPacks(IReadOnlyList<GamePack> packs, PackUpdateService.PackUpdate? update,
        PackUpdateService.PackIndexEntry? entry)
    {
        GamePack pack = packs[0];

        string name = packs.Count == 1
            ? (pack.ServerId.Length > 0 ? $"{pack.DisplayName} · {pack.ServerShortName}" : pack.DisplayName)
            : pack.DisplayName;
        var row = new PackRow(name, $"v{GamePackService.EffectiveVersion(pack) ?? "1"}", pack.Author)
        {
            Pack = pack,
            Entry = entry,
            Verification = VerificationLine(pack),
            DetailUri = ProjectUri(entry?.Repo),
            IssueUri = ProjectUri(entry?.Repo, issues: true),
            IsEnabled = GamePackService.IsEnabled(pack),
        };
        if (update is not null)
        {

            row.UpdateButtonText = Lang.Instance.GamePackPage_UpdateButton;
        }
        return row;
    }

    public static PackRow FromEntry(PackUpdateService.PackIndexEntry entry)
    {
        var row = new PackRow(entry.DisplayName, $"v{entry.EffectiveVersion ?? "1"}", entry.Author)
        {
            Entry = entry,
            DetailUri = ProjectUri(entry.Repo),
            IssueUri = ProjectUri(entry.Repo, issues: true),
            UpdateButtonText = Lang.Instance.GamePackPage_DownloadButton,
        };
        return row;
    }

    private static Uri? ProjectUri(string? repo, bool issues = false)
    {
        if (string.IsNullOrWhiteSpace(repo) || !Uri.TryCreate(repo.Trim(), UriKind.Absolute, out Uri? uri))
        {
            return null;
        }
        if (!issues)
        {
            return uri;
        }
        string url = uri.AbsoluteUri.TrimEnd('/') + "/issues";
        return Uri.TryCreate(url, UriKind.Absolute, out Uri? issueUri) ? issueUri : null;
    }


    private static string VerificationLine(GamePack pack)
        => !pack.IsValid
            ? ""
            : pack.AuthorVerified
                ? Lang.Instance.GamePackPage_AuthorVerified
                : Lang.Instance.GamePackPage_AuthorUnsigned;


    public GamePack? Pack { get; private init; }
    public PackUpdateService.PackIndexEntry? Entry { get; private set; }
    public string Name { get; }

    public Uri? DetailUri { get; private init; }
    public Uri? IssueUri { get; private init; }
    public Visibility DetailVisibility => DetailUri is not null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility IssueVisibility => IssueUri is not null ? Visibility.Visible : Visibility.Collapsed;
    public string Initial { get; }
    public string Version { get; }

    public string Author { get; }
    public string Verification { get; private init; } = "";
    public Visibility AuthorVisibility => Author.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility VerificationVisibility => Verification.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    public bool IsEnabled { get; private init; }
    public BitmapImage? Icon { get; set; }
    public Visibility IconVisibility { get; set; } = Visibility.Visible;

    public string UpdateButtonText { get; private set; } = "";
    public Visibility UpdateVisibility => UpdateButtonText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ToggleVisibility => Pack is null ? Visibility.Collapsed : Visibility.Visible;

}
