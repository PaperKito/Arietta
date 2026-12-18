using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Arietta.Features.GamePacks;

public sealed class PackAccountEntry
{
    [JsonPropertyName("credential")]
    public string Credential { get; set; } = "";

    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("uid")]
    public string Uid { get; set; } = "";

    [JsonPropertyName("avatar")]
    public string Avatar { get; set; } = "";

    [JsonPropertyName("level")]
    public int Level { get; set; }

    [JsonIgnore]
    public bool IsCurrent { get; set; }

    [JsonIgnore]
    public string Display
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Uid))
            {
                return Uid;
            }
            return string.IsNullOrWhiteSpace(Name) ? "未命名账号" : Name;
        }
    }
}
