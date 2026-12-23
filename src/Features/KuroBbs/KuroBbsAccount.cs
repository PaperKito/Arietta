using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Arietta.Helpers;

namespace Arietta.Features.KuroBbs;

public sealed class KuroBbsAccount
{

    public string Token { get; set; } = "";

    public string Phone { get; set; } = "";

    public string Did { get; set; } = "";

    public string UserId { get; set; } = "";

    public string UserName { get; set; } = "";

    public string RoleId { get; set; } = "";

    public string ServerId { get; set; } = "";

    public string PgrRoleId { get; set; } = "";

    public string PgrServerId { get; set; } = "";

    public bool? HasPgrRole { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public DateTimeOffset PgrRoleCheckedAt { get; set; }

    public string PgrRoleName { get; set; } = "";

    public int PgrLevel { get; set; }

    public string PgrAvatarUrl { get; set; } = "";

    public string RoleName { get; set; } = "";

    public string AvatarUrl { get; set; } = "";

    public string KuroAvatarUrl { get; set; } = "";

    public int Level { get; set; }

    public bool IsValid => !string.IsNullOrWhiteSpace(Token)
        && !string.IsNullOrWhiteSpace(Did)
        && !string.IsNullOrWhiteSpace(UserId)
        && !string.IsNullOrWhiteSpace(RoleId);
}

public static class KuroBbsAccountStore
{
    private const string KeyAccounts = "KuroBbs_Accounts";

    private const string KeyCurrent = "KuroBbs_Current";

    private const string KeyCurrentPgr = "KuroBbs_Current_Pgr";

    private static readonly Microsoft.Extensions.Logging.ILogger Log = AppConfig.GetLogger("KuroBbsAccountStore");

    private static readonly TimeSpan PgrRoleRecheckInterval = TimeSpan.FromMinutes(10);

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };

    private static List<KuroBbsAccount> _accounts = [];

    private static int _currentIndex;

    private static int _pgrIndex;

    public static IReadOnlyList<KuroBbsAccount> Accounts
    {
        get
        {
            EnsureLoaded();
            return _accounts;
        }
    }

    public static int CurrentIndex
    {
        get
        {
            EnsureLoaded();
            return _currentIndex;
        }
    }

    public static int GetIndex(bool pgr)
    {
        EnsureLoaded();
        return Math.Clamp(pgr ? _pgrIndex : _currentIndex, 0, Math.Max(_accounts.Count - 1, 0));
    }

    public static KuroBbsAccount? Load()
    {
        EnsureLoaded();
        return _accounts.Count == 0 ? null : _accounts[Math.Clamp(_currentIndex, 0, _accounts.Count - 1)];
    }

    public static KuroBbsAccount? Load(bool pgr)
    {
        EnsureLoaded();
        if (_accounts.Count == 0)
        {
            return null;
        }
        int idx = Math.Clamp(pgr ? _pgrIndex : _currentIndex, 0, _accounts.Count - 1);
        if (pgr && _accounts[idx].HasPgrRole == false)
        {
            int better = _accounts.FindIndex(a => a.HasPgrRole == true);
            if (better >= 0 && better != idx)
            {
                idx = better;
                _pgrIndex = better;
                AppConfig.SetConfig(KeyCurrentPgr, better.ToString());
            }
        }
        return _accounts[idx];
    }

    public static void SwitchTo(int index, bool pgr)
    {
        EnsureLoaded();
        if (index >= 0 && index < _accounts.Count)
        {
            if (pgr)
            {
                _pgrIndex = index;
                AppConfig.SetConfig(KeyCurrentPgr, index.ToString());
            }
            else
            {
                _currentIndex = index;
                AppConfig.SetConfig(KeyCurrent, index.ToString());
            }
        }
    }

    public static void AddOrUpdate(KuroBbsAccount account, bool setCurrent = true)
    {
        EnsureLoaded();
        int existing = FindAccountIndex(_accounts, account);
        if (existing >= 0)
        {

            if (!ReferenceEquals(_accounts[existing], account))
            {
                MergeInto(_accounts[existing], account);
            }
            if (setCurrent)
            {
                _currentIndex = existing;
                _pgrIndex = existing;
            }
        }
        else
        {
            _accounts.Add(account);
            if (setCurrent)
            {
                _currentIndex = _accounts.Count - 1;
                _pgrIndex = _accounts.Count - 1;
            }
        }
        Persist();
    }

    private static string? Identity(KuroBbsAccount a)
    {
        if (!string.IsNullOrWhiteSpace(a.UserId))
        {
            return "u:" + a.UserId.Trim();
        }
        if (!string.IsNullOrWhiteSpace(a.RoleId))
        {
            return "r:" + a.RoleId.Trim();
        }
        if (!string.IsNullOrWhiteSpace(a.Token))
        {
            return "t:" + a.Token.Trim();
        }
        return null;
    }

    private static int FindAccountIndex(List<KuroBbsAccount> list, KuroBbsAccount account)
    {
        int byRef = list.FindIndex(a => ReferenceEquals(a, account));
        if (byRef >= 0)
        {
            return byRef;
        }
        string? key = Identity(account);
        if (key is not null)
        {
            int byId = list.FindIndex(a => Identity(a) == key);
            if (byId >= 0)
            {
                return byId;
            }
        }
        if (!string.IsNullOrWhiteSpace(account.Token))
        {
            int byToken = list.FindIndex(a => a.Token == account.Token);
            if (byToken >= 0)
            {
                return byToken;
            }
        }
        if (!string.IsNullOrWhiteSpace(account.RoleId))
        {
            return list.FindIndex(a => string.Equals(a.RoleId, account.RoleId, StringComparison.OrdinalIgnoreCase));
        }
        return -1;
    }

    private static void MergeInto(KuroBbsAccount target, KuroBbsAccount incoming)
    {
        target.Token = Pick(incoming.Token, target.Token);
        target.Did = Pick(incoming.Did, target.Did);
        target.Phone = Pick(incoming.Phone, target.Phone);
        target.UserId = Pick(incoming.UserId, target.UserId);
        target.UserName = Pick(incoming.UserName, target.UserName);
        target.RoleId = Pick(incoming.RoleId, target.RoleId);
        target.ServerId = Pick(incoming.ServerId, target.ServerId);
        target.PgrRoleId = Pick(incoming.PgrRoleId, target.PgrRoleId);
        target.PgrServerId = Pick(incoming.PgrServerId, target.PgrServerId);
        target.PgrRoleName = Pick(incoming.PgrRoleName, target.PgrRoleName);
        target.PgrAvatarUrl = Pick(incoming.PgrAvatarUrl, target.PgrAvatarUrl);
        target.RoleName = Pick(incoming.RoleName, target.RoleName);
        target.AvatarUrl = Pick(incoming.AvatarUrl, target.AvatarUrl);
        target.KuroAvatarUrl = Pick(incoming.KuroAvatarUrl, target.KuroAvatarUrl);
        if (incoming.Level > 0)
        {
            target.Level = incoming.Level;
        }
        if (incoming.PgrLevel > 0)
        {
            target.PgrLevel = incoming.PgrLevel;
        }
        target.HasPgrRole = incoming.HasPgrRole ?? target.HasPgrRole;
        if (incoming.PgrRoleCheckedAt > target.PgrRoleCheckedAt)
        {
            target.PgrRoleCheckedAt = incoming.PgrRoleCheckedAt;
        }
    }


    private static string Pick(string newer, string older)
        => !string.IsNullOrWhiteSpace(newer) ? newer : older;

    public static async Task<bool> EnsurePgrRoleAsync(KuroBbsAccount account)
    {
        if (!string.IsNullOrEmpty(account.PgrRoleId))
        {

            if (account.HasPgrRole != true)
            {
                account.HasPgrRole = true;
                AddOrUpdate(account, setCurrent: false);
            }
            return true;
        }
        if (string.IsNullOrEmpty(account.Token))
        {
            return false;
        }

        if (account.HasPgrRole == false
            && DateTimeOffset.UtcNow - account.PgrRoleCheckedAt < PgrRoleRecheckInterval)
        {
            return false;
        }
        var roles = await KuroBbsClient.Instance.SeekGameRoleAsync(account.Token, 2);
        account.PgrRoleCheckedAt = DateTimeOffset.UtcNow;
        Log.LogInformation("PGR character query: code={Code} success={Success} count={Count}",
            roles?.Code, roles?.IsSuccess, roles?.Data?.Count);
        if (roles is { IsSuccess: true, Data: { Count: > 0 } })
        {
            var role = roles.Data.FirstOrDefault(r => string.Equals(r.RoleId, account.PgrRoleId, StringComparison.OrdinalIgnoreCase))
                ?? roles.Data[0];
            account.PgrRoleId = role.RoleId;
            account.PgrServerId = role.ServerId;
            account.PgrRoleName = role.RoleName;
            account.PgrLevel = role.Level;
            account.HasPgrRole = true;

            AddOrUpdate(account, setCurrent: false);
            return true;
        }

        if (roles is { IsSuccess: true })
        {
            account.HasPgrRole = false;
            Log.LogInformation("PGR character query: {Cuid} has no PGR characters, removed from account switch list", account.UserId);
            AddOrUpdate(account, setCurrent: false);
        }
        return false;
    }

    public static async Task EnsurePgrRolesAsync()
    {
        EnsureLoaded();
        foreach (var account in _accounts.ToList())
        {
            try
            {
                await EnsurePgrRoleAsync(account);
            }
            catch
            {

            }
        }
    }


    public static void RemoveAt(int index)
    {
        EnsureLoaded();
        if (index < 0 || index >= _accounts.Count)
        {
            return;
        }
        _accounts.RemoveAt(index);

        _currentIndex = FixIndexAfterRemove(_currentIndex, index);
        _pgrIndex = FixIndexAfterRemove(_pgrIndex, index);
        Persist();
    }

    private static int FixIndexAfterRemove(int currentIndex, int removedIndex)
    {
        if (currentIndex > removedIndex)
        {
            return currentIndex - 1;
        }
        return Math.Min(currentIndex, Math.Max(_accounts.Count - 1, 0));
    }

    public static void Clear()
    {
        _accounts = [];
        _currentIndex = 0;
        _pgrIndex = 0;
        AppConfig.SetConfig(KeyAccounts, null);
        AppConfig.SetConfig(KeyCurrent, null);
        AppConfig.SetConfig(KeyCurrentPgr, null);
    }


    private static void Persist()
    {
        try
        {
            string json = JsonSerializer.Serialize(_accounts, JsonOptions);
            AppConfig.SetConfig(KeyAccounts, DpapiProtector.Protect(json));
            AppConfig.SetConfig(KeyCurrent, _currentIndex.ToString());
            AppConfig.SetConfig(KeyCurrentPgr, _pgrIndex.ToString());
        }
        catch { }
    }

    private static bool _loaded;

    private static void EnsureLoaded()
    {
        if (_loaded)
        {
            return;
        }
        _loaded = true;
        try
        {
            string? protectedJson = AppConfig.GetConfig(KeyAccounts);
            string? json = DpapiProtector.Unprotect(protectedJson ?? "");
            string? currentRaw = AppConfig.GetConfig(KeyCurrent);
            string? pgrRaw = AppConfig.GetConfig(KeyCurrentPgr);
            _ = int.TryParse(currentRaw, out int oldCurrent);
            _ = int.TryParse(pgrRaw, out int oldPgr);
            if (!string.IsNullOrEmpty(json))
            {
                var loaded = JsonSerializer.Deserialize<List<KuroBbsAccount>>(json) ?? [];

                _accounts = [];
                var indexMap = new int[loaded.Count];
                for (int i = 0; i < loaded.Count; i++)
                {
                    int existing = FindAccountIndex(_accounts, loaded[i]);
                    if (existing >= 0)
                    {
                        MergeInto(_accounts[existing], loaded[i]);
                        indexMap[i] = existing;
                    }
                    else
                    {
                        indexMap[i] = _accounts.Count;
                        _accounts.Add(loaded[i]);
                    }
                }
                _currentIndex = MapIndex(indexMap, oldCurrent, _accounts.Count);
                _pgrIndex = MapIndex(indexMap, oldPgr, _accounts.Count);
                if (_accounts.Count != loaded.Count)
                {
                    Persist();
                }
            }
            else
            {
                _currentIndex = 0;
                _pgrIndex = 0;
            }

            if (string.IsNullOrEmpty(pgrRaw))
            {
                _pgrIndex = _currentIndex;
            }
        }
        catch
        {
            _accounts = [];
        }
    }

    private static int MapIndex(int[] map, int oldIndex, int count)
    {
        if (count == 0)
        {
            return 0;
        }
        if (oldIndex < 0 || oldIndex >= map.Length)
        {
            return Math.Clamp(oldIndex, 0, count - 1);
        }
        return Math.Clamp(map[oldIndex], 0, count - 1);
    }
}
