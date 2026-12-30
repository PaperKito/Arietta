using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Arietta.Core;

public sealed class GamePack
{

    public string Id { get; set; } = "";

    public Dictionary<string, string>? Names { get; set; }

    public Dictionary<string, string>? Intro { get; set; }

    public string? Vendor { get; set; }

    public Dictionary<string, string>? Developer { get; set; }

    public string? Version { get; set; }

    public int Order { get; set; } = 100;

    public string? Icon { get; set; }

    public string? ServerCode { get; set; }

    public List<GamePackServer> Servers { get; set; } = new();

    [JsonIgnore]
    public string ServerId { get; set; } = "";

    [JsonIgnore]
    public string GroupId { get; set; } = "";

    [JsonIgnore]
    public string PluginId => string.IsNullOrWhiteSpace(GroupId) ? Id : GroupId;

    [JsonIgnore]
    public int ServerIndex { get; set; }

    [JsonIgnore]
    public Dictionary<string, string>? ServerNames { get; set; }

    [JsonIgnore]
    public string? ServerIcon { get; set; }

    public string? ServerIconPath => ResolveAssetPath(ServerIcon);

    public string ServerDisplayName
    {
        get
        {
            if (ServerNames is not { Count: > 0 })
            {
                return "";
            }
            string tag = LanguageTagFor(Localization.UiLanguage.Current);
            return ServerNames.TryGetValue(tag, out string? value) ? value
                : ServerNames.TryGetValue("en", out value) ? value
                : ServerNames.Values.First();
        }
    }

    public string ServerShortName => ServerDisplayName.Length > 0
        ? ServerDisplayName
        : ServerCode switch
        {
            "CN" => Localization.Lang.Instance.GameBiz_ShortCn,
            "GL" => Localization.Lang.Instance.GameBiz_ShortGlobal,
            "BILI" => Localization.Lang.Instance.GameBiz_ShortBilibili,
            "KR" => Localization.Lang.Instance.GameBiz_ShortKorea,
            "JP" => Localization.Lang.Instance.GameBiz_ShortJapan,
            "TW" => Localization.Lang.Instance.GameBiz_ShortTaiwan,
            _ => DisplayName,
        };

    public string[] ExeNames { get; set; } = Array.Empty<string>();

    public string[] MarkerDirs { get; set; } = Array.Empty<string>();

    public string[] RegistryKeys { get; set; } = Array.Empty<string>();

    public GamePackLaunch Launch { get; set; } = new();

    public GamePackCapabilities Capabilities { get; set; } = new();

    public GamePackProvider? Provider { get; set; }

    public GamePackAssets Assets { get; set; } = new();

    public string? Icons { get; set; }

    [JsonPropertyName("sync")]
    public List<string> SyncFiles { get; set; } = [];

    public Dictionary<string, string>? Ui { get; set; }

    public GamePackUpdate? Update { get; set; }

    public GamePackCloudGame? CloudGame { get; set; }

    public Dictionary<string, string>? Strings { get; set; }

    public GamePackSettings? Settings { get; set; }

    public GamePackProvider? SettingsProvider { get; set; }

    public GamePackProvider? UpdateProvider { get; set; }

    [JsonIgnore]
    public string Folder { get; set; } = "";

    [JsonIgnore]
    public string? LoadError { get; set; }

    [JsonIgnore]
    public string? Author { get; set; }

    [JsonIgnore]
    public bool AuthorVerified { get; set; }

    [JsonIgnore]
    public string? SignatureReason { get; set; }

    [JsonIgnore]
    public bool IsValid => LoadError is null;

    [JsonIgnore]
    public string? ExePath { get; set; }


    public string IconPath => string.IsNullOrEmpty(Icon) ? "" : Path.Combine(Folder, Icon);

    public string? ResolveAssetPath(string? path)
        => string.IsNullOrWhiteSpace(path) || Folder.Length == 0
            ? null
            : File.Exists(Path.Combine(Folder, path)) ? Path.Combine(Folder, path) : null;

    public string DisplayName
    {
        get
        {
            string tag = LanguageTagFor(Localization.UiLanguage.Current);
            return Names is not null && Names.TryGetValue(tag, out string? value) && !string.IsNullOrWhiteSpace(value)
                ? value
                : Id;
        }
    }

    public string DisplayIntro
    {
        get
        {
            if (Intro is not { Count: > 0 })
            {
                return "";
            }
            string tag = LanguageTagFor(Localization.UiLanguage.Current);
            if (Intro.TryGetValue(tag, out string? value) && !string.IsNullOrWhiteSpace(value))
            {
                return value;
            }
            if (Intro.TryGetValue("en", out value) && !string.IsNullOrWhiteSpace(value))
            {
                return value;
            }
            return Intro.Values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? "";
        }
    }

    public string DisplayDeveloper
    {
        get
        {
            if (Developer is not { Count: > 0 })
            {
                return "";
            }
            string tag = LanguageTagFor(Localization.UiLanguage.Current);
            if (Developer.TryGetValue(tag, out string? value) && !string.IsNullOrWhiteSpace(value))
            {
                return value;
            }
            if (Developer.TryGetValue("en", out value) && !string.IsNullOrWhiteSpace(value))
            {
                return value;
            }
            return Developer.Values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? "";
        }
    }

    public IReadOnlyList<GamePack> ExpandServers()
    {
        if (Servers.Count == 0)
        {
            GroupId = Id;
            return new[] { this };
        }

        int primary = Servers.FindIndex(s => s.Primary);
        if (primary < 0)
        {
            primary = 0;
        }
        string baseId = Id;
        var variants = new List<GamePack>(Servers.Count);
        for (int i = 0; i < Servers.Count; i++)
        {
            GamePackServer server = Servers[i];
            string code = string.IsNullOrWhiteSpace(server.Code) ? i.ToString() : server.Code.Trim();
            string slug = string.IsNullOrWhiteSpace(server.Id) ? code.ToLowerInvariant() : server.Id.Trim();
            var variant = (GamePack)MemberwiseClone();
            variant.GroupId = baseId;
            variant.ServerId = code;
            variant.ServerIndex = i;
            variant.ServerCode = code;
            variant.ServerNames = server.Names;
            variant.ServerIcon = server.ServerIcon;
            variant.Servers = new List<GamePackServer>();
            variant.Id = i == primary ? baseId : $"{baseId}-{slug}";
            if (server.ExeNames is { Length: > 0 })
            {
                variant.ExeNames = server.ExeNames;
            }
            if (server.MarkerDirs is { Length: > 0 })
            {
                variant.MarkerDirs = server.MarkerDirs;
            }
            if (server.RegistryKeys is { Length: > 0 })
            {
                variant.RegistryKeys = server.RegistryKeys;
            }
            if (server.Launch is { } patch)
            {
                variant.Launch = new GamePackLaunch
                {
                    Exe = patch.Exe ?? Launch.Exe,
                    ExePath = Launch.ExePath,
                    Args = patch.Args ?? Launch.Args,
                    DecoyParent = Launch.DecoyParent,
                    RequireAdmin = Launch.RequireAdmin,
                    UseProvider = Launch.UseProvider,
                    ProviderMethod = Launch.ProviderMethod,
                };
            }
            if (server.Provider is { } provider)
            {
                variant.Provider = provider;
            }
            if (server.Strings is { } strings)
            {
                variant.Strings = strings;
            }
            if (server.CloudGame is { } cloud)
            {
                variant.CloudGame = cloud;
            }
            variants.Add(variant);
        }
        return variants;
    }


    public static string LanguageTagFor(Localization.UiLanguageKind kind) => kind switch
    {
        Localization.UiLanguageKind.SimplifiedChinese => "zh-Hans",
        Localization.UiLanguageKind.TraditionalChinese => "zh-Hant",
        Localization.UiLanguageKind.English => "en",
        Localization.UiLanguageKind.Japanese => "ja",
        Localization.UiLanguageKind.Korean => "ko",
        Localization.UiLanguageKind.French => "fr",
        Localization.UiLanguageKind.German => "de",
        Localization.UiLanguageKind.Spanish => "es",
        Localization.UiLanguageKind.Thai => "th",
        Localization.UiLanguageKind.PortugueseBrazil => "pt-BR",
        _ => "en",
    };


    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static GamePack Load(string manifestPath)
    {
        var pack = new GamePack { Folder = Path.GetDirectoryName(manifestPath) ?? "" };
        try
        {
            pack = JsonSerializer.Deserialize<GamePack>(File.ReadAllText(manifestPath), JsonOptions) ?? pack;
            pack.Folder = Path.GetDirectoryName(manifestPath) ?? "";
            pack.Validate();
        }
        catch (Exception ex)
        {
            pack.LoadError = ex.Message;
        }
        return pack;
    }

    public static GamePack FromDraft(PluginApi.PackManifestDraft draft, string folder, string fallbackId)
    {
        var pack = new GamePack { Folder = folder };
        try
        {
            string json = JsonSerializer.Serialize(draft, DraftJsonOptions);
            pack = JsonSerializer.Deserialize<GamePack>(json, JsonOptions) ?? pack;
            pack.Folder = folder;
            if (string.IsNullOrWhiteSpace(pack.Id))
            {
                pack.Id = fallbackId ?? "";
            }
            pack.Validate();
        }
        catch (Exception ex)
        {
            pack.LoadError = ex.Message;
        }
        return pack;
    }


    private static readonly JsonSerializerOptions DraftJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(Id))
        {
            LoadError = "id is required";
            return;
        }
        foreach (char c in Id)
        {
            bool ok = c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-';
            if (!ok)
            {
                LoadError = $"invalid id '{Id}' (lowercase ascii and hyphen only)";
                return;
            }
        }
        if (string.IsNullOrEmpty(Icon) && File.Exists(Path.Combine(Folder, "icon.png")))
        {

            Icon = "icon.png";
        }
        if (!string.IsNullOrEmpty(Icon) && !File.Exists(IconPath))
        {

            Icon = null;
        }
    }

}

public sealed class GamePackLaunch
{

    public string? Exe { get; set; }

    public string? ExePath { get; set; }

    public string? Args { get; set; }

    public string? DecoyParent { get; set; }

    public bool RequireAdmin { get; set; } = true;

    public bool UseProvider { get; set; }

    public string? ProviderMethod { get; set; }

}


public sealed class GamePackCapabilities
{
    public bool Launch { get; set; } = true;
    public bool Gacha { get; set; }
    public bool Settings { get; set; }
    public bool Update { get; set; }

    public bool Accounts { get; set; }

    public bool Community { get; set; }

    public bool CommunityAutoSign { get; set; }

    public bool DataStore { get; set; }

    public List<string>? Screenshots { get; set; }
}


public sealed class GamePackAssets
{

    public string? Background { get; set; }

    public bool PreferPackBackground { get; set; }

    public string? Poster { get; set; }

    public PackArt? Logo { get; set; }

    public GamePackSwitcherAssets Switcher { get; set; } = new();

    public string? AccentColor { get; set; }
}

public sealed class GamePackSwitcherAssets
{
    public PackArt? Panorama { get; set; }
    public PackArt? CardFront { get; set; }
    public PackArt? CardBack { get; set; }

    public bool PreferProviderPoster { get; set; }

    public bool ShowTopLeftLogo { get; set; } = true;

    public bool ShowCardLogo { get; set; } = true;

    public bool ShowCardsLogo { get; set; } = true;
}

[JsonConverter(typeof(PackArtConverter))]
public sealed class PackArt
{
    public string? Single { get; set; }
    public Dictionary<string, string> Localized { get; set; } = new();

    public string? PickFor()
    {
        if (Single is not null)
        {
            return Single;
        }
        if (Localized.Count == 0)
        {
            return null;
        }
        string tag = GamePack.LanguageTagFor(Localization.UiLanguage.Current);
        return Localized.TryGetValue(tag, out string? path) ? path
            : Localized.TryGetValue("en", out path) ? path
            : Localized.Values.First();
    }
}


public sealed class PackArtConverter : JsonConverter<PackArt>
{
    public override PackArt? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.TokenType switch
    {
        JsonTokenType.String => new PackArt { Single = reader.GetString() },
        JsonTokenType.StartObject => new PackArt { Localized = JsonSerializer.Deserialize<Dictionary<string, string>>(ref reader, options) ?? new Dictionary<string, string>() },
        _ => null,
    };

    public override void Write(Utf8JsonWriter writer, PackArt value, JsonSerializerOptions options)
        => throw new NotSupportedException("game.json is read-only for the host");
}


public sealed class GamePackUpdate
{

    public string? ProviderMethod { get; set; }

    public string? BaseUrl { get; set; }
}


public sealed class GamePackProvider
{
    public string? Command { get; set; }
    public string[] Args { get; set; } = Array.Empty<string>();
    public int Protocol { get; set; } = 1;
}


public sealed class GamePackSettings
{
    public GamePackSettingStore Store { get; set; } = new();
    public List<GamePackSettingGroup> Groups { get; set; } = new();
}


public sealed class GamePackSettingStore
{

    public string Type { get; set; } = "registry";

    public string Path { get; set; } = "";
}


public sealed class GamePackSettingGroup
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";

    public int Column { get; set; }
    public List<GamePackSettingItem> Items { get; set; } = new();
}


public sealed class GamePackSettingItem
{

    public string Key { get; set; } = "";
    public string Label { get; set; } = "";

    public string Type { get; set; } = "int";
    public List<GamePackSettingOption>? Options { get; set; }
    public long Min { get; set; }
    public long Max { get; set; } = 100;

    public double Step { get; set; } = 0.1;

    public double Scale { get; set; } = 1;

    public Dictionary<string, long>? Sets { get; set; }

    public GamePackSettingCondition? VisibleIf { get; set; }

    public GamePackSettingCondition? EnabledIf { get; set; }

    public bool NvidiaOnly { get; set; }
}


public sealed class GamePackSettingOption
{
    public long Value { get; set; }
    public string Label { get; set; } = "";

    public Dictionary<string, long>? Sets { get; set; }

    public bool NvidiaOnly { get; set; }
}


public sealed class GamePackSettingCondition
{

    public string Key { get; set; } = "";
    public long Value { get; set; }
}

public sealed class GamePackServer
{

    public string Code { get; set; } = "";

    public string? Id { get; set; }

    public bool Primary { get; set; }

    public Dictionary<string, string>? Names { get; set; }

    public string? ServerIcon { get; set; }

    public string[]? ExeNames { get; set; }

    public string[]? MarkerDirs { get; set; }

    public string[]? RegistryKeys { get; set; }

    public GamePackServerLaunch? Launch { get; set; }

    public GamePackProvider? Provider { get; set; }

    public Dictionary<string, string>? Strings { get; set; }

    public GamePackCloudGame? CloudGame { get; set; }
}

public sealed class GamePackCloudGame
{
    public string? Url { get; set; }

    public string? Icon { get; set; }

    public string? ButtonIcon { get; set; }
}


public sealed class GamePackServerLaunch
{
    public string? Exe { get; set; }
    public string? Args { get; set; }
}
