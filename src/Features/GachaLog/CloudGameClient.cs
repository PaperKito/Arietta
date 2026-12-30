using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using Arietta.Helpers;

namespace Arietta.Features.GachaLog;

public static class CloudGameClient
{

    public const string CloudHomePage = "https://mc.kurogames.com/cloud/index.html";

    public const string CloudPlayPage = "https://mc.kurogames.com/cloud/index.html#/";

    public const string CloudApiBase = "https://cloud-game-sh.aki-game.com/";

    public const string CloudCardPoolId = "5c13a63f85465e9fcc0f24d6efb15083";

    public const string CloudServerId = "76402e5b20be2c39f095a152090afddc";

    public const string CloudLanguageCode = "zh-Hans";

    private const string UserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/139.0.0.0 Safari/537.36 Edg/139.0.0.0";

    private static readonly HttpClient Client = SharedHttp.Default;

    public static Task<(GachaParams? Params, string? Error)> TryBuildParamsAsync(IReadOnlyDictionary<string, string> cookies)
    {
        cookies.TryGetValue("token", out string? cloudToken);
        string cookieHeader = string.Join("; ", cookies.Select(kv => $"{kv.Key}={kv.Value}"));
        return TryRequestRecordInfoAsync(cookieHeader, cloudToken, null);
    }

    public static Task<(GachaParams? Params, string? Error)> TryBuildParamsWithCapturedHeadersAsync(
        string? cookieHeader, string? xToken, string? traceId)
    {
        return TryRequestRecordInfoAsync(cookieHeader ?? "", xToken, traceId);
    }

    public static async Task<(GachaParams? Params, string? Error)> TryBuildParamsFromSessionAsync()
    {
        var snapshot = CloudGameSession.TryGetSnapshot();
        if (snapshot is null)
        {
            return (null, Localization.Lang.Instance.CloudGame_ErrNoLogin);
        }
        var result = await TryRequestRecordInfoAsync(snapshot.Cookie ?? "", snapshot.XToken, snapshot.TraceId);
        if (result.Params is null)
        {

            CloudGameSession.Clear();
        }
        return result;
    }

    public static async Task<(GachaParams? Params, string? Error)> TryBuildParamsFromSavedLoginAsync(string? targetPlayerId = null)
    {
        var candidates = PickCandidates(targetPlayerId);
        if (candidates.Count == 0)
        {
            return (null, Localization.Lang.Instance.CloudGame_ErrNoLogin);
        }
        string? lastError = null;
        foreach (var saved in candidates)
        {
            var (xToken, loginError) = await TryLoginAsync(saved);
            if (xToken is null)
            {
                lastError = loginError;
                continue;
            }
            var (parameters, error, code) = await RequestRecordInfoCoreAsync("", xToken, null);
            if (parameters is not null)
            {

                CloudGameLoginStore.UpdatePlayerId(saved.Cuid, parameters.PlayerId);
                if (targetPlayerId is null || parameters.PlayerId == targetPlayerId)
                {
                    return (parameters, null);
                }

                lastError = error;
            }
            else if (code != 0)
            {

                CloudGameLoginStore.Clear(saved.Cuid);
                lastError = error;
            }
            else
            {
                lastError = error;
            }
        }

        return (null, lastError ?? Localization.Lang.Instance.CloudGame_ErrNoLogin);
    }

    private static List<SavedCloudLogin> PickCandidates(string? targetPlayerId)
    {
        var all = CloudGameLoginStore.GetAll();
        if (targetPlayerId is null)
        {
            return all.Count > 0 ? new List<SavedCloudLogin> { all[0] } : new List<SavedCloudLogin>();
        }
        var exact = all.FirstOrDefault(x => x.PlayerId == targetPlayerId);
        if (exact is not null)
        {
            return new List<SavedCloudLogin> { exact };
        }

        return all.Where(x => string.IsNullOrEmpty(x.PlayerId)).ToList();
    }

    private static async Task<(string? Token, string? Error)> TryLoginAsync(SavedCloudLogin saved)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, CloudApiBase + "Login/Login");
        var headers = request.Headers;
        headers.Accept.ParseAdd("application/json");
        headers.TryAddWithoutValidation("Origin", "https://mc.kurogames.com");
        headers.TryAddWithoutValidation("Referer", CloudHomePage);
        headers.TryAddWithoutValidation("x-os", "web");
        headers.TryAddWithoutValidation("x-b3-traceid", Guid.NewGuid().ToString("N"));
        var body = new
        {
            loginType = 1,
            userId = saved.Cuid,
            userName = saved.Username,
            token = saved.Token,
            deviceId = Guid.NewGuid().ToString("D"),
            platform = "web",
            appVersion = "3.4.0",
        };
        request.Content = new StringContent(JsonSerializer.Serialize(body), System.Text.Encoding.UTF8, "application/json");
        try
        {
            using var response = await Client.SendAsync(request);
            string text = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode)
            {
                if ((int)response.StatusCode is 401 or 403)
                {
                    CloudGameLoginStore.Clear(saved.Cuid);
                }
                return (null, string.Format(Localization.Lang.Instance.CloudGame_ErrHttp, (int)response.StatusCode));
            }
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            int code = root.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetInt32() : -1;
            if (code != 0)
            {

                CloudGameLoginStore.Clear(saved.Cuid);
                string msg = root.TryGetProperty("msg", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : null;
                return (null, string.Format(Localization.Lang.Instance.CloudGame_ErrCode, code, msg ?? Truncate(text)));
            }
            if (root.TryGetProperty("data", out var data) && data.TryGetProperty("token", out var t) && t.ValueKind == JsonValueKind.String)
            {
                return (t.GetString(), null);
            }
            return (null, string.Format(Localization.Lang.Instance.CloudGame_ErrEmpty, Truncate(text)));
        }
        catch (Exception e)
        {
            return (null, string.Format(Localization.Lang.Instance.CloudGame_ErrRequest, e.Message));
        }
    }

    private static async Task<(GachaParams? Params, string? Error)> TryRequestRecordInfoAsync(
        string cookieHeader, string? xToken, string? traceId)
    {
        var (parameters, error, _) = await RequestRecordInfoCoreAsync(cookieHeader, xToken, traceId);
        return (parameters, error);
    }

    private static async Task<(GachaParams? Params, string? Error, int Code)> RequestRecordInfoCoreAsync(
        string cookieHeader, string? xToken, string? traceId)
    {
        if (string.IsNullOrWhiteSpace(cookieHeader) && string.IsNullOrWhiteSpace(xToken))
        {
            return (null, Localization.Lang.Instance.CloudGame_ErrNoLogin, 0);
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, CloudApiBase + "Message/GameRecordInfo");
        var headers = request.Headers;
        headers.Accept.ParseAdd("application/json");
        headers.Accept.ParseAdd("text/plain");
        headers.AcceptLanguage.ParseAdd("zh-CN,zh;q=0.9");
        headers.Referrer = new Uri(CloudHomePage);
        if (!string.IsNullOrEmpty(cookieHeader))
        {
            headers.TryAddWithoutValidation("Cookie", cookieHeader);
        }
        headers.TryAddWithoutValidation("Origin", "https://mc.kurogames.com");
        headers.TryAddWithoutValidation("x-os", "web");
        if (!string.IsNullOrEmpty(xToken))
        {
            headers.TryAddWithoutValidation("x-token", xToken);
        }
        headers.TryAddWithoutValidation("x-b3-traceid",
            string.IsNullOrEmpty(traceId) ? Guid.NewGuid().ToString("N") : traceId);

        string body;
        try
        {
            using var response = await Client.SendAsync(request);
            if (!response.IsSuccessStatusCode)
            {
                return (null, string.Format(Localization.Lang.Instance.CloudGame_ErrHttp, (int)response.StatusCode), 0);
            }
            body = await response.Content.ReadAsStringAsync();
        }
        catch (Exception e)
        {
            return (null, string.Format(Localization.Lang.Instance.CloudGame_ErrRequest, e.Message), 0);
        }

        CloudRecordResponse? model;
        try
        {
            model = JsonSerializer.Deserialize<CloudRecordResponse>(body, JsonOpts.CaseInsensitive);
        }
        catch (JsonException)
        {
            return (null, string.Format(Localization.Lang.Instance.CloudGame_ErrParse, Truncate(body)), 0);
        }
        if (model is null)
        {
            return (null, string.Format(Localization.Lang.Instance.CloudGame_ErrEmpty, Truncate(body)), 0);
        }
        if (model.Code != 0 || model.Data is null || string.IsNullOrEmpty(model.Data.RecordId))
        {
            return (null, string.Format(Localization.Lang.Instance.CloudGame_ErrCode, model.Code, model.Msg ?? Truncate(body)), model.Code);
        }

        var parameters = new GachaParams
        {
            PlayerId = model.Data.PlayerId.ToString(),
            RecordId = model.Data.RecordId,
            CardPoolId = CloudCardPoolId,
            CardPoolType = "1",
            ServerId = CloudServerId,
            LanguageCode = CloudLanguageCode,
        };
        return (parameters, null, 0);
    }


    private static string Truncate(string s) => s.Length <= 120 ? s : s[..120] + "…";
}

public class CloudRecordResponse
{
    [JsonPropertyName("code")]
    public int Code { get; set; }

    [JsonPropertyName("msg")]
    public string? Msg { get; set; }

    [JsonPropertyName("data")]
    public CloudRecordData? Data { get; set; }
}


public class CloudRecordData
{
    [JsonPropertyName("playerId")]
    public long PlayerId { get; set; }

    [JsonPropertyName("recordId")]
    public string RecordId { get; set; } = "";
}
