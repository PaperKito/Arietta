using Microsoft.Extensions.Logging;
using Arietta.Core;
using Arietta.Helpers;
using Arietta.Features.DynamicBackground;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace Arietta.Features.GameSelector;

public static class SwitcherArtworkStore
{

    public const string WuwaKey = "aki";

    public const string PgrKey = "haru";

    public const string BnbKey = "nami";

    public const int CooldownHours = 6;

    public const string AutoUpdateConfigKey = "SwitcherArtAutoUpdate";

    private const string ConfigPath =
        "/launcher/app/10003_oLNgHF1CESo51DGHN2odtp40e3oI1HfZ/game-selection.json";

    private static readonly string[] Hosts =
    {
        "https://prod-cn-alicdn-gamestarter.kurogame.com",
        "https://prod-volcdn-gamestarter.kurogame.xyz",
    };

    private const string MetaFileName = "meta.json";
    private const string LastCheckVersion = "v1";

    private static ILogger Log => AppConfig.GetLogger("SwitcherArtworkStore");

    private static readonly HttpClient Http = SharedHttp.LauncherBackground;

    public static string Folder => Path.Combine(AppConfig.BackgroundFolder, "Switcher");

    public static bool IsAutoUpdateEnabled => AppConfig.GetConfig(AutoUpdateConfigKey) != "0";

    private static string LastCheckKey => $"SwitcherArtLastCheck_{LastCheckVersion}";

    public static event EventHandler? Updated;

    private sealed class SelectionRoot
    {
        [JsonPropertyName("gameSelection")]
        public Dictionary<string, SelectionEntry>? GameSelection { get; set; }
    }

    private sealed class SelectionEntry
    {
        [JsonPropertyName("backgroundImageUrl")]
        public string? BackgroundImageUrl { get; set; }
    }

    private sealed class ArtMeta
    {
        [JsonPropertyName("source")] public string? Source { get; set; }
        [JsonPropertyName("file")] public string? File { get; set; }
        [JsonPropertyName("updatedAt")] public string? UpdatedAt { get; set; }
        [JsonPropertyName("size")] public long Size { get; set; }
    }

    public static string? GetLocalArt(string key)
    {
        try
        {
            Dictionary<string, ArtMeta> meta = ReadMeta();
            if (!meta.TryGetValue(key, out ArtMeta? entry) ||
                string.IsNullOrWhiteSpace(entry.File))
            {
                return null;
            }
            string path = Path.Combine(Folder, entry.File);
            return File.Exists(path) && new FileInfo(path).Length > 0 ? path : null;
        }
        catch
        {
            return null;
        }
    }

    public static async Task SyncAllAsync(bool force = false, CancellationToken ct = default)
    {
        if (!force && !IsAutoUpdateEnabled)
        {
            return;
        }
        if (!force && IsCoolingDown())
        {
            return;
        }

        try
        {
            Dictionary<string, string>? urls = await FetchUrlsAsync(ct);
            if (urls is null || urls.Count == 0)
            {
                return;
            }

            Dictionary<string, ArtMeta> meta = ReadMeta();
            Directory.CreateDirectory(Folder);
            bool changed = false;
            foreach (var (key, url) in urls)
            {
                ct.ThrowIfCancellationRequested();
                string? local = GetLocalArt(key);
                meta.TryGetValue(key, out ArtMeta? entry);
                if (!force && local is not null && entry is not null &&
                    string.Equals(entry.Source, url, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string fileName = VersionedFileName(key, url);
                string dest = Path.Combine(Folder, fileName);
                long size = await KuroLauncherBackgroundClient.DownloadAsync(url, dest, null, ct);

                if (local is not null && !string.Equals(local, dest, StringComparison.OrdinalIgnoreCase)
                    && await KuroLauncherBackgroundClient.FilesHaveSameContentAsync(local, dest, ct))
                {
                    try { File.Delete(dest); } catch { }
                    fileName = Path.GetFileName(local);
                    size = new FileInfo(local).Length;
                }
                meta[key] = new ArtMeta
                {
                    Source = url,
                    File = fileName,
                    UpdatedAt = DateTimeOffset.Now.ToString("o"),
                    Size = size,
                };
                changed = true;
                Log.LogInformation("Switcher artwork {Key} updated: {Url} ({Size} bytes)", key, url, size);
            }

            WriteMeta(meta);
            if (changed)
            {
                CleanupOldFiles(meta);
                MarkChecked();
                Updated?.Invoke(null, EventArgs.Empty);
            }
            else
            {

                MarkChecked();
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.LogWarning(ex, "Switcher artwork sync failed");
        }
    }

    private static async Task<Dictionary<string, string>?> FetchUrlsAsync(CancellationToken ct)
    {
        foreach (string host in Hosts)
        {
            try
            {
                string payload = await Http.GetStringAsync(host + ConfigPath, ct);
                var root = JsonSerializer.Deserialize<SelectionRoot>(payload);
                var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (root?.GameSelection is not null)
                {
                    foreach (var (key, entry) in root.GameSelection)
                    {
                        if (!string.IsNullOrWhiteSpace(entry.BackgroundImageUrl))
                        {
                            result[key] = Absolute(host, entry.BackgroundImageUrl);
                        }
                    }
                }
                if (result.Count > 0)
                {
                    return result;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Log.LogWarning(ex, "Switcher selection request failed on {Host}", host);
            }
        }
        return null;
    }

    private static string VersionedFileName(string key, string url)
    {
        string stem = Path.GetFileName(new Uri(url).AbsolutePath);
        if (string.IsNullOrWhiteSpace(stem))
        {
            stem = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(url)))[..12].ToLowerInvariant() + ".png";
        }
        return $"{key}-{stem}";
    }

    private static void CleanupOldFiles(Dictionary<string, ArtMeta> meta)
    {
        try
        {
            var keep = meta.Values
                .Where(m => !string.IsNullOrWhiteSpace(m.File))
                .Select(m => m.File!)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (string file in Directory.GetFiles(Folder, "*.png"))
            {
                if (!keep.Contains(Path.GetFileName(file)))
                {
                    try { File.Delete(file); }
                    catch { }
                }
            }
        }
        catch { }
    }

    private static string Absolute(string host, string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return url ?? "";
        }
        if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return url;
        }
        return url.StartsWith('/') ? host + url : $"{host}/{url}";
    }

    private static Dictionary<string, ArtMeta> ReadMeta()
    {
        try
        {
            string path = Path.Combine(Folder, MetaFileName);
            if (!File.Exists(path))
            {
                return new Dictionary<string, ArtMeta>(StringComparer.OrdinalIgnoreCase);
            }
            var data = JsonSerializer.Deserialize<Dictionary<string, ArtMeta>>(File.ReadAllText(path))
                ?? new Dictionary<string, ArtMeta>();
            return new Dictionary<string, ArtMeta>(data, StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new Dictionary<string, ArtMeta>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static void WriteMeta(Dictionary<string, ArtMeta> meta)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(Path.Combine(Folder, MetaFileName), JsonSerializer.Serialize(meta));
        }
        catch (Exception ex)
        {
            Log.LogWarning(ex, "Write switcher artwork meta failed");
        }
    }

    private static bool IsCoolingDown()
    {
        if (!long.TryParse(AppConfig.GetConfig(LastCheckKey), out long seconds))
        {
            return false;
        }
        return DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeSeconds(seconds) < TimeSpan.FromHours(CooldownHours);
    }

    private static void MarkChecked()
    {
        AppConfig.SetConfig(LastCheckKey, DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString());
    }

    public static void Clear()
    {
        try
        {
            if (Directory.Exists(Folder))
            {
                Directory.Delete(Folder, true);
            }
        }
        catch { }
        AppConfig.SetConfig(LastCheckKey, null);
    }
}
