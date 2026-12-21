using Arietta.Helpers;
using Microsoft.Extensions.Logging;
using System;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Arietta.Features.GamePacks;

public static class PackIconService
{
    private static readonly HttpClient Http = SharedHttp.Default;

    private static string CacheFolder => Path.Combine(AppConfig.LocalFolder, "packicons");

    public static async Task<string?> GetIconPathAsync(PackUpdateService.PackIndexEntry entry,
        CancellationToken ct = default)
    {
        string? url = entry.IconUrl;
        if (url is null)
        {
            return null;
        }
        string path = CachePath(entry.Id, url);
        if (File.Exists(path) && new FileInfo(path).Length > 0)
        {
            return path;
        }
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            using HttpResponseMessage response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead,
                timeout.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            Directory.CreateDirectory(CacheFolder);

            string temp = path + ".tmp";
            using (var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false))
            using (var file = File.Create(temp))
            {
                await stream.CopyToAsync(file, timeout.Token).ConfigureAwait(false);
            }
            File.Move(temp, path, overwrite: true);
            return path;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || ct.IsCancellationRequested)
        {
            AppConfig.GetLogger("GamePack").LogWarning(ex, "Cannot download icon for pack {Id}: {Url}", entry.Id, url);
            return null;
        }
    }

    private static string CachePath(string id, string url)
    {
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url)))[..16].ToLowerInvariant();
        string ext = ".png";
        try
        {
            string segment = new Uri(url).AbsolutePath;
            string candidate = Path.GetExtension(segment);
            if (candidate is ".png" or ".jpg" or ".jpeg" or ".webp")
            {
                ext = candidate;
            }
        }
        catch
        {

        }
        string safeId = string.Concat(id.Split(Path.GetInvalidFileNameChars()));
        return Path.Combine(CacheFolder, $"{safeId}-{hash}{ext}");
    }
}
