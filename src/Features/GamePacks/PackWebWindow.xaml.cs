using Arietta.Helpers;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.Web.WebView2.Core;
using System;
using System.Threading.Tasks;
using Windows.System;

namespace Arietta.Features.GamePacks;

public sealed partial class PackWebWindow : Window
{
    private static PackWebWindow? _current;
    private bool _coreReady;
    private bool _closed;
    private bool _shownOnce;
    private string? _scriptId;
    private string _title = "";
    private string _url = "";
    private string? _ua;
    private string? _script;

    private const string ErrorReport = """
        (() => {
          const report = (m) => { try { window.chrome.webview.postMessage('__packweb: ' + m); } catch {} };
          window.addEventListener('error', (e) => report('error: ' + e.message + ' @' + e.filename + ':' + e.lineno));
          window.addEventListener('unhandledrejection', (e) => report('rejection: ' + (e.reason && e.reason.message ? e.reason.message : e.reason)));
        })();
        """;


    private PackWebWindow(string title, string url, string? ua, string? script)
    {
        this.InitializeComponent();

        this.Activated += (_, _) =>
        {
            if (_shownOnce || _closed)
            {
                return;
            }
            _shownOnce = true;
            _ = ReloadAsync();
        };
        this.Closed += (_, _) =>
        {
            _closed = true;
            if (ReferenceEquals(_current, this))
            {
                _current = null;
            }
        };
        ApplyArgs(title, url, ua, script);

        this.AppWindow.Resize(new Windows.Graphics.SizeInt32(620, 1140));
        try
        {
            this.AppWindow.TitleBar.IconShowOptions = IconShowOptions.HideIconAndSystemMenu;
        }
        catch (Exception ex)
        {
            AppConfig.GetLogger("PackWeb").LogWarning(ex, "Failed to configure pack web window title bar");
        }
    }

    public static void Show(string title, string url, string? ua, string? script)
    {
        if (_current is not null)
        {
            _current.ApplyArgs(title, url, ua, script);
            _current.Activate();
            _ = _current.ReloadAsync();
            return;
        }
        _current = new PackWebWindow(title, url, ua, script);
        _current.Activate();
    }


    private void ApplyArgs(string title, string url, string? ua, string? script)
    {
        _title = title;
        _url = url;
        _ua = ua;
        _script = script;
        Title = title;
    }


    private async Task ReloadAsync()
    {
        if (_closed)
        {

            return;
        }
        try
        {
            await EnsureCoreAsync();
            if (Web.CoreWebView2 is null)
            {
                return;
            }

            await InstallScriptAsync();
            Web.CoreWebView2.Navigate(_url);
        }
        catch (Exception ex)
        {
            AppConfig.GetLogger("PackWeb").LogError(ex, "Failed to open pack web window: {Title}", _title);
        }
    }


    private async Task EnsureCoreAsync()
    {
        if (_coreReady && Web.CoreWebView2 is not null)
        {
            return;
        }

        WebviewHost.UseDataFolder();
        await Web.EnsureCoreWebView2Async();
        if (Web.CoreWebView2 is null)
        {
            return;
        }
        var core = Web.CoreWebView2;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = true;
        core.NavigationCompleted += (_, args) =>
        {
            if (!args.IsSuccess)
            {
                AppConfig.GetLogger("PackWeb").LogWarning(
                    "Pack web page failed to load: {Status}", args.WebErrorStatus);
            }
        };

        core.WebMessageReceived += (_, args) =>
        {
            try
            {
                string message = args.TryGetWebMessageAsString();
                if (message.Contains("__packweb:"))
                {
                    AppConfig.GetLogger("PackWeb").LogWarning("[Pack web JS] {Message}", message);
                }
            }
            catch { }
        };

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
        _coreReady = true;
    }

    private async Task InstallScriptAsync()
    {
        if (Web.CoreWebView2 is null)
        {
            return;
        }
        if (_scriptId is not null)
        {
            try
            {
                Web.CoreWebView2.RemoveScriptToExecuteOnDocumentCreated(_scriptId);
            }
            catch { }
            _scriptId = null;
        }

        if (!string.IsNullOrWhiteSpace(_ua))
        {
            Web.CoreWebView2.Settings.UserAgent = _ua;
        }
        string combined = ErrorReport;
        if (!string.IsNullOrWhiteSpace(_script))
        {
            combined += "\n" + _script;
        }
        _scriptId = await Web.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(combined);
    }
}
