using Arietta.Frameworks;
using Arietta.Helpers;
using Arietta.Localization;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Windows.Graphics;

namespace Arietta.Features.GamePacks;

public sealed partial class PackUpdateWindow : WindowEx
{
    private static readonly ILogger _logger = AppConfig.GetLogger<PackUpdateWindow>();

    private const string NotesHost = "packnotes.arietta.local";

    private readonly PackUpdateService.PackUpdate _update;
    private readonly string _packName;

    private string _releaseUrl = "";
    private bool _isDownloading;
    private bool _closed;
    private bool _webReady;
    private CancellationTokenSource _cts = new();

    public PackUpdateWindow(PackUpdateService.PackUpdate update, string packName)
    {
        _update = update;
        _packName = packName;
        InitializeComponent();
        Title = "Arietta · Pack Update";
        AppWindow.TitleBar.ExtendsContentIntoTitleBar = true;
        SystemBackdrop = new Microsoft.UI.Xaml.Media.DesktopAcrylicBackdrop();
        AdaptTitleBarButtonColorToActuallTheme();
        SetDragRectangles(new RectInt32(0, 0, 100000, (int)(48 * UIScale)));
        ApplyWindowPlacement();

        var lang = Localization.Lang.Instance;
        TextBlock_Title.Text = packName;
        TextBlock_OldVersion.Text = update.Pack is null ? "" : $"v{GamePackService.EffectiveVersion(update.Pack) ?? "1"}";
        TextBlock_NewVersion.Text = $"v{update.Entry.EffectiveVersion ?? "?"}";

        TextBlock_BuildLabel.Text = lang.UpdateWindow_BuildTime;
        TextBlock_Build.Text = "—";
        TextBlock_LinksLabel.Text = lang.SettingPage_About_Links;
        if (Uri.TryCreate(update.Entry.Repo, UriKind.Absolute, out Uri? repoUri))
        {

            _releaseUrl = repoUri.AbsoluteUri;
            HyperlinkButton_Repo.Content = lang.UpdateWindow_ReleasePage;
            HyperlinkButton_Repo.Visibility = Visibility.Visible;
        }
        else
        {
            HyperlinkButton_Repo.Visibility = Visibility.Collapsed;
            TextBlock_LinksLabel.Visibility = Visibility.Collapsed;
        }
        Button_Update.Content = update.Pack is null
            ? lang.GamePackPage_DownloadButton
            : lang.GamePackPage_UpdateButton;
        Closed += (_, _) =>
        {
            _closed = true;
            _cts.Cancel();
        };

        _ = LoadNotesAsync();
    }


    private void RootGrid_Loaded(object sender, RoutedEventArgs e) => _ = EnsureNotesWebAsync();

    private void ApplyWindowPlacement()
    {
        DisplayArea display = DisplayArea.GetFromWindowId(MainWindowId, DisplayAreaFallback.Nearest);
        double scale = UIScale;
        int pw = (int)(1000 * scale), ph = (int)(750 * scale);
        if (ph > display.WorkArea.Height * 0.9 || pw > display.WorkArea.Width * 0.9)
        {
            ph = (int)(display.WorkArea.Height * 0.9);
            pw = (int)(ph * 4.0 / 3.0);
            if (pw > display.WorkArea.Width)
            {
                pw = (int)(display.WorkArea.Width * 0.9);
                ph = (int)(pw * 3.0 / 4.0);
            }
        }
        CenterInScreen((int)Math.Round(pw / scale), (int)Math.Round(ph / scale));
    }

    private async Task LoadNotesAsync()
    {
        string? body = null;
        string tag = "";
        bool isMarkdown = false;
        if (!string.IsNullOrWhiteSpace(_update.Entry.Repo))
        {
            (tag, body, string? releaseTime, bool fromApi) = await PackUpdateService.FetchReleaseNotesAsync(
                _update.Entry.Repo!, _cts.Token) ?? (tag, null, null, false);
            isMarkdown = fromApi;
            if (!_closed)
            {
                if (releaseTime is not null)
                {
                    TextBlock_Build.Text = releaseTime;
                }

                if (!string.IsNullOrWhiteSpace(tag)
                    && Uri.TryCreate(_update.Entry.Repo, UriKind.Absolute, out Uri? repoUri))
                {
                    _releaseUrl = $"{repoUri.GetLeftPart(UriPartial.Path).TrimEnd('/')}/releases/tag/{tag}";
                }
            }
        }
        if (_closed)
        {
            return;
        }
        if (body is null || !await EnsureNotesWebAsync())
        {
            ShowNativeNotes(body);
            return;
        }

        string? html;
        if (isMarkdown)
        {
            html = await Features.Setting.SelfUpdateService.TryRenderMarkdownAsync(body, _cts.Token);
            if (_closed)
            {
                return;
            }
            if (html is not { Length: > 0 })
            {
                html = $"<pre style=\"white-space:pre-wrap\">{System.Net.WebUtility.HtmlEncode(body)}</pre>";
            }
        }
        else
        {
            html = body;
        }
        string page = ReleaseNotesHtml.Build([(tag, "", html)], IsDarkTheme);
        try
        {
            string notesDir = Path.Combine(AppConfig.LocalFolder, "webview");
            Directory.CreateDirectory(notesDir);
            await File.WriteAllTextAsync(Path.Combine(notesDir, "pack-notes.html"), page, _cts.Token);
            if (_closed)
            {
                return;
            }

            NotesWeb.Source = new Uri($"https://{NotesHost}/pack-notes.html?v={DateTime.UtcNow.Ticks}");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "PackUpdate: failed to write notes page");
            ShowNativeNotes(body);
        }
    }


    private async Task<bool> EnsureNotesWebAsync()
    {
        if (_webReady)
        {
            return true;
        }
        try
        {
            WebviewHost.UseDataFolder();
            NotesWeb.CoreWebView2Initialized += (_, e) =>
            {
                if (e.Exception is not null)
                {
                    _logger.LogError(e.Exception, "PackUpdate: CoreWebView2 initialization failed");
                }
            };
            await NotesWeb.EnsureCoreWebView2Async();
            if (NotesWeb.CoreWebView2 is null)
            {
                await Task.Delay(100);
                await NotesWeb.EnsureCoreWebView2Async();
            }
            if (NotesWeb.CoreWebView2 is null)
            {
                throw new InvalidOperationException("CoreWebView2 is still null");
            }
            NotesWeb.CoreWebView2.Profile.PreferredColorScheme = IsDarkTheme
                ? Microsoft.Web.WebView2.Core.CoreWebView2PreferredColorScheme.Dark
                : Microsoft.Web.WebView2.Core.CoreWebView2PreferredColorScheme.Light;
            NotesWeb.CoreWebView2.Settings.IsStatusBarEnabled = false;

            NotesWeb.CoreWebView2.NewWindowRequested += (w, args) =>
            {
                args.Handled = true;
                _ = Windows.System.Launcher.LaunchUriAsync(new Uri(args.Uri));
            };
            NotesWeb.CoreWebView2.SetVirtualHostNameToFolderMapping(
                NotesHost, Path.Combine(AppConfig.LocalFolder, "webview"),
                Microsoft.Web.WebView2.Core.CoreWebView2HostResourceAccessKind.DenyCors);
            NotesWeb.CoreWebView2.NavigationCompleted += (w, args) =>
            {
                if (_closed)
                {
                    return;
                }
                if (args.IsSuccess)
                {
                    NotesWeb.Visibility = Visibility.Visible;
                    Panel_Loading.Visibility = Visibility.Collapsed;
                }
                else
                {
                    _logger.LogWarning("PackUpdate: notes navigation failed ({Status})", args.WebErrorStatus);
                    ShowNativeNotes(null);
                }
            };
            _webReady = true;
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "PackUpdate: WebView2 unavailable, using native notes");
            return false;
        }
    }

    private void ShowNativeNotes(string? body)
    {
        if (_closed)
        {
            return;
        }
        Panel_Loading.Visibility = Visibility.Collapsed;
        NotesWeb.Visibility = Visibility.Collapsed;
        Rich_Notes.Blocks.Clear();
        IReadOnlyList<(string Text, bool Heading)> blocks = NotesText.ToBlocks(body);
        if (blocks.Count == 0)
        {
            blocks = [(Localization.Lang.Instance.GamePackPage_NotesUnavailable, false)];
        }
        foreach ((string text, bool heading) in blocks)
        {
            var paragraph = new Paragraph { Margin = new Thickness(0, heading ? 12 : 0, 0, 7) };
            foreach ((string segment, bool bold) in NotesText.SplitBold(text))
            {
                paragraph.Inlines.Add(new Run
                {
                    Text = segment,
                    FontWeight = bold || heading
                        ? Microsoft.UI.Text.FontWeights.SemiBold
                        : Microsoft.UI.Text.FontWeights.Normal,
                    FontSize = heading ? 15 : 14,
                });
            }
            Rich_Notes.Blocks.Add(paragraph);
        }
        Scroll_Notes.Visibility = Visibility.Visible;
    }


    private bool IsDarkTheme => (Content as FrameworkElement)?.ActualTheme is not ElementTheme.Light;


    private void HyperlinkButton_Repo_Click(object sender, RoutedEventArgs e)
    {
        if (Uri.TryCreate(_releaseUrl, UriKind.Absolute, out Uri? uri))
        {
            _ = Windows.System.Launcher.LaunchUriAsync(uri);
        }
    }


    private void OnUpdateClick(object sender, RoutedEventArgs e)
    {
        if (_isDownloading)
        {
            return;
        }
        _isDownloading = true;
        Button_Update.IsEnabled = false;
        Panel_Progress.Visibility = Visibility.Visible;
        _ = RunUpdateAsync();
    }

    private async Task RunUpdateAsync()
    {
        var lang = Localization.Lang.Instance;
        try
        {
            var progress = new Progress<double>(p =>
            {
                ProgressBar_Download.Value = p * 100;
                TextBlock_Percent.Text = $"{p * 100:F0}%";
            });
            await PackUpdateService.UpdateAsync(_update, progress, _cts.Token);
            InAppToast.MainWindow?.SuccessSingle(
                _packName,
                _update.Pack is null
                    ? $"v{_update.Entry.EffectiveVersion}"
                    : $"v{GamePackService.EffectiveVersion(_update.Pack) ?? "1"} → v{_update.Entry.EffectiveVersion}");
            Close();
        }
        catch (OperationCanceledException)
        {

        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Pack update failed: {Id}", _update.Entry.Id);
            InAppToast.MainWindow?.ErrorSingle(lang.GamePackPage_UpdateFailed, ex.Message);
            _isDownloading = false;
            Button_Update.IsEnabled = true;
            Panel_Progress.Visibility = Visibility.Collapsed;
        }
    }
}
