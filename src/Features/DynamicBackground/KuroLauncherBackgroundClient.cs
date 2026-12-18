using Microsoft.Extensions.Logging;
using Arietta.Core;
using Arietta.Helpers;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace Arietta.Features.DynamicBackground;

public sealed record KuroLauncherApp(string GameId, string AppId, string AppKey, string ServerCode = "")
{

    public string DirName => $"{AppId}_{AppKey}";

    public bool IsNewApi => ServerCode.Length > 0;

    public string LauncherConfigPath(string host) => IsNewApi
        ? $"{host}/launcher/game/{DirName}/{GameId}/{ServerCode}/index.json"
        : $"{host}/launcher/launcher/{DirName}/{GameId}/index.json";

    public string BackgroundConfigPath(string host, string backgroundId, string lang)
        => IsNewApi
            ? $"{host}/launcher/game/{DirName}/{GameId}/{ServerCode}/background/{backgroundId}/{lang}.json"
            : $"{host}/launcher/{DirName}/{GameId}/background/{backgroundId}/{lang}.json";
}

public sealed class KuroBackgroundInfo
{

    [JsonPropertyName("backgroundFile")]
    public string? BackgroundFile { get; set; }

    [JsonPropertyName("backgroundFileType")]
    public int BackgroundFileType { get; set; }

    [JsonPropertyName("firstFrameImage")]
    public string? FirstFrameImage { get; set; }

    [JsonPropertyName("slogan")]
    public string? Slogan { get; set; }

    [JsonIgnore]
    public string? BackgroundId { get; set; }

    [JsonIgnore]
    public bool IsVideo => BackgroundFileType == 2;
}

public static class KuroLauncherBackgroundClient
{

    public const string Language = "zh-Hans";

    public static readonly string[] Hosts =
    {
        "https://prod-cn-alicdn-gamestarter.kurogame.com",
        "https://prod-volcdn-gamestarter.kurogame.xyz",
    };

    private static ILogger Log => AppConfig.GetLogger("KuroLauncherBackgroundClient");

    private static readonly HttpClient Http = SharedHttp.LauncherBackground;

    public static KuroLauncherApp? GetApp(GameBiz biz)
    {
        return biz switch
        {
            GameBiz.WutheringWaves => new KuroLauncherApp(
                "G152", "10003", "oLNgHF1CESo51DGHN2odtp40e3oI1HfZ", "official"),
            GameBiz.PunishingGrayRaven => new KuroLauncherApp(
                "G148", "10003", "oLNgHF1CESo51DGHN2odtp40e3oI1HfZ", "official"),
            _ => null,
        };
    }

    public static KuroLauncherApp? GetSourceApp(GameBiz biz)
        => GetApp(biz) ?? GetApp(GetSourceBiz(biz));

    public static GameBiz GetSourceBiz(GameBiz biz)
    {
        if (GetApp(biz) is not null)
        {
            return biz;
        }
        if (biz.IsPunishingGrayRaven())
        {
            return GameBiz.PunishingGrayRaven;
        }
        return biz switch
        {
            GameBiz.WutheringWavesGlobal => GameBiz.WutheringWaves,
            GameBiz.WutheringWavesBilibili => GameBiz.WutheringWaves,

            GameBiz.External => biz,
            _ => GameBiz.WutheringWaves,
        };
    }

    public static bool CanFetch(GameBiz biz) => GetSourceApp(biz) is not null;

    public sealed record KuroSloganSet(string PosterUrl, IReadOnlyDictionary<string, string> Slogans);

    private sealed record SloganChain(GameBiz BaseBiz, KuroLauncherApp App, string[] Hosts, string[] Languages);

    private static readonly string[] SloganHostsOverseas =
    {
        "https://prod-alicdn-gamestarter.kurogame.com",
        "https://prod-volcdn-gamestarter.kurogame.net",
    };

    private static readonly string[] SloganLanguagesWutheringWaves =
        { "zh-Hant", "en", "ja", "ko", "fr", "de", "es", "th", "pt-BR" };

    private static readonly SloganChain[] SloganChains =
    {
        new(GameBiz.WutheringWaves,
            new KuroLauncherApp("G153", "50004", "P7xcUZnEr1AXIGON25E6KjpOgTlVrg6e", "official"),
            SloganHostsOverseas, SloganLanguagesWutheringWaves),

        new(GameBiz.PunishingGrayRaven,
            new KuroLauncherApp("G143", "50004", "P7xcUZnEr1AXIGON25E6KjpOgTlVrg6e", "en"),
            SloganHostsOverseas, new[] { "en" }),
        new(GameBiz.PunishingGrayRaven,
            new KuroLauncherApp("G279", "50004", "P7xcUZnEr1AXIGON25E6KjpOgTlVrg6e", "tw"),
            SloganHostsOverseas, new[] { "zh-Hant" }),
        new(GameBiz.PunishingGrayRaven,
            new KuroLauncherApp("G282", "50004", "P7xcUZnEr1AXIGON25E6KjpOgTlVrg6e", "jp"),
            SloganHostsOverseas, new[] { "ja" }),
        new(GameBiz.PunishingGrayRaven,
            new KuroLauncherApp("G286", "50004", "P7xcUZnEr1AXIGON25E6KjpOgTlVrg6e", "kr"),
            SloganHostsOverseas, new[] { "ko" }),
    };

    public static string[] SloganLanguagesFor(GameBiz biz)
    {
        GameBiz baseBiz = biz.GetBaseBiz();
        return SloganChains.Where(c => c.BaseBiz == baseBiz)
            .SelectMany(c => c.Languages)
            .Distinct()
            .ToArray();
    }

    public static async Task<IReadOnlyList<KuroSloganSet>> GetSloganSetsAsync(GameBiz biz, CancellationToken ct = default)
    {
        GameBiz baseBiz = biz.GetBaseBiz();
        var sets = new List<KuroSloganSet>();
        foreach (var chain in SloganChains.Where(c => c.BaseBiz == baseBiz))
        {
            foreach (string host in chain.Hosts)
            {
                try
                {
                    using var index = JsonDocument.Parse(await Http.GetByteArrayAsync(chain.App.LauncherConfigPath(host), ct));
                    string? backgroundId = FindBackgroundId(index.RootElement);
                    if (string.IsNullOrWhiteSpace(backgroundId))
                    {
                        continue;
                    }

                    var slogans = new Dictionary<string, string>();
                    string? posterUrl = null;
                    foreach (string lang in chain.Languages)
                    {
                        string payload = await Http.GetStringAsync(chain.App.BackgroundConfigPath(host, backgroundId, lang), ct);
                        var info = JsonSerializer.Deserialize<KuroBackgroundInfo>(payload);
                        if (info?.Slogan is { Length: > 0 })
                        {
                            slogans[lang] = Absolute(host, info.Slogan);
                        }
                        posterUrl ??= info?.FirstFrameImage is { Length: > 0 } f ? Absolute(host, f) : null;
                    }
                    if (slogans.Count > 0 && posterUrl is not null)
                    {
                        Log.LogInformation("Kuro slogan set {Langs}: id={Id}", string.Join(',', slogans.Keys), backgroundId);
                        sets.Add(new KuroSloganSet(posterUrl, slogans));
                    }
                    break;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    Log.LogWarning(ex, "Kuro slogan request failed on {Host}", host);
                }
            }
        }
        return sets;
    }

    public static async Task<byte[]?> TryGetBytesAsync(string? url, CancellationToken ct)
    {
        if (url is not { Length: > 0 })
        {
            return null;
        }
        try
        {
            return await Http.GetByteArrayAsync(url, ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.LogWarning(ex, "Fetch {Url} failed", url);
            return null;
        }
    }

    public static async Task<KuroBackgroundInfo?> GetBackgroundAsync(GameBiz biz, CancellationToken ct = default)
    {
        var app = GetSourceApp(biz);
        if (app is null)
        {
            return null;
        }

        foreach (string host in Hosts)
        {
            try
            {
                string indexUrl = app.LauncherConfigPath(host);
                using var index = JsonDocument.Parse(await Http.GetByteArrayAsync(indexUrl, ct));
                string? backgroundId = FindBackgroundId(index.RootElement);
                if (string.IsNullOrWhiteSpace(backgroundId))
                {
                    continue;
                }

                string jsonUrl = app.BackgroundConfigPath(host, backgroundId, Language);
                string payload = await Http.GetStringAsync(jsonUrl, ct);
                var info = JsonSerializer.Deserialize<KuroBackgroundInfo>(payload);
                if (info?.BackgroundFile is not { Length: > 0 })
                {
                    continue;
                }

                info.BackgroundId = backgroundId;
                info.BackgroundFile = Absolute(host, info.BackgroundFile);
                info.FirstFrameImage = Absolute(host, info.FirstFrameImage);
                info.Slogan = Absolute(host, info.Slogan);
                Log.LogInformation("Kuro background {Biz}: id={Id} file={File}", biz, backgroundId, info.BackgroundFile);
                return info;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Log.LogWarning(ex, "Kuro background request failed on {Host}", host);
            }
        }
        return null;
    }

    private static string? FindBackgroundId(JsonElement root)
    {
        if (TryRead(root, out string? id))
        {
            return id;
        }
        if (root.TryGetProperty("config", out var config) && TryRead(config, out id))
        {
            return id;
        }
        return null;

        static bool TryRead(JsonElement node, out string? id)
        {
            id = null;
            if (node.ValueKind != JsonValueKind.Object ||
                !node.TryGetProperty("functionCode", out var functionCode) ||
                !functionCode.TryGetProperty("background", out var background))
            {
                return false;
            }
            id = background.GetString();
            return !string.IsNullOrWhiteSpace(id);
        }
    }

    public static async Task<bool> FilesHaveSameContentAsync(string pathA, string pathB, CancellationToken ct = default)
    {
        try
        {
            if (!File.Exists(pathA) || !File.Exists(pathB))
            {
                return false;
            }
            if (new FileInfo(pathA).Length != new FileInfo(pathB).Length)
            {
                return false;
            }
            await using var a = File.OpenRead(pathA);
            await using var b = File.OpenRead(pathB);
            byte[] ha = await System.Security.Cryptography.SHA256.HashDataAsync(a, ct);
            byte[] hb = await System.Security.Cryptography.SHA256.HashDataAsync(b, ct);
            return ha.AsSpan().SequenceEqual(hb);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }

    public static async Task<long> DownloadAsync(string url, string destPath, IProgress<double>? progress, CancellationToken ct)
    {
        string? dir = Path.GetDirectoryName(destPath);
        if (dir is { Length: > 0 })
        {
            Directory.CreateDirectory(dir);
        }
        string partPath = destPath + ".part";

        using (var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            response.EnsureSuccessStatusCode();
            long? total = response.Content.Headers.ContentLength;

            await using (var input = await response.Content.ReadAsStreamAsync(ct))
            await using (var output = File.Create(partPath))
            {
                byte[] buffer = new byte[81920];
                long done = 0;
                int read;
                while ((read = await input.ReadAsync(buffer, ct)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read), ct);
                    done += read;
                    if (total is > 0)
                    {
                        progress?.Report((double)done / total.Value);
                    }
                }
            }
        }

        File.Move(partPath, destPath, true);
        return new FileInfo(destPath).Length;
    }

    public static async Task<bool> TryDownloadAsync(string? url, string destPath, CancellationToken ct)
    {
        if (url is not { Length: > 0 })
        {
            return false;
        }
        try
        {
            await DownloadAsync(url, destPath, null, ct);
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.LogWarning(ex, "Download {Url} failed", url);
            return false;
        }
    }


    private static string? Absolute(string host, string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return url;
        }
        if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return url;
        }
        return url.StartsWith('/') ? host + url : $"{host}/{url}";
    }

}
