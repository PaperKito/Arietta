using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Arietta.Core;

public enum GameBiz
{
    WutheringWaves = 0,
    WutheringWavesGlobal = 1,
    WutheringWavesBilibili = 2,
    PunishingGrayRaven = 3,
    PunishingGrayRavenGlobal,
    PunishingGrayRavenKorea,
    PunishingGrayRavenJapan,
    PunishingGrayRavenTaiwan,

    External = 100,
}

public static class GameBizExtensions
{

    public static bool IsPunishingGrayRaven(this GameBiz biz)
    {
        return biz is GameBiz.PunishingGrayRaven
            or GameBiz.PunishingGrayRavenGlobal
            or GameBiz.PunishingGrayRavenKorea
            or GameBiz.PunishingGrayRavenJapan
            or GameBiz.PunishingGrayRavenTaiwan;
    }

    public static bool IsOverseas(this GameBiz biz)
    {
        return biz is GameBiz.WutheringWavesGlobal
            or GameBiz.PunishingGrayRavenGlobal
            or GameBiz.PunishingGrayRavenKorea
            or GameBiz.PunishingGrayRavenJapan
            or GameBiz.PunishingGrayRavenTaiwan;
    }

    public static GameBiz GetBaseBiz(this GameBiz biz)
    {
        if (biz.IsPunishingGrayRaven())
        {
            return GameBiz.PunishingGrayRaven;
        }
        return biz is GameBiz.WutheringWavesGlobal or GameBiz.WutheringWavesBilibili
            ? GameBiz.WutheringWaves
            : biz;
    }
}

public static class GameRegistry
{

    public record GameEntry(
        GameBiz Biz,
        string Name,
        bool HasGachaPage)
    {

        public string? PackId { get; init; }

        public GamePack? Pack { get; init; }

        public string Key => PackId is null ? Biz.ToString() : $"{nameof(GameBiz.External)}:{PackId}";

        public bool IsExternal => PackId is not null;

        public string ShortName => Pack is { } pack
            ? pack.ServerShortName
            : Biz switch
        {
            GameBiz.WutheringWaves => Localization.Lang.Instance.GameBiz_ShortCn,
            GameBiz.WutheringWavesGlobal => Localization.Lang.Instance.GameBiz_ShortGlobal,
            GameBiz.WutheringWavesBilibili => Localization.Lang.Instance.GameBiz_ShortBilibili,
            GameBiz.PunishingGrayRaven => Localization.Lang.Instance.GameBiz_ShortPgr,
            GameBiz.PunishingGrayRavenGlobal => Localization.Lang.Instance.GameBiz_ShortGlobal,
            GameBiz.PunishingGrayRavenKorea => Localization.Lang.Instance.GameBiz_ShortKorea,
            GameBiz.PunishingGrayRavenJapan => Localization.Lang.Instance.GameBiz_ShortJapan,
            GameBiz.PunishingGrayRavenTaiwan => Localization.Lang.Instance.GameBiz_ShortTaiwan,
            _ => Name,
        };

        public string GameIconPath => Pack?.IconPath is { Length: > 0 } packIcon ? packIcon : Biz switch
        {
            GameBiz.PunishingGrayRaven or GameBiz.PunishingGrayRavenGlobal or GameBiz.PunishingGrayRavenKorea
                or GameBiz.PunishingGrayRavenJapan or GameBiz.PunishingGrayRavenTaiwan
                => "ms-appx:///Assets/Image/Game/gameicon_pgr.png",
            GameBiz.WutheringWavesGlobal => "ms-appx:///Assets/Image/Game/gameicon_wuwa.png",
            _ => "ms-appx:///Assets/Image/Game/gameicon_wuwa.png",
        };

        public string? ServerIconPath => Pack?.ServerIconPath
            ?? (IsExternal ? null : Biz switch
            {
                GameBiz.WutheringWavesBilibili => "ms-appx:///Assets/Image/Game/gameicon_bilibili.png",
                _ => null,
            });

        public string ServerCode => Pack?.ServerIconPath is not null
            ? ""
            : (Pack?.ServerCode ?? Biz switch
            {
                GameBiz.WutheringWaves => "CN",
                GameBiz.WutheringWavesGlobal => "GL",
                GameBiz.PunishingGrayRaven => "CN",
                GameBiz.PunishingGrayRavenGlobal => "GL",
                GameBiz.PunishingGrayRavenKorea => "KR",
                GameBiz.PunishingGrayRavenJapan => "JP",
                GameBiz.PunishingGrayRavenTaiwan => "TW",
                _ => "",
            });

        public string[] ExeNames => Pack is { } pack
            ? pack.ExeNames
            : Biz switch
        {
            GameBiz.PunishingGrayRaven or GameBiz.PunishingGrayRavenGlobal or GameBiz.PunishingGrayRavenKorea
                or GameBiz.PunishingGrayRavenJapan or GameBiz.PunishingGrayRavenTaiwan
                => new[] { "PGR.exe", "Client-Win64-Shipping.exe" },
            _ => new[] { "Client-Win64-Shipping.exe", "Wuthering Waves.exe" },
        };

        public string[] MarkerDirs => Pack is { MarkerDirs.Length: > 0 } p ? p.MarkerDirs : Biz switch
        {
            GameBiz.PunishingGrayRaven => new[] { "Punishing Gray Raven" },

            GameBiz.PunishingGrayRavenGlobal or GameBiz.PunishingGrayRavenKorea
                or GameBiz.PunishingGrayRavenJapan or GameBiz.PunishingGrayRavenTaiwan
                => Array.Empty<string>(),
            _ => new[] { "Wuthering Waves" },
        };

        public string DefaultInstallDirName => Pack?.Id ?? Biz switch
        {
            GameBiz.WutheringWavesGlobal => "Wuthering Waves Global",
            GameBiz.WutheringWavesBilibili => "Wuthering Waves bilibili",
            GameBiz.PunishingGrayRaven or GameBiz.PunishingGrayRavenGlobal or GameBiz.PunishingGrayRavenKorea
                or GameBiz.PunishingGrayRavenJapan or GameBiz.PunishingGrayRavenTaiwan
                => "Punishing Gray Raven",
            _ => "Wuthering Waves",
        };

        public string[] RegistryKeys => Pack is { RegistryKeys.Length: > 0 } p ? p.RegistryKeys : Biz switch
        {
            GameBiz.WutheringWaves => new[]
            {
                @"HKEY_CURRENT_USER\Software\kurogame\KRLauncher\Aki_G152_default_10003",
                @"HKEY_CURRENT_USER\Software\Kuro Games\Wuthering Waves",
                @"HKEY_LOCAL_MACHINE\SOFTWARE\Wuthering Waves",
                @"HKEY_LOCAL_MACHINE\SOFTWARE\KuroGames\Wuthering Waves",
            },
            GameBiz.WutheringWavesBilibili => new[]
            {
                @"HKEY_CURRENT_USER\Software\kurogame\KRLauncher\Aki_G152_default_10004",
            },
            GameBiz.WutheringWavesGlobal => new[]
            {
                @"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\KRInstall Wuthering Waves Overseas",
                @"HKEY_CURRENT_USER\Software\Kuro Games\Wuthering Waves",
            },
            GameBiz.PunishingGrayRaven => new[]
            {
                @"HKEY_CURRENT_USER\Software\kurogame\KRLauncher\Haru_G148_default_10012",
                @"HKEY_CURRENT_USER\Software\Kuro Games\Punishing Gray Raven",
                @"HKEY_LOCAL_MACHINE\SOFTWARE\KuroGames\Punishing Gray Raven",
                @"HKEY_LOCAL_MACHINE\SOFTWARE\Punishing Gray Raven",
            },

            GameBiz.PunishingGrayRavenGlobal or GameBiz.PunishingGrayRavenKorea
                or GameBiz.PunishingGrayRavenJapan or GameBiz.PunishingGrayRavenTaiwan
                => Array.Empty<string>(),
            _ => Array.Empty<string>(),
        };

        public string? DirHint => IsExternal ? null : Biz switch
        {
            GameBiz.WutheringWavesGlobal => "global",
            GameBiz.WutheringWavesBilibili => "bilibili",
            _ => null,
        };
    }

    public static string KeyOf(GameEntry? entry, GameBiz biz) => entry?.Key ?? biz.ToString();

    public static GameEntry? FindEntryByKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return null;
        }
        GameEntry? entry = FindEntry(key);
        if (entry is not null)
        {
            return entry;
        }
        return Enum.TryParse<GameBiz>(key, true, out var biz)
            ? Games.FirstOrDefault(g => g.Biz == biz && !g.IsExternal)
            : null;
    }

    public static string? GetConfiguredExePath(GameEntry? entry)
    {
        if (entry?.Pack is { } pack)
        {

            return !string.IsNullOrWhiteSpace(pack.ExePath) && File.Exists(pack.ExePath) ? pack.ExePath : null;
        }
        return entry is null ? null : GetConfiguredExePath(entry.Biz);
    }

    public static GameEntry[] Games => _games ??= BuildGames();

    private static GameEntry[]? _games;

    public static Func<IEnumerable<GameEntry>>? ExternalEntriesProvider { get; set; }

    public static void Invalidate()
    {
        _games = null;
        _groups = null;
    }


    private static GameEntry[] BuildGames()
    {
        var list = new List<GameEntry>
        {
            new(GameBiz.WutheringWaves, Localization.Lang.Instance.GameBiz_WuwaCn, true),
            new(GameBiz.WutheringWavesGlobal, Localization.Lang.Instance.GameBiz_WuwaGlobal, true),
            new(GameBiz.WutheringWavesBilibili, Localization.Lang.Instance.GameBiz_WuwaBilibili, true),
            new(GameBiz.PunishingGrayRaven, Localization.Lang.Instance.GameBiz_Pgr, false),
            new(GameBiz.PunishingGrayRavenGlobal, Localization.Lang.Instance.GameBiz_PgrGlobal, false),
            new(GameBiz.PunishingGrayRavenKorea, Localization.Lang.Instance.GameBiz_PgrKorea, false),
            new(GameBiz.PunishingGrayRavenJapan, Localization.Lang.Instance.GameBiz_PgrJapan, false),
            new(GameBiz.PunishingGrayRavenTaiwan, Localization.Lang.Instance.GameBiz_PgrTaiwan, false),
        };
        if (ExternalEntriesProvider is { } provider)
        {
            try
            {
                list.AddRange(provider());
            }
            catch
            {

            }
        }
        return list.ToArray();
    }

    public static GameEntry GetEntry(GameBiz biz)
    {
        foreach (var g in Games)
        {
            if (g.Biz == biz)
            {
                return g;
            }
        }
        return Games[0];
    }

    public static GameEntry? FindEntry(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return null;
        }
        foreach (var g in Games)
        {
            if (string.Equals(g.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                return g;
            }
        }
        return null;
    }

    public record GameGroup(
        string Game,
        GameEntry[] Servers,
        string? PanoramaPath = null,
        string? CardFrontPath = null,
        string? CardBackPath = null,
        string? LogoPath = null,
        string? Intro = null);

    public static GameGroup[] Groups => _groups ??= BuildGroups();

    private static GameGroup[]? _groups;

    private static GameGroup[] BuildGroups()
    {
        var groups = new List<GameGroup>
        {

            new(Localization.Lang.Instance.GameBiz_Wuwa, new[]
            {
                Games[1],
                Games[0],
                Games[2],
            }),
            new(Localization.Lang.Instance.GameBiz_Pgr, new[]
            {
                Games[3],
                Games[4],
                Games[5],
                Games[6],
                Games[7],
            }),
        };

        foreach (IGrouping<string, GameEntry> byPack in Games.Where(g => g.IsExternal)
                     .GroupBy(g => string.IsNullOrEmpty(g.Pack!.GroupId) ? g.Pack!.Id : g.Pack!.GroupId))
        {
            GameEntry[] servers = byPack.ToArray();
            GamePack pack = servers[0].Pack!;

            string logo = ResolvePackArt(pack, pack.Assets.Logo)
                ?? ResolvePackLogo(pack)
                ?? servers[0].GameIconPath;

            string? poster = pack.ResolveAssetPath(pack.Assets.Poster);
            string? declaredPano = ResolvePackArt(pack, pack.Assets.Switcher.Panorama);
            string? declaredFront = ResolvePackArt(pack, pack.Assets.Switcher.CardFront);
            string? declaredBack = ResolvePackArt(pack, pack.Assets.Switcher.CardBack);
            string panoPath = declaredPano ?? declaredFront ?? poster ?? logo;
            string frontPath = declaredFront ?? declaredPano ?? poster ?? logo;
            groups.Add(new GameGroup(pack.DisplayName, servers, panoPath, frontPath, declaredBack,
                logo, pack.DisplayIntro));
        }
        return groups.ToArray();
    }

    private static string? ResolvePackArt(GamePack pack, PackArt? art)
        => art?.PickFor() is { } path && pack.ResolveAssetPath(path) is { } resolved ? resolved : null;

    private static string? ResolvePackLogo(GamePack pack)
        => pack.ResolveAssetPath("logo.png")
            ?? pack.ResolveAssetPath("logo.jpg")
            ?? pack.ResolveAssetPath("logo.jpeg")
            ?? pack.ResolveAssetPath("logo.webp");

    static GameRegistry()
    {
        Localization.UiLanguage.Changed += () =>
        {
            _games = null;
            _groups = null;
        };
    }

    public static string GetExePathConfigKey(GameBiz biz)
    {
        return biz switch
        {
            GameBiz.WutheringWaves => "GameExePath",
            _ => $"GameExePath_{biz}",
        };
    }

    public static string GetInstallDirConfigKey(GameBiz biz)
    {
        return biz switch
        {
            GameBiz.WutheringWaves => "GameInstallDir",
            _ => $"GameInstallDir_{biz}",
        };
    }

    public static string GetCustomBgConfigKey(GameBiz biz)
    {
        return biz switch
        {
            GameBiz.WutheringWaves => "CustomBackground",
            _ => $"CustomBackground_{biz}",
        };
    }

    public static string GetEnableCustomBgConfigKey(GameBiz biz)
    {
        return biz switch
        {
            GameBiz.WutheringWaves => "EnableCustomBg",
            _ => $"EnableCustomBg_{biz}",
        };
    }

    public static string GetStartGameArgumentConfigKey(GameBiz biz)
    {
        return biz switch
        {
            GameBiz.WutheringWaves => "StartGameArgument",
            _ => $"StartGameArgument_{biz}",
        };
    }

    public static string GetEnableThirdPartyToolConfigKey(GameBiz biz)
    {
        return biz switch
        {
            GameBiz.WutheringWaves => "EnableThirdPartyTool",
            _ => $"EnableThirdPartyTool_{biz}",
        };
    }

    public static string GetThirdPartyToolPathConfigKey(GameBiz biz)
    {
        return biz switch
        {
            GameBiz.WutheringWaves => "ThirdPartyToolPath",
            _ => $"ThirdPartyToolPath_{biz}",
        };
    }

    public static string? GetEnabledThirdPartyToolPath(GameBiz biz)
    {
        if (AppConfig.GetConfig(GetEnableThirdPartyToolConfigKey(biz)) != "1")
        {
            return null;
        }
        string? path = AppConfig.GetConfig(GetThirdPartyToolPathConfigKey(biz));
        return path is { Length: > 0 } && File.Exists(path) ? path : null;
    }

    public static string GetSelectedBgConfigKey(GameBiz biz)
    {
        return biz switch
        {
            GameBiz.WutheringWaves => "SelectedBackground",
            _ => $"SelectedBackground_{biz}",
        };
    }

    public static string GetEnableDynamicBgConfigKey(GameBiz biz)
    {
        return biz.GetBaseBiz() switch
        {
            GameBiz.WutheringWaves => "EnableKuroDynamicBg",
            GameBiz.PunishingGrayRaven => "EnableKuroDynamicBg_PunishingGrayRaven",
            _ => $"EnableKuroDynamicBg_{biz.GetBaseBiz()}",
        };
    }

        public static bool IsExePathMatchBiz(GameBiz biz, string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return false;
            }
            string? hint = GetEntry(biz).DirHint;
            if (hint != null)
            {
                return path.Contains(hint, StringComparison.OrdinalIgnoreCase);
            }
            if (biz.IsPunishingGrayRaven())
            {

                return true;
            }
            return !path.Contains("bilibili", StringComparison.OrdinalIgnoreCase)
                && !path.Contains("overseas", StringComparison.OrdinalIgnoreCase)
                && !path.Contains("global", StringComparison.OrdinalIgnoreCase);
        }

        public static string? GetConfiguredExePath(GameBiz biz)
        {
            string? path = AppConfig.GetConfig(GetExePathConfigKey(biz));
            return IsExePathMatchBiz(biz, path) ? path : null;
        }

    public static bool IsDynamicBgEnabled(GameBiz biz)
    {
        return AppConfig.GetConfig(GetEnableDynamicBgConfigKey(biz)) != "0";
    }

    public static string GetShowDynBgSloganConfigKey(GameBiz biz) =>
        $"ShowDynBgSlogan_{biz.GetBaseBiz()}";

    public static bool IsDynBgSloganShown(GameBiz biz)
    {
        return AppConfig.GetConfig(GetShowDynBgSloganConfigKey(biz)) != "0";
    }

    public static void SetDynBgSloganShown(GameBiz biz, bool shown)
    {
        AppConfig.SetConfig(GetShowDynBgSloganConfigKey(biz), shown ? null : "0");
    }

    public static bool IsCustomBgEnabled(GameBiz biz)
    {
        return AppConfig.GetConfig(GetEnableCustomBgConfigKey(biz)) != "0";
    }

    public static string? GetCustomBgPath(GameBiz biz)
    {
        string? path = AppConfig.GetConfig(GetCustomBgConfigKey(biz));
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return null;
        }

        return IsCustomBgEnabled(biz) ? path : null;
    }

    public static string GetCustomBgConfigKey(GameEntry entry)
        => entry.Pack is { } pack ? $"CustomBackground_{pack.Id}" : GetCustomBgConfigKey(entry.Biz);

    public static string GetEnableCustomBgConfigKey(GameEntry entry)
        => entry.Pack is { } pack ? $"EnableCustomBg_{pack.Id}" : GetEnableCustomBgConfigKey(entry.Biz);

    public static string GetSelectedBgConfigKey(GameEntry entry)
        => entry.Pack is { } pack ? $"SelectedBackground_{pack.Id}" : GetSelectedBgConfigKey(entry.Biz);

    public static bool IsCustomBgEnabled(GameEntry entry)
        => AppConfig.GetConfig(GetEnableCustomBgConfigKey(entry)) != "0";

    public static string? GetCustomBgPath(GameEntry entry)
    {
        string? path = AppConfig.GetConfig(GetCustomBgConfigKey(entry));
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return null;
        }
        return IsCustomBgEnabled(entry) ? path : null;
    }
}
