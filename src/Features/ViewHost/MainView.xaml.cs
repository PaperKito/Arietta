using System.Collections.Generic;
using GameEntry = Arietta.Core.GameRegistry.GameEntry;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.Extensions.Logging;
using Arietta.Core;
using Arietta.Features.Background;
using Arietta.Features.DynamicBackground;
using Arietta.Features.GameLauncher;
using Arietta.Features.GameSelector;
using Arietta.Features.GachaLog;
using Arietta.Features.GameSetting;
using Arietta.Features.KuroBbs;
using Arietta.Features.Screenshot;
using Arietta.Features.Setting;
using System;
using System.IO;
using System.Numerics;

namespace Arietta.Features.ViewHost;

public sealed partial class MainView : UserControl
{

    public static GameBiz CurrentGameBiz { get; private set; } = GameBiz.WutheringWavesGlobal;

    public static GameEntry? CurrentGameEntry { get; private set; }

    public static event EventHandler<GameBiz>? GameChanged;

    private static readonly Microsoft.UI.Xaml.Media.Imaging.BitmapImage DefaultBackground =
        new(new Uri("ms-appx:///Assets/Image/bg_default.jpg"));

    private static Type? _pluginPageFallback;


    public MainView()
    {
        this.InitializeComponent();

        CurrentGameBiz = GameSelectorControl.CurrentGameBiz ?? GameBiz.WutheringWavesGlobal;
        CurrentGameEntry = GameSelectorControl.CurrentGameEntry ?? GameRegistry.GetEntry(CurrentGameBiz);

        GameSelectorControl.HomeVideoFrameSource = () => DynamicBgHost.CurrentFrameSource;

        ApplyPackStrings();

        UpdateNavVisibility();
        LoadCustomBackground(null, null);
        GameLauncherSettingDialog.CustomBackgroundChanged += LoadCustomBackground;

        Features.GamePacks.GamePackService.Changed += OnPackEnableChanged;

        Features.GamePacks.GamePackService.PacksInstalled += OnPackInstalled;

        BackgroundGallery.SelectionChanged += OnBackgroundChanged;
        DynamicBackgroundStore.Updated += OnBackgroundChanged;

        Localization.UiLanguage.Changed += OnUiLanguageChanged;

        GameLauncherSettingDialog.ShowVersionPosterChanged += OnShowBgSloganChanged;

        if (GameSelectorControl.HasSelection)
        {
            NavigateTo(typeof(LauncherPage), null, new SuppressNavigationTransitionInfo());
        }
    }

    private async void LoadCustomBackground(object? sender, string? path)
    {
        try
        {

            BackgroundItem? item = GameSelectorControl.HasSelection ? BackgroundGallery.Resolve(CurrentGameBiz, CurrentGameEntry) : null;

            if (item is { Kind: BackgroundKind.Video } && item.FilePath is { Length: > 0 } video)
            {

                string? poster = item.IsOfficial ? DynamicBackgroundStore.GetLocal(CurrentGameBiz)?.PosterPath : null;
                Image_Background.Source = poster is { Length: > 0 }
                    ? new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(poster))
                    {
                        CreateOptions = Microsoft.UI.Xaml.Media.Imaging.BitmapCreateOptions.IgnoreImageCache,
                    }
                    : null;
                DynamicBgHost.Play(video);

                UpdateSloganLayer(item.IsOfficial);

                BackgroundAccentService.Apply(poster, DispatcherQueue, item?.DeclaredAccent);
                return;
            }

            DynamicBgHost.Stop();
            UpdateSloganLayer(false);
            if (item?.FilePath is { Length: > 0 } image && File.Exists(image))
            {

                var bitmap = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage();
                using (FileStream stream = File.OpenRead(image))
                {
                    await bitmap.SetSourceAsync(stream.AsRandomAccessStream());
                }
                Image_Background.Source = bitmap;
            }
            else
            {

                Image_Background.Source = DefaultBackground;
            }

            BackgroundAccentService.Apply(item?.FilePath, DispatcherQueue, item?.DeclaredAccent);
        }
        catch
        {
            DynamicBgHost.Stop();
            UpdateSloganLayer(false);
        }
    }

    private void UpdateSloganLayer(bool visible)
    {
        string? path = visible && GameRegistry.IsDynBgSloganShown(CurrentGameBiz)
            ? DynamicBackgroundStore.GetSloganPath(CurrentGameBiz)
            : null;
        if (path is null)
        {
            Image_Slogan.Source = null;
            Image_Slogan.Visibility = Visibility.Collapsed;
            return;
        }

        Image_Slogan.Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(path))
        {
            CreateOptions = Microsoft.UI.Xaml.Media.Imaging.BitmapCreateOptions.IgnoreImageCache,
        };
        Image_Slogan.Visibility = Visibility.Visible;
    }

    private void OnUiLanguageChanged()
    {
        if (DispatcherQueue.HasThreadAccess)
        {
            LoadCustomBackground(null, null);
        }
        else
        {
            DispatcherQueue.TryEnqueue(() => LoadCustomBackground(null, null));
        }
    }

    private void OnShowBgSloganChanged(object? sender, EventArgs e)
    {
        if (DispatcherQueue.HasThreadAccess)
        {
            LoadCustomBackground(null, null);
        }
        else
        {
            DispatcherQueue.TryEnqueue(() => LoadCustomBackground(null, null));
        }
    }

    private void OnBackgroundChanged(object? sender, GameBiz biz)
    {
        if (biz.GetBaseBiz() != CurrentGameBiz.GetBaseBiz())
        {
            return;
        }
        if (DispatcherQueue.HasThreadAccess)
        {
            LoadCustomBackground(null, null);
        }
        else
        {
            DispatcherQueue.TryEnqueue(() => LoadCustomBackground(null, null));
        }
    }

    private static void ApplyPackStrings()
        => Localization.Lang.Instance.SetPackStrings(CurrentGameEntry?.Pack?.Strings);

    private void OnPackEnableChanged()
    {
        try
        {
            GameSelectorControl.ReloadGames();
            bool has = GameSelectorControl.HasSelection;
            CurrentGameBiz = GameSelectorControl.CurrentGameBiz ?? GameBiz.WutheringWavesGlobal;
            CurrentGameEntry = GameSelectorControl.CurrentGameEntry;
            ApplyPackStrings();
            UpdateNavVisibility();
            if (has)
            {
                LoadCustomBackground(null, null);
                NavigateTo(typeof(LauncherPage));
                GameChanged?.Invoke(this, CurrentGameBiz);
            }
            else
            {

                MainView_Frame.Content = null;
                LoadCustomBackground(null, null);
            }
        }
        catch (Exception ex)
        {

            AppConfig.GetLogger("MainView").LogWarning(ex, "OnPackEnableChanged failed");
        }
    }

    private void OnPackInstalled()
    {
        if (DispatcherQueue.HasThreadAccess)
        {
            GameSelectorControl.ReloadGames();
        }
        else
        {
            DispatcherQueue.TryEnqueue(() => GameSelectorControl.ReloadGames());
        }
    }

    private void GameSelector_CurrentGameChanged(object? sender, GameBiz biz)
    {
        CurrentGameBiz = biz;
        CurrentGameEntry = GameSelectorControl.CurrentGameEntry ?? GameRegistry.GetEntry(biz);
        ApplyPackStrings();

        LoadCustomBackground(null, null);

        if (CurrentGameEntry?.IsExternal != true)
        {
            _ = DynamicBackgroundStore.SyncAllAsync(biz);
        }

        UpdateNavVisibility();
        GameChanged?.Invoke(this, biz);
        NavigateTo(typeof(LauncherPage));
    }

    private void UpdateNavVisibility()
    {

        bool has = GameSelectorControl.HasSelection;

        bool external = CurrentGameEntry?.IsExternal == true;
        GameEntry entry = CurrentGameEntry ?? GameRegistry.GetEntry(CurrentGameBiz);
        NavigationViewItem_Launcher.Visibility = has ? Visibility.Visible : Visibility.Collapsed;

        bool packHasSettings = entry.Pack?.Settings is not null || entry.Pack?.SettingsProvider is not null
            || (entry.Pack is { } settingsPack
                && Features.PluginHost.PluginLoader.ForPack(settingsPack.PluginId)?.ResolveContentType("game-settings") is not null);
        NavigationViewItem_GameSetting.Visibility = has && (!external || packHasSettings)
            ? Visibility.Visible
            : Visibility.Collapsed;

        bool packHasScreenshots = entry.Pack?.Capabilities.Screenshots is { Count: > 0 };
        NavigationViewItem_Screenshot.Visibility = has && (!external || packHasScreenshots)
            ? Visibility.Visible
            : Visibility.Collapsed;
        NavigationViewItem_GachaLog.Visibility = has && entry.HasGachaPage
            ? Visibility.Visible
            : Visibility.Collapsed;

        bool packCommunity = external && entry.Pack?.Capabilities.Community == true;
        NavigationViewItem_KuroBbs.Visibility = has
            && (packCommunity || (!external && !CurrentGameBiz.IsOverseas()))
            ? Visibility.Visible
            : Visibility.Collapsed;

        RefreshPluginNavItems(has);
    }

    private readonly List<DependencyObject> _pluginNavItems = new();
    private readonly HashSet<string> _pluginNavIds = new(StringComparer.Ordinal);

    private void RefreshPluginNavItems(bool hasSelection)
    {
        foreach (DependencyObject old in _pluginNavItems)
        {
            MainView_NavigationView.MenuItems.Remove(old);
        }
        _pluginNavItems.Clear();
        _pluginNavIds.Clear();
        if (!hasSelection)
        {
            return;
        }
        if (CurrentGameEntry?.IsExternal == true
            && CurrentGameEntry.Pack is { } pack
            && Features.PluginHost.PluginLoader.ForPack(pack.PluginId) is { } plugin
            && plugin.GetMainNavItems() is { } items)
        {
            foreach (Arietta.PluginApi.PluginMainNavItem mi in items)
            {
                if (string.IsNullOrWhiteSpace(mi.Id))
                {
                    continue;
                }
                if (mi.Separator)
                {
                    var sep = new Microsoft.UI.Xaml.Controls.NavigationViewItemSeparator();
                    MainView_NavigationView.MenuItems.Add(sep);
                    _pluginNavItems.Add(sep);
                }
                var nav = new Microsoft.UI.Xaml.Controls.NavigationViewItem
                {
                    Tag = mi.Id,
                    Content = new Microsoft.UI.Xaml.Controls.TextBlock
                    {
                        Text = mi.Label,
                        VerticalAlignment = Microsoft.UI.Xaml.VerticalAlignment.Center,
                    },
                };
                Microsoft.UI.Xaml.Controls.ToolTipService.SetToolTip(nav, mi.Label);
                if (!string.IsNullOrWhiteSpace(mi.Glyph))
                {
                    nav.Icon = new Microsoft.UI.Xaml.Controls.FontIcon { Glyph = mi.Glyph };
                }
                MainView_NavigationView.MenuItems.Add(nav);
                _pluginNavItems.Add(nav);
                _pluginNavIds.Add(mi.Id);
            }
            if (items.Count > 0)
            {
                try
                {
                    AppConfig.GetLogger("PluginHost").LogInformation(
                        "Main nav: plugin {Pack} added {Count} item(s)", pack.Id, items.Count);
                }
                catch { }
            }
        }
    }


    private void NavigationView_ItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        try
        {
            if (args.InvokedItemContainer?.IsSelected ?? false)
            {
                return;
            }
            if (args.IsSettingsInvoked)
            {
                NavigateTo(typeof(SettingPage));
            }
            else if (args.InvokedItemContainer is NavigationViewItem item)
            {
                var tag = item.Tag as string;

                if (tag is not null && _pluginNavIds.Contains(tag))
                {
                    Type? pluginPage = CurrentGameEntry?.IsExternal == true
                        && CurrentGameEntry.Pack is { } pluginPack
                        && Features.PluginHost.PluginLoader.ForPack(pluginPack.PluginId) is { } navPlugin
                            ? navPlugin.ResolveContentType(tag)
                            : null;
                    if (pluginPage is not null)
                    {
                        NavigateTo(pluginPage);
                    }
                    return;
                }
                var type = tag switch
                {
                    nameof(LauncherPage) => typeof(LauncherPage),
                    nameof(GameSettingPage) => typeof(GameSettingPage),
                    nameof(ScreenshotPage) => typeof(ScreenshotPage),
                    nameof(GachaLogPage) => typeof(GachaLogPage),
                    nameof(KuroBbsPage) => typeof(KuroBbsPage),
                    nameof(ToolboxPage) => typeof(ToolboxPage),
                    _ => null,
                };
                NavigateTo(type);
            }
        }
        catch { }
    }


    private void NavigateTo(Type? page, object? param = null, NavigationTransitionInfo? infoOverride = null)
    {
        page ??= typeof(LauncherPage);
        _pluginPageFallback = null;

        if (page == typeof(GameSettingPage) && CurrentGameEntry?.IsExternal == true)
        {
            page = typeof(Features.GamePacks.PackSettingsPage);
            param = null;
        }

        if (page == typeof(KuroBbsPage)
            && CurrentGameEntry?.IsExternal == true
            && CurrentGameEntry.Pack?.Capabilities.Community == true)
        {
            page = typeof(Features.GamePacks.PackCommunityPage);
            param = null;
        }

        if (page == typeof(GachaLogPage)
            && CurrentGameEntry?.IsExternal == true
            && CurrentGameEntry.Pack?.Capabilities.Gacha == true)
        {
            Type? gachaOverride = CurrentGameEntry.Pack is { } gachaPack
                ? Features.PluginHost.PluginLoader.ForPack(gachaPack.PluginId)?.ResolveContentType("gacha")
                : null;
            page = gachaOverride ?? typeof(Features.GamePacks.PackCommunityPage);
            _pluginPageFallback = typeof(Features.GamePacks.PackCommunityPage);
            param = null;
        }

        if (page.Assembly != typeof(MainView).Assembly)
        {
            try
            {
                object instance = Activator.CreateInstance(page)
                    ?? throw new InvalidOperationException($"Cannot create plugin page {page.FullName}");
                MainView_Frame.Content = instance;
                if (instance is Arietta.PluginApi.IPluginPageInitialize initializable)
                {
                    _ = initializable.InitializeAsync();
                }
            }
            catch (Exception ex)
            {
                AppConfig.GetLogger("PluginHost").LogError(ex, "Failed to open plugin page {Page}", page.FullName);

                MainView_Frame.Navigate(_pluginPageFallback ?? typeof(Features.GamePacks.PackCommunityPage));
            }
            if (page.Name is nameof(LauncherPage))
            {
                MainView_NavigationView.SelectedItem = NavigationViewItem_Launcher;
                Border_OverlayMask.Opacity = 0;
            }
            else
            {
                Border_OverlayMask.Opacity = 1;
            }
            return;
        }
        MainView_Frame.Navigate(page, param, infoOverride);
        if (page.Name is nameof(LauncherPage))
        {
            MainView_NavigationView.SelectedItem = NavigationViewItem_Launcher;
            Border_OverlayMask.Opacity = 0;
        }
        else
        {
            Border_OverlayMask.Opacity = 1;
        }
    }

    private void NavigationView_Loaded(object sender, RoutedEventArgs e)
    {
        if (FindDescendant(MainView_NavigationView, "PaneContentGrid") is Grid paneGrid)
        {
            paneGrid.PointerEntered += NavPane_PointerEntered;
            paneGrid.PointerExited += NavPane_PointerExited;
        }
        if (FindDescendant(MainView_NavigationView, "PaneToggleButtonGrid") is Grid toggleGrid)
        {
            toggleGrid.PointerEntered += NavPane_PointerEntered;
            toggleGrid.PointerExited += NavPane_PointerExited;
        }
    }


    private void NavPane_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        Border_NavPaneBackground.Opacity = 1;
        Border_NavPaneBackground.Translation = new Vector3(0, 0, 32);
    }


    private void NavPane_PointerExited(object sender, PointerRoutedEventArgs e)
    {

        float x = (float)e.GetCurrentPoint(Border_NavPaneBackground).Position.X;
        if (x <= 4 || x > Border_NavPaneBackground.Width - 8)
        {
            Border_NavPaneBackground.Opacity = 0;
            Border_NavPaneBackground.Translation = new Vector3(-56, 0, 0);
        }
    }


    private static DependencyObject? FindDescendant(DependencyObject parent, string name)
    {
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
            if (child is FrameworkElement { Name: string n } && n == name)
            {
                return child;
            }
            if (FindDescendant(child, name) is { } found)
            {
                return found;
            }
        }
        return null;
    }


}
