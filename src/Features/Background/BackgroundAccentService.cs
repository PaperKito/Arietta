using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using Arietta.Features.ViewHost;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Windows.UI;

namespace Arietta.Features.Background;

internal static class BackgroundAccentService
{

    private static readonly ILogger _logger = AppConfig.GetLogger("BackgroundAccent");

    private static readonly Dictionary<string, Color> _cache = new(StringComparer.OrdinalIgnoreCase);

    private static readonly object _cacheLock = new();

    private const uint DecodeWidth = 128;

    private const int MaxCacheEntries = 64;

    private static Color? _appliedColor;

    private static bool _appliedColorKnown;

    public static void Apply(string? accentSourcePath, DispatcherQueue? dispatcher, Color? declaredAccent = null)
    {
        _ = Task.Run(async () =>
        {
            Color? color = null;
            bool fromCache = false;
            string source = accentSourcePath ?? "none (default restored)";
            try
            {
                if (declaredAccent is { } declared)
                {
                    color = declared;
                    source = "pack-declared accent";
                }
                else if (!string.IsNullOrWhiteSpace(accentSourcePath) && File.Exists(accentSourcePath))
                {
                    (color, fromCache) = await GetAccentColorAsync(accentSourcePath);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to get background accent color: {Path}", accentSourcePath);
            }

            Color effective = color ?? AccentColorHelper.DefaultAccent;
            if (_appliedColorKnown && _appliedColor == effective)
            {

                return;
            }
            _appliedColor = effective;
            _appliedColorKnown = true;

            void ApplyOnUiThread()
            {
                try
                {
                    AccentColorHelper.ApplyAccentColor(effective);

                    MainWindow? window = MainWindow.Current;
                    window?.ChangeAccentColor();

                    _logger.LogInformation("Background accent color {Color} (from {Source}, cache={FromCache}); {Resolved}",
                                           ToHex(effective),
                                           source,
                                           fromCache,
                                           AccentColorHelper.DescribeResolvedAccent());
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to apply background accent color");
                }
            }

            if (dispatcher is null || dispatcher.HasThreadAccess)
            {
                ApplyOnUiThread();
            }
            else
            {
                dispatcher.TryEnqueue(ApplyOnUiThread);
            }
        });
    }

    public static void Invalidate(string filePath)
    {
        if (string.IsNullOrEmpty(filePath))
        {
            return;
        }
        lock (_cacheLock)
        {
            string prefix = filePath + "|";
            List<string> stale = [];
            foreach (string key in _cache.Keys)
            {
                if (string.Equals(key, filePath, StringComparison.OrdinalIgnoreCase)
                    || key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    stale.Add(key);
                }
            }
            foreach (string key in stale)
            {
                _cache.Remove(key);
            }
        }
    }


    private static string ToHex(Color color) => $"#{color.A:X2}{color.R:X2}{color.G:X2}{color.B:X2}";

    private static string BuildCacheKey(string filePath)
    {
        try
        {
            FileInfo info = new(filePath);
            return info.Exists
                ? $"{filePath}|{info.LastWriteTimeUtc.Ticks}|{info.Length}"
                : filePath;
        }
        catch
        {
            return filePath;
        }
    }


    private static async Task<(Color? Color, bool FromCache)> GetAccentColorAsync(string filePath)
    {
        string key = BuildCacheKey(filePath);
        lock (_cacheLock)
        {
            if (_cache.TryGetValue(key, out Color cached))
            {
                return (cached, true);
            }
        }

        using FileStream stream = File.OpenRead(filePath);
        BitmapDecoder decoder = await BitmapDecoder.CreateAsync(stream.AsRandomAccessStream());

        uint width = Math.Min(DecodeWidth, decoder.PixelWidth);
        uint height = (uint)Math.Max(1, decoder.PixelHeight * (double)width / decoder.PixelWidth);
        PixelDataProvider pixelData = await decoder.GetPixelDataAsync(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Ignore,
            new BitmapTransform
            {
                ScaledWidth = width,
                ScaledHeight = height,
                InterpolationMode = BitmapInterpolationMode.Linear,
            },
            ExifOrientationMode.IgnoreExifOrientation,
            ColorManagementMode.DoNotColorManage);

        Color? color = AccentColorHelper.GetAccentColor(pixelData.DetachPixelData(), (int)width, (int)height);
        if (color is { } value)
        {
            lock (_cacheLock)
            {
                if (_cache.Count >= MaxCacheEntries)
                {
                    _cache.Clear();
                }
                _cache[key] = value;
            }
        }
        return (color, false);
    }

}
