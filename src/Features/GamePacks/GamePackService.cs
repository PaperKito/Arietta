using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml.Controls;
using Arietta.Core;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Arietta.Features.GamePacks;

public static class GamePackService
{

    private const string ManifestFileName = "game.json";

    private static readonly List<GamePack> _packs = new();

    public static string Root => Path.Combine(AppConfig.LocalFolder, "games");


    public static IReadOnlyList<GamePack> Packs => _packs;

    public static event Action? Changed;

    public static event Action? PacksInstalled;

    public static void NotifyPacksInstalled() => PacksInstalled?.Invoke();

    public static void Reload()
    {
        _packs.Clear();
        GameRegistry.ExternalEntriesProvider ??= BuildExternalEntries;
        try
        {
            Directory.CreateDirectory(Root);
            foreach (string dir in Directory.EnumerateDirectories(Root))
            {

                string manifest = Path.Combine(dir, ManifestFileName);
                PluginHost.PluginLoader.LoadedPlugin? plugin = PluginHost.PluginLoader.ForFolder(dir);
                GamePack loaded;
                if (File.Exists(manifest))
                {
                    loaded = GamePack.Load(manifest);
                    if (loaded.IsValid && plugin is { } manifestPlugin)
                    {
                        loaded = PluginHost.PackManifestMerger.Apply(
                            loaded, manifest, manifestPlugin.BuildManifestDraft());
                    }
                }
                else if (plugin?.BuildManifestDraft() is { } draft)
                {
                    loaded = GamePack.FromDraft(draft, dir, plugin.PackId);
                }
                else
                {
                    continue;
                }
                GamePackSignatureVerifier.Result sig = GamePackSignatureVerifier.Verify(loaded.Folder);

                foreach (GamePack pack in loaded.ExpandServers())
                {
                    pack.AuthorVerified = sig.Verified;
                    pack.Author = sig.Verified ? sig.Author : null;
                    pack.SignatureReason = sig.Verified ? null : sig.Reason;
                    pack.ExePath = ResolveExe(pack);
                    _packs.Add(pack);
                }
            }
        }
        catch (Exception ex)
        {
            AppConfig.GetLogger("GamePack").LogWarning(ex, "Failed to enumerate game packs under {Root}", Root);
        }
        _packs.Sort((a, b) =>
        {
            int byOrder = a.Order.CompareTo(b.Order);
            if (byOrder != 0)
            {
                return byOrder;
            }
            int byName = string.Compare(a.DisplayName, b.DisplayName, StringComparison.CurrentCulture);
            if (byName != 0)
            {
                return byName;
            }
            int byGroup = string.Compare(a.GroupId, b.GroupId, StringComparison.Ordinal);
            return byGroup != 0 ? byGroup : a.ServerIndex.CompareTo(b.ServerIndex);
        });

        foreach (GamePack pack in _packs.GroupBy(p => p.Id, StringComparer.OrdinalIgnoreCase).Select(g => g.First()))
        {
            try
            {
                Arietta.Features.Sync.PackDataService.EnsureImported(pack);
            }
            catch (Exception ex)
            {
                AppConfig.GetLogger("GamePack").LogWarning(ex, "Pack data import failed for {Id}", pack.Id);
            }
        }

        GameRegistry.Invalidate();
    }

    public static string? ResolveExe(GamePack pack)
    {
        string? stored = AppConfig.GetConfig(ExeConfigKey(pack.Id));
        if (!string.IsNullOrWhiteSpace(stored) && File.Exists(stored))
        {
            return stored;
        }
        if (!string.IsNullOrWhiteSpace(pack.Launch.ExePath) && File.Exists(pack.Launch.ExePath))
        {
            return pack.Launch.ExePath;
        }
        return null;
    }


    public static void SetExePath(GamePack pack, string exePath)
    {
        AppConfig.SetConfig(ExeConfigKey(pack.Id), exePath);
        pack.ExePath = exePath;
    }


    private static string ExeConfigKey(string id) => $"PackExePath_{id}";

    public static bool IsEnabled(GamePack pack) => AppConfig.GetConfig(EnabledConfigKey(GroupKeyFor(pack))) != "0";


    public static void SetEnabled(GamePack pack, bool enabled)
    {
        AppConfig.SetConfig(EnabledConfigKey(GroupKeyFor(pack)), enabled ? null : "0");
        GameRegistry.Invalidate();
        Changed?.Invoke();
    }

    public static string GroupKeyFor(GamePack pack)
        => string.IsNullOrEmpty(pack.GroupId) ? pack.Id : pack.GroupId;

    public static string? EffectiveVersion(GamePack pack)
    {
        string? installed = AppConfig.GetConfig(InstalledVersionConfigKey(GroupKeyFor(pack)));
        return !string.IsNullOrWhiteSpace(installed) ? installed : pack.Version;
    }

    public static void SetInstalledVersion(string groupKey, string? version)
        => AppConfig.SetConfig(InstalledVersionConfigKey(groupKey), string.IsNullOrWhiteSpace(version) ? null : version.Trim());

    private static string InstalledVersionConfigKey(string id) => $"PackInstalledVersion_{id}";


    private static string EnabledConfigKey(string id) => $"PackEnabled_{id}";

    public static string? SearchExe(GamePack pack, Action<string>? progress = null)
    {
        string[] exeNames = pack.ExeNames.Length > 0
            ? pack.ExeNames
            : new[] { pack.Launch.Exe ?? "" }.Where(s => s.Length > 0).ToArray();
        if (exeNames.Length == 0 || pack.MarkerDirs.Length == 0)
        {
            return null;
        }

        var drives = new List<DriveInfo>();
        foreach (DriveInfo drive in DriveInfo.GetDrives())
        {
            try
            {
                if (drive.DriveType == DriveType.Fixed && drive.IsReady)
                {
                    drives.Add(drive);
                }
            }
            catch (IOException)
            {
            }
        }

        using var cts = new CancellationTokenSource();
        string? hit = null;
        var gate = new object();
        var tasks = new List<Task>();
        foreach (DriveInfo drive in drives)
        {
            string root = drive.RootDirectory.FullName;
            tasks.Add(Task.Run(() =>
            {
                progress?.Invoke(root);
                string? found = Scan(root, exeNames, pack.MarkerDirs, cts.Token);
                if (found is null)
                {
                    return;
                }
                lock (gate)
                {
                    if (hit is null)
                    {
                        hit = found;
                        cts.Cancel();
                    }
                }
            }, cts.Token));
        }

        try
        {
            Task.WaitAll(tasks.ToArray(), TimeSpan.FromMinutes(2));
        }
        catch (AggregateException)
        {

        }
        return hit;
    }


    private static readonly string[] SkipNames =
    {
        "$RECYCLE.BIN", "Windows", "ProgramData", "System Volume Information", "AppData",
        "$WinREAgent", "Recovery", "PerfLogs", "node_modules", ".git",
    };


    private static string? Scan(string root, string[] exeNames, string[] markerDirs, CancellationToken token)
    {
        var queue = new Queue<(string Dir, int Depth)>();
        queue.Enqueue((root, 0));
        while (queue.Count > 0)
        {
            if (token.IsCancellationRequested)
            {
                return null;
            }
            (string dir, int depth) = queue.Dequeue();
            string name = Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar));
            if (depth > 0 && markerDirs.Any(m => name.Contains(m, StringComparison.OrdinalIgnoreCase)))
            {
                string? exe = FindExe(dir, exeNames);
                if (exe is not null)
                {
                    return exe;
                }
            }
            if (depth >= 4)
            {
                continue;
            }
            try
            {
                foreach (string sub in Directory.EnumerateDirectories(dir))
                {
                    if (token.IsCancellationRequested)
                    {
                        return null;
                    }
                    string subName = Path.GetFileName(sub);
                    if (SkipNames.Contains(subName, StringComparer.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    queue.Enqueue((sub, depth + 1));
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {

            }
        }
        return null;
    }


    private static string? FindExe(string dir, string[] exeNames)
    {
        try
        {
            foreach (string candidate in exeNames)
            {
                string direct = Path.Combine(dir, candidate);
                if (File.Exists(direct))
                {
                    return direct;
                }
            }

            foreach (string sub in Directory.EnumerateDirectories(dir))
            {
                foreach (string candidate in exeNames)
                {
                    string nested = Path.Combine(sub, candidate);
                    if (File.Exists(nested))
                    {
                        return nested;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
        }
        return null;
    }

    private static IEnumerable<GameRegistry.GameEntry> BuildExternalEntries()
    {
        foreach (GamePack pack in _packs)
        {
            if (!pack.IsValid)
            {
                continue;
            }
            if (!IsEnabled(pack))
            {
                continue;
            }
            yield return new GameRegistry.GameEntry(GameBiz.External, pack.DisplayName, pack.Capabilities.Gacha)
            {
                PackId = pack.Id,
                Pack = pack,
            };
        }
    }

    public static async Task<JsonElement> RunProviderAsync(GamePack pack, string method, object? reqParams,
        int timeoutSeconds = 30)
    {
        GamePackProvider? provider = pack.Provider;

        if ((provider is null || string.IsNullOrWhiteSpace(provider.Command))
            && Arietta.Features.PluginHost.PluginLoader.ForPack(pack.PluginId)?.Handles(method) != true)
        {
            throw new InvalidOperationException("该游戏包没有配置 provider。");
        }
        return await RunProviderAsync(pack, provider, method, reqParams, timeoutSeconds);
    }

    public static bool CanProvide(GamePack pack, string method)
        => Arietta.Features.PluginHost.PluginLoader.ForPack(pack.PluginId)?.Handles(method) == true
           || (pack.Provider is { } p && !string.IsNullOrWhiteSpace(p.Command));

    public static string? GetGameRoot(GamePack pack)
    {

        try
        {
            string? exe = ResolveExe(pack);
            if (!string.IsNullOrWhiteSpace(exe))
            {
                string? dir = Path.GetDirectoryName(exe);
                if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                {
                    return dir;
                }
            }
        }
        catch
        {

        }
        return SearchExe(pack) is { } found
            ? Path.GetDirectoryName(found)
            : null;
    }

    private static (string Code, string Message) ReadProviderError(JsonElement root)
    {
        string code = "provider_error";
        string message = "";
        if (root.TryGetProperty("error", out JsonElement error))
        {
            if (error.ValueKind == JsonValueKind.Object)
            {
                message = error.TryGetProperty("message", out JsonElement msg) ? msg.GetString() ?? "" : "";
                code = error.TryGetProperty("code", out JsonElement c) ? c.GetString() ?? "provider_error" : "provider_error";
            }
            else
            {
                message = error.GetString() ?? "";
            }
        }
        return (code, message);
    }

    public static async Task<JsonElement> RunProviderAsync(GamePack pack, GamePackProvider? provider, string method,
        object? reqParams, int timeoutSeconds = 30)
    {

        var plugin = Arietta.Features.PluginHost.PluginLoader.ForPack(pack.PluginId);
        if (plugin?.Handles(method) == true)
        {
            var pluginParams = reqParams is null
                ? new System.Text.Json.Nodes.JsonObject()
                : JsonSerializer.SerializeToNode(reqParams) as System.Text.Json.Nodes.JsonObject
                  ?? new System.Text.Json.Nodes.JsonObject();
            pluginParams["ui_lang"] = GamePack.LanguageTagFor(Arietta.Localization.UiLanguage.Current);
            using var pluginCts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
            string pluginLine = await plugin.InvokeAsync(method, pluginParams.ToJsonString(), pluginCts.Token)
                .ConfigureAwait(false);
            using var pluginDoc = JsonDocument.Parse(pluginLine);
            JsonElement pluginRoot = pluginDoc.RootElement;

            TryShowPackToast(pluginRoot);
            if (pluginRoot.GetProperty("ok").GetBoolean())
            {
                return pluginRoot.GetProperty("result").Clone();
            }
            (string pluginCode, string pluginMessage) = ReadProviderError(pluginRoot);
            throw new PackProviderException(pluginCode,
                string.IsNullOrWhiteSpace(pluginMessage) ? "provider 返回失败。" : pluginMessage);
        }

        if (provider is null || string.IsNullOrWhiteSpace(provider.Command))
        {
            throw new InvalidOperationException("该游戏包没有配置 provider。");
        }

        string command = provider.Command.Trim();
        string fileName = command;
        if (!Path.IsPathRooted(command) && !string.IsNullOrWhiteSpace(pack.Folder))
        {
            string local = Path.GetFullPath(Path.Combine(pack.Folder, command));
            if (File.Exists(local))
            {
                fileName = local;
            }
        }

        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = string.Join(" ", provider.Args),
            WorkingDirectory = pack.Folder,
            UseShellExecute = false,

            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,

            EnvironmentVariables = { ["PYTHONIOENCODING"] = "utf-8", ["PYTHONUTF8"] = "1" },
        };

        using Process? process = Process.Start(psi);
        if (process is null)
        {
            throw new InvalidOperationException($"无法启动 provider：{provider.Command}");
        }

        try
        {

            var paramsNode = reqParams is null
                ? new System.Text.Json.Nodes.JsonObject()
                : JsonSerializer.SerializeToNode(reqParams) as System.Text.Json.Nodes.JsonObject
                  ?? new System.Text.Json.Nodes.JsonObject();
            paramsNode["ui_lang"] = GamePack.LanguageTagFor(Arietta.Localization.UiLanguage.Current);
            string request = JsonSerializer.Serialize(new { id = 1, method, @params = paramsNode });
            await process.StandardInput.WriteLineAsync(request);
            await process.StandardInput.DisposeAsync();

            Task<string?> readTask = process.StandardOutput.ReadLineAsync();
            if (await Task.WhenAny(readTask, Task.Delay(TimeSpan.FromSeconds(timeoutSeconds))) != readTask)
            {
                try { process.Kill(); } catch { }
                throw new TimeoutException($"provider 响应超时（{timeoutSeconds}s）。");
            }

            string? line = await readTask;
            string stderr = (await process.StandardError.ReadToEndAsync()).Trim();
            if (stderr.Length > 200)
            {
                stderr = stderr[..200];
            }
            if (string.IsNullOrWhiteSpace(line))
            {
                throw new InvalidOperationException(
                    "provider 没有返回数据。" + (stderr.Length == 0 ? "" : $"\n{stderr}"));
            }

            using var doc = JsonDocument.Parse(line);
            JsonElement root = doc.RootElement;
            TryShowPackToast(root);
            if (root.GetProperty("ok").GetBoolean())
            {
                return root.GetProperty("result").Clone();
            }
            (string code, string message) = ReadProviderError(root);
            throw new PackProviderException(code,
                string.IsNullOrWhiteSpace(message) ? "provider 返回失败。" : message);
        }
        finally
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill();
                }
            }
            catch { }
        }
    }

    private static void PushProviderStreamLine(string line, Action<JsonElement> onLine)
    {
        using var doc = JsonDocument.Parse(line);
        JsonElement root = doc.RootElement;
        if (root.GetProperty("ok").GetBoolean())
        {
            onLine(root.GetProperty("result").Clone());
            return;
        }
        (string code, string message) = ReadProviderError(root);
        throw new PackProviderException(code,
            string.IsNullOrWhiteSpace(message) ? "provider 返回失败。" : message);
    }

    public static async Task RunProviderStreamAsync(GamePack pack, GamePackProvider provider, string method,
        object? reqParams, Action<JsonElement> onLine, CancellationToken ct, Action<string>? onStderr = null)
    {

        var plugin = Arietta.Features.PluginHost.PluginLoader.ForPack(pack.PluginId);
        if (plugin?.Handles(method) == true)
        {
            var pluginParams = reqParams is null
                ? new System.Text.Json.Nodes.JsonObject()
                : JsonSerializer.SerializeToNode(reqParams) as System.Text.Json.Nodes.JsonObject
                  ?? new System.Text.Json.Nodes.JsonObject();
            pluginParams["ui_lang"] = GamePack.LanguageTagFor(Arietta.Localization.UiLanguage.Current);

            pluginParams["pack_dir"] = pack.Folder ?? "";
            await plugin.InvokeStreamAsync(method, pluginParams.ToJsonString(), ct,
                line => PushProviderStreamLine(line, onLine)).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return;
        }

        if (provider is null || string.IsNullOrWhiteSpace(provider.Command))
        {
            throw new InvalidOperationException("该游戏包没有配置 provider。");
        }

        string command = provider.Command.Trim();
        string fileName = command;
        if (!Path.IsPathRooted(command) && !string.IsNullOrWhiteSpace(pack.Folder))
        {
            string local = Path.GetFullPath(Path.Combine(pack.Folder, command));
            if (File.Exists(local))
            {
                fileName = local;
            }
        }

        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = string.Join(" ", provider.Args),
            WorkingDirectory = pack.Folder,
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException($"无法启动 provider：{provider.Command}");
        using var cancelReg = ct.Register(() => { try { process.Kill(true); } catch { } });
        try
        {
            var paramsNode = reqParams is null
                ? new System.Text.Json.Nodes.JsonObject()
                : JsonSerializer.SerializeToNode(reqParams) as System.Text.Json.Nodes.JsonObject
                  ?? new System.Text.Json.Nodes.JsonObject();
            paramsNode["ui_lang"] = GamePack.LanguageTagFor(Arietta.Localization.UiLanguage.Current);
            string request = JsonSerializer.Serialize(new { id = 1, method, @params = paramsNode });
            await process.StandardInput.WriteLineAsync(request);
            await process.StandardInput.DisposeAsync();

            Task stderrTask = Task.Run(async () =>
            {
                try
                {
                    while (await process.StandardError.ReadLineAsync(CancellationToken.None) is { } line)
                    {
                        onStderr?.Invoke(line);
                    }
                }
                catch { }
            }, CancellationToken.None);

            while (await process.StandardOutput.ReadLineAsync(ct) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }
                PushProviderStreamLine(line, onLine);
            }
            await process.WaitForExitAsync(CancellationToken.None);
            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException($"provider 进程异常退出（退出码 {process.ExitCode}）。");
            }
            await stderrTask;
        }
        finally
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(true);
                }
            }
            catch { }
        }
    }

    private static void TryShowPackToast(JsonElement root)
    {
        try
        {
            if (!root.TryGetProperty("toast", out JsonElement toast)
                || toast.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            string? title = ReadToastText(toast, "title", 200);
            string? message = ReadToastText(toast, "message", 1000);
            if (title is null && message is null)
            {
                return;
            }

            string level = (ReadToastText(toast, "severity", 32) ?? "informational").ToLowerInvariant();
            InfoBarSeverity severity = level switch
            {
                "success" => InfoBarSeverity.Success,
                "warning" => InfoBarSeverity.Warning,
                "error" => InfoBarSeverity.Error,
                _ => InfoBarSeverity.Informational,
            };

            int duration = 5000;
            if (toast.TryGetProperty("duration", out JsonElement durationEl)
                && durationEl.ValueKind == JsonValueKind.Number
                && durationEl.TryGetInt32(out int ms))
            {
                duration = Math.Clamp(ms, 0, 30000);
            }

            Arietta.Helpers.InAppToast.MainWindow?.ShowSingle(severity, title, message, duration);
            AppConfig.GetLogger("GamePack").LogDebug("Pack toast: {Severity} {Title}", severity, title);
        }
        catch (Exception ex)
        {
            AppConfig.GetLogger("GamePack").LogDebug(ex, "Pack toast ignored");
        }
    }


    private static string? ReadToastText(JsonElement obj, string name, int maxLength)
    {
        if (!obj.TryGetProperty(name, out JsonElement el) || el.ValueKind != JsonValueKind.String)
        {
            return null;
        }
        string? text = el.GetString();
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }
        return text.Length > maxLength ? text[..maxLength] : text;
    }

}
