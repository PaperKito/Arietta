using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Arietta.Core;
using Arietta.Features.GameLauncher.GameUpdate;
using Arietta.Helpers;
using Arietta.Localization;
using Microsoft.Extensions.Logging;

namespace Arietta.Features.GamePacks;

internal static class PackGameUpdateService
{

    private static readonly ILogger _logger = AppConfig.GetLogger("PackGameUpdate");

    private static readonly ConcurrentDictionary<string, GameUpdateService.GameUpdateState> _stateCache = new();

    private static readonly ConcurrentDictionary<string, ProviderUpdate> _planCache = new();

    private static string InstallDirKey(string entryKey) => $"PackInstallDir_{entryKey}";

    public static string? GetPersistedInstallDir(string entryKey) =>
        AppConfig.GetConfig(InstallDirKey(entryKey));

    public static void SetPersistedInstallDir(string entryKey, string dir) =>
        AppConfig.SetConfig(InstallDirKey(entryKey), dir);

    public static string PackUseSystemUnzipKey(string packId) => $"PackUseSystemUnzip_{packId}";

    public static string PackExtractCoresKey(string packId) => $"PackExtractCores_{packId}";

    public static bool UseSystemUnzip(string packId) =>
        AppConfig.GetConfig(PackUseSystemUnzipKey(packId)) == "1";

    public static int ExtractCores(string packId)
    {
        int cores = Environment.ProcessorCount;
        return int.TryParse(AppConfig.GetConfig(PackExtractCoresKey(packId)), out int value)
            ? Math.Clamp(value, 1, cores)
            : cores;
    }

    public static bool HasResumableInstall(GameRegistry.GameEntry entry)
    {
        string? dir = GetPersistedInstallDir(entry.Key);
        string root = Path.Combine(dir ?? "", "predownload");
        return Directory.Exists(root) && Directory.EnumerateDirectories(root).Any();
    }

    public static GameUpdateService.GameUpdateState? GetCachedState(string entryKey) =>
        _stateCache.TryGetValue(entryKey, out var state) ? state : null;

    public static void InvalidateStateCache(string entryKey)
    {
        _stateCache.TryRemove(entryKey, out _);
        _planCache.TryRemove(entryKey, out _);
    }

    private sealed class ProviderUpdate
    {
        [JsonPropertyName("kind")] public string Kind { get; set; } = "";
        [JsonPropertyName("version")] public string? Version { get; set; }
        [JsonPropertyName("latest")] public string Latest { get; set; } = "";
        [JsonPropertyName("total_bytes")] public long TotalBytes { get; set; }
        [JsonPropertyName("manifest")] public ManifestDecl? Manifest { get; set; }
        [JsonPropertyName("patch")] public PatchDecl? Patch { get; set; }
        [JsonPropertyName("pre_patch")] public PatchDecl? PrePatch { get; set; }

        [JsonPropertyName("delta")] public DeltaDecl? Delta { get; set; }
        [JsonPropertyName("pre_delta")] public DeltaDecl? PreDelta { get; set; }
    }

    private sealed class DeltaDecl
    {
        [JsonPropertyName("password")] public string? Password { get; set; }
        [JsonPropertyName("parts")] public List<DeltaPartDecl> Parts { get; set; } = [];
        [JsonPropertyName("download_bytes")] public long DownloadBytes { get; set; }
        [JsonPropertyName("staging_bytes")] public long StagingBytes { get; set; }
        [JsonPropertyName("manifest_url")] public string? ManifestUrl { get; set; }
    }

    private sealed class DeltaPartDecl
    {
        [JsonPropertyName("url")] public string Url { get; set; } = "";
        [JsonPropertyName("md5")] public string Md5 { get; set; } = "";
        [JsonPropertyName("size")] public long Size { get; set; }
    }

    private sealed class ManifestDecl
    {
        [JsonPropertyName("url")] public string Url { get; set; } = "";
        [JsonPropertyName("cipher")] public string Cipher { get; set; } = "";
        [JsonPropertyName("key_b64")] public string KeyB64 { get; set; } = "";
        [JsonPropertyName("iv_b64")] public string IvB64 { get; set; } = "";
        [JsonPropertyName("format")] public string Format { get; set; } = "";
        [JsonPropertyName("base_url")] public string BaseUrl { get; set; } = "";
    }

    private sealed class PatchDecl
    {
        [JsonPropertyName("version")] public string? Version { get; set; }
        [JsonPropertyName("archive")] public ArchiveDecl? Archive { get; set; }
        [JsonPropertyName("files")] public List<PatchFileDecl>? Files { get; set; }
        [JsonPropertyName("delete")] public DeleteListDecl? Delete { get; set; }
    }

    private sealed class ArchiveDecl
    {
        [JsonPropertyName("url")] public string Url { get; set; } = "";
        [JsonPropertyName("md5")] public string Md5 { get; set; } = "";
        [JsonPropertyName("size")] public long Size { get; set; }
        [JsonPropertyName("password")] public string? Password { get; set; }
    }

    private sealed class PatchFileDecl
    {
        [JsonPropertyName("to")] public string To { get; set; } = "";
        [JsonPropertyName("md5")] public string Md5 { get; set; } = "";
        [JsonPropertyName("size")] public long Size { get; set; }
    }

    private sealed class DeleteListDecl
    {
        [JsonPropertyName("file")] public string File { get; set; } = "";
        [JsonPropertyName("format")] public string Format { get; set; } = "";
    }

    public static async Task<GameUpdateService.GameUpdateState?> GetStateAsync(GameRegistry.GameEntry entry)
    {
        if (_stateCache.TryGetValue(entry.Key, out var cached))
        {
            return cached;
        }
        var pack = entry.Pack ?? throw new InvalidOperationException("该条目没有游戏包。");
        var rsp = await FetchAsync(pack, entry);
        _planCache[entry.Key] = rsp;

        switch (rsp.Kind)
        {
            case "install":
                return null;

            case "up-to-date":
            {
                var state = new GameUpdateService.GameUpdateState { Kind = GameUpdateService.UpdateKind.None };
                _stateCache[entry.Key] = state;
                return state;
            }

            case "update":
            {
                string? gameDir = GameDir(pack);
                if (rsp.Delta is { Parts.Count: > 0 } delta && !string.IsNullOrEmpty(gameDir))
                {

                    var partEntries = delta.Parts.Select((p, i) => new GameResourceEntry
                    {
                        Dest = $"delta.zip.{i + 1:D3}",
                        Md5 = string.IsNullOrEmpty(p.Md5) ? null : p.Md5,
                        Size = p.Size,
                        Url = p.Url,
                    }).ToList();
                    long requiredBytes = delta.DownloadBytes + delta.StagingBytes;
                    var plan = BuildPlan(partEntries, "", delta.DownloadBytes, rsp.Latest);
                    var state = new GameUpdateService.GameUpdateState
                    {
                        Kind = GameUpdateService.UpdateKind.Update,
                        LocalVersion = rsp.Version,
                        TargetVersion = rsp.Latest,
                        Plan = partEntries,
                        PlanInfo = plan,
                        TotalBytes = requiredBytes,
                        RequiredDiskSpace = requiredBytes,
                        Preload = BuildPreloadState(pack, rsp),
                    };
                    _stateCache[entry.Key] = state;
                    return state;
                }
                var patch = rsp.Patch ?? throw new InvalidOperationException("provider 返回 update 但没有增量清单。");
                string baseUrl = rsp.Manifest?.BaseUrl ?? "";
                List<GameResourceEntry> missing = CompareLocal(gameDir, patch.Files, baseUrl, out long missingBytes);
                var filePlan = BuildPlan(missing, baseUrl, missingBytes, rsp.Latest);

                long totalBytes = missingBytes + (patch.Archive?.Size ?? 0);
                var fallbackState = new GameUpdateService.GameUpdateState
                {
                    Kind = GameUpdateService.UpdateKind.Update,
                    LocalVersion = rsp.Version,
                    TargetVersion = rsp.Latest,
                    Plan = missing,
                    PlanInfo = filePlan,
                    TotalBytes = totalBytes,

                    Preload = BuildPreloadState(pack, rsp),
                };
                _stateCache[entry.Key] = fallbackState;
                return fallbackState;
            }

            case "predownload":
            {
                var state = BuildPreloadState(pack, rsp)
                    ?? throw new InvalidOperationException("provider 返回 predownload 但没有预下载清单。");
                _stateCache[entry.Key] = state;
                return state;
            }

            default:
                _logger.LogWarning("Pack provider returned unknown kind {Kind} for {Key}", rsp.Kind, entry.Key);
                return null;
        }
    }

    private static GameUpdateService.GameUpdateState? BuildPreloadState(GamePack pack, ProviderUpdate rsp)
    {

        if (rsp.PreDelta is { Parts.Count: > 0 } preDelta)
        {
            string preVersion = rsp.PrePatch?.Version is { Length: > 0 } v ? v : rsp.Latest;
            var partEntries = preDelta.Parts.Select((part, i) => new GameResourceEntry
            {
                Dest = $"delta.zip.{i + 1:D3}",
                Md5 = string.IsNullOrEmpty(part.Md5) ? null : part.Md5,
                Size = part.Size,
                Url = part.Url,
            }).ToList();
            string? deltaPartsDir = GameDir(pack) is { } gd
                ? Path.Combine(StagingDir(gd, preVersion), "delta-parts") : null;
            long preStaged = StagedBytes(deltaPartsDir, partEntries);
            var prePlan = BuildPlan(partEntries, "", preDelta.DownloadBytes, preVersion);
            return new GameUpdateService.GameUpdateState
            {
                Kind = GameUpdateService.UpdateKind.Predownload,
                LocalVersion = rsp.Version,
                TargetVersion = preVersion,
                Plan = partEntries,
                PlanInfo = prePlan,
                TotalBytes = preDelta.DownloadBytes,
                PredownloadedBytes = preStaged,
                HasStagedProgress = preStaged > 0,
            };
        }
        var pre = rsp.PrePatch;
        if (pre is null)
        {
            return null;
        }
        string baseUrl = rsp.Manifest?.BaseUrl ?? "";
        List<GameResourceEntry> files = ToEntries(pre.Files, baseUrl);
        long filesBytes = files.Sum(f => f.Size);
        long totalBytes = filesBytes + (pre.Archive?.Size ?? 0);
        var plan = BuildPlan(files, baseUrl, filesBytes,
            string.IsNullOrEmpty(pre.Version) ? rsp.Latest : pre.Version);
        string? gameDir = GameDir(pack);
        long staged = gameDir is null ? 0 : StagedBytes(StagingDir(gameDir, plan.Version), files);
        return new GameUpdateService.GameUpdateState
        {
            Kind = GameUpdateService.UpdateKind.Predownload,
            LocalVersion = rsp.Version,
            TargetVersion = plan.Version,
            Plan = files,
            PlanInfo = plan,
            TotalBytes = totalBytes,
            PredownloadedBytes = staged,
            HasStagedProgress = staged > 0,
        };
    }

    public static async Task<(GameUpdateService.GameUpdateState State, GameUpdateService.DownloadPlan Plan)> GetInstallStateAsync(
        GameRegistry.GameEntry entry)
    {
        var pack = entry.Pack ?? throw new InvalidOperationException("该条目没有游戏包。");
        var rsp = await FetchAsync(pack, entry);
        _planCache[entry.Key] = rsp;

        if (rsp.Delta is { Parts.Count: > 0 } delta)
        {
            var partEntries = delta.Parts.Select((p, i) => new GameResourceEntry
            {
                Dest = $"delta.zip.{i + 1:D3}",
                Md5 = string.IsNullOrEmpty(p.Md5) ? null : p.Md5,
                Size = p.Size,
                Url = p.Url,
            }).ToList();
            long requiredBytes = delta.DownloadBytes + delta.StagingBytes;
            var partPlan = BuildPlan(partEntries, "", delta.DownloadBytes, rsp.Latest);
            var partState = new GameUpdateService.GameUpdateState
            {
                Kind = GameUpdateService.UpdateKind.Update,
                LocalVersion = rsp.Version,
                TargetVersion = rsp.Latest,
                Plan = partEntries,
                PlanInfo = partPlan,
                TotalBytes = requiredBytes,
                RequiredDiskSpace = requiredBytes,
            };
            return (partState, partPlan);
        }
        var manifest = rsp.Manifest ?? throw new InvalidOperationException(Lang.Instance.GameUpdate_ErrNoManifest);
        List<GameResourceEntry> files = await LoadManifestAsync(manifest, CancellationToken.None);
        var plan = BuildPlan(files, manifest.BaseUrl, files.Sum(f => f.Size), rsp.Latest);
        var state = new GameUpdateService.GameUpdateState
        {
            Kind = GameUpdateService.UpdateKind.Update,
            LocalVersion = rsp.Version,
            TargetVersion = rsp.Latest,
            Plan = files,
            PlanInfo = plan,
            TotalBytes = plan.TotalBytes,
        };
        return (state, plan);
    }

    public static bool StartInstall(GameRegistry.GameEntry entry, GameUpdateService.GameUpdateState state,
        string installDir)
    {
        return GameUpdateSession.Current.StartPack(entry.Key, entry.Biz, GameUpdateService.UpdateKind.Update,
            state.TargetVersion, state.TotalBytes, state.PredownloadedBytes,
            async (progress, ct) =>
            {
                await InstallAsync(entry, installDir, progress, ct);
                InAppToast.MainWindow?.Success(string.Format(Lang.Instance.GameUpdate_InstallDone, state.TargetVersion));
            }, errorTitle: Lang.Instance.LauncherPage_InstallGame);
    }

    public static bool StartUpdate(GameRegistry.GameEntry entry, GameUpdateService.GameUpdateState state)
    {
        return GameUpdateSession.Current.StartPack(entry.Key, entry.Biz, GameUpdateService.UpdateKind.Update,
            state.TargetVersion, state.TotalBytes, 0,
            async (progress, ct) =>
            {
                await UpdateAsync(entry, state, progress, ct);
                InAppToast.MainWindow?.Success(string.Format(Lang.Instance.GameUpdate_Done, state.TargetVersion));
            });
    }

    public static bool StartPredownload(GameRegistry.GameEntry entry, GameUpdateService.GameUpdateState state)
    {
        return GameUpdateSession.Current.StartPack(entry.Key, entry.Biz, GameUpdateService.UpdateKind.Predownload,
            state.TargetVersion, state.TotalBytes, state.PredownloadedBytes,
            async (progress, ct) =>
            {
                await PredownloadAsync(entry, state, progress, ct);
                InAppToast.MainWindow?.Success(string.Format(Lang.Instance.GameUpdate_PredownloadDone, state.TargetVersion));
            });
    }

    public static bool StartRepair(GameRegistry.GameEntry entry)
    {
        var pack = entry.Pack ?? throw new InvalidOperationException("该条目没有游戏包。");
        string gameDir = GameDir(pack) ?? throw new InvalidOperationException("未定位游戏目录。");
        return GameUpdateSession.Current.StartPack(entry.Key, entry.Biz, GameUpdateService.UpdateKind.Update,
            null, 0, 0,
            async (progress, ct) =>
            {
                int repaired = await RepairAsync(pack, gameDir, progress, ct);
                InAppToast.MainWindow?.Success(string.Format(Lang.Instance.GameUpdate_RepairDone, repaired));
            }, errorTitle: Lang.Instance.LauncherPage_RepairGame);
    }

    private static async Task InstallAsync(GameRegistry.GameEntry entry, string installDir,
        IProgress<GameDownloadProgress> progress, CancellationToken ct)
    {
        var pack = entry.Pack ?? throw new InvalidOperationException("该条目没有游戏包。");
        if (!_planCache.TryGetValue(entry.Key, out var rsp))
        {
            rsp = await FetchAsync(pack, entry);
        }

        if (rsp.Delta is { Parts.Count: > 0 } delta)
        {
            await RunUpdaterAsync(pack, rsp, delta, progress, ct, gameDirOverride: installDir);
            if (FindPackExe(installDir, pack) is { } deltaExe)
            {
                GamePackService.SetExePath(pack, deltaExe);
                _logger.LogInformation("Pack install: game exe backfilled {Exe}", deltaExe);
            }
            else
            {
                _logger.LogWarning("Pack install: game exe not found in {Dir}; locate it manually in settings", installDir);
            }
            try { GameUpdateService.DeleteStaging(installDir); } catch { }
            _logger.LogInformation("Pack install done (delta): {Version}", rsp.Latest);
            return;
        }
        var manifest = rsp.Manifest ?? throw new InvalidOperationException(Lang.Instance.GameUpdate_ErrNoManifest);
        List<GameResourceEntry> files = await LoadManifestAsync(manifest, ct);
        var plan = BuildPlan(files, manifest.BaseUrl, files.Sum(f => f.Size), rsp.Latest);

        string stageDir = StagingDir(installDir, rsp.Latest);
        Directory.CreateDirectory(stageDir);

        long downloaded = await PrepareStagingWithFreshUrlsAsync(entry, pack, rsp, manifest, files,
            stageDir, installDir, progress, ct);

        var reportApplying = GameUpdateService.MakeThrottledReporter(progress, plan.TotalBytes, DownloadPhase.Applying);
        reportApplying(0, files.Count, 0, force: true);

        bool keepStaging = await Task.Run(() => GameUpdateService.ApplyStagedToGame(installDir, stageDir, files, ct,
            (done, total, bytes) => reportApplying(done, total, bytes)), ct);

        if (FindPackExe(installDir, pack) is { } exe)
        {
            GamePackService.SetExePath(pack, exe);
            _logger.LogInformation("Pack install: game exe backfilled {Exe}", exe);
        }
        else
        {
            _logger.LogWarning("Pack install: game exe not found in {Dir}; locate it manually in settings", installDir);
        }

        if (keepStaging)
        {
            GameUpdateService.CleanStagingRoots(installDir, keepVersion: rsp.Latest);
        }
        else
        {
            GameUpdateService.DeleteStaging(installDir);
        }
        _logger.LogInformation("Pack install done: {Version}, {Files} files, {Bytes} bytes downloaded",
            rsp.Latest, files.Count, downloaded);
    }

    private static async Task<long> PrepareStagingWithFreshUrlsAsync(
        GameRegistry.GameEntry entry, GamePack pack, ProviderUpdate rsp, ManifestDecl manifest,
        List<GameResourceEntry> files, string stageDir, string installDir,
        IProgress<GameDownloadProgress> progress, CancellationToken ct)
    {
        const long BatchBytes = 1L << 30;
        const int RefreshRetry = 2;
        long totalBytes = files.Sum(f => f.Size);
        var batches = ChunkByBytes(files, BatchBytes);
        string baseUrl = manifest.BaseUrl;
        long downloaded = 0;
        int doneFiles = 0;

        _logger.LogInformation("Pack full install: {Files} files, {Bytes} bytes in {Batches} fresh-url batches",
            files.Count, totalBytes, batches.Count);

        foreach (var batch in batches)
        {
            ct.ThrowIfCancellationRequested();
            long batchBytes = batch.Sum(f => f.Size);
            for (int attempt = 0; ; attempt++)
            {
                try
                {

                    var fresh = await FetchAsync(pack, entry);
                    if (!string.IsNullOrWhiteSpace(fresh.Manifest?.BaseUrl))
                    {
                        baseUrl = fresh.Manifest.BaseUrl;
                    }
                    var refreshed = batch.Select(f => new GameResourceEntry
                    {
                        Dest = f.Dest,
                        Md5 = f.Md5,
                        Size = f.Size,
                        Url = JoinUrl(baseUrl, f.Dest),
                    }).ToList();
                    var batchPlan = BuildPlan(refreshed, baseUrl, batchBytes, rsp.Latest);
                    var wrapped = new OffsetProgress(progress, downloaded, doneFiles, files.Count, totalBytes);
                    await GameUpdateService.PrepareStagingAsync(entry.Biz, batchPlan, stageDir, installDir,
                        wrapped, ct, channelSetOverride: BuildChannels(baseUrl), hardLinkFromSiblings: false);
                    downloaded += batchBytes;
                    doneFiles += batch.Count;
                    _logger.LogInformation("Pack full install: batch {Done}/{Total} files, {Bytes} bytes, url refreshed",
                        doneFiles, files.Count, downloaded);
                    break;
                }
                catch (Exception ex) when (attempt < RefreshRetry && IsUrlExpired(ex))
                {
                    _logger.LogWarning(ex,
                        "Pack full install: batch URL expired (attempt {Attempt}/{Max}), refreshing signature",
                        attempt + 1, RefreshRetry);
                    await Task.Delay(TimeSpan.FromSeconds(attempt + 1), ct);
                }
            }
        }
        return downloaded;
    }

    private static bool IsUrlExpired(Exception ex)
    {
        for (Exception? cur = ex; cur is not null; cur = cur.InnerException)
        {
            string msg = cur.Message;
            if (msg.Contains("403", StringComparison.Ordinal)
                || msg.Contains("401", StringComparison.Ordinal)
                || msg.Contains("Forbidden", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("Unauthorized", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static List<List<GameResourceEntry>> ChunkByBytes(List<GameResourceEntry> files, long maxBytes)
    {
        var chunks = new List<List<GameResourceEntry>>();
        var cur = new List<GameResourceEntry>();
        long curBytes = 0;
        foreach (var f in files)
        {
            if (cur.Count > 0 && curBytes + f.Size > maxBytes)
            {
                chunks.Add(cur);
                cur = new List<GameResourceEntry>();
                curBytes = 0;
            }
            cur.Add(f);
            curBytes += f.Size;
        }
        if (cur.Count > 0)
        {
            chunks.Add(cur);
        }
        return chunks;
    }

    private sealed class OffsetProgress : IProgress<GameDownloadProgress>
    {
        private readonly IProgress<GameDownloadProgress> _inner;
        private readonly long _bytesOffset;
        private readonly int _filesOffset;
        private readonly int _totalFiles;
        private readonly long _totalBytes;

        public OffsetProgress(IProgress<GameDownloadProgress> inner, long bytesOffset, int filesOffset,
            int totalFiles, long totalBytes)
        {
            _inner = inner;
            _bytesOffset = bytesOffset;
            _filesOffset = filesOffset;
            _totalFiles = totalFiles;
            _totalBytes = totalBytes;
        }

        public void Report(GameDownloadProgress value) => _inner.Report(new GameDownloadProgress
        {
            Phase = value.Phase,
            CompletedFiles = (int)Math.Min(_filesOffset + value.CompletedFiles, int.MaxValue),
            TotalFiles = _totalFiles,
            ReceivedBytes = _bytesOffset + value.ReceivedBytes,
            TotalBytes = _totalBytes,
            SpeedBytesPerSec = value.SpeedBytesPerSec,
            OverallProgress = value.OverallProgress,
        });
    }

    private static async Task UpdateAsync(GameRegistry.GameEntry entry, GameUpdateService.GameUpdateState state,
        IProgress<GameDownloadProgress> progress, CancellationToken ct)
    {
        var pack = entry.Pack ?? throw new InvalidOperationException("该条目没有游戏包。");
        string? gameDir = GameDir(pack) ?? throw new InvalidOperationException("未定位游戏目录。");

        var rsp = await FetchAsync(pack, entry);
        _planCache[entry.Key] = rsp;
        if (rsp.Delta is { Parts.Count: > 0 } delta)
        {

            await RunUpdaterAsync(pack, rsp, delta, progress, ct);
            return;
        }
        var patch = rsp.Patch ?? throw new InvalidOperationException("provider 返回 update 但没有增量清单。");
        var manifest = rsp.Manifest ?? throw new InvalidOperationException(Lang.Instance.GameUpdate_ErrNoManifest);

        List<GameResourceEntry> missing = state.PlanInfo is { } planned && planned.Files.Count > 0
            ? planned.Files
            : CompareLocal(gameDir, patch.Files, manifest.BaseUrl, out _);
        long totalBytes = missing.Sum(f => f.Size) + (patch.Archive?.Size ?? 0);

        string stageDir = StagingDir(gameDir, rsp.Latest);
        Directory.CreateDirectory(stageDir);
        var plan = BuildPlan(missing, manifest.BaseUrl, missing.Sum(f => f.Size), rsp.Latest);
        await GameUpdateService.PrepareStagingAsync(entry.Biz, plan, stageDir, gameDir,
            progress, ct, channelSetOverride: BuildChannels(manifest.BaseUrl), hardLinkFromSiblings: false);

        List<GameResourceEntry> archiveFiles = [];
        if (patch.Archive is { } archive)
        {
            archiveFiles = await DownloadAndExtractArchiveAsync(archive, stageDir, progress, ct, totalBytes, pack.Id);
        }

        List<string> deletes = [];
        if (patch.Delete is { } del && !string.IsNullOrWhiteSpace(del.File))
        {
            string delPath = Path.Combine(stageDir, del.File.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(delPath))
            {
                deletes = (await File.ReadAllLinesAsync(delPath, ct))
                    .Select(l => l.Trim().Replace('\\', '/'))
                    .Where(l => l.Length > 0).ToList();
            }
        }

        var reportApplying = GameUpdateService.MakeThrottledReporter(progress, totalBytes, DownloadPhase.Applying);
        var applyList = missing.Concat(archiveFiles).ToList();
        reportApplying(0, applyList.Count, 0, force: true);
        bool keepStaging = await Task.Run(() => GameUpdateService.ApplyStagedToGame(gameDir, stageDir, applyList, ct,
            (done, total, bytes) => reportApplying(done, total, bytes)), ct);

        foreach (string rel in deletes)
        {
            string target = Path.Combine(gameDir, rel.Replace('/', Path.DirectorySeparatorChar));
            try
            {
                if (File.Exists(target))
                {
                    File.SetAttributes(target, FileAttributes.Normal);
                    File.Delete(target);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Pack update: failed to delete legacy file {File}", rel);
            }
        }

        if (keepStaging)
        {
            GameUpdateService.CleanStagingRoots(gameDir, keepVersion: rsp.Latest);
        }
        else
        {
            GameUpdateService.DeleteStaging(gameDir);
        }
        _logger.LogInformation("Pack update done: {Version}, {Missing}+{Archive} files applied",
            rsp.Latest, missing.Count, archiveFiles.Count);
    }

    private static async Task<int> RepairAsync(GamePack pack, string gameDir,
        IProgress<GameDownloadProgress> progress, CancellationToken ct)
    {
        long speedLimitBytes = GameUpdateService.DownloadSpeedLimitBytesPerSec;
        int speedLimitMbps = speedLimitBytes <= 0
            ? 0
            : (int)Math.Clamp(speedLimitBytes / (1024L * 1024L), 0, int.MaxValue);
        int threads = Math.Clamp(GameUpdateService.DownloadThreads, 1, 16);
        object reqParams = new
        {
            server = pack.ServerId,
            dir = gameDir,
            download_options = new
            {
                speed_limit_mbps = speedLimitMbps,
                threads = threads,
            },
        };
        var provider = pack.UpdateProvider
            ?? throw new InvalidOperationException("该游戏包没有配置 updateProvider（update-provider.exe）。");
        var emptyDelta = new DeltaDecl();
        var emptyRsp = new ProviderUpdate();
        int repaired = 0;
        await GamePackService.RunProviderStreamAsync(pack, provider, "repair-run", reqParams,
            line =>
            {
                if (line.TryGetProperty("type", out var t) && t.GetString() == "done"
                    && line.TryGetProperty("repaired", out var r) && r.TryGetInt32(out var n))
                {
                    repaired = n;
                }
                ForwardUpdaterLine(line, progress, emptyDelta, emptyRsp);
            }, ct);
        _logger.LogInformation("Pack repair done: repaired={Repaired} files", repaired);
        return repaired;
    }

    private static async Task RunUpdaterAsync(GamePack pack, ProviderUpdate rsp, DeltaDecl delta,
        IProgress<GameDownloadProgress> progress, CancellationToken ct,
        string method = "update-run", string? versionOverride = null, string? gameDirOverride = null)
    {
        string gameDir = gameDirOverride ?? GameDir(pack)
            ?? throw new InvalidOperationException("未定位游戏目录。");
        var provider = pack.UpdateProvider
            ?? throw new InvalidOperationException("该游戏包没有配置 updateProvider（update-provider.exe）。");

        long speedLimitBytes = GameUpdateService.DownloadSpeedLimitBytesPerSec;
        int speedLimitMbps = speedLimitBytes <= 0
            ? 0
            : (int)Math.Clamp(speedLimitBytes / (1024L * 1024L), 0, int.MaxValue);
        int threads = Math.Clamp(GameUpdateService.DownloadThreads, 1, 16);
        object reqParams = new
        {
            game_dir = gameDir,
            latest = versionOverride ?? rsp.Latest,
            base_url = rsp.Manifest?.BaseUrl ?? "",
            hpatchz_path = GameUpdateService.LocateHpatchz(),
            download_options = new
            {
                speed_limit_mbps = speedLimitMbps,
                threads = threads,
            },
            delta = new
            {
                password = delta.Password,
                parts = delta.Parts,
                download_bytes = delta.DownloadBytes,
                staging_bytes = delta.StagingBytes,
            },
        };
        await GamePackService.RunProviderStreamAsync(pack, provider, method, reqParams,
            line => ForwardUpdaterLine(line, progress, delta, rsp),
            ct);
    }

    private static void ForwardUpdaterLine(JsonElement line, IProgress<GameDownloadProgress> progress,
        DeltaDecl delta, ProviderUpdate rsp)
    {
        string type = line.TryGetProperty("type", out var t) ? t.GetString() ?? "" : "";
        switch (type)
        {
            case "progress":
            {
                string phase = line.TryGetProperty("phase", out var ph) ? ph.GetString() ?? "" : "";
                long done = line.TryGetProperty("done", out var d) && d.TryGetInt64(out var dv) ? dv : 0;
                long total = line.TryGetProperty("total", out var tt) && tt.TryGetInt64(out var tv) ? tv : 0;
                long bytes = line.TryGetProperty("bytes", out var b) && b.TryGetInt64(out var bv) ? bv : 0;
                long speed = line.TryGetProperty("speed", out var sp) && sp.TryGetInt64(out var sv) ? sv : 0;
                double? overall = line.TryGetProperty("overall", out var o) && o.ValueKind == JsonValueKind.Number
                    ? o.GetDouble() : null;
                progress.Report(new GameDownloadProgress
                {
                    Phase = phase switch
                    {
                        "downloading" => DownloadPhase.Downloading,
                        "verifying" => DownloadPhase.Verifying,
                        "patching" => DownloadPhase.Patching,
                        "applying" => DownloadPhase.Applying,
                        _ => DownloadPhase.Downloading,
                    },
                    CompletedFiles = (int)Math.Min(done, int.MaxValue),
                    TotalFiles = (int)Math.Min(total, int.MaxValue),
                    ReceivedBytes = bytes,
                    TotalBytes = delta.DownloadBytes + delta.StagingBytes,
                    SpeedBytesPerSec = speed,
                    OverallProgress = overall,
                });
                break;
            }
            case "done":
                _logger.LogInformation("Pack updater done: {Version}",
                    line.TryGetProperty("version", out var v) ? v.GetString() : "");
                break;
            case "error":
                throw new InvalidOperationException(
                    line.TryGetProperty("message", out var m) ? m.GetString() ?? "包更新器执行失败。" : "包更新器执行失败。");
        }
    }

    private static async Task PredownloadAsync(GameRegistry.GameEntry entry, GameUpdateService.GameUpdateState state,
        IProgress<GameDownloadProgress> progress, CancellationToken ct)
    {
        var pack = entry.Pack ?? throw new InvalidOperationException("该条目没有游戏包。");
        string? gameDir = GameDir(pack) ?? throw new InvalidOperationException("未定位游戏目录。");

        var rsp = await FetchAsync(pack, entry);
        _planCache[entry.Key] = rsp;
        if (rsp.PreDelta is { Parts.Count: > 0 } preDelta)
        {

            string preVersion = rsp.PrePatch?.Version is { Length: > 0 } v ? v : rsp.Latest;
            await RunUpdaterAsync(pack, rsp, preDelta, progress, ct, "predownload-run", preVersion);
            return;
        }
        var pre = rsp.PrePatch ?? throw new InvalidOperationException("provider 返回 predownload 但没有预下载清单。");
        var manifest = rsp.Manifest ?? throw new InvalidOperationException(Lang.Instance.GameUpdate_ErrNoManifest);

        List<GameResourceEntry> files = ToEntries(pre.Files, manifest.BaseUrl);
        string stageDir = StagingDir(gameDir, string.IsNullOrEmpty(pre.Version) ? rsp.Latest : pre.Version);
        Directory.CreateDirectory(stageDir);
        var plan = BuildPlan(files, manifest.BaseUrl, files.Sum(f => f.Size), rsp.Latest);
        await GameUpdateService.PrepareStagingAsync(entry.Biz, plan, stageDir, gameDir,
            progress, ct, channelSetOverride: BuildChannels(manifest.BaseUrl), hardLinkFromSiblings: false);
        if (pre.Archive is { } archive)
        {
            await DownloadAndExtractArchiveAsync(archive, stageDir, progress, ct, archive.Size, pack.Id);
        }
        _logger.LogInformation("Pack predownload staged: {Version} at {Dir}", state.TargetVersion, stageDir);
    }

    private static async Task<ProviderUpdate> FetchAsync(GamePack pack, GameRegistry.GameEntry entry)
    {
        string method = pack.Update?.ProviderMethod;
        if (string.IsNullOrWhiteSpace(method))
        {
            method = "update";
        }
        object reqParams = new { server = pack.ServerId, dir = GameDir(pack) ?? "" };
        var rsp = await GamePackService.RunProviderAsync(pack, method, reqParams, 30);
        var parsed = JsonSerializer.Deserialize<ProviderUpdate>(rsp)
            ?? throw new InvalidOperationException("provider update 响应无法解析。");
        return parsed;
    }

    private static string? GameDir(GamePack pack) =>
        Path.GetDirectoryName(GamePackService.ResolveExe(pack));

    private static string StagingDir(string gameDir, string version) =>
        Path.Combine(gameDir, "predownload", string.IsNullOrWhiteSpace(version) ? "unknown" : version);

    private static DownloadChannelSet BuildChannels(string baseUrl)
    {
        var channels = new List<DownloadChannel>
        {
            new(SharedHttp.GameUpdateDownload, baseUrl, 0),
            new(SharedHttp.GameUpdateDownloadViaProxy, baseUrl, 0),
        };
        return new DownloadChannelSet(channels, "pack");
    }

    private static GameUpdateService.DownloadPlan BuildPlan(List<GameResourceEntry> files, string baseUrl,
        long totalBytes, string version) =>
        new(files, baseUrl, totalBytes, Version: version);

    private static List<GameResourceEntry> ToEntries(List<PatchFileDecl>? files, string baseUrl) =>
        (files ?? []).Select(f => new GameResourceEntry
        {
            Dest = f.To.Replace('\\', '/'),
            Md5 = string.IsNullOrEmpty(f.Md5) ? null : f.Md5,
            Size = f.Size,
            Url = JoinUrl(baseUrl, f.To),
        }).ToList();

    private static string JoinUrl(string baseUrl, string path) =>
        $"{baseUrl.TrimEnd('/')}/{path.TrimStart('/')}";

    private static async Task<List<GameResourceEntry>> LoadManifestAsync(ManifestDecl manifest, CancellationToken ct)
    {
        if (!string.Equals(manifest.Cipher, "aes-256-cbc", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"不支持的清单加密方式：{manifest.Cipher}");
        }
        if (!string.Equals(manifest.Format, "ndjson-lines", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"不支持的清单格式：{manifest.Format}");
        }
        _logger.LogInformation("Loading pack game manifest from {Url}", manifest.Url);
        HttpClient client = SharedHttp.GameUpdateDownload;
        byte[] encrypted;
        try
        {
            encrypted = await client.GetByteArrayAsync(manifest.Url, ct);
        }
        catch (Exception ex)
        {

            _logger.LogWarning(ex, "Manifest fetch failed directly, retrying via proxy");
            encrypted = await SharedHttp.GameUpdateDownloadViaProxy.GetByteArrayAsync(manifest.Url, ct);
        }
        byte[] plain = DecryptAesCbc(encrypted,
            Convert.FromBase64String(manifest.KeyB64), Convert.FromBase64String(manifest.IvB64));
        var list = new List<GameResourceEntry>();
        using var reader = new StreamReader(new MemoryStream(plain));
        while (await reader.ReadLineAsync() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }
            var node = JsonSerializer.Deserialize<ManifestNode>(line);
            if (node is null || string.IsNullOrWhiteSpace(node.Path))
            {
                continue;
            }
            list.Add(new GameResourceEntry
            {
                Dest = node.Path.Replace('\\', '/'),
                Md5 = string.IsNullOrEmpty(node.Md5) ? null : node.Md5,
                Size = node.Size,
                Url = JoinUrl(manifest.BaseUrl, node.Path),
            });
        }
        _logger.LogInformation("Pack manifest loaded: {Count} files, {Bytes} bytes", list.Count,
            list.Sum(f => f.Size));
        return list;
    }

    private sealed class ManifestNode
    {
        [JsonPropertyName("path")] public string Path { get; set; } = "";
        [JsonPropertyName("md5")] public string? Md5 { get; set; }
        [JsonPropertyName("size")] public long Size { get; set; }
    }

    private static byte[] DecryptAesCbc(byte[] data, byte[] key, byte[] iv)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        aes.IV = iv;
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;
        using var decryptor = aes.CreateDecryptor();
        return decryptor.TransformFinalBlock(data, 0, data.Length);
    }

    private static List<GameResourceEntry> CompareLocal(string? gameDir, List<PatchFileDecl>? files, string baseUrl,
        out long missingBytes)
    {
        var missing = new List<GameResourceEntry>();
        long bytes = 0;
        foreach (var f in files ?? [])
        {
            string local = string.IsNullOrEmpty(gameDir)
                ? "" : Path.Combine(gameDir, f.To.Replace('/', Path.DirectorySeparatorChar));
            try
            {
                if (File.Exists(local) && new FileInfo(local).Length == f.Size)
                {
                    continue;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Local compare failed for {File}, re-downloading", f.To);
            }
            bytes += f.Size;
            missing.Add(new GameResourceEntry
            {
                Dest = f.To.Replace('\\', '/'),
                Md5 = string.IsNullOrEmpty(f.Md5) ? null : f.Md5,
                Size = f.Size,
                Url = JoinUrl(baseUrl, f.To),
            });
        }
        missingBytes = bytes;
        return missing;
    }

    private static long StagedBytes(string? stageDir, IEnumerable<GameResourceEntry> files)
    {
        if (stageDir is null || !Directory.Exists(stageDir))
        {
            return 0;
        }
        long total = 0;
        foreach (var f in files)
        {
            string path = Path.Combine(stageDir, f.Dest.Replace('/', Path.DirectorySeparatorChar));
            try
            {
                if (File.Exists(path) && new FileInfo(path).Length == f.Size)
                {
                    total += f.Size;
                }
            }
            catch { }
        }
        return total;
    }

    private static async Task<List<GameResourceEntry>> DownloadAndExtractArchiveAsync(ArchiveDecl archive,
        string stageDir, IProgress<GameDownloadProgress>? progress, CancellationToken ct, long totalBytes,
        string packId)
    {
        string archivePath = Path.Combine(stageDir, "_pack_patch.zip");
        var reportVerifying = GameUpdateService.MakeThrottledReporter(progress, Math.Max(totalBytes, archive.Size),
            DownloadPhase.Verifying);
        var entry = new GameResourceEntry { Dest = "_pack_patch.zip", Md5 = archive.Md5, Size = archive.Size, Url = archive.Url };
        var downloader = new GameUpdateDownloader(BuildChannels(archive.Url), "", stageDir, [entry], 0, archive.Size);
        await downloader.DownloadAsync(progress, ct);

        (string Exe, string[] Args)? tool = UseSystemUnzip(packId)
            ? GameUpdateService.ResolveDefaultAppUnzip(archivePath, stageDir)
            : null;
        if (tool is { } unzipTool)
        {
            GameUpdateService.RunExternalUnzip(unzipTool.Exe, unzipTool.Args, ct);
        }

        var extracted = new List<GameResourceEntry>();

        var entries = new List<ZipArchiveEntry>();
        using (var stream = File.OpenRead(archivePath))
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
        {
            foreach (var zipEntry in zip.Entries)
            {
                if (!string.IsNullOrEmpty(zipEntry.Name))
                {
                    entries.Add(zipEntry);
                }
            }
        }
        foreach (var zipEntry in entries)
        {
            extracted.Add(new GameResourceEntry
            {
                Dest = zipEntry.FullName.Replace('\\', '/'),
                Size = zipEntry.Length,
            });
        }

        long doneBytes = 0;
        int totalEntries = entries.Count;
        if (tool is null && entries.Count > 0)
        {

            int workers = Math.Min(ExtractCores(packId), entries.Count);
            var sync = new object();
            int doneCount = 0;
            void Report(long bytes)
            {
                lock (sync)
                {
                    doneCount++;
                    reportVerifying(doneCount, totalEntries, bytes, force: false);
                }
            }
            var queue = new ConcurrentQueue<ZipArchiveEntry>(entries);
            using var failCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            await Task.WhenAll(Enumerable.Range(0, workers).Select(_ => Task.Run(() =>
            {
                try
                {
                    using var stream = File.OpenRead(archivePath);
                    using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
                    var map = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
                    foreach (var zipEntry in zip.Entries)
                    {
                        map[zipEntry.FullName.Replace('\\', '/')] = zipEntry;
                    }
                    while (queue.TryDequeue(out var declared))
                    {
                        failCts.Token.ThrowIfCancellationRequested();
                        string dest = Path.Combine(stageDir,
                            declared.FullName.Replace('/', Path.DirectorySeparatorChar));
                        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                        if (!map.TryGetValue(declared.FullName.Replace('\\', '/'), out var zipEntry))
                        {
                            throw new InvalidDataException(
                                string.Format(Lang.Instance.GameUpdate_ErrFileMissing, declared.FullName));
                        }
                        zipEntry.ExtractToFile(dest, true);
                        Report(Interlocked.Add(ref doneBytes, declared.Length));
                    }
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {

                }
                catch (Exception)
                {
                    failCts.Cancel();
                    throw;
                }
            }, ct)));
            lock (sync)
            {
                reportVerifying(doneCount, totalEntries, doneBytes, force: true);
            }
        }
        else if (tool is not null)
        {

            int i = 0;
            foreach (var zipEntry in entries)
            {
                ct.ThrowIfCancellationRequested();
                reportVerifying(++i, totalEntries, doneBytes += zipEntry.Length, force: false);
            }
        }
        File.Delete(archivePath);
        return extracted;
    }

    private static string? FindPackExe(string installDir, GamePack pack)
    {
        foreach (string name in pack.ExeNames)
        {
            string root = Path.Combine(installDir, name);
            if (File.Exists(root))
            {
                return root;
            }
        }
        if (pack.ExeNames.Length == 0)
        {
            return null;
        }
        try
        {
            return Directory.EnumerateFiles(installDir, "*.exe", SearchOption.AllDirectories)
                .FirstOrDefault(f => pack.ExeNames.Contains(Path.GetFileName(f), StringComparer.OrdinalIgnoreCase));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Pack install: failed to scan install dir for exe {Dir}", installDir);
            return null;
        }
    }
}
