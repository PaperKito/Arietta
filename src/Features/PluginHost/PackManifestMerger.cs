using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Arietta.Core;
using Arietta.PluginApi;

namespace Arietta.Features.PluginHost;

internal static class PackManifestMerger
{
    private static readonly JsonSerializerOptions DraftOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static GamePack Apply(GamePack jsonPack, string manifestPath, PackManifestDraft? draft)
    {
        if (draft is null)
        {
            return jsonPack;
        }
        try
        {
            if (JsonNode.Parse(File.ReadAllText(manifestPath), documentOptions: DocumentOptions) is not JsonObject baseObject)
            {
                return jsonPack;
            }
            if (JsonSerializer.SerializeToNode(draft, DraftOptions) is not JsonObject overlay)
            {
                return jsonPack;
            }

            Merge(baseObject, overlay);

            GamePack merged = baseObject.Deserialize<GamePack>(GamePack.JsonOptions) ?? jsonPack;
            merged.Folder = jsonPack.Folder;
            merged.Validate();
            return merged;
        }
        catch (Exception ex)
        {
            try
            {
                AppConfig.GetLogger("PluginHost").LogWarning(ex,
                    "Failed to merge plugin manifest for pack {Pack}; using game.json as-is", jsonPack.Id);
            }
            catch { }
            return jsonPack;
        }
    }

    private static void Merge(JsonObject target, JsonObject overlay)
    {
        foreach ((string key, JsonNode? value) in overlay)
        {
            if (value is null)
            {
                continue;
            }
            if (target[key] is JsonObject targetObject && value is JsonObject overlayObject)
            {
                Merge(targetObject, overlayObject);
                continue;
            }
            target[key] = value.DeepClone();
        }
    }
}
