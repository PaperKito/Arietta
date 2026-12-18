using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Arietta.PluginApi;

namespace Arietta.Features.PluginHost;

public static class PluginLoader
{
    private static readonly Dictionary<string, LoadedPlugin> ByPack =
        new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, LoadedPlugin> ByFolder =
        new(StringComparer.OrdinalIgnoreCase);
    private static bool _loaded;

    public sealed class LoadedPlugin
    {
        public required string PackId { get; init; }
        public required string Version { get; init; }
        public required Assembly Assembly { get; init; }
        public required IReadOnlyDictionary<string, string> PageTypeNames { get; init; }
        public required IPackPlugin Instance { get; init; }

        public required string Folder { get; init; }

        public PackManifestDraft? BuildManifestDraft()
        {
            if (Instance is not IPackManifestProvider provider)
            {
                return null;
            }
            try
            {
                return provider.BuildManifestDraft();
            }
            catch (Exception ex)
            {
                try
                {
                    AppConfig.GetLogger("PluginHost").LogWarning(ex,
                        "Failed to build manifest draft for pack {Pack}", PackId);
                }
                catch { }
                return null;
            }
        }

        public bool Handles(string method)
        {
            try
            {
                return Instance.HandledMethods?.Contains(method) == true;
            }
            catch
            {
                return false;
            }
        }

        public async Task<string> InvokeAsync(string method, string paramsJson, CancellationToken ct)
        {
            try
            {
                string line = await Instance.InvokeAsync(method, paramsJson, ct).ConfigureAwait(false);
                return string.IsNullOrWhiteSpace(line)
                    ? "{\"ok\":false,\"error\":{\"code\":\"internal_error\",\"message\":\"plugin returned an empty response\"}}"
                    : line;
            }
            catch (Exception ex)
            {
                try
                {
                    AppConfig.GetLogger("PluginHost").LogWarning(ex,
                        "Plugin provider {Method} failed for pack {Pack}", method, PackId);
                }
                catch { }
                string message = ex.Message.Replace("\\", "\\\\").Replace("\"", "\\\"");
                return $"{{\"ok\":false,\"error\":{{\"code\":\"internal_error\",\"message\":\"{message}\"}}}}";
            }
        }

        public async Task InvokeStreamAsync(string method, string paramsJson, CancellationToken ct,
            Action<string> onLine)
        {
            try
            {
                await Instance.InvokeStreamAsync(method, paramsJson, ct, onLine).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                try
                {
                    AppConfig.GetLogger("PluginHost").LogWarning(ex,
                        "Plugin streaming provider {Method} failed for pack {Pack}", method, PackId);
                }
                catch { }
                onLine(JsonSerializer.Serialize(new
                {
                    ok = false,
                    error = new { code = "internal_error", message = ex.Message },
                }));
            }
        }

        public Type? ResolvePage(string slot)
        {
            if (!PageTypeNames.TryGetValue(slot, out string? typeName)
                || string.IsNullOrWhiteSpace(typeName))
            {
                return null;
            }

            try
            {
                return Assembly.GetType(typeName, throwOnError: false);
            }
            catch
            {
                return null;
            }
        }

        public Type? ResolveContentType(string panelId)
        {
            string? typeName;
            try
            {
                typeName = Instance.ResolveContentPage(panelId);
            }
            catch
            {
                return null;
            }
            if (string.IsNullOrWhiteSpace(typeName))
            {
                return null;
            }
            try
            {
                return Assembly.GetType(typeName, throwOnError: false);
            }
            catch
            {
                return null;
            }
        }

        public IReadOnlyList<PluginMenuItem>? GetMenuItems()
        {
            try
            {
                return Instance.GetMenuItems();
            }
            catch
            {
                return null;
            }
        }

        public IReadOnlyList<PluginMainNavItem>? GetMainNavItems()
        {
            try
            {
                return Instance.GetMainNavItems();
            }
            catch
            {
                return null;
            }
        }

        public Type? ResolveSettingSection(string pageId)
        {
            try
            {
                IReadOnlyDictionary<string, string>? sections = Instance.GetSettingSections();
                if (sections is null
                    || !sections.TryGetValue(pageId, out string? typeName)
                    || string.IsNullOrWhiteSpace(typeName))
                {
                    return null;
                }
                return Assembly.GetType(typeName, throwOnError: false);
            }
            catch
            {
                return null;
            }
        }

        public object? CreateContentPage(string panelId, string panelJson, string error)
        {
            Type? type = ResolveContentType(panelId);
            if (type is null)
            {
                return null;
            }
            object? page;
            try
            {
                page = Activator.CreateInstance(type);
            }
            catch (Exception ex)
            {
                try
                {
                    AppConfig.GetLogger("PluginHost").LogError(ex,
                        "Failed to create plugin content page {Type}", type.FullName);
                }
                catch { }
                return null;
            }
            if (page is IPluginPanelContent content)
            {
                content.PanelId = panelId;
                content.PanelJson = panelJson;
                content.Error = error;
            }
            return page;
        }
    }

    public static IReadOnlyDictionary<string, LoadedPlugin> All
    {
        get
        {
            if (!_loaded)
            {
                Load();
            }
            return ByPack;
        }
    }

    public static LoadedPlugin? ForPack(string? packId)
    {
        if (string.IsNullOrWhiteSpace(packId))
        {
            return null;
        }
        return All.TryGetValue(packId, out LoadedPlugin? plugin) ? plugin : null;
    }

    public static LoadedPlugin? ForFolder(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
        {
            return null;
        }
        _ = All;
        return ByFolder.TryGetValue(Path.GetFullPath(folder), out LoadedPlugin? plugin) ? plugin : null;
    }

    public static void Reload()
    {
        ByPack.Clear();
        ByFolder.Clear();
        _loaded = false;
        Load();
    }

    private static void Load()
    {
        if (_loaded)
        {
            return;
        }
        _loaded = true;

        var groups = new List<(string Name, string Folder, List<string> Dlls)>();
        string legacy = Path.Combine(AppConfig.LocalFolder, "Plugins");
        if (Directory.Exists(legacy))
        {
            groups.Add(("legacy-plugins", legacy, [.. Directory.GetFiles(legacy, "*.dll")]));
        }

        try
        {
            foreach (string dir in Directory.EnumerateDirectories(Arietta.Features.GamePacks.GamePackService.Root))
            {

                if (!Arietta.Core.GamePackSignatureVerifier.Verify(dir).Verified)
                {
                    continue;
                }

                var packDlls = new List<string>();
                string? pluginFolder = null;
                foreach (string sub in new[] { "bin", "plugins" })
                {
                    string candidate = Path.Combine(dir, sub);
                    if (!Directory.Exists(candidate))
                    {
                        continue;
                    }
                    pluginFolder ??= candidate;
                    packDlls.AddRange(Directory.GetFiles(candidate, "*.dll"));
                }
                if (pluginFolder is not null && packDlls.Count > 0)
                {
                    groups.Add((Path.GetFileName(dir), pluginFolder, packDlls));
                }
            }
        }
        catch (Exception ex)
        {
            try
            {
                AppConfig.GetLogger("PluginHost").LogWarning(ex, "Failed to scan pack plugin folders");
            }
            catch { }
        }

        foreach (var (name, folder, dlls) in groups)
        {
            var context = new PackPluginLoadContext(name);
            var assemblies = new List<Assembly>();
            foreach (string dll in dlls.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    assemblies.Add(context.LoadFromAssemblyPath(dll));
                }
                catch (Exception ex)
                {
                    try
                    {
                        AppConfig.GetLogger("PluginHost").LogWarning(ex,
                            "Failed to load plugin {Plugin}", Path.GetFileName(dll));
                    }
                    catch { }
                }
            }

            string folderName = Path.GetFileName(folder);
            string packFolder = string.Equals(folderName, "plugins", StringComparison.OrdinalIgnoreCase)
                || string.Equals(folderName, "bin", StringComparison.OrdinalIgnoreCase)
                ? (Path.GetDirectoryName(folder) ?? folder)
                : folder;
            packFolder = Path.GetFullPath(packFolder);

            foreach (Assembly asm in assemblies)
            {
                try
                {
                    Type[] types;
                    try
                    {
                        types = asm.GetTypes();
                    }
                    catch (ReflectionTypeLoadException ex)
                    {
                        types = ex.Types.Where(t => t is not null).Cast<Type>().ToArray();
                    }

                    foreach (Type type in types)
                    {
                        if (!typeof(IPackPlugin).IsAssignableFrom(type)
                            || type.IsAbstract || type.IsInterface)
                        {
                            continue;
                        }

                        var plugin = (IPackPlugin?)Activator.CreateInstance(type);
                        if (plugin is null)
                        {
                            continue;
                        }
                        if (plugin.ApiVersion < PluginApiVersion.MinimumSupported
                            || plugin.ApiVersion > PluginApiVersion.Current)
                        {

                            continue;
                        }
                        if (string.IsNullOrWhiteSpace(plugin.PackId)
                            || plugin.PageTypeNames is null)
                        {
                            continue;
                        }

                        var loaded = new LoadedPlugin
                        {
                            PackId = plugin.PackId,
                            Version = plugin.Version,
                            Assembly = asm,
                            PageTypeNames = plugin.PageTypeNames,
                            Instance = plugin,
                            Folder = packFolder,
                        };
                        ByPack[plugin.PackId] = loaded;
                        ByFolder[packFolder] = loaded;
                    }
                }
                catch (Exception ex)
                {
                    try
                    {
                        AppConfig.GetLogger("PluginHost").LogWarning(ex,
                            "Failed to scan plugin assembly in {Folder}", folder);
                    }
                    catch { }
                }
            }
        }
    }
}

internal sealed class PackPluginLoadContext : AssemblyLoadContext
{
    public PackPluginLoadContext(string name) : base(name, isCollectible: false) { }

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        foreach (Assembly loaded in Default.Assemblies)
        {
            if (string.Equals(loaded.GetName().Name, assemblyName.Name, StringComparison.OrdinalIgnoreCase))
            {
                return loaded;
            }
        }
        return null;
    }
}
