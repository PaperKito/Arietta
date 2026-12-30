using Microsoft.Extensions.Logging;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using Arietta.Frameworks;
using Arietta.Localization;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Windows.Graphics;

namespace Arietta.Features.GachaLog;

public sealed partial class CloudGameWindow : WindowEx
{

    private const int TitleBarHeight = 48;

    private readonly Func<GachaParams, Task> _onGrabbed;

    private readonly string? _targetPlayerId;

    private readonly CloudGameWindowMode _mode;

    private string? _capturedCookie;
    private string? _capturedXToken;
    private string? _capturedTraceId;

    private bool _autoImporting;

    private bool _grabbing;

    private bool _closed;


    public CloudGameWindow(Func<GachaParams, Task> onGrabbed, string? targetPlayerId = null,
        CloudGameWindowMode mode = CloudGameWindowMode.ManualGrab)
    {
        _onGrabbed = onGrabbed;
        _targetPlayerId = targetPlayerId;
        _mode = mode;
        this.InitializeComponent();

        Title = Lang.Instance.CloudGame_WindowTitle;

        SetWindowIcon(Path.Combine("Assets", "Image", "Game", "gameicon_cloudgame.ico"));

        SystemBackdrop = new Microsoft.UI.Xaml.Media.DesktopAcrylicBackdrop();

        AppWindow.TitleBar.ExtendsContentIntoTitleBar = true;

        AppWindow.TitleBar.IconShowOptions = IconShowOptions.HideIconAndSystemMenu;
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        AdaptTitleBarButtonColorToActuallTheme();
        CenterInScreen(1180, 780);

        Button_Grab.Visibility = _mode == CloudGameWindowMode.ManualGrab ? Visibility.Visible : Visibility.Collapsed;

        if (!string.IsNullOrEmpty(_targetPlayerId))
        {
            SetTargetUidPrompt(_targetPlayerId);
        }
        else
        {
            SetStatus(Lang.Instance.CloudGame_StatusDefault, false);
        }
        RootGrid.Loaded += (_, _) =>
        {
            AdaptTitleBarButtonColorToActuallTheme();
            UpdateDragRectangles();
        };
        AppTitleBar.SizeChanged += (_, _) => UpdateDragRectangles();
        Button_Grab.SizeChanged += (_, _) => UpdateDragRectangles();
        AppWindow.Changed += (_, _) =>
        {
            if (!_closed)
            {
                UpdateDragRectangles();
            }
        };
        RootGrid.ActualThemeChanged += (_, _) => AdaptTitleBarButtonColorToActuallTheme();
        Web.Loaded += async (_, _) => await EnsureWebviewAsync();

        this.Closed += (_, _) =>
        {
            _closed = true;
            Web.Close();
        };
    }

    private void UpdateDragRectangles()
    {
        if (_closed)
        {
            return;
        }
        if (!AppWindowTitleBar.IsCustomizationSupported() || AppWindow.TitleBar.ExtendsContentIntoTitleBar != true)
        {
            return;
        }
        int height = (int)(TitleBarHeight * UIScale);

        int grabWidth = Button_Grab.Visibility == Visibility.Visible
            ? (int)(Button_Grab.ActualWidth * UIScale) + (int)(12 * UIScale)
            : 0;
        int split = (int)(AppTitleBar.ActualWidth * UIScale) - (int)(150 * UIScale) - grabWidth;
        if (height <= 0 || split <= 0)
        {
            return;
        }
        SetDragRectangles(new RectInt32(0, 0, split, height));
    }


    private async Task EnsureWebviewAsync()
    {
        try
        {

            Arietta.Helpers.WebviewHost.UseDataFolder();
            await Web.EnsureCoreWebView2Async();

            Web.CoreWebView2.WebResourceResponseReceived -= CaptureCloudApiHeaders;
            Web.CoreWebView2.WebResourceResponseReceived += CaptureCloudApiHeaders;
            Web.CoreWebView2.Navigate(CloudGameClient.CloudHomePage);
        }
        catch (Exception e)
        {
            AppConfig.GetLogger<CloudGameWindow>().LogError(e, "Failed to initialize WebView2");
            SetStatus(Lang.Instance.CloudGame_StatusNoRuntime, false);
        }
    }


    private void CaptureCloudApiHeaders(CoreWebView2 sender, CoreWebView2WebResourceResponseReceivedEventArgs args)
    {
        try
        {
            string uri = args.Request.Uri;
            if (!uri.StartsWith(CloudGameClient.CloudApiBase, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            var headers = args.Request.Headers;
            foreach (var pair in headers)
            {
                switch (pair.Key.ToLowerInvariant())
                {
                    case "cookie":
                        _capturedCookie = pair.Value;
                        break;
                    case "x-token":
                        _capturedXToken = pair.Value;
                        break;
                    case "x-b3-traceid":
                        _capturedTraceId = pair.Value;
                        break;
                }
            }

            bool hasCredential = _capturedCookie is not null || !string.IsNullOrWhiteSpace(_capturedXToken);
            if (!hasCredential)
            {
                return;
            }

            CloudGameSession.Update(_capturedCookie, _capturedXToken, _capturedTraceId);
            if (_mode == CloudGameWindowMode.AutoImport && !string.IsNullOrWhiteSpace(_capturedXToken))
            {

                DispatcherQueue.TryEnqueue(async () => await TryAutoImportAsync(sender));
            }
            else
            {

                DispatcherQueue.TryEnqueue(() => SetStatus(Lang.Instance.CloudGame_StatusSessionReady, false));
            }
        }
        catch (Exception e)
        {
            AppConfig.GetLogger<CloudGameWindow>().LogWarning(e, "Failed to intercept cloud gaming request headers");
        }
    }

    private async void Grab_Click(object sender, RoutedEventArgs e)
    {
        if (_grabbing || _closed)
        {
            return;
        }
        _grabbing = true;
        Button_Grab.IsEnabled = false;
        GrabProgress.Visibility = Visibility.Visible;
        GrabProgress.IsActive = true;
        SetStatus(Lang.Instance.CloudGame_StatusGrabbing, false);
        try
        {
            if (Web.CoreWebView2 is null)
            {
                await EnsureWebviewAsync();
            }

            (GachaParams? Params, string? Error) result;
            if (_capturedCookie is not null || _capturedXToken is not null)
            {
                result = await CloudGameClient.TryBuildParamsWithCapturedHeadersAsync(
                    _capturedCookie, _capturedXToken, _capturedTraceId);
            }
            else
            {

                var core = Web.CoreWebView2;
                if (core is null)
                {
                    SetStatus(Lang.Instance.CloudGame_StatusNoRuntime, true);
                    return;
                }
                var cookies = await core.CookieManager.GetCookiesAsync("https://mc.kurogames.com/");
                var dict = cookies.ToDictionary(c => c.Name, c => c.Value);
                result = await CloudGameClient.TryBuildParamsAsync(dict);
            }

            if (result.Params is null)
            {
                SetStatus(string.Format(Lang.Instance.CloudGame_StatusFailReason, result.Error ?? "未知原因"), true);
                return;
            }
            SetStatus(string.Format(Lang.Instance.CloudGame_StatusOk, result.Params.PlayerId), false);
            Close();
            await _onGrabbed(result.Params);
        }
        catch (Exception ex)
        {
            AppConfig.GetLogger<CloudGameWindow>().LogError(ex, "Failed to grab cloud gacha link");
            SetStatus(string.Format(Lang.Instance.CloudGame_StatusFailReason, ex.Message), true);
        }
        finally
        {
            _grabbing = false;
            if (!_closed)
            {
                Button_Grab.IsEnabled = true;
                GrabProgress.Visibility = Visibility.Collapsed;
                GrabProgress.IsActive = false;
            }
        }
    }

    private async Task TryAutoImportAsync(CoreWebView2 core)
    {
        if (_autoImporting || _closed)
        {
            return;
        }
        _autoImporting = true;
        try
        {
            var (parameters, error) = await CloudGameClient.TryBuildParamsWithCapturedHeadersAsync(
                _capturedCookie, _capturedXToken, _capturedTraceId);
            if (parameters is null)
            {
                SetStatus(string.Format(Lang.Instance.CloudGame_StatusFailReason, error ?? "未知原因"), true);
                return;
            }

            if (!string.IsNullOrEmpty(_targetPlayerId) && parameters.PlayerId != _targetPlayerId)
            {
                SetStatus(string.Format(Lang.Instance.CloudGame_ErrAccountMismatch, parameters.PlayerId, _targetPlayerId), true);
                return;
            }

            await CloudGameLoginStore.SaveFromWebviewAsync(core, force: true);
            SetStatus(string.Format(Lang.Instance.CloudGame_StatusOk, parameters.PlayerId), false);
            Close();
            await _onGrabbed(parameters);
        }
        catch (Exception ex)
        {
            AppConfig.GetLogger<CloudGameWindow>().LogError(ex, "Failed to auto import cloud gacha link");
            SetStatus(string.Format(Lang.Instance.CloudGame_StatusFailReason, ex.Message), true);
        }
        finally
        {
            _autoImporting = false;
        }
    }

    private void SetTargetUidPrompt(string uid)
    {
        string text = Lang.Instance.CloudGame_StatusLoginTarget;
        int pos = text.IndexOf("{0}", StringComparison.Ordinal);
        if (pos < 0)
        {
            SetStatus(text, false);
            return;
        }
        StatusPrefix.Text = text[..pos];
        StatusUid.Text = uid;
        StatusSuffix.Text = text[(pos + 3)..];
        var gray = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Gray);
        StatusPrefix.Foreground = gray;
        StatusSuffix.Foreground = gray;
    }

    private void SetStatus(string message, bool isError)
    {
        StatusPrefix.Text = message;
        StatusUid.Text = "";
        StatusSuffix.Text = "";
        StatusPrefix.Foreground = isError
            ? new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.IndianRed)
            : new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Gray);
    }
}

public enum CloudGameWindowMode
{

    ManualGrab,

    AutoImport,
}
