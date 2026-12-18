using Arietta.Core;
using Arietta.Helpers;
using Microsoft.Extensions.Logging;
using System;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Arietta.Features.GamePacks;

public static class GamePackCommunityAutoSignService
{

    private const string PrefixDone = "GamePack_CommunityAutoSign_Last_";

    private static readonly ILogger Log = AppConfig.GetLogger("GamePackCommunityAutoSign");

    private static int _running;

    private static string Today => DateTime.Now.ToString("yyyyMMdd");

    public static async Task RunDailyOnceAsync()
    {

        if (Interlocked.Exchange(ref _running, 1) == 1)
        {
            return;
        }
        try
        {
            var packs = GamePackService.Packs
                .Where(p => p.Capabilities.CommunityAutoSign)
                .ToList();
            bool ran = false;
            string? failures = null;
            foreach (GamePack pack in packs)
            {
                string doneKey = PrefixDone + PackCommunityPage.Sanitize(pack.Id);
                if (AppConfig.GetConfig(doneKey) == Today)
                {
                    continue;
                }

                if (AppConfig.GetConfig(PackCommunitySectionPage.ToggleKey(pack.Id, "auto")) == "0")
                {
                    continue;
                }
                string credential = PackCommunityPage.ReadCredential(pack);
                if (string.IsNullOrWhiteSpace(credential))
                {
                    continue;
                }
                ran = true;
                try
                {
                    JsonElement result = await GamePackService.RunProviderAsync(
                        pack, "community-action",

                        new { action = "signin", credential, server = pack.ServerCode }, 60);
                    bool ok = result.ValueKind == JsonValueKind.Object
                        && result.TryGetProperty("ok", out JsonElement okEl)
                        && okEl.ValueKind == JsonValueKind.True;
                    string message = "";
                    if (result.ValueKind == JsonValueKind.Object
                        && result.TryGetProperty("message", out JsonElement msgEl)
                        && msgEl.ValueKind == JsonValueKind.String)
                    {
                        message = msgEl.GetString() ?? "";
                    }
                    if (ok)
                    {
                        AppConfig.SetConfig(doneKey, Today);
                        Log.LogInformation("Pack auto sign-in ok: {Pack} {Message}", pack.Id, message);
                    }
                    else
                    {
                        failures = (failures is null ? "" : failures + "；")
                            + $"{pack.DisplayName}：{(string.IsNullOrEmpty(message) ? "签到失败" : message)}";
                        Log.LogWarning("Pack auto sign-in failed: {Pack} {Message}", pack.Id, message);
                    }
                }
                catch (Exception ex)
                {

                    Log.LogWarning(ex, "Pack auto sign-in exception: {Pack}", pack.Id);
                    failures = (failures is null ? "" : failures + "；") + $"{pack.DisplayName}：{ex.Message}";
                }
            }

            if (!ran)
            {
                return;
            }

            await Task.Delay(2000);
            if (failures is not null)
            {
                InAppToast.MainWindow?.Error("游戏包自动签到失败", failures);
            }
            else
            {
                InAppToast.MainWindow?.Success("每日签到完成");
            }
        }
        finally
        {
            Interlocked.Exchange(ref _running, 0);
        }
    }
}
