using Microsoft.Extensions.Logging;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.Web.WebView2.Core;
using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Windows.Graphics;
using Vanara.PInvoke;

namespace Arietta.Features.GamePacks;

internal sealed partial class PackWebViewWindow : Window
{
    private const int BaseWidth = 640;
    private const int BaseHeight = 500;
    private const string Host = "arietta.webview";
    private const string PageName = "page.html";

    private static PackWebViewWindow? _current;

    private readonly TaskCompletionSource<string?> _result = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly string _html;
    private readonly CancellationTokenSource _lifeCts = new();
    private readonly CancellationTokenRegistration _cancelReg;
    private bool _started;

    private PackWebViewWindow(string html, string title, CancellationToken ct)
    {
        InitializeComponent();
        _html = html;
        Title = title;

        int width = BaseWidth;
        int height = BaseHeight;
        try
        {
            double scale = User32.GetDpiForWindow((IntPtr)AppWindow.Id.Value) / 96d;
            if (scale > 1)
            {
                width = (int)(BaseWidth * scale);
                height = (int)(BaseHeight * scale);
            }
        }
        catch { }

        AppWindow.Resize(new SizeInt32(width, height));
        try
        {
            var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary)?.WorkArea;
            if (area is { } rect)
            {
                AppWindow.Move(new PointInt32(
                    rect.X + (rect.Width - width) / 2,
                    rect.Y + (rect.Height - height) / 2));
            }
            AppWindow.TitleBar.IconShowOptions = IconShowOptions.HideIconAndSystemMenu;
        }
        catch (Exception ex)
        {
            AppConfig.GetLogger("PackWebView").LogWarning(ex, "Failed to configure webview window");
        }

        Closed += (_, _) =>
        {
            if (ReferenceEquals(_current, this))
            {
                _current = null;
            }
            _lifeCts.Cancel();
            _result.TrySetResult(null);
        };
        _cancelReg = ct.Register(() => DispatcherQueue.TryEnqueue(Close));

        Activated += (_, _) =>
        {
            if (_started)
            {
                return;
            }
            _started = true;
            _ = RunAsync();
        };
    }


    private async Task RunAsync()
    {
        string? data = await LoadAndWaitAsync(_lifeCts.Token);
        if (_result.TrySetResult(data))
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                _cancelReg.Dispose();
                Close();
            });
        }
    }


    private async Task<string?> LoadAndWaitAsync(CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var reg = ct.Register(() => tcs.TrySetResult(null));
        try
        {

            Arietta.Helpers.WebviewHost.UseDataFolder();
            await Web.EnsureCoreWebView2Async();
            CoreWebView2? core = Web.CoreWebView2;
            if (core is null)
            {
                return null;
            }
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;

            string dir = Path.Combine(AppConfig.LocalFolder, "webview", "page");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, PageName), _html, new UTF8Encoding(false));
            core.SetVirtualHostNameToFolderMapping(Host, dir, CoreWebView2HostResourceAccessKind.DenyCors);
            core.WebMessageReceived += (sender, args) =>
            {
                try
                {
                    string raw = args.TryGetWebMessageAsString();
                    using var doc = JsonDocument.Parse(raw);
                    JsonElement root = doc.RootElement;
                    string type = root.TryGetProperty("type", out JsonElement t) ? t.GetString() ?? "" : "";
                    string data = root.TryGetProperty("data", out JsonElement d) ? d.GetString() ?? "" : "";
                    if (type == "success" && data.Length > 0)
                    {
                        tcs.TrySetResult(data);
                    }
                    else if (type == "error" || type == "close")
                    {
                        tcs.TrySetResult(null);
                    }
                }
                catch { }
            };
            core.Navigate($"https://{Host}/{PageName}?t={DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}");
            return await tcs.Task;
        }
        catch (Exception ex)
        {
            AppConfig.GetLogger("PackWebView").LogWarning(ex, "Webview window init failed");
            return null;
        }
    }

    public static Task<string?> ShowAsync(string html, CancellationToken ct, string title = "安全验证")
    {
        var window = new PackWebViewWindow(html, title, ct);
        _current = window;
        window.Activate();
        return window._result.Task;
    }
}
