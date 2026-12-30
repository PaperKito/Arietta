using Arietta.Features.GachaLog;
using Arietta.Frameworks;
using Arietta.Helpers;
using Arietta.Localization;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Vanara.PInvoke;

namespace Arietta.Features.CloudGame;

public sealed partial class CloudGamePlayWindow : WindowEx
{
    private static CloudGamePlayWindow? _active;

    private const string DefaultIconPath = "Assets/Image/Game/gameicon_cloudgame.ico";

    public static bool IsOpen => _active is not null && _active._launch.CaptureHeaders;

    public static event Action? OpenStateChanged;

    private CloudGameLaunch _launch;

    private bool _closed;

    private const string HideCursorConfigKey = "CloudGameHideCursor";

    private bool _cursorFixEnabled;

    private bool _hideCursor;

    private bool _manualShowCursor;

    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _cursorHideTimer;

    private const string CursorHideMessage = "cg:cursor:hide";
    private const string CursorShowMessage = "cg:cursor:show";
    private const string CursorRequestMessage = "cg:req";
    private const string CursorExitMessage = "cg:exit";
    private const string CursorLockedMessage = "cg:lock";
    private const string CursorUnlockedMessage = "cg:unlock";
    private const string CursorErrorMessage = "cg:err";

    private const string CursorFixScript = """
        (function () {
          if (window.top !== window || window.__ariettaCloudHook) return;
          window.__ariettaCloudHook = true;
          function post(msg) {
            try { window.chrome && window.chrome.webview && window.chrome.webview.postMessage(msg); } catch (e) { }
          }
          var altCodes = [];
          function dispatchAltUp(code) {
            try {
              var ev = new KeyboardEvent('keyup', { key: 'Alt', code: code, bubbles: true, cancelable: true, view: window });
              try {
                Object.defineProperty(ev, 'keyCode', { get: function () { return 18; } });
                Object.defineProperty(ev, 'which', { get: function () { return 18; } });
              } catch (e) { }
              ev.__ariettaSynthetic = true;
              document.dispatchEvent(ev);
            } catch (e) { }
          }
          window.__ariettaAltUp = function () {
            var list = altCodes.length ? altCodes.slice() : ['AltLeft'];
            altCodes.length = 0;
            for (var i = 0; i < list.length; i++) dispatchAltUp(list[i]);
          };
          window.addEventListener('keydown', function (e) {
            if (e.__ariettaSynthetic) return;
            if (e.key === 'Alt' || e.code === 'AltLeft' || e.code === 'AltRight') {
              var c = e.code === 'AltRight' ? 'AltRight' : 'AltLeft';
              if (altCodes.indexOf(c) < 0) altCodes.push(c);
            }
          }, true);
          window.addEventListener('keyup', function (e) {
            if (e.__ariettaSynthetic) return;
            if (e.key === 'Alt' || e.code === 'AltLeft' || e.code === 'AltRight') window.__ariettaAltUp();
          }, true);
          window.addEventListener('blur', function () { altCodes.length = 0; }, true);
          var origReq = Element.prototype.requestPointerLock;
          if (origReq) {
            Element.prototype.requestPointerLock = function () {
              post('cg:req');
              return origReq.apply(this, arguments);
            };
          }
          var origExit = Document.prototype.exitPointerLock;
          if (origExit) {
            Document.prototype.exitPointerLock = function () {
              post('cg:exit');
              return origExit.apply(this, arguments);
            };
          }
          document.addEventListener('pointerlockchange', function () {
            post(document.pointerLockElement ? 'cg:lock' : 'cg:unlock');
          });
          document.addEventListener('pointerlockerror', function () {
            post('cg:err');
          });
        })();
        """;

    public static void Open(CloudGameLaunch launch)
    {
        if (_active is not null)
        {
            if (string.Equals(_active._launch.Url, launch.Url, StringComparison.OrdinalIgnoreCase))
            {
                _active.Show();
                return;
            }

            _active.Reload(launch);
            _active.Show();
            return;
        }
        var window = new CloudGamePlayWindow(launch);
        _active = window;
        OpenStateChanged?.Invoke();
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_active, window))
            {
                _active = null;
                OpenStateChanged?.Invoke();
            }
        };
        window.Show();
    }

    public CloudGamePlayWindow(CloudGameLaunch launch)
    {
        _launch = launch;
        this.InitializeComponent();
        _cursorFixEnabled = !string.Equals(AppConfig.GetConfig(HideCursorConfigKey), "off", StringComparison.OrdinalIgnoreCase);
        Title = ResolveTitle(launch);
        SetWindowIcon(ResolveIcon(launch));

        AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
        Web.Loaded += async (_, _) => await EnsureWebviewAsync();
        _cursorHideTimer = DispatcherQueue.CreateTimer();
        _cursorHideTimer.Interval = TimeSpan.FromMilliseconds(15);
        _cursorHideTimer.IsRepeating = true;
        _cursorHideTimer.Tick += (_, _) => ForceHideCursor();
        this.Closed += (_, _) =>
        {
            _closed = true;
            _cursorHideTimer.Stop();
            ApplyNativeCursorHidden(false);
            Web.Close();
        };

        this.Activated += (_, args) =>
        {
            if (args.WindowActivationState == WindowActivationState.Deactivated)
            {
                SetHideCursor(false);
            }
        };
    }

    private void Reload(CloudGameLaunch launch)
    {
        if (_closed)
        {
            return;
        }
        _launch = launch;
        Title = ResolveTitle(launch);
        SetWindowIcon(ResolveIcon(launch));
        SetHideCursor(false);
        var core = Web.CoreWebView2;
        if (core is not null)
        {
            ApplyCaptureSubscription(core);
            core.Navigate(launch.Url);
            Web.Focus(FocusState.Programmatic);
        }
        OpenStateChanged?.Invoke();
    }

    private static string ResolveTitle(CloudGameLaunch launch)
        => string.IsNullOrWhiteSpace(launch.Title) ? Lang.Instance.CloudGame_WindowTitle : launch.Title;

    private static string ResolveIcon(CloudGameLaunch launch)
        => string.IsNullOrWhiteSpace(launch.IconPath) ? DefaultIconPath : launch.IconPath;

    private void ApplyCaptureSubscription(CoreWebView2 core)
    {
        core.WebResourceResponseReceived -= CaptureCloudApiHeaders;
        if (_launch.CaptureHeaders)
        {
            core.WebResourceResponseReceived += CaptureCloudApiHeaders;
        }
    }

    private void SetHideCursor(bool hide, bool centerOnShow = false)
    {
        if (_hideCursor == hide)
        {
            return;
        }
        _hideCursor = hide;
        if (_closed)
        {
            return;
        }
        if (_cursorFixEnabled && hide && !_manualShowCursor)
        {
            ApplyNativeCursorHidden(true);
            _cursorHideTimer.Start();
        }
        else
        {
            _cursorHideTimer.Stop();
            ApplyNativeCursorHidden(false);

            if (centerOnShow)
            {
                CenterCursor();
            }
        }
        AppConfig.GetLogger<CloudGamePlayWindow>().LogInformation("CloudGame cursor state: hide={Hide}", hide);
    }

    private void ApplyNativeCursorHidden(bool hidden)
    {
        if (hidden)
        {
            CursorSetHook.Suppress = 1;
            _ = SetCursor(IntPtr.Zero);
        }
        else
        {
            CursorSetHook.Suppress = 0;
            RestoreArrowCursor();
        }
    }

    private void CenterCursor()
    {
        try
        {
            if (GetWindowRect(WindowHandle, out RECT rc))
            {
                _ = SetCursorPos((rc.Left + rc.Right) / 2, (rc.Top + rc.Bottom) / 2);
            }
        }
        catch
        {

        }
    }

    private void ForceHideCursor()
    {
        if (_closed || !_cursorFixEnabled || !_hideCursor || _manualShowCursor)
        {
            _cursorHideTimer.Stop();
            CursorSetHook.Suppress = 0;
            return;
        }
        if (!GetCursorPos(out POINT pt))
        {
            return;
        }
        if (GetForegroundWindow() != WindowHandle || !IsCursorOverOurWindow(pt))
        {
            LogCursorDiagOnce();
            return;
        }
        CursorSetHook.Suppress = 1;
        _ = SetCursor(IntPtr.Zero);
        if (++_diagTick % 60 == 0)
        {
            var ci = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
            _ = GetCursorInfo(ref ci);
            AppConfig.GetLogger<CloudGamePlayWindow>().LogInformation(
                "CloudGame cursor tick: calls={Calls} suppressed={Sup} flags={Flags} hCursor={HCursor} suppress={Suppress}",
                CursorSetHook.Calls, CursorSetHook.SuppressedCalls, ci.flags, ci.hCursor, CursorSetHook.Suppress);
        }
    }

    private int _diagTick;

    private int _cursorDiagCount;

    private void LogCursorDiagOnce()
    {
        if (_cursorDiagCount++ >= 3)
        {
            return;
        }
        IntPtr fg = GetForegroundWindow();
        _ = GetCursorPos(out POINT pt);
        IntPtr at = WindowFromPoint(pt);
        AppConfig.GetLogger<CloudGamePlayWindow>().LogInformation(
            "CloudGame cursor diag: fg={Fg} ours={Ours} at={At} atRoot={AtRoot}",
            fg, WindowHandle, at, at == IntPtr.Zero ? IntPtr.Zero : GetAncestor(at, 2));
    }

    private void RestoreArrowCursor()
    {
        try
        {
            if (GetCursorPos(out POINT pt) && IsCursorOverOurWindow(pt))
            {
                _ = SetCursor(LoadCursor(IntPtr.Zero, (IntPtr)32512 ));
            }
        }
        catch
        {

        }
    }

    private bool IsCursorOverOurWindow(POINT pt)
    {
        IntPtr hwnd = WindowFromPoint(pt);
        return hwnd != IntPtr.Zero && GetAncestor(hwnd, 2 ) == WindowHandle;
    }

    private async Task EnsureWebviewAsync()
    {
        try
        {

            WebviewHost.UseDataFolder();
            await Web.EnsureCoreWebView2Async();
            var core = Web.CoreWebView2;
            if (_cursorFixEnabled)
            {

                await core.AddScriptToExecuteOnDocumentCreatedAsync(CursorFixScript);
                core.WebMessageReceived -= OnWebMessage;
                core.WebMessageReceived += OnWebMessage;

                _ = CursorSetHook.Install();
            }

            ApplyCaptureSubscription(core);

            core.ContainsFullScreenElementChanged -= OnContainsFullScreenElementChanged;
            core.ContainsFullScreenElementChanged += OnContainsFullScreenElementChanged;
            core.NavigationCompleted -= OnNavigationCompleted;
            core.NavigationCompleted += OnNavigationCompleted;
            core.Navigate(_launch.Url);

            Web.Focus(FocusState.Programmatic);
        }
        catch (Exception e)
        {
            AppConfig.GetLogger<CloudGamePlayWindow>().LogError(e, "Failed to initialize cloud game WebView2");
        }
    }

    private void OnWebMessage(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        try
        {
            string msg = args.TryGetWebMessageAsString();
            AppConfig.GetLogger<CloudGamePlayWindow>().LogInformation("CloudGame web message: {Msg}", msg);
            switch (msg)
            {
                case CursorHideMessage:
                case CursorRequestMessage:
                case CursorLockedMessage:
                    SetHideCursor(true);
                    break;
                case CursorShowMessage:
                case CursorExitMessage:
                case CursorUnlockedMessage:
                case CursorErrorMessage:
                    SetHideCursor(false, centerOnShow: true);
                    break;
            }
        }
        catch (Exception e)
        {
            AppConfig.GetLogger<CloudGamePlayWindow>().LogWarning(e, "Failed to handle cloud game web message");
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
            string? cookie = null, xToken = null, traceId = null;
            foreach (var pair in args.Request.Headers)
            {
                switch (pair.Key.ToLowerInvariant())
                {
                    case "cookie":
                        cookie = pair.Value;
                        break;
                    case "x-token":
                        xToken = pair.Value;
                        break;
                    case "x-b3-traceid":
                        traceId = pair.Value;
                        break;
                }
            }
            CloudGameSession.Update(cookie, xToken, traceId);

            if (!string.IsNullOrWhiteSpace(xToken))
            {
                DispatcherQueue.TryEnqueue(async () => await CloudGameLoginStore.SaveFromWebviewAsync(sender));
            }
        }
        catch (Exception e)
        {
            AppConfig.GetLogger<CloudGamePlayWindow>().LogWarning(e, "Failed to intercept cloud gaming request headers");
        }
    }

    private void OnNavigationCompleted(CoreWebView2 sender, CoreWebView2NavigationCompletedEventArgs e)
    {

        SetHideCursor(false);
    }

    private void NotifyAltReleased()
    {
        var core = Web.CoreWebView2;
        if (core is null || _closed)
        {
            return;
        }
        _ = core.ExecuteScriptAsync("window.__ariettaAltUp&&window.__ariettaAltUp()");
    }

    private void OnContainsFullScreenElementChanged(CoreWebView2 sender, object e)
    {
        if (_closed || !sender.ContainsFullScreenElement) return;

        try
        {
            if (AppWindow.Presenter.Kind != AppWindowPresenterKind.FullScreen)
            {
                AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
            }
        }
        catch (Exception ex)
        {
            AppConfig.GetLogger<CloudGamePlayWindow>().LogWarning(ex, "Failed to sync fullscreen presenter");
        }
    }

    protected override unsafe IntPtr WindowSubclassProc(HWND hWnd, uint uMsg, IntPtr wParam, IntPtr lParam, nuint uIdSubclass, IntPtr dwRefData)
    {

        if (uMsg == 0x0020 && _cursorFixEnabled && _hideCursor && !_manualShowCursor && !_closed && (lParam.ToInt64() & 0xFFFF) == 1 )
        {
            _ = SetCursor(IntPtr.Zero);
            return IntPtr.Zero;
        }

        if (_cursorFixEnabled && !_closed
            && (uMsg == 0x0105 || uMsg == 0x0101 )
            && wParam == (nint)0x12 )
        {
            NotifyAltReleased();
        }

        if (uMsg == (uint)User32.WindowMessage.WM_KEYDOWN && wParam == (nint)0x7A && !_closed)
        {
            try
            {
                bool isFull = AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen;
                AppWindow.SetPresenter(isFull ? AppWindowPresenterKind.Overlapped : AppWindowPresenterKind.FullScreen);
                if (isFull)
                {

                    AppWindow.TitleBar.ExtendsContentIntoTitleBar = false;
                    AppWindow.TitleBar.IconShowOptions = IconShowOptions.ShowIconAndSystemMenu;
                }
            }
            catch (Exception ex)
            {
                AppConfig.GetLogger<CloudGamePlayWindow>().LogWarning(ex, "Failed to toggle fullscreen");
            }
            return IntPtr.Zero;
        }

        if (uMsg == (uint)User32.WindowMessage.WM_KEYDOWN && wParam == (nint)0x78 && !_closed)
        {
            _manualShowCursor = !_manualShowCursor;
            if (_manualShowCursor)
            {
                _cursorHideTimer.Stop();
                ApplyNativeCursorHidden(false);
            }
            else if (_cursorFixEnabled && _hideCursor)
            {
                ApplyNativeCursorHidden(true);
                _cursorHideTimer.Start();
            }
            return IntPtr.Zero;
        }
        return base.WindowSubclassProc(hWnd, uMsg, wParam, lParam, uIdSubclass, dwRefData);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int X, int Y);

    [StructLayout(LayoutKind.Sequential)]
    private struct CURSORINFO
    {
        public int cbSize;
        public int flags;
        public IntPtr hCursor;
        public POINT ptScreenPos;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorInfo(ref CURSORINFO pci);

    [DllImport("user32.dll")]
    private static extern IntPtr SetCursor(IntPtr hCursor);

    [DllImport("user32.dll")]
    private static extern IntPtr LoadCursor(IntPtr hInstance, IntPtr lpCursorName);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(POINT point);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

}
