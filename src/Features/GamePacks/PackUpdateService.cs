using Arietta.Core;
using Arietta.Helpers;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace Arietta.Features.GamePacks;

public static class PackUpdateService
{

    public const string DefaultIndexUrl = "https://arietta-gamepacks.github.io/index/index.json";

    private const string IndexUrlConfigKey = "PackIndexUrl";

    public static string IndexUrl
    {
        get
        {
            string? raw = AppConfig.GetConfig(IndexUrlConfigKey);
            return string.IsNullOrWhiteSpace(raw) ? DefaultIndexUrl : raw.Trim();
        }
    }

    public static void SetIndexUrl(string? url)
        => AppConfig.SetConfig(IndexUrlConfigKey, string.IsNullOrWhiteSpace(url) ? null : url.Trim());

    public sealed class PackIndexEntry
    {
        public string Id { get; set; } = "";
        public Dictionary<string, string>? Names { get; set; }
        public string? Author { get; set; }

        public string? Icon { get; set; }
        public string? PublicKey { get; set; }
        public string? Repo { get; set; }
        public string? Version { get; set; }
        public string? Download { get; set; }
        public string? Sha256 { get; set; }

        public string? LiveVersion { get; set; }
        public string? LiveDownload { get; set; }
        public string? LiveSha256 { get; set; }

        [JsonIgnore]
        public bool LiveResolved { get; set; }

        public string? EffectiveVersion => LiveVersion ?? Version;
        public string? EffectiveDownload => LiveDownload ?? Download;

        public string? EffectiveSha256 => LiveSha256 ?? (LiveResolved ? null : Sha256);

        public string DisplayName
        {
            get
            {
                if (Names is null || Names.Count == 0)
                {
                    return Id;
                }
                string tag = GamePack.LanguageTagFor(Localization.UiLanguage.Current);
                if (Names.TryGetValue(tag, out string? name) && !string.IsNullOrWhiteSpace(name))
                {
                    return name;
                }
                if (Names.TryGetValue("en", out name) && !string.IsNullOrWhiteSpace(name))
                {
                    return name;
                }
                if (Names.TryGetValue("zh-Hans", out name) && !string.IsNullOrWhiteSpace(name))
                {
                    return name;
                }
                string? first = Names.Values.FirstOrDefault(n => !string.IsNullOrWhiteSpace(n));
                return first ?? Id;
            }
        }

        public string? IconUrl
        {
            get
            {
                if (string.IsNullOrWhiteSpace(Icon))
                {
                    return null;
                }
                string value = Icon.Trim();
                if (Uri.TryCreate(value, UriKind.Absolute, out Uri? absolute)
                    && (absolute.Scheme == Uri.UriSchemeHttp || absolute.Scheme == Uri.UriSchemeHttps))
                {
                    return absolute.AbsoluteUri;
                }
                if (Uri.TryCreate(IndexUrl, UriKind.Absolute, out Uri? baseUri)
                    && Uri.TryCreate(baseUri, value, out Uri? resolved)
                    && (resolved.Scheme == Uri.UriSchemeHttp || resolved.Scheme == Uri.UriSchemeHttps))
                {
                    return resolved.AbsoluteUri;
                }
                return null;
            }
        }
    }

    private sealed class PackIndexFile
    {
        public List<PackIndexEntry> Packs { get; set; } = new();
    }

    public sealed record PackUpdate(GamePack? Pack, PackIndexEntry Entry);

    public static async Task<List<PackIndexEntry>?> FetchIndexAsync(CancellationToken ct = default)
    {
        var logger = AppConfig.GetLogger("GamePack");
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(30));
            using var response = await SharedHttp.GameUpdateJson.GetAsync(IndexUrl, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            response.EnsureSuccessStatusCode();
            string json = await response.Content.ReadAsStringAsync(cts.Token);

            return JsonSerializer.Deserialize<PackIndexFile>(json, JsonOpts.CaseInsensitive)?.Packs
                ?? throw new InvalidDataException("index has no packs array");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Pack index fetch timed out: {Url}", IndexUrl);
            return null;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Pack index fetch failed: {Url}", IndexUrl);
            return null;
        }
    }

    public static async Task UpdateAsync(PackUpdate update, IProgress<double>? progress, CancellationToken ct = default)
    {
        string zipPath = Path.Combine(AppConfig.LocalFolder, "pack-update.zip");
        string stagePath = Path.Combine(AppConfig.LocalFolder, "pack-update-stage");
        string? expectedSha = update.Entry.EffectiveSha256;
        string? downloadUrl = update.Entry.EffectiveDownload;
        try
        {
            progress?.Report(0);
            await Features.DynamicBackground.KuroLauncherBackgroundClient.DownloadAsync(
                downloadUrl ?? throw new InvalidDataException("entry has no download url"),
                zipPath, progress, ct);

            if (!string.IsNullOrEmpty(expectedSha))
            {
                string actual = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(zipPath, ct)));
                if (!string.Equals(actual, expectedSha, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException($"sha256 mismatch: expected {expectedSha}, got {actual}");
                }
            }

            if (Directory.Exists(stagePath))
            {
                Directory.Delete(stagePath, true);
            }
            ZipFile.ExtractToDirectory(zipPath, stagePath, overwriteFiles: true);

            GamePackSignatureVerifier.Result sig = GamePackSignatureVerifier.Verify(stagePath);
            if (!sig.Verified)
            {
                throw new InvalidDataException($"signature invalid: {sig.Reason}");
            }

            GamePackSignature signed = JsonSerializer.Deserialize<GamePackSignature>(
                File.ReadAllText(Path.Combine(stagePath, GamePackSignature.FileName)), GamePack.JsonOptions)
                ?? throw new InvalidDataException("signature.json unreadable");
            if (!string.Equals(signed.PublicKey, update.Entry.PublicKey, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("publicKey does not match the index entry");
            }

            string target = update.Pack?.Folder ?? Path.Combine(GamePackService.Root, update.Entry.Id);
            if (Directory.Exists(target))
            {
                Directory.Delete(target, true);
            }
            Directory.Move(stagePath, target);

            string versionKey = update.Pack is not null ? GamePackService.GroupKeyFor(update.Pack) : update.Entry.Id;
            GamePackService.SetInstalledVersion(versionKey, update.Entry.EffectiveVersion);
            GamePackService.Reload();
            GamePackService.NotifyPacksInstalled();
            AppConfig.GetLogger("GamePack").LogInformation(
                "Pack {Id} {Action} {Version}", update.Entry.Id,
                update.Pack is null ? "installed" : "updated to", update.Entry.EffectiveVersion);
        }
        finally
        {
            TryDelete(zipPath);
            TryDelete(stagePath);
        }
    }

    public static async Task<string> InstallZipAsync(string zipPath, CancellationToken ct = default)
    {
        string stagePath = Path.Combine(AppConfig.LocalFolder, "pack-update-stage");
        try
        {
            if (Directory.Exists(stagePath))
            {
                Directory.Delete(stagePath, true);
            }
            ZipFile.ExtractToDirectory(zipPath, stagePath, overwriteFiles: true);
            string manifestPath = Path.Combine(stagePath, "game.json");
            GamePack? manifest = null;
            string id;
            if (File.Exists(manifestPath))
            {
                manifest = GamePack.Load(manifestPath);
                if (!manifest.IsValid || string.IsNullOrWhiteSpace(manifest.Id))
                {
                    throw new InvalidDataException($"bad game.json: {manifest.LoadError}");
                }
                id = manifest.Id;
            }
            else
            {

                if (!Directory.Exists(Path.Combine(stagePath, "plugins")))
                {
                    throw new InvalidDataException("pack has neither game.json nor plugins/*.dll");
                }
                id = SanitizeId(Path.GetFileNameWithoutExtension(zipPath));
            }
            GamePackSignatureVerifier.Result sig = GamePackSignatureVerifier.Verify(stagePath);
            AppConfig.GetLogger("GamePack").LogInformation(
                "Imported pack {Id} from {Zip}; signature: {Result}",
                id, zipPath, sig.Verified ? sig.Author : sig.Reason);

            string target = Path.Combine(GamePackService.Root, id);
            if (Directory.Exists(target))
            {
                Directory.Delete(target, true);
            }
            Directory.Move(stagePath, target);
            GamePackService.Reload();
            GamePackService.NotifyPacksInstalled();
            if (manifest is null)
            {

                id = GamePackService.Packs
                    .FirstOrDefault(p => string.Equals(p.Folder, target, StringComparison.OrdinalIgnoreCase))?.Id
                    ?? id;
            }
            return id;
        }
        finally
        {
            TryDelete(stagePath);
        }
    }

    public static async Task ResolveReleasesAsync(List<PackIndexEntry> entries, CancellationToken ct = default)
    {
        foreach (PackIndexEntry entry in entries.Where(e => !string.IsNullOrWhiteSpace(e.Repo)))
        {
            (string? version, string? download, string? sha)? release =
                await FetchLatestReleaseAsync(entry.Repo!, entry, ct);
            if (release is { } r)
            {
                entry.LiveVersion = r.version;
                entry.LiveDownload = r.download;
                entry.LiveSha256 = r.sha;

                entry.LiveResolved = true;
            }
        }
    }

    public static async Task<(string Tag, string? Body, string? ReleaseTime, bool IsMarkdown)?> FetchReleaseNotesAsync(
        string repoUrl, CancellationToken ct = default)
    {
        var logger = AppConfig.GetLogger("GamePack");
        string[] parts = repoUrl.TrimEnd('/').Split('/');
        if (parts.Length < 2)
        {
            return null;
        }
        string repo = $"{parts[^2]}/{parts[^1]}";
        string tag = "";
        string? body = null;
        string? releaseTime = null;
        bool isMarkdown = false;

        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(15));
            using var response = await SharedHttp.SelfUpdate.GetAsync(
                $"https://api.github.com/repos/{repo}/releases/latest", cts.Token);
            if (response.IsSuccessStatusCode)
            {
                using JsonDocument doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cts.Token));
                tag = doc.RootElement.GetProperty("tag_name").GetString() ?? "";
                body = doc.RootElement.TryGetProperty("body", out JsonElement notes)
                    ? notes.GetString() : null;
                isMarkdown = true;
                releaseTime = doc.RootElement.TryGetProperty("published_at", out JsonElement publishedAt)
                    && DateTimeOffset.TryParse(publishedAt.GetString(), out DateTimeOffset publishedOn)
                        ? publishedOn.ToLocalTime().ToString("yyyy/MM/dd HH:mm")
                        : null;
            }
            else
            {
                logger.LogWarning("Pack release notes {Repo}: {Status} — trying web routes", repo, response.StatusCode);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Pack release notes API failed: {Repo} — trying web routes", repo);
        }

        try
        {
            if (string.IsNullOrWhiteSpace(body))
            {
                (string? atomTag, string? atomBody) = await FetchLatestReleaseViaAtomAsync(repo, ct);
                tag = string.IsNullOrWhiteSpace(tag) ? atomTag ?? tag : tag;
                body = atomBody;
                isMarkdown = false;
            }
            if (string.IsNullOrWhiteSpace(releaseTime) && !string.IsNullOrWhiteSpace(tag))
            {
                releaseTime = await FetchReleaseTimeViaWebAsync(repo, tag, ct);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Pack release notes web fallback failed: {Repo}", repo);
        }

        if (string.IsNullOrWhiteSpace(tag) && string.IsNullOrWhiteSpace(body) && string.IsNullOrWhiteSpace(releaseTime))
        {
            return null;
        }
        return (tag, string.IsNullOrWhiteSpace(body) ? null : body, releaseTime, isMarkdown);
    }

    private static async Task<(string? Tag, string? Body)> FetchLatestReleaseViaAtomAsync(
        string repo, CancellationToken ct)
    {
        var logger = AppConfig.GetLogger("GamePack");
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(15));
            string xml = await SharedHttp.SelfUpdateWeb.GetStringAsync(
                $"https://github.com/{repo}/releases.atom", limit.Token);

            var settings = new System.Xml.XmlReaderSettings
            {
                DtdProcessing = System.Xml.DtdProcessing.Prohibit,
                XmlResolver = null,
            };
            using var reader = System.Xml.XmlReader.Create(new StringReader(xml), settings);
            System.Xml.Linq.XDocument doc = System.Xml.Linq.XDocument.Load(reader);
            System.Xml.Linq.XNamespace atom = "http://www.w3.org/2005/Atom";
            foreach (System.Xml.Linq.XElement entry in doc.Root?.Elements(atom + "entry") ?? [])
            {
                string href = entry.Element(atom + "link")?.Attribute("href")?.Value ?? "";
                string? entryTag = ParseTagFromReleaseUrl(href);
                if (string.IsNullOrWhiteSpace(entryTag))
                {
                    continue;
                }
                string? entryBody = entry.Element(atom + "content")?.Value is { Length: > 0 } html
                    ? System.Net.WebUtility.HtmlDecode(html)
                    : null;
                return (entryTag, entryBody);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Pack release notes atom fallback failed: {Repo}", repo);
        }
        return (null, null);
    }

    private static async Task<string?> FetchReleaseTimeViaWebAsync(
        string repo, string tag, CancellationToken ct)
    {
        var logger = AppConfig.GetLogger("GamePack");
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(15));
            string html = await SharedHttp.SelfUpdateWeb.GetStringAsync(
                $"https://github.com/{repo}/releases/tag/{tag}", limit.Token);
            System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(
                html, "datetime=\"(\\d{4}-\\d{2}-\\d{2}T[^\"]+)\"");
            if (m.Success && DateTimeOffset.TryParse(m.Groups[1].Value, out DateTimeOffset at))
            {
                return at.ToLocalTime().ToString("yyyy/MM/dd HH:mm");
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Pack release time web fallback failed: {Repo} {Tag}", repo, tag);
        }
        return null;
    }

    private static async Task<(string? version, string? download, string? sha)?> FetchLatestReleaseAsync(
        string repoUrl, PackIndexEntry entry, CancellationToken ct)
    {
        var logger = AppConfig.GetLogger("GamePack");

        string[] parts = repoUrl.TrimEnd('/').Split('/');
        if (parts.Length < 2)
        {
            return null;
        }
        string repo = $"{parts[^2]}/{parts[^1]}";
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(20));
            using var response = await SharedHttp.SelfUpdate.GetAsync(
                $"https://api.github.com/repos/{repo}/releases/latest", HttpCompletionOption.ResponseHeadersRead, cts.Token);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("Release lookup {Repo}: {Status} — trying web route", repo, response.StatusCode);
            }
            else
            {
                using JsonDocument doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cts.Token));
                string tag = doc.RootElement.GetProperty("tag_name").GetString() ?? "";
                string? version = tag.StartsWith("v", StringComparison.OrdinalIgnoreCase) ? tag[1..] : tag;
                string preferred = DeriveAssetName(entry, version ?? "");
                JsonElement? fallback = null;
                foreach (JsonElement asset in doc.RootElement.GetProperty("assets").EnumerateArray())
                {
                    string name = asset.GetProperty("name").GetString() ?? "";
                    if (!name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    fallback ??= asset;
                    if (!string.Equals(name, preferred, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    string? download = asset.GetProperty("browser_download_url").GetString();
                    string? digest = asset.TryGetProperty("digest", out JsonElement d) ? d.GetString() : null;
                    string? sha = digest is not null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)
                        ? digest["sha256:".Length..]
                        : null;
                    if (download is not null)
                    {
                        return (string.IsNullOrEmpty(version) ? null : version, download, sha);
                    }
                }

                if (fallback is { } first)
                {
                    string? download = first.GetProperty("browser_download_url").GetString();
                    string? digest = first.TryGetProperty("digest", out JsonElement fd) ? fd.GetString() : null;
                    string? sha = digest is not null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)
                        ? digest["sha256:".Length..]
                        : null;
                    if (download is not null)
                    {
                        return (string.IsNullOrEmpty(version) ? null : version, download, sha);
                    }
                }
                logger.LogWarning("Release {Repo} has no zip asset — trying web route", repo);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Release lookup timed out: {Repo} — trying web route", repoUrl);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Release lookup failed: {Repo} — trying web route", repoUrl);
        }
        return await FetchLatestReleaseViaWebAsync(repo, entry, ct);
    }

    private static async Task<(string? version, string? download, string? sha)?> FetchLatestReleaseViaWebAsync(
        string repo, PackIndexEntry entry, CancellationToken ct)
    {
        var logger = AppConfig.GetLogger("GamePack");
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(20));

            using var response = await SharedHttp.SelfUpdateWeb.GetAsync(
                $"https://github.com/{repo}/releases/latest", HttpCompletionOption.ResponseHeadersRead, cts.Token);
            string? tag = ParseTagFromReleaseUrl(response.Headers.Location?.ToString());
            if (string.IsNullOrWhiteSpace(tag))
            {
                logger.LogWarning("Release lookup {Repo}: web route did not redirect to a tag", repo);
                return null;
            }
            string version = tag.TrimStart('v', 'V');
            string assetName = DeriveAssetName(entry, version);
            string download = $"https://github.com/{repo}/releases/download/{tag}/{assetName}";
            logger.LogInformation("Release lookup {Repo}: web route resolved {Tag} (no digest)", repo, tag);
            return (string.IsNullOrEmpty(version) ? null : version, download, null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Release lookup web route timed out: {Repo}", repo);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Release lookup web route failed: {Repo}", repo);
        }
        return null;
    }

    private static string? ParseTagFromReleaseUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }
        string marker = "/releases/tag/";
        int i = url.LastIndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (i < 0)
        {
            marker = "/tag/";
            i = url.LastIndexOf(marker, StringComparison.OrdinalIgnoreCase);
        }
        if (i < 0)
        {
            return null;
        }
        string tag = url[(i + marker.Length)..].TrimEnd('/');
        return tag.Length == 0 ? null : Uri.UnescapeDataString(tag);
    }

    private static string DeriveAssetName(PackIndexEntry entry, string version)
    {
        string? fallback = string.IsNullOrWhiteSpace(entry.Id) ? null : $"{entry.Id}-{version}.zip";
        if (Uri.TryCreate(entry.Download, UriKind.Absolute, out Uri? uri))
        {
            string file = Path.GetFileName(uri.LocalPath);
            if (file.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                string old = entry.Version ?? "";
                if (!string.IsNullOrWhiteSpace(old)
                    && file.IndexOf(old, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return file.Replace(old, version, StringComparison.OrdinalIgnoreCase);
                }
                return fallback ?? file;
            }
        }
        return fallback ?? $"pack-{version}.zip";
    }

    public static bool IsNewer(string? published, string? installed)
    {
        if (string.IsNullOrWhiteSpace(published))
        {
            return false;
        }
        string[] a = published.Trim().Split('.');
        string[] b = (installed ?? "1").Trim().Split('.');
        for (int i = 0; i < Math.Max(a.Length, b.Length); i++)
        {
            string sa = i < a.Length ? a[i] : "0";
            string sb = i < b.Length ? b[i] : "0";
            int cmp = int.TryParse(sa, out int ia) && int.TryParse(sb, out int ib)
                ? ia.CompareTo(ib)
                : string.CompareOrdinal(sa, sb);
            if (cmp != 0)
            {
                return cmp > 0;
            }
        }
        return false;
    }

    private static string SanitizeId(string raw)
    {
        var sb = new System.Text.StringBuilder(raw.Length);
        foreach (char c in raw.Trim().ToLowerInvariant())
        {
            if (c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-')
            {
                sb.Append(c);
            }
            else if (sb.Length > 0 && sb[^1] != '-')
            {
                sb.Append('-');
            }
        }
        string id = sb.ToString().Trim('-');
        return id.Length == 0 ? "pack" : id;
    }


    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
            else if (Directory.Exists(path))
            {
                Directory.Delete(path, true);
            }
        }
        catch (Exception ex)
        {
            AppConfig.GetLogger("GamePack").LogWarning(ex, "Cannot clean up {Path}", path);
        }
    }

}
