using Arietta.Core;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Microsoft.Web.WebView2.Core;
using System;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Arietta.Features.GamePacks;

public sealed class PackCommunityLoginDialog
{
    private readonly GamePack _pack;
    private readonly ContentDialog _dialog;
    private readonly TextBox _textBoxToken = new() { PlaceholderText = "粘贴账号凭证" };
    private readonly TextBox _textBoxPhone = new() { PlaceholderText = "手机号" };
    private readonly TextBox _textBoxCode = new() { PlaceholderText = "短信验证码" };
    private readonly PasswordBox _passwordBox = new() { PlaceholderText = "密码" };
    private readonly Button _buttonSendCode = new() { Content = "发送验证码", VerticalAlignment = VerticalAlignment.Stretch };
    private readonly TextBlock _textHint = new()
    {
        Opacity = 0.75,
        TextWrapping = TextWrapping.Wrap,
        FontSize = 12,
        MinHeight = 18,
    };
    private readonly RadioButton _radioToken = new() { Content = "Token 登录", IsChecked = true };
    private readonly RadioButton _radioAccount = new() { Content = "账号登录" };
    private readonly RadioButton _radioQr = new() { Content = "扫码登录" };

    private readonly RadioButton _radioCodeMode = new() { Content = "验证码", IsChecked = true, FontSize = 12 };
    private readonly RadioButton _radioPasswordMode = new() { Content = "密码", FontSize = 12 };
    private readonly StackPanel _panelToken;
    private readonly StackPanel _panelAccount;
    private readonly StackPanel _panelQr;
    private readonly Grid _rowCode;
    private readonly Grid _rowPassword;

    private readonly Grid _panelHost = new();
    private readonly Border _card = new();

    private readonly WebView2 _qrView = new()
    {
        Width = 220,
        Height = 220,
        HorizontalAlignment = HorizontalAlignment.Center,
    };
    private bool _qrReady;
    private CancellationTokenSource? _captchaCts;
    private CancellationTokenSource? _qrCts;
    private int _busy;

    public string? Credential { get; private set; }


    public PackCommunityLoginDialog(XamlRoot xamlRoot, GamePack pack, string credentialLabel, string credentialHelp)
    {
        _pack = pack;

        _panelToken = new StackPanel { Spacing = 12 };
        _panelToken.Children.Add(FormRow("凭证", _textBoxToken));
        _panelToken.Children.Add(BuildHelp(credentialHelp.Length > 0
            ? credentialHelp
            : "在浏览器登录账号后，复制对应的凭证字段。"));

        var phoneRow = new Grid { ColumnSpacing = 8 };
        phoneRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        phoneRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _buttonSendCode.MinWidth = 110;
        Grid.SetColumn(_textBoxPhone, 0);
        Grid.SetColumn(_buttonSendCode, 1);
        phoneRow.Children.Add(_textBoxPhone);
        phoneRow.Children.Add(_buttonSendCode);

        _panelAccount = new StackPanel { Spacing = 12 };
        _panelAccount.Children.Add(phoneRow);

        var modeRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 20 };
        modeRow.Children.Add(_radioCodeMode);
        modeRow.Children.Add(_radioPasswordMode);
        _panelAccount.Children.Add(modeRow);

        _rowCode = FormRow("验证码", _textBoxCode);
        _rowPassword = FormRow("密码", _passwordBox);
        _rowPassword.Visibility = Visibility.Collapsed;
        _panelAccount.Children.Add(_rowCode);
        _panelAccount.Children.Add(_rowPassword);

        var qrRefresh = new Button
        {
            Content = "刷新二维码",
            HorizontalAlignment = HorizontalAlignment.Left,
        };

        var qrCard = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            Padding = new Thickness(8),
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Microsoft.UI.Colors.White),
        };
        qrCard.Child = _qrView;
        _panelQr = new StackPanel { Spacing = 12 };
        _panelQr.Children.Add(qrCard);
        _panelQr.Children.Add(new TextBlock
        {
            Text = "请用手机 App 扫描二维码，并在手机上确认登录。",
            FontSize = 12,
            Opacity = 0.7,
            TextWrapping = TextWrapping.Wrap,
        });
        _panelQr.Children.Add(qrRefresh);

        var radioRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 20,
            Margin = new Thickness(0, 0, 0, 4),
        };
        radioRow.Children.Add(_radioToken);
        radioRow.Children.Add(_radioAccount);
        radioRow.Children.Add(_radioQr);

        _card.Padding = new Thickness(14);
        _card.CornerRadius = new CornerRadius(8);
        _card.Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"];
        _card.BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"];
        _card.BorderThickness = new Thickness(1);
        _panelHost.Children.Add(_panelToken);
        _panelHost.Children.Add(_panelAccount);
        _panelHost.Children.Add(_panelQr);
        _card.Child = _panelHost;

        var stack = new StackPanel { Spacing = 12, MinWidth = 400 };
        stack.Children.Add(radioRow);
        stack.Children.Add(_card);
        stack.Children.Add(_textHint);

        _dialog = new ContentDialog
        {
            Title = string.IsNullOrEmpty(credentialLabel) ? "登录" : $"登录 · {credentialLabel}",
            Content = stack,
            CloseButtonText = "取消",
            PrimaryButtonText = "登录",
            XamlRoot = xamlRoot,
        };

        _radioToken.Checked += (_, _) => UpdatePanels();
        _radioAccount.Checked += (_, _) => UpdatePanels();
        _radioQr.Checked += (_, _) => UpdatePanels();
        _radioCodeMode.Checked += (_, _) => UpdateAccountMode();
        _radioPasswordMode.Checked += (_, _) => UpdateAccountMode();
        qrRefresh.Click += (_, _) => _ = StartQrLoginAsync();
        _buttonSendCode.Click += async (_, _) => await SendCodeAsync();
        _dialog.Closed += (_, _) =>
        {
            CancelCaptcha();
            CancelQr();
            try
            {
                _qrView.Close();
            }
            catch { }
        };
        _dialog.PrimaryButtonClick += async (_, args) =>
        {
            args.Cancel = true;
            await ConfirmAsync();
        };
        UpdatePanels();
    }


    private static Grid FormRow(string label, FrameworkElement control)
    {
        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var text = new TextBlock
        {
            Text = label,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
        };
        Grid.SetColumn(text, 0);
        Grid.SetColumn(control, 1);
        row.Children.Add(text);
        row.Children.Add(control);
        return row;
    }


    private bool ByToken => _radioToken.IsChecked == true;
    private bool ByAccount => _radioAccount.IsChecked == true;
    private bool ByQr => _radioQr.IsChecked == true;
    private bool ByPassword => _radioPasswordMode.IsChecked == true;

    private static TextBlock BuildHelp(string text)
    {
        var block = new TextBlock { FontSize = 11, Opacity = 0.6, TextWrapping = TextWrapping.Wrap };
        int pos = 0;
        foreach (Match m in LinkRegex.Matches(text))
        {
            if (m.Index > pos)
            {
                block.Inlines.Add(new Run { Text = text[pos..m.Index] });
            }
            bool named = m.Groups["label"].Success;
            string url = named ? m.Groups["url"].Value : m.Value;
            string label = named ? m.Groups["label"].Value : url;
            if (Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
            {
                var link = new Hyperlink { NavigateUri = uri };
                link.Inlines.Add(new Run { Text = label });
                block.Inlines.Add(link);
            }
            else
            {
                block.Inlines.Add(new Run { Text = label });
            }
            pos = m.Index + m.Length;
        }
        if (pos < text.Length)
        {
            block.Inlines.Add(new Run { Text = text[pos..] });
        }
        return block;
    }

    private static readonly Regex LinkRegex = new(
        @"\[(?<label>[^\]\r\n]+)\]\((?<url>https?://[^)\s]+)\)|(?<bare>https?://[^\s，。、；：）),;!?'""]+)",
        RegexOptions.Compiled);


    private void UpdatePanels()
    {
        _panelToken.Visibility = ByToken ? Visibility.Visible : Visibility.Collapsed;
        _panelAccount.Visibility = ByAccount ? Visibility.Visible : Visibility.Collapsed;
        _panelQr.Visibility = ByQr ? Visibility.Visible : Visibility.Collapsed;
        _textHint.Text = "";
        if (!ByAccount)
        {
            CancelCaptcha();
        }
        if (!ByQr)
        {
            CancelQr();
        }
        if (ByQr)
        {
            _ = StartQrLoginAsync();
        }
        UpdateAccountMode();
    }

    private void UpdateAccountMode()
    {
        bool pwd = ByPassword;
        _rowCode.Visibility = pwd ? Visibility.Collapsed : Visibility.Visible;
        _rowPassword.Visibility = pwd ? Visibility.Visible : Visibility.Collapsed;
        _buttonSendCode.Visibility = pwd ? Visibility.Collapsed : Visibility.Visible;
        if (pwd)
        {
            CancelCaptcha();
        }
    }


    private void CancelCaptcha()
    {
        try
        {
            _captchaCts?.Cancel();
        }
        catch (ObjectDisposedException) { }
    }


    private void CancelQr()
    {
        try
        {
            _qrCts?.Cancel();
        }
        catch (ObjectDisposedException) { }
    }


    public async Task<string?> ShowAsync()
    {
        try
        {
            _ = await _dialog.ShowAsync();
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"Login window failed to open: {ex.Message} (0x{ex.HResult:X8})", ex);
        }
        return Credential;
    }

    private async Task SendCodeAsync()
    {
        if (Interlocked.CompareExchange(ref _busy, 1, 0) == 1)
        {
            return;
        }
        try
        {
            string phone = _textBoxPhone.Text.Trim();
            if (!Regex.IsMatch(phone, @"^1[3-9]\d{9}$"))
            {
                _textHint.Text = "手机号格式不正确";
                return;
            }
            _buttonSendCode.IsEnabled = false;

            JsonElement rsp = await RunActionAsync(new { action = "login-send-code", phone });

            if (GetBool(rsp, "needCaptcha") && TryString(rsp, "gt", out string gt) && TryString(rsp, "challenge", out string challenge))
            {
                _textHint.Text = "正在加载安全验证，请完成滑块验证…";
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(180));
                _captchaCts = cts;
                string? captchaJson = await PackWebViewWindow.ShowAsync(
                    GeetestV3Html(gt, challenge, GetBool(rsp, "newCaptcha")), cts.Token);
                _captchaCts = null;
                if (captchaJson is null)
                {
                    _textHint.Text = "安全验证未完成（取消、加载失败或超时），可重试；也可改用 Token 登录";
                    _buttonSendCode.IsEnabled = true;
                    return;
                }
                using JsonDocument doc = JsonDocument.Parse(captchaJson);
                rsp = await RunActionAsync(new
                {
                    action = "login-send-code",
                    phone,
                    captcha = doc.RootElement.Clone(),
                });
            }

            if (GetBool(rsp, "ok"))
            {
                _textHint.Text = "验证码已发送，请查收短信";
                _ = StartCountdownAsync();
            }
            else
            {
                TryString(rsp, "message", out string msg);
                _textHint.Text = msg.Length > 0 ? msg : "发送验证码失败";
                _buttonSendCode.IsEnabled = true;
            }
        }
        catch (Exception ex)
        {
            _textHint.Text = $"发送验证码失败：{ex.Message}";
            _buttonSendCode.IsEnabled = true;
        }
        finally
        {
            Interlocked.Exchange(ref _busy, 0);
        }
    }


    private async Task StartCountdownAsync()
    {
        for (int i = 60; i > 0; i--)
        {
            _buttonSendCode.Content = $"{i}s";
            await Task.Delay(1000);
        }
        _buttonSendCode.Content = "发送验证码";
        _buttonSendCode.IsEnabled = true;
    }


    private async Task ConfirmAsync()
    {
        if (Interlocked.CompareExchange(ref _busy, 1, 0) == 1)
        {
            return;
        }
        try
        {
            _textHint.Text = "正在登录…";
            if (ByQr)
            {
                return;
            }
            if (ByToken)
            {
                string token = _textBoxToken.Text.Trim();
                if (token.Length < 20)
                {
                    _textHint.Text = "Token 无效：请粘贴完整的账号凭证";
                    return;
                }
                Credential = token;
                _dialog.Hide();
                return;
            }

            string phone = _textBoxPhone.Text.Trim();
            if (!Regex.IsMatch(phone, @"^1[3-9]\d{9}$"))
            {
                _textHint.Text = "手机号格式不正确";
                return;
            }

            JsonElement rsp;
            if (ByPassword)
            {
                string password = _passwordBox.Password ?? "";
                if (password.Length == 0)
                {
                    _textHint.Text = "请填写密码";
                    return;
                }
                rsp = await RunActionAsync(new { action = "login-password", phone, password });
            }
            else
            {
                string code = _textBoxCode.Text.Trim();
                if (code.Length == 0)
                {
                    _textHint.Text = "请填写短信验证码";
                    return;
                }
                rsp = await RunActionAsync(new { action = "login-phone", phone, code });
            }
            if (GetBool(rsp, "ok") && TryString(rsp, "credential", out string credential) && credential.Length > 0)
            {
                Credential = credential;
                _dialog.Hide();
                return;
            }
            TryString(rsp, "message", out string msg);
            _textHint.Text = msg.Length > 0 ? msg : "登录失败";
        }
        catch (Exception ex)
        {
            _textHint.Text = $"登录失败：{ex.Message}";
        }
        finally
        {
            Interlocked.Exchange(ref _busy, 0);
        }
    }


    private async Task<JsonElement> RunActionAsync(object parameters)
    {
        JsonElement result = await GamePackService.RunProviderAsync(_pack, "community-action", parameters, 60);
        return result.ValueKind == JsonValueKind.Object ? result : default;
    }

    private async Task StartQrLoginAsync()
    {
        CancelQr();
        var cts = new CancellationTokenSource();
        _qrCts = cts;
        try
        {
            _textHint.Text = "正在获取二维码…";
            JsonElement created = await RunActionAsync(new { action = "login-qrcode-create" });
            if (!GetBool(created, "ok")
                || !TryString(created, "url", out string url) || url.Length == 0
                || !TryString(created, "scanId", out string scanId))
            {
                TryString(created, "message", out string m);
                _textHint.Text = m.Length > 0 ? m : "获取二维码失败";
                return;
            }

            if (!await EnsureQrViewAsync())
            {
                _textHint.Text = "二维码组件初始化失败，可点「刷新二维码」重试，或改用 Token 登录";
                return;
            }
            if (cts.IsCancellationRequested)
            {
                return;
            }
            _qrView.NavigateToString(QrHtml(url));
            _textHint.Text = "请用手机 App 扫码";

            DateTime deadline = DateTime.UtcNow.AddSeconds(150);
            while (!cts.IsCancellationRequested && DateTime.UtcNow < deadline)
            {
                await Task.Delay(2000, cts.Token);
                JsonElement st = await RunActionAsync(new { action = "login-qrcode-poll", scanId });
                if (!GetBool(st, "ok"))
                {
                    TryString(st, "message", out string m);
                    _textHint.Text = m.Length > 0 ? m : "扫码状态查询失败";
                    continue;
                }
                TryString(st, "state", out string state);
                if (state == "confirmed" && TryString(st, "credential", out string cred) && cred.Length > 0)
                {
                    Credential = cred;
                    cts.Cancel();
                    _dialog.Hide();
                    return;
                }
                if (state == "expired")
                {
                    _textHint.Text = "二维码已过期，请点「刷新二维码」重试";
                    return;
                }
                if (state == "scanned")
                {
                    _textHint.Text = "已扫描，请在手机上确认登录";
                }
            }
            if (!cts.IsCancellationRequested && Credential is null)
            {
                _textHint.Text = "二维码已超时，请点「刷新二维码」重试";
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _textHint.Text = $"扫码登录失败：{ex.Message}";
        }
        finally
        {
            if (ReferenceEquals(_qrCts, cts))
            {
                _qrCts = null;
            }
            cts.Cancel();
        }
    }

    private async Task<bool> EnsureQrViewAsync()
    {
        if (_qrReady)
        {
            return true;
        }
        try
        {

            Arietta.Helpers.WebviewHost.UseDataFolder();
            await _qrView.EnsureCoreWebView2Async();
            CoreWebView2? core = _qrView.CoreWebView2;
            if (core is null)
            {
                return false;
            }
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            _qrReady = true;
            return true;
        }
        catch (Exception ex)
        {
            AppConfig.GetLogger("PackCommunityLogin").LogWarning(ex, "Inline QR webview init failed");
            return false;
        }
    }

    private static string QrHtml(string content)
    {
        string js = "";
        try
        {
            js = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Assets", "Lib", "qrcode.min.js"));
        }
        catch { }
        if (js.Length == 0)
        {
            return "<!DOCTYPE html><html><body style='font-family:sans-serif;color:#c0392b;padding:20px'>"
                 + "二维码组件缺失，请重试或改用其它登录方式。</body></html>";
        }
        return QrTemplate
            .Replace("__CONTENT__", JsonSerializer.Serialize(content))
            .Replace("__QRJS__", js);
    }

    private const string QrTemplate = @"<!DOCTYPE html>
<html lang='zh-CN'>
<head>
<meta charset='utf-8'/>
<style>
  html,body{margin:0;padding:0;height:100%;overflow:hidden;font-family:'Microsoft YaHei',sans-serif;background:#fff}
  #wrap{height:100%;box-sizing:border-box;padding:6px;display:flex;flex-direction:column;align-items:center;justify-content:center;gap:4px}
  #qr{flex:1 1 auto;aspect-ratio:1/1;max-width:100%;max-height:100%;min-height:0;display:flex;align-items:center;justify-content:center}
  #qr img,#qr canvas{display:block;width:auto!important;height:auto!important;max-width:100%;max-height:100%}
  #tip{flex:0 0 auto;font-size:11px;color:#8a8a8a;text-align:center}
</style>
<script>__QRJS__</script>
</head>
<body>
<div id='wrap'>
  <div id='qr'></div>
  <div id='tip'></div>
</div>
<script>
(function(){
  var el = document.getElementById('qr');
  var tip = document.getElementById('tip');
  try {
    new QRCode(el, {
      text: __CONTENT__,
      width: 640,
      height: 640,
      correctLevel: QRCode.CorrectLevel.M
    });
  } catch(e) {
    tip.textContent = '二维码生成失败：' + e;
    tip.style.color = '#c0392b';
  }
})();
</script>
</body>
</html>";


    private static bool TryString(JsonElement obj, string name, out string value)
    {
        value = "";
        return obj.ValueKind == JsonValueKind.Object
            && obj.TryGetProperty(name, out JsonElement el)
            && el.ValueKind == JsonValueKind.String
            && (value = el.GetString() ?? "").Length >= 0;
    }


    private static bool GetBool(JsonElement obj, string name)
        => obj.ValueKind == JsonValueKind.Object
            && obj.TryGetProperty(name, out JsonElement el)
            && el.ValueKind == JsonValueKind.True;

    private static string GeetestV3Html(string gt, string challenge, bool newCaptcha)
        => GeetestV3Template
            .Replace("__GT__", JsonSerializer.Serialize(gt))
            .Replace("__CHALLENGE__", JsonSerializer.Serialize(challenge))
            .Replace("__NEWCAPTCHA__", newCaptcha ? "true" : "false");


    private const string GeetestV3Template = @"<!DOCTYPE html>
<html lang='zh-CN'>
<head>
<meta charset='utf-8'/>
<meta name='viewport' content='width=device-width,initial-scale=1'/>
<title>Security verification</title>
<style>
  html,body{margin:0;padding:0;width:100%;height:100%;overflow:hidden;font-family:'Microsoft YaHei',sans-serif;background:transparent}
  #tip{box-sizing:border-box;padding:10px;font-size:12px;color:#888;text-align:center}
  #tip.ok{color:#0a7b52}
  #tip.err{color:#c0392b}
</style>
<script src='https://static.geetest.com/static/js/gt.0.4.9.js'></script>
</head>
<body>
<div id='tip'>正在加载安全验证…</div>
<div id='captcha'></div>
<script>
(function(){
  var tip = document.getElementById('tip');
  function post(type, data){
    try {
      if (window.chrome && window.chrome.webview) {
        window.chrome.webview.postMessage(JSON.stringify({type:type, data:data || ''}));
      }
    } catch(e) {}
  }
  function setTip(text, cls){ tip.textContent = text; tip.className = cls || ''; }
  function fail(msg){ setTip(msg, 'err'); post('error', msg); }

  if (!window.initGeetest) {
    fail('安全验证加载失败，请检查网络后重试');
    return;
  }
  try {
    window.initGeetest({
      gt: __GT__,
      challenge: __CHALLENGE__,
      offline: false,
      new_captcha: __NEWCAPTCHA__,
      product: 'bind',
      lang: 'zh-cn',
      width: '100%'
    }, function(captchaObj){
      captchaObj.appendTo('#captcha');
      captchaObj.onReady(function(){ setTip('请完成滑块验证', ''); });
      captchaObj.onSuccess(function(){
        var r = captchaObj.getValidate();
        if (!r) { fail('未拿到验证结果，请重试'); return; }
        setTip('验证通过', 'ok');
        post('success', JSON.stringify(r));
      });
      captchaObj.onError(function(){ setTip('验证出错，请重试', 'err'); });
      captchaObj.onClose(function(){ setTip('验证已关闭', ''); });
    });
  } catch(e) {
    fail('安全验证初始化失败');
  }
})();
</script>
</body>
</html>";
}
