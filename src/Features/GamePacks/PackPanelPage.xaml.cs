using Arietta.Features.ViewHost;
using Arietta.Frameworks;
using Arietta.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.Extensions.Logging;
using Microsoft.Web.WebView2.Core;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Windows.System;

namespace Arietta.Features.GamePacks;

public sealed partial class PackPanelPage : PageBase
{
    private const int ProviderTimeoutSeconds = 120;
    private readonly object _stateLock = new();
    private string _panelId = "community";
    private string _packId = "";
    private string _stateName = "";
    private bool _prepared;


    public PackPanelPage()
    {

        InitializeComponent();
    }

    private const string Bootstrap = """
        (() => {
          if (window.Arietta) return;
          let seq = 0;
          const pending = new Map();
          try {
            window.chrome.webview.addEventListener('message', (ev) => {
              let msg = ev.data;
              if (typeof msg === 'string') { try { msg = JSON.parse(msg); } catch (e) { return; } }
              if (!msg || msg.id === undefined) return;
              const p = pending.get(String(msg.id));
              if (!p) return;
              pending.delete(String(msg.id));
              if (msg.ok) p.resolve(msg.result);
              else p.reject(new Error(msg.error || 'provider 调用失败'));
            });
          } catch (e) { return; }
          const send = (payload) => new Promise((resolve, reject) => {
            const id = ++seq;
            pending.set(String(id), { resolve, reject });
            window.chrome.webview.postMessage(JSON.stringify(Object.assign({ id }, payload)));
          });
          window.Arietta = {
            call: (method, params) => send({ kind: 'call', method: String(method), params: params || {} }),
            state: {
              get: (key) => send({ kind: 'state', op: 'get', key: String(key) }),
              set: (key, value) => send({ kind: 'state', op: 'set', key: String(key), value: value })
            }
          };
        })();
        """;


    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is string { Length: > 0 } id)
        {
            _panelId = id;
        }
    }


    protected override async void OnLoaded()
    {
        if (_prepared)
        {
            return;
        }
        _prepared = true;

        var pack = MainView.CurrentGameEntry?.Pack;
        if (pack?.Ui is null
            || !pack.Ui.TryGetValue(_panelId, out var rel)
            || string.IsNullOrWhiteSpace(rel))
        {
            ShowFallback("页面不可用", $"当前游戏包没有声明 {_panelId} 面板。");
            return;
        }

        _packId = pack.Id;
        string scope = Sanitize(pack.Id) + "-" + Sanitize(_panelId);
        _stateName = Sanitize(_panelId) + ".state.json";

        rel = rel.Replace('\\', '/').TrimStart('/');
        string folder = Path.GetFullPath(pack.Folder);
        string full;
        try
        {
            full = Path.GetFullPath(Path.Combine(folder, rel));
        }
        catch (Exception ex)
        {
            ShowFallback("页面不可用", ex.Message);
            return;
        }
        if (!full.StartsWith(folder, StringComparison.OrdinalIgnoreCase) || !File.Exists(full))
        {
            ShowFallback("页面不可用", "找不到包声明的面板文件。");
            return;
        }

        try
        {
            WebviewHost.UseDataFolder();
            await PackWeb.EnsureCoreWebView2Async();
            var core = PackWeb.CoreWebView2;
            if (core is null)
            {
                await PackWeb.EnsureCoreWebView2Async();
                core = PackWeb.CoreWebView2;
            }
            if (core is null)
            {
                ShowFallback("页面加载失败", "WebView2 初始化未完成。");
                return;
            }
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            PackWeb.DefaultBackgroundColor = Microsoft.UI.Colors.Transparent;
            core.WebMessageReceived += OnWebMessageReceived;
            await core.AddScriptToExecuteOnDocumentCreatedAsync(Bootstrap);

            core.NewWindowRequested += (sender, args) =>
            {
                args.Handled = true;

                if (!Uri.TryCreate(args.Uri, UriKind.Absolute, out Uri? target))
                {
                    return;
                }
                if (DispatcherQueue.HasThreadAccess)
                {
                    _ = Launcher.LaunchUriAsync(target);
                }
                else
                {
                    DispatcherQueue.TryEnqueue(() => _ = Launcher.LaunchUriAsync(target));
                }
            };

            string host = "pack-" + scope + ".local";
            core.SetVirtualHostNameToFolderMapping(
                host, folder, CoreWebView2HostResourceAccessKind.DenyCors);

            FallbackPanel.Visibility = Visibility.Collapsed;
            PackWeb.Visibility = Visibility.Visible;
            core.Navigate($"https://{host}/{rel}");
        }
        catch (Exception ex)
        {
            AppConfig.GetLogger("GamePack").LogWarning(ex, "Pack panel init failed");
            ShowFallback("页面加载失败", ex.Message);
        }
    }


    private async void OnWebMessageReceived(CoreWebView2 sender,
        CoreWebView2WebMessageReceivedEventArgs args)
    {
        string raw;
        try
        {
            raw = args.TryGetWebMessageAsString();
        }
        catch
        {
            return;
        }
        if (string.IsNullOrWhiteSpace(raw))
        {
            return;
        }

        string id = "0";
        try
        {
            using var doc = JsonDocument.Parse(raw);
            JsonElement root = doc.RootElement;
            if (root.TryGetProperty("id", out JsonElement idEl))
            {
                id = idEl.ToString();
            }
            string kind = root.TryGetProperty("kind", out JsonElement kindEl)
                ? kindEl.GetString() ?? "" : "";
            var pack = MainView.CurrentGameEntry?.Pack;

            if (kind == "call")
            {
                if (pack is null)
                {
                    Reply(sender, id, false, null, "当前没有选中的游戏包。");
                    return;
                }
                string method = root.TryGetProperty("method", out JsonElement m)
                    ? m.GetString() ?? "" : "";

                var callParams = new Dictionary<string, object>();
                if (root.TryGetProperty("params", out JsonElement p)
                    && p.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in p.EnumerateObject())
                    {
                        callParams[prop.Name] = prop.Value.Clone();
                    }
                }
                callParams["credential"] = PackCommunityPage.ReadCredential(pack);
                callParams["server"] = pack.ServerCode;
                JsonElement result = await GamePackService.RunProviderAsync(
                    pack, method, callParams, ProviderTimeoutSeconds);
                Reply(sender, id, true, result, null);
            }
            else if (kind == "state")
            {
                string op = root.TryGetProperty("op", out JsonElement opEl)
                    ? opEl.GetString() ?? "" : "";
                string key = root.TryGetProperty("key", out JsonElement k)
                    ? k.GetString() ?? "" : "";
                if (op == "get")
                {
                    object? value = ReadState(key);
                    Reply(sender, id, true, value, null);
                }
                else if (op == "set")
                {
                    if (root.TryGetProperty("value", out JsonElement v))
                    {
                        WriteState(key, v.Clone());
                    }
                    Reply(sender, id, true, true, null);
                }
                else
                {
                    Reply(sender, id, false, null, $"未知的面板状态操作：{op}");
                }
            }
            else
            {
                Reply(sender, id, false, null, $"未知的面板消息类型：{kind}");
            }
        }
        catch (Exception ex)
        {
            Reply(sender, id, false, null, ex.Message);
        }
    }


    private void Reply(CoreWebView2 core, string id, bool ok, object? result, string? error)
    {
        string json = ok
            ? JsonSerializer.Serialize(new { id, ok = true, result })
            : JsonSerializer.Serialize(new { id, ok = false, error = error ?? "调用失败" });
        Action post = () =>
        {
            try { core.PostWebMessageAsString(json); }
            catch { }
        };
        if (DispatcherQueue.HasThreadAccess)
        {
            post();
        }
        else
        {
            DispatcherQueue.TryEnqueue(() => post());
        }
    }


    private object? ReadState(string key)
    {
        lock (_stateLock)
        {
            return LoadState().TryGetValue(Sanitize(key), out JsonElement v) ? v.Clone() : null;
        }
    }


    private void WriteState(string key, JsonElement value)
    {
        lock (_stateLock)
        {
            var state = LoadState();
            state[Sanitize(key)] = value;
            try
            {
                PackDataStore.SetText(_packId, _stateName, JsonSerializer.Serialize(state));
            }
            catch (Exception ex)
            {
                AppConfig.GetLogger("GamePack").LogWarning(ex, "Pack panel state write failed");
            }
        }
    }


    private Dictionary<string, JsonElement> LoadState()
    {
        try
        {
            string? text = PackDataStore.GetText(_packId, _stateName);
            if (!string.IsNullOrEmpty(text))
            {
                return JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(text) ?? new();
            }
        }
        catch { }
        return new Dictionary<string, JsonElement>();
    }


    private static string Sanitize(string value)
    {
        string s = Regex.Replace((value ?? "").ToLowerInvariant(), "[^a-z0-9-]", "-");
        return s.Trim('-') is { Length: > 0 } t ? t : "default";
    }


    private void ShowFallback(string title, string detail)
    {

        if (PackWeb is null || FallbackPanel is null || FallbackTitle is null || FallbackDetail is null)
        {
            AppConfig.GetLogger("GamePack").LogError(
                "Pack panel fallback unavailable: {Title} - {Detail}", title, detail);
            return;
        }
        PackWeb.Visibility = Visibility.Collapsed;
        FallbackTitle.Text = title;
        FallbackDetail.Text = detail;
        FallbackPanel.Visibility = Visibility.Visible;
    }
}
