using Arietta.Core;
using Arietta.Features.GachaLog;
using Arietta.Features.GameLauncher;
using Arietta.Features.ViewHost;
using Arietta.Frameworks;
using Arietta.Helpers;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.UI;

namespace Arietta.Features.GamePacks;

public sealed partial class PackGachaPage : PageBase
{
    private GamePack? _pack;
    private string? _u8Token;
    private string? _serverId;
    private string? _provider;

    private string _pasteLabel = "";
    private string _pasteHelp = "";
    private string _pastePlaceholder = "";
    private bool _loaded;
    private bool _logProbed;
    private bool _suppressAccountChange;
    private bool _suppressLangChange;

    private readonly List<string> _langCodes = [];

    private readonly Dictionary<string, string> _uidToCredential = [];
    private readonly Stopwatch _clock = new();
    private DispatcherTimer? _timer;

    public PackGachaViewModel ViewModel { get; } = new();

    public PackGachaPage()
    {
        InitializeComponent();

        ViewModel.Pools.CollectionChanged += (_, _) => UpdatePoolColumnWidth();
    }

    protected override void OnLoaded()
    {
        if (_loaded)
        {
            return;
        }
        _loaded = true;
        _ = LoadAsync();
    }

    private async Task LoadAsync(string mode = "cache")
    {
        _pack = MainView.CurrentGameEntry?.Pack;
        if (_pack is null)
        {
            ViewModel.ErrorText = "当前没有选中的游戏包。";
            return;
        }
        ViewModel.IsLoading = true;
        ViewModel.ErrorText = "";
        ReloadAccounts();
        StartClock();
        try
        {

            string credential = PackCommunityPage.ReadCredential(_pack);

            if (mode != "cache")
            {
                await EnsureLogTokenAsync();
            }

            var req = new Dictionary<string, object?>
            {

                ["data_dir"] = PackCommunityPage.DataDir(_pack),
                ["mode"] = mode,

                ["server"] = _pack.ServerCode,

                ["lang"] = SelectedLangCode(),
            };
            if (!string.IsNullOrWhiteSpace(credential))
            {
                req["credential"] = credential;
            }
            if (!string.IsNullOrWhiteSpace(_u8Token))
            {
                req["u8_token"] = _u8Token;
                req["server_id"] = _serverId ?? "1";
                req["provider"] = _provider ?? "hypergryph";
            }
            JsonElement model = await GamePackService.RunProviderAsync(_pack, "gacha-model", req, 180);
            ApplyModel(model);
        }
        catch (Exception ex)
        {
            AppConfig.GetLogger("GamePack").LogError(ex, "Pack gacha model failed");

            if (!ViewModel.HasData)
            {
                ViewModel.Pools.Clear();
                ViewModel.AllPools.Clear();
                ViewModel.Items.Clear();
            }
            ViewModel.Refresh();
            ViewModel.ErrorText = ex.Message;
        }
        finally
        {
            ViewModel.IsLoading = false;
            StopClock();
        }
    }

    private void StartClock()
    {
        _clock.Restart();
        ViewModel.ElapsedText = "同步中… 0s";
        if (_timer is null)
        {
            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _timer.Tick += Timer_Tick;
        }
        _timer.Start();
    }

    private void StopClock()
    {
        _timer?.Stop();
        _clock.Stop();
        ViewModel.ElapsedText = "";
    }

    private void Timer_Tick(object? sender, object e) =>
        ViewModel.ElapsedText = $"同步中… {_clock.Elapsed.TotalSeconds:F0}s";

    private void ReloadAccounts()
    {
        if (_pack is null)
        {
            return;
        }
        string current = PackCommunityPage.ReadCredential(_pack);
        _uidToCredential.Clear();
        _suppressAccountChange = true;
        try
        {
            ViewModel.Players.Clear();
            ViewModel.SelectedPlayer = null;
            foreach (PackAccountEntry entry in PackCommunityPage.ReadAccounts(_pack))
            {

                if (string.IsNullOrWhiteSpace(entry.Uid) || _uidToCredential.ContainsKey(entry.Uid))
                {
                    continue;
                }
                _uidToCredential[entry.Uid] = entry.Credential;
                ViewModel.Players.Add(entry.Uid);
                if (entry.Credential == current)
                {
                    ViewModel.SelectedPlayer = entry.Uid;
                }
            }
        }
        finally
        {
            _suppressAccountChange = false;
        }
        ViewModel.Refresh();
    }

    private void Combo_Account_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressAccountChange || _pack is null)
        {
            return;
        }
        if (Combo_Account.SelectedItem is not string uid
            || !_uidToCredential.TryGetValue(uid, out string? credential))
        {
            return;
        }
        if (credential == PackCommunityPage.ReadCredential(_pack))
        {
            return;
        }
        PackCommunityPage.SetCredential(_pack, credential);
        _ = LoadAsync("cache");
    }

    public const string LangConfigPrefix = "PackGachaLang_";

    private static string LangConfigKey(string packId) => LangConfigPrefix + packId;

    public static void ResetAllPackGachaLanguages() => AppConfig.RemoveConfigsByPrefix(LangConfigPrefix);

    private string SelectedLangCode()
    {
        string? explicitChoice = _pack is null ? null : AppConfig.GetConfig(LangConfigKey(_pack.Id));
        return string.IsNullOrWhiteSpace(explicitChoice)
            ? AnnouncementLanguageSettings.Selected
            : explicitChoice;
    }

    private void Combo_GachaLanguage_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        int index = Combo_GachaLanguage.SelectedIndex;
        if (_suppressLangChange || _pack is null
            || index < 0 || index >= _langCodes.Count)
        {
            return;
        }
        string code = _langCodes[index];

        AppConfig.SetConfig(LangConfigKey(_pack.Id), code);
        _ = LoadAsync("cache");
    }

    public const string VisiblePoolsConfigPrefix = "PackGachaVisiblePools_";

    private bool _restoringPools;

    private string? VisiblePoolsConfigKey =>
        _pack is null ? null : VisiblePoolsConfigPrefix + _pack.Id;

    private HashSet<string>? GetVisiblePools()
    {
        string? saved = VisiblePoolsConfigKey is null ? null : AppConfig.GetConfig(VisiblePoolsConfigKey);
        if (string.IsNullOrWhiteSpace(saved))
        {
            return null;
        }
        var set = saved.Split(',').ToHashSet();
        return set.Count == 0 ? null : set;
    }

    private void ApplyVisiblePools()
    {
        HashSet<string>? visible = GetVisiblePools();
        ViewModel.Pools.Clear();
        foreach (PackPool pool in ViewModel.AllPools)
        {

            if (visible is null || string.IsNullOrEmpty(pool.PoolId) || visible.Contains(pool.PoolId))
            {
                ViewModel.Pools.Add(pool);
            }
        }
    }

    private void InitializePoolVisibility()
    {
        _restoringPools = true;
        try
        {
            ListView_Pools.SelectedItems.Clear();
            HashSet<string>? visible = GetVisiblePools();
            bool any = false;
            if (visible is not null)
            {
                foreach (PackPool pool in ViewModel.AllPools)
                {
                    if (visible.Contains(pool.PoolId))
                    {
                        ListView_Pools.SelectedItems.Add(pool);
                        any = true;
                    }
                }
            }
            if (!any)
            {
                foreach (PackPool pool in ViewModel.AllPools)
                {
                    ListView_Pools.SelectedItems.Add(pool);
                }
            }
        }
        finally
        {
            _restoringPools = false;
        }
    }

    private void ListView_Pools_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_restoringPools || VisiblePoolsConfigKey is null)
        {
            return;
        }

        AppConfig.SetConfig(VisiblePoolsConfigKey,
            string.Join(',', ListView_Pools.SelectedItems.Cast<PackPool>().Select(x => x.PoolId)));
        ApplyVisiblePools();
    }

    private void ApplyModel(JsonElement model)
    {
        ViewModel.Pools.Clear();
        ViewModel.AllPools.Clear();
        ViewModel.Items.Clear();

        ViewModel.AuthRequired = model.TryGetProperty("authRequired", out JsonElement authEl)
            && authEl.ValueKind == JsonValueKind.True;

        bool needsSync = model.TryGetProperty("needsSync", out JsonElement syncEl)
            && syncEl.ValueKind == JsonValueKind.True;
        ViewModel.AuthHint = needsSync ? Str(model, "syncHint") : Str(model, "authHint");

        if (model.TryGetProperty("sync", out JsonElement syncDecl))
        {
            bool canLog = syncDecl.TryGetProperty("log", out JsonElement logEl)
                && logEl.ValueKind == JsonValueKind.True;
            Menu_Log.Visibility = canLog ? Visibility.Visible : Visibility.Collapsed;
            if (syncDecl.TryGetProperty("paste", out JsonElement pasteEl)
                && pasteEl.ValueKind == JsonValueKind.Object)
            {
                _pasteLabel = Str(pasteEl, "label");
                _pasteHelp = Str(pasteEl, "help");
                _pastePlaceholder = Str(pasteEl, "placeholder");
                Menu_Paste.Text = _pasteLabel;
                Menu_Paste.Visibility = Visibility.Visible;
            }
            else
            {
                Menu_Paste.Visibility = Visibility.Collapsed;
            }
        }

        if (model.TryGetProperty("languages", out JsonElement langs)
            && langs.ValueKind == JsonValueKind.Array)
        {
            _suppressLangChange = true;
            _langCodes.Clear();
            ViewModel.GachaLanguages.Clear();
            string current = Str(model, "language");
            if (string.IsNullOrWhiteSpace(current))
            {
                current = SelectedLangCode();
            }
            int selectedIndex = 0;
            foreach (JsonElement lang in langs.EnumerateArray())
            {
                string code = Str(lang, "code");
                string label = Str(lang, "label");
                if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(label))
                {
                    continue;
                }
                if (string.Equals(code, current, StringComparison.OrdinalIgnoreCase))
                {
                    selectedIndex = ViewModel.GachaLanguages.Count;
                }
                _langCodes.Add(code);
                ViewModel.GachaLanguages.Add(label);
            }
            if (Combo_GachaLanguage.SelectedIndex != selectedIndex)
            {
                Combo_GachaLanguage.SelectedIndex = selectedIndex;
            }
            _suppressLangChange = false;
        }

        if (!ViewModel.AuthRequired
            && _pack is not null
            && model.TryGetProperty("account", out JsonElement accountInfo))
        {
            string uid = Str(accountInfo, "uid");
            string credential = PackCommunityPage.ReadCredential(_pack);
            if (!string.IsNullOrWhiteSpace(uid) && !string.IsNullOrWhiteSpace(credential))
            {
                PackCommunityPage.UpdateAccountInfo(_pack, credential, "", "", 0, uid);
            }
        }

        int point = 66, guarantee = 80;
        if (model.TryGetProperty("pools", out JsonElement pools))
        {
            foreach (JsonElement p in pools.EnumerateArray())
            {
                var pool = new PackPool
                {
                    PoolId = Str(p, "id"),
                    Name = Str(p, "name"),
                    Total = Str(p, "total"),
                    Range = Str(p, "range"),
                };
                point = Int(p, "pityPoint", 66);
                guarantee = Int(p, "pityGuarantee", 80);

                if (p.TryGetProperty("rows", out JsonElement rows))
                {
                    foreach (JsonElement r in rows.EnumerateArray())
                    {
                        pool.Rows.Add(new PackStatRow
                        {
                            Label = Str(r, "label"),
                            Value = Str(r, "value"),
                            Foreground = RowBrush(Str(r, "color")),
                        });
                    }
                }
                if (p.TryGetProperty("tabs", out JsonElement tabs))
                {
                    int index = 0;
                    foreach (JsonElement tab in tabs.EnumerateArray())
                    {
                        var target = index++ == 0 ? pool.Items6 : pool.Items5;
                        if (!tab.TryGetProperty("items", out JsonElement items))
                        {
                            continue;
                        }
                        foreach (JsonElement it in items.EnumerateArray())
                        {
                            int pity = Int(it, "pity", 0);
                            bool up = it.TryGetProperty("up", out JsonElement upEl)
                                && upEl.ValueKind == JsonValueKind.True;
                            bool current = it.TryGetProperty("current", out JsonElement curEl)
                                && curEl.ValueKind == JsonValueKind.True;

                            string mark = Str(it, "mark");
                            if (mark.Length == 0 && up)
                            {
                                mark = "up!";
                            }
                            target.Add(new PackBarItem
                            {
                                Name = Str(it, "name"),
                                Pity = pity,
                                MarkText = mark,
                                MarkColor = Str(it, "markColor"),
                                IsCurrent = current,
                                Time = Str(it, "time"),
                                BarBrush = CreateBarBrush(pity,
                                    Int(it, "pityPoint", point),
                                    Int(it, "pityGuarantee", guarantee)),
                                IconPath = Str(it, "icon"),
                            });
                        }
                    }
                }
                ViewModel.AllPools.Add(pool);
            }
        }

        if (model.TryGetProperty("items", out JsonElement cards))
        {
            foreach (JsonElement c in cards.EnumerateArray())
            {
                int quality = Int(c, "quality", 5);
                ViewModel.Items.Add(new PackItemCard
                {
                    Name = Str(c, "name"),
                    CountText = Str(c, "count"),

                    QualityBrush = quality >= 6
                        ? new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0x5C, 0x5C))
                        : quality >= 5
                            ? new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0xD7, 0x51))
                            : new SolidColorBrush(Color.FromArgb(0xFF, 0xA9, 0x7E, 0xE3)),
                    IconPath = Str(c, "icon"),
                });
            }
        }
        ApplyVisiblePools();
        InitializePoolVisibility();
        ViewModel.Refresh();
        UpdatePoolColumnWidth();
        ReloadAccounts();
    }

    private void UpdatePoolColumnWidth()
    {

        double viewport = Scroll_Pools.ViewportWidth;
        if (viewport <= 0)
        {
            viewport = Scroll_Pools.ActualWidth;
        }
        if (viewport <= 0 || ViewModel.Pools.Count == 0)
        {
            return;
        }
        const int visibleColumns = 4;
        const double sideMargin = 48;
        const double gap = 12;
        double width = (viewport - sideMargin - (gap * (visibleColumns - 1))) / visibleColumns;
        width = Math.Clamp(Math.Floor(width), 240, 360);
        foreach (PackPool pool in ViewModel.Pools)
        {
            pool.ColumnWidth = width;
        }
    }

    private void Scroll_Pools_SizeChanged(object sender, SizeChangedEventArgs e) => UpdatePoolColumnWidth();

    private void Button_Update_Click(SplitButton sender, SplitButtonClickEventArgs e) =>
        _ = LoadAsync("incremental");

    private void Menu_FullRefresh_Click(object sender, RoutedEventArgs e) => _ = LoadAsync("full");

    private void UpdateMenu_Opening(object sender, object e)
    {
        double width = Button_Update.ActualWidth;
        if (width <= 0)
        {
            return;
        }
        Menu_FullRefresh.MinWidth = width;
        Menu_Log.MinWidth = width;
        Menu_Paste.MinWidth = width;
    }

    private async void Menu_ClearCache_Click(object sender, RoutedEventArgs e)
    {
        if (_pack is null)
        {
            return;
        }
        try
        {
            string dir = PackCommunityPage.DataDir(_pack);
            if (Directory.Exists(dir))
            {
                foreach (string file in Directory.GetFiles(dir, "gacha-*.json"))
                {
                    File.Delete(file);
                }
            }
            await LoadAsync("full");
        }
        catch (Exception ex)
        {
            AppConfig.GetLogger("GamePack").LogError(ex, "Clear gacha cache failed");
            ViewModel.ErrorText = ex.Message;
        }
    }

    private Dictionary<string, object?> GachaParams()
    {
        var req = new Dictionary<string, object?>
        {
            ["data_dir"] = PackCommunityPage.DataDir(_pack!),
            ["lang"] = SelectedLangCode(),
        };
        string credential = PackCommunityPage.ReadCredential(_pack!);
        if (!string.IsNullOrWhiteSpace(credential))
        {
            req["credential"] = credential;
        }
        if (!string.IsNullOrWhiteSpace(_u8Token))
        {
            req["u8_token"] = _u8Token;
            req["server_id"] = _serverId ?? "1";
            req["provider"] = _provider ?? "hypergryph";
        }
        return req;
    }

    private async void Menu_Export_Click(object sender, RoutedEventArgs e)
    {
        if (_pack is null)
        {
            return;
        }
        try
        {
            JsonElement result = await GamePackService.RunProviderAsync(_pack, "gacha-export", GachaParams(), 60);
            var picker = new Windows.Storage.Pickers.FileSavePicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker,
                WinRT.Interop.WindowNative.GetWindowHandle(ViewHost.MainWindow.Current));
            picker.SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary;
            string uid = Str(result, "uid");
            picker.SuggestedFileName = string.IsNullOrWhiteSpace(uid)
                ? $"GachaLog_{DateTime.Now:yyyyMMdd_HHmm}"
                : $"GachaLog_{uid}_{DateTime.Now:yyyyMMdd_HHmm}";
            picker.FileTypeChoices.Add("JSON", [".json"]);
            var file = await picker.PickSaveFileAsync();
            if (file is null)
            {
                return;
            }

            await Windows.Storage.FileIO.WriteTextAsync(file, JsonSerializer.Serialize(
                result.GetProperty("ugf"), new JsonSerializerOptions
                {
                    WriteIndented = true,
                    Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                }));
        }
        catch (Exception ex)
        {
            ViewModel.ErrorText = ex.Message;
        }
    }

    private async void Menu_Import_Click(object sender, RoutedEventArgs e)
    {
        if (_pack is null)
        {
            return;
        }
        try
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker,
                WinRT.Interop.WindowNative.GetWindowHandle(ViewHost.MainWindow.Current));
            picker.FileTypeFilter.Add(".json");
            picker.SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary;
            var file = await picker.PickSingleFileAsync();
            if (file is null)
            {
                return;
            }
            string json = await Windows.Storage.FileIO.ReadTextAsync(file);
            var req = GachaParams();
            req["ugf"] = json;
            JsonElement result = await GamePackService.RunProviderAsync(_pack, "gacha-import", req, 60);
            await LoadAsync("cache");
            ViewModel.ErrorText = Str(result, "message");
        }
        catch (Exception ex)
        {
            ViewModel.ErrorText = ex.Message;
        }
    }

    private void Menu_OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_pack is null)
        {
            return;
        }
        try
        {
            string dir = PackCommunityPage.DataDir(_pack);
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"")
            {
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            ViewModel.ErrorText = ex.Message;
        }
    }

    private void Button_Pane_Click(object sender, RoutedEventArgs e) =>
        ViewModel.IsPaneOpen = !ViewModel.IsPaneOpen;

    private void Button_Login_Click(object sender, RoutedEventArgs e) => _ = LoginAsync();

    private async Task EnsureLogTokenAsync()
    {
        if (_logProbed || _pack is null)
        {
            return;
        }
        _logProbed = true;
        try
        {
            JsonElement auth = await GamePackService.RunProviderAsync(_pack, "gacha-url", null, 20);
            _u8Token = Str(auth, "u8_token");
            _serverId = Str(auth, "server_id");
            _provider = Str(auth, "provider");
        }
        catch (Exception ex)
        {
            AppConfig.GetLogger("GamePack").LogDebug(ex, "Gacha log token probe skipped");
        }
    }

    private async Task LoginAsync()
    {
        if (_pack is null)
        {
            return;
        }
        try
        {

            string label = "";
            string help = "";
            try
            {
                JsonElement community = await GamePackService.RunProviderAsync(
                    _pack, "community-model", new Dictionary<string, object?>(), 60);
                if (community.TryGetProperty("credential", out JsonElement cred)
                    && cred.ValueKind == JsonValueKind.Object)
                {
                    label = Str(cred, "label");
                    help = Str(cred, "help");
                }
            }
            catch (Exception ex)
            {
                AppConfig.GetLogger("GamePack").LogDebug(ex, "Read credential labels failed");
            }

            var dialog = new PackCommunityLoginDialog(XamlRoot, _pack, label, help);
            string? credential = await dialog.ShowAsync();
            if (string.IsNullOrEmpty(credential))
            {
                return;
            }
            PackCommunityPage.SetCredential(_pack, credential);
            await LoadAsync();
        }
        catch (Exception ex)
        {
            AppConfig.GetLogger("GamePack").LogError(ex, "Pack gacha login failed");
            ViewModel.ErrorText = ex.Message;
        }
    }

    private async void Menu_Log_Click(object sender, RoutedEventArgs e)
    {
        if (_pack is null)
        {
            return;
        }
        try
        {
            _logProbed = false;
            await EnsureLogTokenAsync();
            if (string.IsNullOrWhiteSpace(_u8Token))
            {
                ViewModel.ErrorText = "没有从本地日志拿到可用的凭证。";
                return;
            }
            await LoadAsync("incremental");
        }
        catch (Exception ex)
        {
            ViewModel.ErrorText = ex.Message;
        }
    }

    private async void Menu_Paste_Click(object sender, RoutedEventArgs e)
    {
        if (_pack is null)
        {
            return;
        }
        try
        {
            var input = new TextBox
            {
                PlaceholderText = _pastePlaceholder,
                TextWrapping = TextWrapping.Wrap,
                AcceptsReturn = false,
            };
            var dialog = new ContentDialog
            {
                Title = _pasteLabel,
                Content = new StackPanel
                {
                    Spacing = 10,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = _pasteHelp,
                            FontSize = 12,
                            Foreground = new SolidColorBrush(Microsoft.UI.Colors.Gray),
                            TextWrapping = TextWrapping.Wrap,
                        },
                        input,
                    },
                },
                PrimaryButtonText = Arietta.Localization.Lang.Instance.Common_Confirm,
                CloseButtonText = Arietta.Localization.Lang.Instance.Common_Cancel,
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = this.XamlRoot,
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || input.Text.Trim() is not { Length: > 0 } url)
            {
                return;
            }
            JsonElement auth = await GamePackService.RunProviderAsync(
                _pack, "gacha-url", new Dictionary<string, object?> { ["url"] = url.Trim() }, 20);
            _u8Token = Str(auth, "u8_token");
            _serverId = Str(auth, "server_id");
            _provider = Str(auth, "provider");
            _logProbed = true;
            await LoadAsync("incremental");
        }
        catch (Exception ex)
        {
            ViewModel.ErrorText = ex.Message;
        }
    }

    private static string Str(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out JsonElement v))
        {
            return "";
        }
        return v.ValueKind switch
        {
            JsonValueKind.String => v.GetString() ?? "",
            JsonValueKind.Number => v.ToString(),
            _ => "",
        };
    }

    private static int Int(JsonElement e, string name, int fallback) =>
        e.TryGetProperty(name, out JsonElement v) && v.TryGetInt32(out int n) ? n : fallback;

    private static Brush RowBrush(string key) => key switch
    {
        "avg" => new SolidColorBrush(Color.FromArgb(0xFF, 0x3B, 0xA2, 0x72)),
        "s6" => new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0x5C, 0x5C)),
        "s5" => new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0xD7, 0x51)),
        "s4" => new SolidColorBrush(Color.FromArgb(0xFF, 0xA9, 0x7E, 0xE3)),
        _ => new SolidColorBrush(Color.FromArgb(0xFF, 0xF2, 0xF2, 0xF2)),
    };

    internal static Brush CreateBarBrush(int pity, int point, int guarantee)
    {
        double offset = Math.Clamp((double)pity / Math.Max(1, guarantee), 0, 1);
        Color color = pity < point
            ? Color.FromArgb(0xFF, 0x00, 0xE0, 0x79)
            : Color.FromArgb(0xFF, 0xC8, 0x3C, 0x23);
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 0),
            Opacity = 0.4,
        };
        brush.GradientStops.Add(new GradientStop { Color = color, Offset = 0 });
        brush.GradientStops.Add(new GradientStop { Color = color, Offset = offset });
        brush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0, 0, 0, 0), Offset = offset });
        return brush;
    }
}

public sealed partial class PackGachaViewModel : ObservableObject
{
    public ObservableCollection<PackPool> Pools { get; } = [];

    public ObservableCollection<PackPool> AllPools { get; } = [];
    public ObservableCollection<PackItemCard> Items { get; } = [];

    public ObservableCollection<string> Players { get; } = [];

    [ObservableProperty] public partial bool IsLoading { get; set; }
    [ObservableProperty] public partial bool IsPaneOpen { get; set; }
    [ObservableProperty] public partial string? SelectedPlayer { get; set; }

    private string _elapsedText = "";

    public string ElapsedText
    {
        get => _elapsedText;
        set => SetProperty(ref _elapsedText, value);
    }

    private string _errorText = "";
    public string ErrorText
    {
        get => _errorText;
        set
        {
            if (SetProperty(ref _errorText, value))
            {
                OnPropertyChanged(nameof(HasError));
                OnPropertyChanged(nameof(ErrorVisibility));
            }
        }
    }

    private bool _authRequired;
    public bool AuthRequired
    {
        get => _authRequired;
        set
        {
            if (SetProperty(ref _authRequired, value))
            {
                OnPropertyChanged(nameof(LoginVisibility));
                OnPropertyChanged(nameof(EmptyDetailVisibility));
            }
        }
    }

    private string _authHint = "";
    public string AuthHint
    {
        get => _authHint;
        set
        {
            if (SetProperty(ref _authHint, value))
            {
                OnPropertyChanged(nameof(AuthHintVisibility));
                OnPropertyChanged(nameof(EmptyDetailVisibility));
            }
        }
    }

    public ObservableCollection<string> GachaLanguages { get; } = [];
    public Visibility LanguagesVisibility =>
        GachaLanguages.Count > 1 ? Visibility.Visible : Visibility.Collapsed;

    public bool HasData => Pools.Count > 0;
    public bool HasItemStats => Items.Count > 0;
    public bool HasAccounts => Players.Count > 0;
    public bool HasError => !string.IsNullOrWhiteSpace(_errorText);
    public Visibility ContentVisibility => HasData ? Visibility.Visible : Visibility.Collapsed;
    public Visibility EmptyVisibility => HasData ? Visibility.Collapsed : Visibility.Visible;
    public Visibility LoginVisibility => _authRequired ? Visibility.Visible : Visibility.Collapsed;
    public Visibility EmptyDetailVisibility =>
        string.IsNullOrWhiteSpace(_authHint) && !HasError ? Visibility.Collapsed : Visibility.Visible;
    public Visibility ErrorVisibility => HasError ? Visibility.Visible : Visibility.Collapsed;
    public Visibility AuthHintVisibility =>
        string.IsNullOrWhiteSpace(_authHint) ? Visibility.Collapsed : Visibility.Visible;

    public bool ShowErrorBar => HasError && HasData;

    public void Refresh()
    {
        OnPropertyChanged(nameof(HasData));
        OnPropertyChanged(nameof(HasItemStats));
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(HasAccounts));
        OnPropertyChanged(nameof(ContentVisibility));
        OnPropertyChanged(nameof(EmptyVisibility));
        OnPropertyChanged(nameof(EmptyDetailVisibility));
        OnPropertyChanged(nameof(ErrorVisibility));
        OnPropertyChanged(nameof(ShowErrorBar));
        OnPropertyChanged(nameof(LanguagesVisibility));
    }
}

public sealed partial class PackPool : ObservableObject
{

    public string PoolId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Total { get; set; } = "0";
    public string Range { get; set; } = "";
    public ObservableCollection<PackStatRow> Rows { get; } = [];
    public ObservableCollection<PackBarItem> Items6 { get; } = [];
    public ObservableCollection<PackBarItem> Items5 { get; } = [];

    private double _columnWidth = 268;
    public double ColumnWidth
    {
        get => _columnWidth;
        set => SetProperty(ref _columnWidth, value);
    }

    private int _selectedRarityIndex;
    public int SelectedRarityIndex
    {
        get => _selectedRarityIndex;
        set
        {
            if (SetProperty(ref _selectedRarityIndex, value))
            {
                OnPropertyChanged(nameof(Is6Selected));
                OnPropertyChanged(nameof(Is5Selected));
            }
        }
    }

    public bool Is6Selected => _selectedRarityIndex == 0;
    public bool Is5Selected => _selectedRarityIndex == 1;
}

public sealed class PackStatRow
{
    public string Label { get; set; } = "";
    public string Value { get; set; } = "";
    public Brush Foreground { get; set; } = new SolidColorBrush(Color.FromArgb(0xFF, 0xF2, 0xF2, 0xF2));
}

public sealed class PackBarItem
{
    public string Name { get; set; } = "";
    public int Pity { get; set; }

    public string MarkText { get; set; } = "";

    public string MarkColor { get; set; } = "";
    public bool IsCurrent { get; set; }
    public string Time { get; set; } = "";
    public Brush BarBrush { get; set; } = new SolidColorBrush();
    public double MarkOpacity => MarkText.Length > 0 ? 1 : 0;
    public Brush MarkBrush => ParseHexBrush(MarkColor) ?? DefaultUpBrush;
    public Visibility IconVisibility => IsCurrent ? Visibility.Collapsed : Visibility.Visible;

    public string IconPath { get; set; } = "";
    public ImageSource? Icon => string.IsNullOrEmpty(IconPath)
        ? null
        : GachaIcon.FromFile(IconPath);

    private static readonly Brush DefaultUpBrush =
        new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xFF, 0x5C, 0x5C));

    private static Brush? ParseHexBrush(string hex)
    {
        if (hex.Length == 7 && hex[0] == '#'
            && byte.TryParse(hex.AsSpan(1, 2), System.Globalization.NumberStyles.HexNumber, null, out var r)
            && byte.TryParse(hex.AsSpan(3, 2), System.Globalization.NumberStyles.HexNumber, null, out var g)
            && byte.TryParse(hex.AsSpan(5, 2), System.Globalization.NumberStyles.HexNumber, null, out var b))
        {
            return new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, r, g, b));
        }
        return null;
    }
}

public sealed class PackItemCard
{
    public string Name { get; set; } = "";
    public string CountText { get; set; } = "";
    public Brush QualityBrush { get; set; } = new SolidColorBrush();

    public string IconPath { get; set; } = "";
    public ImageSource? Icon => string.IsNullOrEmpty(IconPath)
        ? null
        : GachaIcon.FromFile(IconPath);

    public Visibility NameVisibility => Icon is null ? Visibility.Visible : Visibility.Collapsed;
}
