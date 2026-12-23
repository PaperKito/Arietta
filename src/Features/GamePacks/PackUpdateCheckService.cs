using Arietta.Core;
using Arietta.Helpers;
using Arietta.Localization;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Arietta.Features.GamePacks;

public static class PackUpdateCheckService
{
    private static readonly ILogger _logger = AppConfig.GetLogger("GamePack");

    private static IReadOnlyList<PackUpdateService.PackIndexEntry>? _catalog;

    private static readonly HashSet<string> _toasted = new(StringComparer.Ordinal);

    public static async Task<IReadOnlyList<PackUpdateService.PackIndexEntry>> GetCatalogAsync(
        CancellationToken ct = default)
    {
        if (_catalog is { } cached)
        {
            return cached;
        }
        List<PackUpdateService.PackIndexEntry>? entries = await PackUpdateService.FetchIndexAsync(ct);
        List<PackUpdateService.PackIndexEntry> list = entries is null
            ? []
            : entries.Where(e => !string.IsNullOrEmpty(e.Id)).ToList();

        await PackUpdateService.ResolveReleasesAsync(list, ct);
        _catalog = list;
        return list;
    }

    public static void InvalidateCatalog() => _catalog = null;

    public static bool HasUpdate(PackUpdateService.PackIndexEntry entry, GamePack pack)
        => PackUpdateService.IsNewer(entry.EffectiveVersion, GamePackService.EffectiveVersion(pack));

    public static async Task RunStartupCheckAsync()
    {
        try
        {
            IReadOnlyList<PackUpdateService.PackIndexEntry> catalog = await GetCatalogAsync();
            if (catalog.Count == 0)
            {
                return;
            }
            Dictionary<string, GamePack> installed = GamePackService.Packs
                .Where(p => p.IsValid)
                .GroupBy(p => string.IsNullOrEmpty(p.GroupId) ? p.Id : p.GroupId)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            List<(string Name, string Version, PackUpdateService.PackIndexEntry Entry)> updates = [];
            foreach (PackUpdateService.PackIndexEntry entry in catalog)
            {
                if (_toasted.Contains(entry.Id)
                    || !installed.TryGetValue(entry.Id, out GamePack? pack)
                    || !HasUpdate(entry, pack))
                {
                    continue;
                }
                updates.Add((pack.DisplayName, entry.EffectiveVersion ?? "?", entry));
            }
            if (updates.Count == 0)
            {
                return;
            }

            if (ViewHost.MainWindow.Current is null
                || (App.Current as App)?.SelfUpdatePending == true)
            {
                _logger.LogInformation(
                    "GamePack: {Count} pack update(s) found but self-update is pending, skip toast", updates.Count);
                return;
            }
            foreach ((string name, string version, PackUpdateService.PackIndexEntry entry) in updates)
            {
                _toasted.Add(entry.Id);
                InAppToast.MainWindow?.Information(
                    string.Format(Lang.Instance.GamePackPage_UpdateAvailable, name),
                    $"v{version}");
            }
        }
        catch (Exception ex)
        {

            _logger.LogWarning(ex, "GamePack: startup update check failed");
        }
    }
}
