using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Arietta.Helpers;

namespace Arietta.Features.GachaLog;

public static class GachaNameService
{
    private const string RawBaseUrl = "https://raw.githubusercontent.com/wuwatracker/i18n/master/";

    private static readonly (string Source, string Code)[] Languages =
    [
        ("en", "en"), ("zh-CN", "zh-Hans"), ("zh-TW", "zh-Hant"),
        ("ja", "ja"), ("ko", "ko"), ("fr", "fr"), ("es", "es"),
        ("pt", "pt-BR"), ("th", "th"),
    ];

    private static readonly Dictionary<string, Dictionary<string, string>> ManualFixes =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["Blooming Jadehaven"] = new(StringComparer.OrdinalIgnoreCase)
            {
                ["zh-Hans"] = "玉阙玄华", ["zh-Hant"] = "玉闕玄華",
            },
            ["Unspoken Rue"] = new(StringComparer.OrdinalIgnoreCase)
            {
                ["zh-Hans"] = "沉冥", ["zh-Hant"] = "沉冥",
            },
            ["Suoming"] = new(StringComparer.OrdinalIgnoreCase) { ["zh-Hans"] = "锁瞑" },

            ["Lily"] = new(StringComparer.OrdinalIgnoreCase) { ["zh-Hant"] = "莉莉" },
        };

    private static readonly Dictionary<string, Dictionary<string, string>> ManualFixesByKey =
        BuildManualFixesByKey();

    private static readonly HttpClient Http = SharedHttp.Default;

    private static readonly string CacheFolder = Path.Combine(AppConfig.LocalFolder, "GachaNames");

    private static readonly string CacheFile = Path.Combine(CacheFolder, "i18n.json");

    private static readonly TimeSpan CacheLifetime = TimeSpan.FromHours(24);

    private static readonly SemaphoreSlim RefreshLock = new(1, 1);

    private static volatile Dictionary<string, Dictionary<string, string>>? _items;

    private static DateTime _fetchedAt;

    private static int _refreshing;

    private static Dictionary<string, Dictionary<string, string>> BuildManualFixesByKey()
    {
        var result = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach ((string key, Dictionary<string, string> byLanguage) in ManualFixes)
        {
            result[GachaNameTable.Normalize(key)] = byLanguage;
        }
        return result;
    }

    public static string? Lookup(string? storedName, string targetCode)
    {
        if (string.IsNullOrWhiteSpace(storedName) || string.IsNullOrWhiteSpace(targetCode))
        {
            return null;
        }
        string key = GachaNameTable.Normalize(storedName);

        if (ManualFixesByKey.TryGetValue(key, out Dictionary<string, string>? fixedNames))
        {
            foreach ((string code, string name) in fixedNames)
            {
                if (string.Equals(code, targetCode, StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(name))
                {
                    return name;
                }
            }
        }
        Dictionary<string, Dictionary<string, string>> items = _items ??= LoadDisk() ?? [];
        if (!items.TryGetValue(key, out Dictionary<string, string>? byLanguage))
        {
            return null;
        }
        foreach ((string code, string name) in byLanguage)
        {
            if (string.Equals(code, targetCode, StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(name))
            {
                return name;
            }
        }
        return null;
    }

    public static async Task<bool> RefreshAsync(bool force = false, CancellationToken ct = default)
    {
        if (Interlocked.Exchange(ref _refreshing, 1) != 0)
        {
            return false;
        }
        bool lockTaken = false;
        try
        {
            await RefreshLock.WaitAsync(ct).ConfigureAwait(false);
            lockTaken = true;
            if (!force && !NeedsRefresh())
            {
                return false;
            }

            Dictionary<string, Dictionary<string, string>>? fresh = await FetchAsync(ct).ConfigureAwait(false);
            if (fresh is null)
            {
                return false;
            }
            Dictionary<string, Dictionary<string, string>> old = _items ?? LoadDisk() ?? [];
            bool changed = !SameItems(old, fresh);
            _items = fresh;
            _fetchedAt = DateTime.UtcNow;
            TrySaveDisk(fresh);
            return changed;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return false;
        }
        catch
        {

            return false;
        }
        finally
        {
            if (lockTaken)
            {
                RefreshLock.Release();
            }
            Interlocked.Exchange(ref _refreshing, 0);
        }
    }


    private static bool NeedsRefresh()
    {
        return _items is null || DateTime.UtcNow - _fetchedAt > CacheLifetime;
    }


    private static async Task<Dictionary<string, Dictionary<string, string>>?> FetchAsync(CancellationToken ct)
    {
        var result = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach ((string source, string code) in Languages)
        {
            ct.ThrowIfCancellationRequested();
            string json = await Http.GetStringAsync(RawBaseUrl + source + ".json", ct).ConfigureAwait(false);
            I18nFile? file = JsonSerializer.Deserialize<I18nFile>(json, JsonOpts.CaseInsensitive);
            Dictionary<string, string?>? items = file?.Domain?.Name?.Items;
            if (items is null)
            {
                continue;
            }
            foreach ((string key, string? name) in items)
            {
                if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }
                string normalized = GachaNameTable.Normalize(key);
                if (!result.TryGetValue(normalized, out Dictionary<string, string>? byLanguage))
                {
                    byLanguage = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    result[normalized] = byLanguage;
                }
                byLanguage[code] = name.Trim();
            }
        }
        ApplyManualFixes(result);
        return result.Count > 0 ? result : null;
    }

    private static void ApplyManualFixes(Dictionary<string, Dictionary<string, string>> items)
    {
        foreach ((string key, Dictionary<string, string> fixedNames) in ManualFixesByKey)
        {
            if (!items.TryGetValue(key, out Dictionary<string, string>? byLanguage))
            {
                byLanguage = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                items[key] = byLanguage;
            }
            foreach ((string code, string name) in fixedNames)
            {
                byLanguage[code] = name;
            }
        }
    }


    private static bool SameItems(Dictionary<string, Dictionary<string, string>> left,
                                  Dictionary<string, Dictionary<string, string>> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }
        foreach ((string key, Dictionary<string, string> byLanguage) in left)
        {
            if (!right.TryGetValue(key, out Dictionary<string, string>? other) || byLanguage.Count != other.Count)
            {
                return false;
            }
            foreach ((string code, string name) in byLanguage)
            {
                if (!other.TryGetValue(code, out string? value) || !string.Equals(name, value, StringComparison.Ordinal))
                {
                    return false;
                }
            }
        }
        return true;
    }


    private static Dictionary<string, Dictionary<string, string>>? LoadDisk()
    {
        try
        {
            if (!File.Exists(CacheFile))
            {
                return null;
            }
            using FileStream stream = File.OpenRead(CacheFile);
            CacheFileModel? model = JsonSerializer.Deserialize<CacheFileModel>(stream, JsonOpts.CaseInsensitive);
            if (model?.Items is null)
            {
                return null;
            }
            var result = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
            foreach ((string key, Dictionary<string, string>? byLanguage) in model.Items)
            {
                if (string.IsNullOrWhiteSpace(key) || byLanguage is null)
                {
                    continue;
                }
                result[GachaNameTable.Normalize(key)] =
                    new Dictionary<string, string>(byLanguage, StringComparer.OrdinalIgnoreCase);
            }
            _fetchedAt = model.FetchedAt;
            return result.Count > 0 ? result : null;
        }
        catch
        {
            return null;
        }
    }


    private static void TrySaveDisk(Dictionary<string, Dictionary<string, string>> items)
    {
        try
        {
            Directory.CreateDirectory(CacheFolder);
            var model = new CacheFileModel { FetchedAt = _fetchedAt, Items = items };
            using FileStream stream = File.Create(CacheFile);
            JsonSerializer.Serialize(stream, model, JsonOpts.CaseInsensitive);
        }
        catch
        {

        }
    }


    internal sealed class CacheFileModel
    {
        [JsonPropertyName("fetchedAt")]
        public DateTime FetchedAt { get; set; }

        [JsonPropertyName("items")]
        public Dictionary<string, Dictionary<string, string>>? Items { get; set; }
    }


    internal sealed class I18nFile
    {
        [JsonPropertyName("domain")]
        public I18nDomain? Domain { get; set; }

        internal sealed class I18nDomain
        {
            [JsonPropertyName("name")]
            public I18nName? Name { get; set; }
        }

        internal sealed class I18nName
        {
            [JsonPropertyName("items")]
            public Dictionary<string, string?>? Items { get; set; }
        }
    }
}
