using Arietta.Core;
using Arietta.Features.ViewHost;
using Arietta.Frameworks;
using Arietta.Helpers;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Windows.System;

namespace Arietta.Features.GamePacks;

public sealed partial class PackCommunityPage : PageBase
{
    private const int ProviderTimeoutSeconds = 60;
    private JsonElement _model;
    private string _selectedItemId = "";
    private bool _prepared;
    private string _credentialLabel = "";
    private string _credentialHelp = "";


    public PackCommunityPage()
    {

        InitializeComponent();
    }


    protected override async void OnLoaded()
    {
        if (_prepared)
        {
            return;
        }
        _prepared = true;
        await LoadModelAsync();
    }


    private async Task LoadModelAsync()
    {
        GamePack? pack = MainView.CurrentGameEntry?.Pack;
        if (pack is null)
        {
            ShowFallback("页面不可用", "当前没有选中的游戏包。");
            return;
        }

        bool painted = TryPaintModelCache(pack);

        Button_Refresh.IsEnabled = false;
        try
        {
            JsonElement result = await GamePackService.RunProviderAsync(
                pack, "community-model",

                new { credential = ReadCredential(pack), server = pack.ServerCode, data_dir = DataDir(pack) },
                ProviderTimeoutSeconds);

            bool softError = TryGetString(result, "error", out string modelError) && modelError.Length > 0;
            if (softError && painted)
            {
                return;
            }
            _model = softError ? StripError(result) : result.Clone();
            RenderModel(pack);
            if (!softError)
            {
                WriteModelCache(pack, result);
            }
        }
        catch (Exception ex)
        {
            AppConfig.GetLogger("GamePack").LogWarning(ex, "Pack community model failed");
            if (!painted)
            {
                ShowFallback("数据加载失败", ex.Message);
            }

        }
        finally
        {
            Button_Refresh.IsEnabled = true;
        }
    }

    private static string ModelCacheName(GamePack pack) =>
        $"community-model-{CredentialFingerprint(ReadCredential(pack))}.json";

    private static string CredentialFingerprint(string credential)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(credential ?? "")))[..8].ToLowerInvariant();


    private bool TryPaintModelCache(GamePack pack)
    {
        try
        {
            string? text = PackDataStore.GetText(pack.Id, ModelCacheName(pack));
            if (string.IsNullOrEmpty(text))
            {
                return false;
            }
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }
            _model = doc.RootElement.Clone();
            RenderModel(pack);
            return true;
        }
        catch
        {
            return false;
        }
    }


    private void WriteModelCache(GamePack pack, JsonElement model)
    {
        try
        {
            PackDataStore.SetText(pack.Id, ModelCacheName(pack), JsonSerializer.Serialize(model));
        }
        catch (Exception ex)
        {
            AppConfig.GetLogger("GamePack").LogWarning(ex, "Pack community model cache write failed");
        }
    }

    private static JsonElement StripError(JsonElement model)
    {
        try
        {
            if (System.Text.Json.Nodes.JsonNode.Parse(model.GetRawText())
                is System.Text.Json.Nodes.JsonObject obj)
            {
                obj.Remove("error");
                return JsonSerializer.SerializeToElement(obj);
            }
        }
        catch { }
        return model.Clone();
    }


    private void RenderModel(GamePack pack)
    {
        if (_model.ValueKind != JsonValueKind.Object)
        {
            ShowFallback("数据加载失败", "provider 返回的模型不是对象。");
            return;
        }

        bool hasName = TryGetString(ReadObj(_model, "account"), "name", out string name) && name.Length > 0;
        TryGetString(ReadObj(_model, "account"), "avatar", out string avatarRaw);
        TryGetString(ReadObj(_model, "account"), "uid", out string uidText);
        string avatar = avatarRaw.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? avatarRaw : "";
        TryGetInt(ReadObj(_model, "account"), "level", out int level);

        if (!hasName)
        {
            CredentialFile stored = ReadCredentialFile(pack);
            PackAccountEntry? current = stored.Accounts.FirstOrDefault(a => a.Credential == stored.Credential);
            if (current is not null)
            {
                name = current.Name;
                avatar = current.Avatar.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? current.Avatar : "";
                uidText = current.Uid;
                level = current.Level;
                hasName = name.Length > 0;
            }
        }
        PaintAccount(hasName ? name : uidText, avatar, level);

        bool switcherEnabled = true;
        if (_model.TryGetProperty("accountSwitcher", out JsonElement switcher)
            && switcher.ValueKind == JsonValueKind.Object
            && switcher.TryGetProperty("enabled", out JsonElement enabledEl)
            && enabledEl.ValueKind == JsonValueKind.False)
        {
            switcherEnabled = false;
        }
        Button_AccountSwitcher.IsEnabled = switcherEnabled;

        Grid_Avatar.IsHitTestVisible = switcherEnabled;
        if (!switcherEnabled)
        {
            Flyout_Accounts?.Hide();
        }

        string previousId = _selectedItemId;
        NavigationView_PackCommunity.MenuItems.Clear();
        _selectedItemId = "";
        string firstPanel = "";
        if (_model.TryGetProperty("items", out JsonElement items) && items.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in items.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object
                    || !TryGetString(item, "id", out string id) || id.Length == 0)
                {
                    continue;
                }
                if (item.TryGetProperty("separator", out JsonElement sep)
                    && sep.ValueKind == JsonValueKind.True)
                {
                    NavigationView_PackCommunity.MenuItems.Add(new NavigationViewItemSeparator());
                }
                TryGetString(item, "label", out string label);
                NavigationViewItem nav = new()
                {
                    Tag = id,
                    Content = BuildItemHeader(pack, item, label),
                };
                NavigationView_PackCommunity.MenuItems.Add(nav);

                bool external = TryGetString(item, "url", out string _);
                TryGetString(item, "action", out string navAction);
                if (!external && navAction.Length == 0 && firstPanel.Length == 0)
                {
                    firstPanel = id;
                }
            }
        }

        if (Arietta.Features.PluginHost.PluginLoader.ForPack(pack.PluginId) is { } menuPlugin)
        {
            try
            {
                IReadOnlyList<Arietta.PluginApi.PluginMenuItem>? extra = menuPlugin.GetMenuItems();
                if (extra is not null)
                {
                    foreach (Arietta.PluginApi.PluginMenuItem mi in extra)
                    {
                        if (string.IsNullOrWhiteSpace(mi.Id))
                        {
                            continue;
                        }
                        if (mi.Separator)
                        {
                            NavigationView_PackCommunity.MenuItems.Add(new NavigationViewItemSeparator());
                        }
                        NavigationView_PackCommunity.MenuItems.Add(new NavigationViewItem
                        {
                            Tag = mi.Id,
                            Content = mi.Label,
                        });
                    }
                    if (extra.Count > 0)
                    {
                        try
                        {
                            AppConfig.GetLogger("PluginHost").LogInformation(
                                "Community menu: plugin {Pack} added {Count} item(s)",
                                pack.Id, extra.Count);
                        }
                        catch { }
                    }
                }
            }
            catch (Exception ex)
            {
                try
                {
                    AppConfig.GetLogger("PluginHost").LogWarning(ex,
                        "Plugin menu items failed for pack {Pack}", pack.Id);
                }
                catch { }
            }
        }

        JsonElement credential = ReadObj(_model, "credential");
        TryGetString(credential, "label", out _credentialLabel);
        TryGetString(credential, "help", out _credentialHelp);
        bool hasCredential = _credentialLabel.Length > 0;
        Button_Login.Visibility = hasCredential ? Visibility.Visible : Visibility.Collapsed;
        if (hasCredential)
        {

            CredentialFile file = ReadCredentialFile(pack);
            MergeAccount(file.Accounts, file.Credential, hasName ? name : "", avatar, level, uidText);
            WriteCredentialFile(pack, file);
            RenderAccountList(file);
        }

        if (firstPanel.Length > 0)
        {
            string target = previousId.Length > 0
                && ReadObj(ReadObj(_model, "panels"), previousId).ValueKind == JsonValueKind.Object
                ? previousId : firstPanel;
            SelectItem(target);
            NavigateSection(target);
        }
        else
        {
            NavigateSection("");
        }
    }

    private void PaintAccount(string name, string avatar, int level)
    {
        if (name.Length > 0)
        {
            StackPanel_Account.Visibility = Visibility.Visible;
            TextBlock_AccountName.Text = name;
            TextBlock_AccountSub.Text = level > 0 ? $"Lv.{level}" : "";
            if (avatar.Length > 0)
            {
                Image_Avatar.Source = new BitmapImage(new Uri(avatar));
                Image_Avatar.Visibility = Visibility.Visible;
                TextBlock_AvatarChar.Visibility = Visibility.Collapsed;
            }
            else
            {
                Image_Avatar.Source = null;
                Image_Avatar.Visibility = Visibility.Collapsed;
                TextBlock_AvatarChar.Visibility = Visibility.Visible;
                TextBlock_AvatarChar.Text = name[..1];
            }
        }
        else
        {
            StackPanel_Account.Visibility = Visibility.Collapsed;
            Image_Avatar.Source = null;
            Image_Avatar.Visibility = Visibility.Collapsed;
            TextBlock_AvatarChar.Visibility = Visibility.Visible;
            TextBlock_AvatarChar.Text = "—";
        }
    }

    private void RenderAccountList(CredentialFile file)
    {
        var items = file.Accounts.Select((a, i) => new PackAccountItem(a, i)).ToList();
        ListView_Accounts.ItemsSource = items;
        ListView_Accounts.SelectedItem = items.FirstOrDefault(x => x.Entry.Credential == file.Credential);
    }

    private static Grid BuildItemHeader(GamePack pack, JsonElement item, string label)
    {
        var grid = new Grid { Height = 40, Margin = new Thickness(-2, 0, 0, 0), ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        if (TryGetString(item, "icon", out string icon)
            && pack.ResolveAssetPath(icon) is string path)
        {
            grid.Children.Add(new Image
            {
                Width = 26,
                Height = 26,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                Source = new BitmapImage(new Uri(path)),
            });
        }
        else
        {
            grid.Children.Add(new FontIcon
            {
                FontSize = 22,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                Glyph = "\uE716",
            });
        }
        var text = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            Text = label,
        };
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        return grid;
    }


    private void NavigationView_PackCommunity_ItemInvoked(NavigationView sender,
        NavigationViewItemInvokedEventArgs args)
    {
        if (args.InvokedItemContainer is not NavigationViewItem item || item.Tag is not string id)
        {
            return;
        }

        if (TryGetItemField(id, "url", out string url) && Uri.TryCreate(url, UriKind.Absolute, out Uri? target))
        {
            _ = Launcher.LaunchUriAsync(target);
            SelectItem(_selectedItemId);
            return;
        }

        if (TryGetItemField(id, "action", out string action) && action.Length > 0)
        {
            SelectItem(_selectedItemId);
            _ = RunNavActionAsync(action);
            return;
        }

        _selectedItemId = id;
        NavigateSection(id);
    }

    private bool TryGetItemField(string id, string field, out string value)
    {
        value = "";
        if (_model.ValueKind != JsonValueKind.Object
            || !_model.TryGetProperty("items", out JsonElement items)
            || items.ValueKind != JsonValueKind.Array)
        {
            return false;
        }
        foreach (JsonElement item in items.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object
                && TryGetString(item, "id", out string itemId)
                && itemId == id
                && TryGetString(item, field, out string found))
            {
                value = found;
                return true;
            }
        }
        return false;
    }

    private async Task RunNavActionAsync(string actionId)
    {
        GamePack? pack = MainView.CurrentGameEntry?.Pack;
        if (pack is null)
        {
            ShowNavActionInfo(InfoBarSeverity.Warning, "这个页面没有关联的游戏包，无法执行。");
            return;
        }
        try
        {
            JsonElement result = await GamePackService.RunProviderAsync(
                pack, "community-action",
                new { action = actionId, credential = ReadCredential(pack), server = pack.ServerCode },
                ProviderTimeoutSeconds);
            if (result.ValueKind == JsonValueKind.Object
                && result.TryGetProperty("webWindow", out JsonElement win)
                && win.ValueKind == JsonValueKind.Object
                && TryGetString(win, "url", out string webUrl)
                && Uri.TryCreate(webUrl, UriKind.Absolute, out _))
            {
                TryGetString(win, "title", out string webTitle);
                TryGetString(win, "ua", out string webUa);
                TryGetString(win, "script", out string webScript);
                PackWebWindow.Show(
                    webTitle.Length > 0 ? webTitle : actionId, webUrl,
                    webUa.Length > 0 ? webUa : null,
                    webScript.Length > 0 ? webScript : null);
                return;
            }
            string message = "";
            if (result.ValueKind == JsonValueKind.Object
                && result.TryGetProperty("message", out JsonElement msgEl)
                && msgEl.ValueKind == JsonValueKind.String)
            {
                message = msgEl.GetString() ?? "";
            }
            ShowNavActionInfo(InfoBarSeverity.Error,
                string.IsNullOrWhiteSpace(message) ? $"{actionId} 失败" : message);
        }
        catch (Exception ex)
        {
            AppConfig.GetLogger("GamePack").LogWarning(ex, "Pack community nav action failed");
            ShowNavActionInfo(InfoBarSeverity.Error, $"{actionId} 失败：{ex.Message}");
        }
    }


    private void ShowNavActionInfo(InfoBarSeverity severity, string message)
    {
        InfoBar_NavAction.Severity = severity;
        InfoBar_NavAction.Message = message;
        InfoBar_NavAction.IsOpen = true;
    }


    private void SelectItem(string id)
    {
        foreach (object raw in NavigationView_PackCommunity.MenuItems)
        {
            if (raw is NavigationViewItem item && item.Tag as string == id)
            {
                NavigationView_PackCommunity.SelectedItem = item;

                _selectedItemId = id;
                return;
            }
        }
    }


    private void NavigateSection(string id)
    {
        if (Frame_PackCommunity is null)
        {
            return;
        }
        GamePack? pack = MainView.CurrentGameEntry?.Pack;
        JsonElement panel = ReadObj(ReadObj(_model, "panels"), id);
        TryGetString(_model, "error", out string error);
        if (panel.ValueKind != JsonValueKind.Object)
        {
            panel = default;
        }

        if (panel.ValueKind == JsonValueKind.Object
            && panel.TryGetProperty("web", out JsonElement webEl)
            && webEl.ValueKind == JsonValueKind.String
            && webEl.GetString() is string webPanel && webPanel.Length > 0)
        {
            Frame_PackCommunity.Navigate(typeof(PackPanelPage), webPanel);
            return;
        }

        if (pack is not null
            && Arietta.Features.PluginHost.PluginLoader.ForPack(pack.PluginId) is { } contentPlugin)
        {
            try
            {
                string panelJson = panel.ValueKind == JsonValueKind.Object
                    ? panel.GetRawText() : "";
                if (contentPlugin.CreateContentPage(id, panelJson, error) is { } pluginPage)
                {
                    Frame_PackCommunity.Content = pluginPage;
                    if (pluginPage is Arietta.PluginApi.IPluginPageInitialize initializable)
                    {
                        _ = initializable.InitializeAsync();
                    }
                    return;
                }
            }
            catch (Exception ex)
            {
                try
                {
                    AppConfig.GetLogger("PluginHost").LogError(ex,
                        "Plugin content page for panel {Panel} failed; falling back to host", id);
                }
                catch { }
                Frame_PackCommunity.Content = null;
            }
        }
        Frame_PackCommunity.Navigate(typeof(PackCommunitySectionPage),
            new PackCommunitySectionParam
            {
                Panel = panel.ValueKind == JsonValueKind.Object ? panel : null,
                Error = error,
                Pack = pack,
                Refresh = () => LoadModelAsync(),
            });
    }

    private void Grid_Avatar_Tapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        if (!Button_AccountSwitcher.IsEnabled)
        {
            return;
        }
        Flyout_Accounts.ShowAt(Button_AccountSwitcher);
    }


    private void Button_Refresh_Click(object sender, RoutedEventArgs e)
    {
        Flyout_Accounts?.Hide();
        _ = LoadModelAsync();
    }

    private void Button_Login_Click(object sender, RoutedEventArgs e)
    {
        Flyout_Accounts?.Hide();
        _ = ShowLoginAsync();
    }


    private async Task ShowLoginAsync()
    {
        GamePack? pack = MainView.CurrentGameEntry?.Pack;
        if (pack is null)
        {
            return;
        }
        var dialog = new PackCommunityLoginDialog(XamlRoot, pack, _credentialLabel, _credentialHelp);
        string? credential = await dialog.ShowAsync();
        if (string.IsNullOrEmpty(credential))
        {
            return;
        }
        CredentialFile file = ReadCredentialFile(pack);
        file.Credential = credential;

        MergeAccount(file.Accounts, credential, "", "", 0);
        WriteCredentialFile(pack, file);
        RenderAccountList(file);
        await LoadModelAsync();
    }

    private async void ListView_Accounts_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        GamePack? pack = MainView.CurrentGameEntry?.Pack;
        if (pack is null || ListView_Accounts.SelectedItem is not PackAccountItem item)
        {
            return;
        }
        if (item.Entry.Credential == ReadCredential(pack))
        {
            return;
        }

        CredentialFile file = ReadCredentialFile(pack);
        file.Credential = item.Entry.Credential;
        WriteCredentialFile(pack, file);
        PaintAccount(item.Entry.Name, item.Entry.Avatar, item.Entry.Level);
        await LoadModelAsync();
    }

    private async void MenuFlyoutItem_DeleteAccount_Click(object sender, RoutedEventArgs e)
    {
        GamePack? pack = MainView.CurrentGameEntry?.Pack;
        if (pack is null || sender is not MenuFlyoutItem { Tag: PackAccountItem item })
        {
            return;
        }
        CredentialFile file = ReadCredentialFile(pack);
        bool wasActive = item.Entry.Credential == file.Credential;
        file.Accounts.RemoveAll(a => a.Credential == item.Entry.Credential);
        if (wasActive)
        {
            file.Credential = "";
        }
        WriteCredentialFile(pack, file);
        if (wasActive)
        {
            PaintAccount("", "", 0);
            await LoadModelAsync();
        }
        else
        {
            RenderAccountList(file);
        }
    }

    internal static string DataDir(GamePack pack) =>
        Path.Combine(AppConfig.LocalFolder, "gamepacks", Sanitize(pack.Id));

    internal sealed class CredentialFile
    {
        [JsonPropertyName("credential")]
        public string Credential { get; set; } = "";

        [JsonPropertyName("accounts")]
        public List<PackAccountEntry> Accounts { get; set; } = [];
    }


    private static CredentialFile ReadCredentialFile(GamePack pack)
    {
        var file = new CredentialFile();
        try
        {
            file.Credential = PackDataStore.GetText(pack.Id, PackDataStore.CommunityCredentialName) ?? "";
            foreach (string name in PackDataStore.List(pack.Id, PackDataStore.CommunityAccountPrefix))
            {
                if (PackDataStore.GetText(pack.Id, name) is not { Length: > 0 } text)
                {
                    continue;
                }
                if (JsonSerializer.Deserialize<PackAccountEntry>(text) is { } entry
                    && !string.IsNullOrEmpty(entry.Credential))
                {
                    file.Accounts.Add(entry);
                }
            }
            DedupeAccounts(file);
            return file;
        }
        catch { }
        return file;
    }


    private static void WriteCredentialFile(GamePack pack, CredentialFile file)
    {
        try
        {
            file.Accounts.RemoveAll(a => string.IsNullOrEmpty(a.Credential));
            PackDataStore.SetText(pack.Id, PackDataStore.CommunityCredentialName, file.Credential);
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (PackAccountEntry account in file.Accounts)
            {
                string key = PackDataStore.AccountKey(account);
                keys.Add(key);
                PackDataStore.SetText(pack.Id, PackDataStore.CommunityAccountPrefix + key,
                    JsonSerializer.Serialize(account));
            }

            foreach (string name in PackDataStore.List(pack.Id, PackDataStore.CommunityAccountPrefix))
            {
                if (!keys.Contains(name[PackDataStore.CommunityAccountPrefix.Length..]))
                {
                    PackDataStore.Delete(pack.Id, name);
                }
            }
        }
        catch (Exception ex)
        {
            AppConfig.GetLogger("GamePack").LogWarning(ex, "Pack community credential write failed");
        }
    }

    internal static string ReadCredential(GamePack pack) => ReadCredentialFile(pack).Credential;

    internal static List<PackAccountEntry> ReadAccounts(GamePack pack)
    {
        CredentialFile file = ReadCredentialFile(pack);
        string current = file.Credential;
        foreach (PackAccountEntry entry in file.Accounts)
        {
            if (entry.Credential == current)
            {
                entry.IsCurrent = true;
            }
        }
        return file.Accounts;
    }

    internal static void SetCredential(GamePack pack, string credential)
    {
        if (string.IsNullOrEmpty(credential))
        {
            return;
        }
        CredentialFile file = ReadCredentialFile(pack);
        file.Credential = credential;
        MergeAccount(file.Accounts, credential, "", "", 0);
        WriteCredentialFile(pack, file);
    }

    private static void DedupeAccounts(CredentialFile file)
    {
        var kept = new List<PackAccountEntry>();
        var indexByUid = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (PackAccountEntry entry in file.Accounts)
        {
            if (string.IsNullOrEmpty(entry.Credential))
            {
                continue;
            }
            if (!string.IsNullOrEmpty(entry.Uid)
                && indexByUid.TryGetValue(entry.Uid, out int index))
            {

                if (entry.Credential == file.Credential)
                {
                    kept[index] = entry;
                }
                continue;
            }
            if (!string.IsNullOrEmpty(entry.Uid))
            {
                indexByUid[entry.Uid] = kept.Count;
            }
            kept.Add(entry);
        }
        file.Accounts = kept;
    }

    private static void MergeAccount(List<PackAccountEntry> accounts, string credential, string name,
        string avatar, int level, string uid = "")
    {
        if (string.IsNullOrEmpty(credential))
        {
            return;
        }
        PackAccountEntry? found = accounts.FirstOrDefault(a => a.Credential == credential);
        bool added = found is null;
        found ??= new PackAccountEntry { Credential = credential };
        if (name.Length > 0)
        {
            found.Name = name;
        }
        if (avatar.Length > 0)
        {
            found.Avatar = avatar;
        }
        if (level > 0)
        {
            found.Level = level;
        }
        if (uid.Length > 0)
        {
            found.Uid = uid;
        }
        if (added)
        {
            accounts.Add(found);
        }

        if (uid.Length > 0)
        {
            accounts.RemoveAll(a => !ReferenceEquals(a, found) && a.Uid == uid);
        }
    }

    internal static void UpdateAccountInfo(GamePack pack, string credential, string name,
        string avatar, int level, string uid)
    {
        if (string.IsNullOrEmpty(credential))
        {
            return;
        }
        CredentialFile file = ReadCredentialFile(pack);
        MergeAccount(file.Accounts, credential, name, avatar, level, uid);
        WriteCredentialFile(pack, file);
    }


    internal static string Sanitize(string value)
    {
        string s = Regex.Replace((value ?? "").ToLowerInvariant(), "[^a-z0-9-]", "-");
        return s.Trim('-') is { Length: > 0 } t ? t : "default";
    }


    private static JsonElement ReadObj(JsonElement parent, string name)
        => parent.ValueKind == JsonValueKind.Object
            && parent.TryGetProperty(name, out JsonElement value)
            && value.ValueKind == JsonValueKind.Object ? value : default;


    private static bool TryGetString(JsonElement obj, string name, out string value)
    {
        value = "";
        return obj.ValueKind == JsonValueKind.Object
            && obj.TryGetProperty(name, out JsonElement el)
            && el.ValueKind == JsonValueKind.String
            && (value = el.GetString() ?? "").Length >= 0;
    }


    private static bool TryGetInt(JsonElement obj, string name, out int value)
    {
        value = 0;
        return obj.ValueKind == JsonValueKind.Object
            && obj.TryGetProperty(name, out JsonElement el)
            && el.ValueKind == JsonValueKind.Number
            && el.TryGetInt32(out value);
    }


    private void ShowFallback(string title, string detail)
    {

        if (Frame_PackCommunity is null)
        {
            AppConfig.GetLogger("GamePack").LogError(
                "Pack community fallback unavailable: {Title} - {Detail}", title, detail);
            return;
        }
        Frame_PackCommunity.Navigate(typeof(PackCommunitySectionPage),
            new PackCommunitySectionParam { Error = $"{title}：{detail}" });
    }
}

public sealed class PackAccountItem
{
    public PackAccountEntry Entry { get; init; } = new();
    public ImageSource? AvatarSource { get; init; }
    public string Name { get; init; } = "";
    public string SubText { get; init; } = "";
    public int Index { get; init; }

    public PackAccountItem(PackAccountEntry entry, int index)
    {
        Entry = entry;
        Index = index;
        Name = entry.Name.Length > 0
            ? entry.Name
            : (entry.Uid.Length > 0 ? entry.Uid : $"#{index + 1}");
        SubText = entry.Level > 0 ? $"Lv.{entry.Level}" : "";
        try
        {
            if (entry.Avatar.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                AvatarSource = new BitmapImage(new Uri(entry.Avatar));
            }
        }
        catch { }
    }
}
