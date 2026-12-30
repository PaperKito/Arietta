using Microsoft.Extensions.Logging;
using Microsoft.Web.WebView2.Core;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace Arietta.Features.GachaLog;

public static class CloudGameLoginStore
{
    private static readonly string FilePath = Path.Combine(AppConfig.LocalFolder, "cloudgame_logins.json");

    private static readonly string LegacyFilePath = Path.Combine(AppConfig.LocalFolder, "cloudgame_login.json");
    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private static Dictionary<string, SavedCloudLogin>? _cache;
    private static DateTime _lastReadUtc;

    public static event Action? Changed;

    public static bool HasAnyValidLogin => Load().Count > 0;

    public static bool HasValidLoginFor(string? playerId) =>
        !string.IsNullOrWhiteSpace(playerId) && TryGetByPlayerId(playerId) is not null;

    public static IReadOnlyList<SavedCloudLogin> GetAll() =>
        Load().Values.OrderByDescending(x => x.SavedAtUtc).ToArray();

    public static SavedCloudLogin? TryGetByCuid(string? cuid)
    {
        if (string.IsNullOrWhiteSpace(cuid)) return null;
        return Load().TryGetValue(cuid, out var data) ? data : null;
    }

    public static SavedCloudLogin? TryGetByPlayerId(string? playerId)
    {
        if (string.IsNullOrWhiteSpace(playerId)) return null;
        return Load().Values.FirstOrDefault(x => x.PlayerId == playerId);
    }

    private static Dictionary<string, SavedCloudLogin> Load()
    {
        lock (Gate)
        {
            if (_cache is not null) return _cache;
        }
        var map = new Dictionary<string, SavedCloudLogin>();
        try
        {
            if (File.Exists(FilePath))
            {
                var list = JsonSerializer.Deserialize<List<SavedCloudLogin>>(File.ReadAllText(FilePath), JsonOptions);
                if (list is not null)
                {
                    foreach (var item in list)
                    {
                        if (!string.IsNullOrWhiteSpace(item.Cuid) && !string.IsNullOrWhiteSpace(item.Token))
                        {
                            map[item.Cuid] = item;
                        }
                    }
                }
            }
            else if (File.Exists(LegacyFilePath))
            {

                var legacy = JsonSerializer.Deserialize<SavedCloudLogin>(File.ReadAllText(LegacyFilePath), JsonOptions);
                if (legacy is not null && !string.IsNullOrWhiteSpace(legacy.Cuid) && !string.IsNullOrWhiteSpace(legacy.Token))
                {
                    map[legacy.Cuid] = legacy;
                    Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                    File.WriteAllText(FilePath, JsonSerializer.Serialize(map.Values.ToList()));
                }
            }
        }
        catch (Exception e)
        {
            AppConfig.GetLogger<SavedCloudLogin>().LogWarning(e, "Failed to load cloud game logins");
        }
        lock (Gate)
        {
            _cache = map;
        }
        return map;
    }

    private static void Persist()
    {
        var map = Load();
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(map.Values.ToList()));
    }

    public static void Save(string token, string cuid, string? username)
    {
        if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(cuid))
        {
            return;
        }
        var map = Load();
        lock (Gate)
        {
            if (map.TryGetValue(cuid, out var existing)
                && existing.Token == token && existing.Username == (username ?? ""))
            {
                return;
            }

            string playerId = existing?.PlayerId ?? "";
            var data = new SavedCloudLogin
            {
                Token = token,
                Cuid = cuid,
                Username = username ?? "",
                PlayerId = playerId,
                SavedAtUtc = DateTime.UtcNow,
            };
            map[cuid] = data;
            try
            {
                Persist();
            }
            catch (Exception e)
            {
                AppConfig.GetLogger<SavedCloudLogin>().LogWarning(e, "Failed to save cloud game login");
                return;
            }
        }
        Changed?.Invoke();
    }

    public static void UpdatePlayerId(string cuid, string playerId)
    {
        if (string.IsNullOrWhiteSpace(cuid) || string.IsNullOrWhiteSpace(playerId))
        {
            return;
        }
        var map = Load();
        lock (Gate)
        {
            if (!map.TryGetValue(cuid, out var data) || data.PlayerId == playerId)
            {
                return;
            }
            data.PlayerId = playerId;
            try
            {
                Persist();
            }
            catch (Exception e)
            {
                AppConfig.GetLogger<SavedCloudLogin>().LogWarning(e, "Failed to save cloud game player id");
                return;
            }
        }
        Changed?.Invoke();
    }

    public static void Clear(string cuid)
    {
        if (string.IsNullOrWhiteSpace(cuid))
        {
            return;
        }
        var map = Load();
        lock (Gate)
        {
            if (!map.Remove(cuid))
            {
                return;
            }
            try
            {
                Persist();
            }
            catch (Exception e)
            {
                AppConfig.GetLogger<SavedCloudLogin>().LogWarning(e, "Failed to clear cloud game login");
                return;
            }
        }
        Changed?.Invoke();
    }

    public static async Task SaveFromWebviewAsync(CoreWebView2 core, bool force = false)
    {

        lock (Gate)
        {
            if (!force && (DateTime.UtcNow - _lastReadUtc) < TimeSpan.FromSeconds(3))
            {
                return;
            }
            _lastReadUtc = DateTime.UtcNow;
        }
        try
        {
            string raw = await core.ExecuteScriptAsync("localStorage.getItem('useMcCloudGameAppStore')");
            string? json = JsonSerializer.Deserialize<string>(raw);
            if (string.IsNullOrWhiteSpace(json))
            {
                return;
            }
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("sdkLoginInfo", out var sdk) || sdk.ValueKind != JsonValueKind.Object)
            {
                return;
            }
            string? token = ReadString(sdk, "token");
            string? cuid = ReadString(sdk, "cuid");
            string? username = ReadString(sdk, "username");
            if (!string.IsNullOrWhiteSpace(token) && !string.IsNullOrWhiteSpace(cuid))
            {
                Save(token, cuid, username);
            }
        }
        catch (Exception e)
        {
            AppConfig.GetLogger<SavedCloudLogin>().LogWarning(e, "Failed to read cloud game login from WebView2");
        }
    }

    private static string? ReadString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}

public sealed class SavedCloudLogin
{
    [JsonPropertyName("token")]
    public string Token { get; set; } = "";

    [JsonPropertyName("cuid")]
    public string Cuid { get; set; } = "";

    [JsonPropertyName("username")]
    public string Username { get; set; } = "";

    [JsonPropertyName("playerId")]
    public string PlayerId { get; set; } = "";

    [JsonPropertyName("savedAtUtc")]
    public DateTime SavedAtUtc { get; set; }
}
