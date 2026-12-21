using GameEntry = Arietta.Core.GameRegistry.GameEntry;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Media.Media3D;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Composition;
using Arietta.Core;
using Arietta.Features.Background;
using Arietta.Features.DynamicBackground;
using Arietta.Features.Welcome;
using Arietta.Helpers;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Windows.Foundation;

namespace Arietta.Features.GameSelector;

[INotifyPropertyChanged]
public sealed partial class GameSelector : UserControl
{

    public event EventHandler<GameBiz>? CurrentGameChanged;


    public GameSelector()
    {
        this.InitializeComponent();
        InitializeGameSelector();

        GameBizIcons.CollectionChanged += GameBizIcons_CollectionChanged;

        Localization.UiLanguage.Changed += OnUiLanguageChanged;

        SwitcherArtworkStore.Updated += OnSwitcherArtworkUpdated;

        DynamicBackgroundStore.Updated += OnDynamicBackgroundUpdated;
        TeachTip_SelectGame.Closed += (_, _) => AppConfig.SetConfig("GameSelectorTipDismissed", "1");
        this.Loaded += GameSelector_Loaded;
    }

    public bool IsFullBackgroundOpen
    {
        get => field;
        set => SetProperty(ref field, value);
    }

    public GameBiz? CurrentGameBiz { get; set => SetProperty(ref field, value); }

    public GameEntry? CurrentGameEntry { get; set => SetProperty(ref field, value); }

    public bool HasSelection => CurrentGameBiz is not null;


    public GameBizIcon? CurrentGameBizIcon { get; set => SetProperty(ref field, value); }

    public Microsoft.UI.Xaml.Media.ImageSource? CurrentGameLogo { get; set => SetProperty(ref field, value); }

    public bool ShowCarLogo { get; set => SetProperty(ref field, value); }


    public ObservableCollection<GameBizIcon> GameBizIcons { get; set; } = [];


    public bool IsPinned { get; set => SetProperty(ref field, value); }


    public List<GameBizDisplay> GameBizDisplays { get; set => SetProperty(ref field, value); }

    private ImageSource? _carHeroDecodedSource;
    private int _carHeroPreloadedIndex = -1;

    public Func<ImageSource?>? HomeVideoFrameSource { get; set; }

    private ImageSource? ResolveSwitcherHeroArt(int index, ImageSource? fallback)
    {
        try
        {
            if (index == CarDisplayIndexOfCurrent()
                && CurrentGameBiz is { } biz)
            {
                BackgroundItem? item = BackgroundGallery.Resolve(biz, CurrentGameEntry);
                if (item is { IsOfficial: true })
                {
                    if (item.Kind == BackgroundKind.Video)
                    {

                        if (HomeVideoFrameSource?.Invoke() is { } live)
                        {
                            return live;
                        }

                        string? poster = DynamicBackgroundStore.GetPosterPath(biz);
                        if (poster is { Length: > 0 } && File.Exists(poster))
                        {
                            return GameBizIcon.LoadIcon(poster);
                        }
                    }
                    else if (item.FilePath is { Length: > 0 } file && File.Exists(file))
                    {

                        return GameBizIcon.LoadIcon(file);
                    }
                }
            }
        }
        catch { }
        return fallback;
    }


    public ObservableCollection<GameBizIcon> InstalledGames { get; } = [];

    public string? InstalledGamesActualSize { get; set => SetProperty(ref field, value); }

    private void InitializeGameSelector()
    {
        try
        {

            if (AppConfig.GetConfig("WelcomeShown") == "1" && AppConfig.GetConfig("CurrentGameBiz") is null)
            {
                AppConfig.SetConfig("CurrentGameBiz", GameBiz.WutheringWavesGlobal.ToString());
            }

            CurrentGameEntry = GameRegistry.FindEntry(AppConfig.GetConfig("CurrentGameBiz"));
            if (CurrentGameEntry is not null)
            {
                CurrentGameBiz = CurrentGameEntry.Biz;
            }
            else if (Enum.TryParse(AppConfig.GetConfig("CurrentGameBiz"), out GameBiz saved) && Enum.IsDefined(saved))
            {
                CurrentGameBiz = saved;
                CurrentGameEntry = GameRegistry.GetEntry(saved);
            }
            else
            {
                CurrentGameBiz = null;
                CurrentGameEntry = null;
            }

            GameBizIcons.Clear();
            var pinnedBizs = GetPinnedBizs();
            foreach (string str in pinnedBizs)
            {
                if (CreateIcon(str, true) is GameBizIcon icon)
                {
                    GameBizIcons.Add(icon);
                }
            }
            SyncSelection();

            IsPinned = AppConfig.GetConfig("GameBizSelectorPinned") is "1";
            if (IsPinned)
            {
                GameIconsAreaVisible = true;
            }

            var displays = new List<GameBizDisplay>();
            foreach (var group in GameRegistry.Groups)
            {

                var servers = group.Servers.Select(s => CreateIcon(s.Key, pinnedBizs.Contains(s.Key, StringComparer.OrdinalIgnoreCase))!).ToList();
                bool isPgr = group.Game.Contains("战双", StringComparison.Ordinal)
                    || group.Servers.Any(s => s.Biz is GameBiz.PunishingGrayRaven or GameBiz.PunishingGrayRavenGlobal
                        or GameBiz.PunishingGrayRavenKorea or GameBiz.PunishingGrayRavenJapan or GameBiz.PunishingGrayRavenTaiwan);
                bool isWuwa = group.Game.Contains("鸣潮", StringComparison.Ordinal)
                    || group.Servers.Any(s => s.Biz is GameBiz.WutheringWaves or GameBiz.WutheringWavesGlobal
                        or GameBiz.WutheringWavesBilibili);

                string artKey = isPgr ? SwitcherArtworkStore.PgrKey : SwitcherArtworkStore.WuwaKey;
                string builtInArt = SwitcherArtworkStore.GetLocalArt(artKey)
                    ?? (isPgr
                        ? "ms-appx:///Assets/Image/Game/gameart_pgr.jpg"
                        : "ms-appx:///Assets/Image/Game/gameart_wuwa.jpg");
                string frontPath = group.CardFrontPath ?? builtInArt;
                string panoramaPath = group.PanoramaPath ?? frontPath;

                bool preferProviderPoster = group.Servers.Length > 0
                    && group.Servers[0].Pack?.Assets.Switcher.PreferProviderPoster == true;
                string? packPoster = preferProviderPoster
                    ? DynamicBackgroundStore.GetPosterPath(GameBiz.External)
                    : null;
                if (packPoster is not null)
                {
                    frontPath = packPoster;
                    panoramaPath = packPoster;
                }
                ImageSource? frontArt = GameBizIcon.LoadIcon(frontPath);
                ImageSource? displayLogo = group.LogoPath is { Length: > 0 } packLogo
                    ? GameBizIcon.LoadIcon(packLogo)
                    : LoadGameLogo(isPgr, isWuwa);

                GamePackSwitcherAssets? switcherAssets = group.Servers[0].Pack?.Assets.Switcher;

                displays.Add(new GameBizDisplay
                {
                    GameName = group.Game,

                    Icon = GameBizIcon.LoadIcon(group.Servers[0].GameIconPath),

                    Logo = displayLogo,
                    ShowTopLeftLogo = switcherAssets?.ShowTopLeftLogo ?? true,
                    ShowCardLogo = switcherAssets?.ShowCardLogo ?? true,
                    ShowCardsLogo = switcherAssets?.ShowCardsLogo ?? true,
                    Art = frontArt,
                    PanoramaArt = panoramaPath == frontPath
                        ? frontArt
                        : GameBizIcon.LoadIcon(panoramaPath),
                    CardFrontArt = frontArt,

                    BackArt = group.CardBackPath is { Length: > 0 } backPath
                        ? GameBizIcon.LoadIcon(backPath)
                        : null,

                    Intro = group.Intro is { Length: > 0 } packIntro ? packIntro : IntroOf(group, isPgr, isWuwa),
                    Servers = servers,
                });
            }

            string bnbArt = SwitcherArtworkStore.GetLocalArt(SwitcherArtworkStore.BnbKey)
                ?? "ms-appx:///Assets/Image/Game/gameart_bnb.jpg";
            displays.Insert(0, new GameBizDisplay
            {
                GameName = Localization.Lang.Instance.GameBiz_Bnb,
                Icon = GameBizIcon.LoadIcon("ms-appx:///Assets/Image/Game/gameicon_bnb.png"),
                Logo = GameBizIcon.LoadIcon("ms-appx:///Assets/Image/Game/logoBnb.png"),
                Art = GameBizIcon.LoadIcon(bnbArt),
                PanoramaArt = GameBizIcon.LoadIcon(bnbArt),
                CardFrontArt = GameBizIcon.LoadIcon(bnbArt),
                Intro = Localization.Lang.Instance.GameSelector_IntroBnb,
                ShowReservationBadge = true,
                Servers = [],
            });

            GameBizDisplays = displays;

            SyncSelection();
        }
        catch { }
    }

    private static Border CreateReservationBadge()
    {
        return new Border
        {
            Padding = new Thickness(6, 4, 6, 4),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Background = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"],
            CornerRadius = new CornerRadius(0, 12, 0, 12),
            IsHitTestVisible = false,
            Child = new TextBlock
            {
                FontSize = 12,
                Foreground = (Brush)Application.Current.Resources["TextOnAccentFillColorPrimaryBrush"],
                IsTextScaleFactorEnabled = false,
                Text = Localization.Lang.Instance.GameSelector_PreRegister,
            },
        };
    }

    private static string IntroOf(GameRegistry.GameGroup group, bool isPgr, bool isWuwa)
    {

        bool isPack = group.Servers.Length > 0 && group.Servers[0].IsExternal;
        if (isPack)
        {
            string? vendor = group.Servers[0].Pack?.Vendor;
            return string.IsNullOrWhiteSpace(vendor)
                ? Localization.Lang.Instance.GameSelector_IntroPackDefault
                : Localization.Lang.Get("GameSelector_IntroPackVendor", vendor);
        }
        if (isPgr)
        {
            return Localization.Lang.Instance.GameSelector_IntroPgr;
        }
        if (isWuwa)
        {
            return Localization.Lang.Instance.GameSelector_IntroWuwa;
        }

        return Localization.Lang.Instance.GameSelector_IntroFallback;
    }

    private static ImageSource? LoadGameLogo(bool isPgr, bool isWuwa)
    {
        string? suffix = null;
        if (isPgr)
        {
            suffix = Localization.UiLanguage.Current switch
            {
                Localization.UiLanguageKind.SimplifiedChinese => "zh-Hans",
                Localization.UiLanguageKind.TraditionalChinese => "zh-Hant",
                Localization.UiLanguageKind.Japanese => "ja",
                Localization.UiLanguageKind.Korean => "ko",
                _ => "en",
            };
        }
        else if (isWuwa)
        {
            suffix = Localization.UiLanguage.Current switch
            {
                Localization.UiLanguageKind.SimplifiedChinese => "zh-Hans",
                Localization.UiLanguageKind.TraditionalChinese => "zh-Hant",

                Localization.UiLanguageKind.Japanese => "ja",
                Localization.UiLanguageKind.Korean => "ko",
                _ => "en",
            };
        }
        return suffix is null
            ? null
            : GameBizIcon.LoadIcon($"ms-appx:///Assets/Image/Game/logo{(isPgr ? "Pgr" : "Wuwa")}_{suffix}.png");
    }

    private static Microsoft.UI.Xaml.Media.ImageSource? LoadOptionalGameArt(string fileName)
    {
        try
        {
            string path = Path.Combine(AppContext.BaseDirectory, "Assets", "Image", "Game", fileName);
            return File.Exists(path) ? GameBizIcon.LoadIcon(fileName) : null;
        }
        catch
        {
            return null;
        }
    }

    public void ReloadGames()
    {
        GameRegistry.Invalidate();
        GameBizIcons.CollectionChanged -= GameBizIcons_CollectionChanged;
        try
        {
            if (CurrentGameEntry is { } cur && GameRegistry.FindEntry(cur.Key) is null)
            {
                CurrentGameBiz = null;
                CurrentGameEntry = null;
                AppConfig.SetConfig("CurrentGameBiz", null);
            }
            InitializeGameSelector();
        }
        finally
        {
            GameBizIcons.CollectionChanged += GameBizIcons_CollectionChanged;
        }
        SyncSelection();
    }

    private void OnUiLanguageChanged()
    {

        GameBizIcons.CollectionChanged -= GameBizIcons_CollectionChanged;
        InitializeGameSelector();
        GameBizIcons.CollectionChanged += GameBizIcons_CollectionChanged;

        _installedSignature = null;
    }

    private void OnSwitcherArtworkUpdated(object? sender, EventArgs e) => RefreshDisplaysForArtwork();

    private void OnDynamicBackgroundUpdated(object? sender, GameBiz biz)
    {
        if (biz.GetBaseBiz() == GameBiz.External)
        {
            RefreshDisplaysForArtwork();
        }
    }

    private void RefreshDisplaysForArtwork()
    {
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () =>
        {
            GameBizIcons.CollectionChanged -= GameBizIcons_CollectionChanged;
            InitializeGameSelector();
            GameBizIcons.CollectionChanged += GameBizIcons_CollectionChanged;
        });
    }


    private static string[] GetPinnedBizs()
    {
        return (AppConfig.GetConfig("PinnedGames") ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToArray();
    }


    private static GameBizIcon? CreateIcon(string key, bool isPinned)
    {
        try
        {
            GameEntry? entry = GameRegistry.FindEntry(key);
            GameBiz biz;
            if (entry is null)
            {
                biz = Enum.Parse<GameBiz>(key, true);
                entry = GameRegistry.GetEntry(biz);
            }
            else
            {
                biz = entry.Biz;
            }
            var group = GameRegistry.Groups.FirstOrDefault(g => g.Servers.Contains(entry));

            return new GameBizIcon
            {
                Biz = biz,
                Key = entry.Key,
                GameName = group?.Game ?? entry.ShortName,
                ServerName = entry.ShortName,

                Company = entry.Pack?.DisplayDeveloper is { Length: > 0 } dev ? dev
                          : entry.Pack?.Author is { Length: > 0 } author ? author : "Kuro Games",
                GameIconPath = entry.GameIconPath,
                ServerIconPath = entry.ServerIconPath,
                ServerCode = entry.ServerCode,
                GameIcon = GameBizIcon.LoadIcon(entry.GameIconPath),
                ServerIcon = entry.ServerIconPath is null ? null : GameBizIcon.LoadIcon(entry.ServerIconPath),
                IsPinned = isPinned,
            };
        }
        catch
        {
            return null;
        }
    }

    private void SyncSelection()
    {
        foreach (var icon in GameBizIcons)
        {
            bool selected = CurrentGameEntry is { } cur ? icon.Key == cur.Key : icon.Biz == CurrentGameBiz;
            icon.IsSelected = selected;
            icon.MaskOpacity = selected ? 0 : 1;
        }

        string? currentKey = CurrentGameEntry?.Key ?? CurrentGameBiz?.ToString();
        CurrentGameBizIcon = currentKey is null
            ? null
            : GameBizIcons.FirstOrDefault(x => x.Key == currentKey) ?? CreateIcon(currentKey, false);
        GameBizDisplay? currentDisplay = currentKey is null
            ? null
            : GameBizDisplays?.FirstOrDefault(d => d.Servers.Any(s => s.Key == currentKey));
        SetTopLeftLogo(currentDisplay is { ShowTopLeftLogo: true } ? currentDisplay.Logo : null);
    }


    private async void GameSelector_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            this.XamlRoot.Changed -= XamlRoot_Changed;
            this.XamlRoot.Changed += XamlRoot_Changed;

            UpdateDragRectangles();
            ApplyCardsScale();
            ApplyCardsLogoLayout();
            ApplyScrimHole();
            await Task.Delay(600);
            ShowSelectGameTipWhenReady();
        }
        catch { }
    }

    private void ShowSelectGameTipWhenReady()
    {
        if (WelcomeOverlay.IsShowing)
        {
            WelcomeOverlay.Dismissed -= WelcomeOverlay_Dismissed;
            WelcomeOverlay.Dismissed += WelcomeOverlay_Dismissed;
            return;
        }
        TryShowSelectGameTip();
    }


    private async void WelcomeOverlay_Dismissed(object? sender, EventArgs e)
    {
        WelcomeOverlay.Dismissed -= WelcomeOverlay_Dismissed;

        await Task.Delay(400);
        TryShowSelectGameTip();
    }

    private readonly bool _isFirstRunSession = AppConfig.GetConfig("WelcomeShown") is not "1";

    public void DismissSelectGameTip()
    {
        TeachTip_SelectGame.IsOpen = false;
        AppConfig.SetConfig("GameSelectorTipDismissed", "1");
    }


    private void TryShowSelectGameTip()
    {

        if (_isFirstRunSession && CurrentGameBiz is null && GameBizIcons.Count == 0 && AppConfig.GetConfig("GameSelectorTipDismissed") is not "1")
        {

            AppConfig.SetConfig("GameSelectorTipDismissed", "1");
            TeachTip_SelectGame.IsOpen = true;
        }
    }


    private void XamlRoot_Changed(XamlRoot sender, XamlRootChangedEventArgs args)
    {
        UpdateDragRectangles();
        ApplyScrimHole();
    }

    private void ApplyCardsLogoLayout()
    {
        double carHeight = double.TryParse(AppConfig.GetConfig("TopLeftLogoHeight"), out double h) ? Math.Clamp(h, 40, 120) : 80;
        TopLeftLogo.Height = carHeight;
        UpdateTopLeftLogoWidth();
        double cardsHeight = double.TryParse(AppConfig.GetConfig("CardsLogoHeight"), out double ch) ? Math.Clamp(ch, 40, 120) : 72;
        CardsLogo.Height = cardsHeight;
        UpdateCardsLogoWidth();
    }

    private void SetTopLeftLogo(ImageSource? logo)
    {
        TopLeftLogo.Width = double.NaN;
        CurrentGameLogo = logo;
        if (logo is BitmapImage bmp && bmp.PixelHeight > 0 && TopLeftLogo.Height > 0)
        {
            TopLeftLogo.Width = TopLeftLogo.Height * bmp.PixelWidth / bmp.PixelHeight;
        }
    }

    private void TopLeftLogo_ImageOpened(object sender, RoutedEventArgs e) => UpdateTopLeftLogoWidth();


    private void CardsLogo_ImageOpened(object sender, RoutedEventArgs e) => UpdateCardsLogoWidth();


    private void UpdateTopLeftLogoWidth()
    {
        if (TopLeftLogo.Source is BitmapImage bmp && bmp.PixelHeight > 0 && TopLeftLogo.Height > 0)
        {
            TopLeftLogo.Width = TopLeftLogo.Height * bmp.PixelWidth / bmp.PixelHeight;
        }
    }


    private void UpdateCardsLogoWidth()
    {
        if (CardsLogo.Source is BitmapImage bmp && bmp.PixelHeight > 0 && CardsLogo.Height > 0)
        {
            CardsLogo.Width = CardsLogo.Height * bmp.PixelWidth / bmp.PixelHeight;
        }
    }

    private void ApplyScrimHole()
    {
        double w = Border_FullBackground.ActualWidth;
        double h = Border_FullBackground.ActualHeight;
        if (w <= 0 || h <= 0) return;

        double x = 0, y = 0, hw = 0, hh = 0;
        string? cfg = AppConfig.GetConfig("CardsScrimHole");
        if (!string.IsNullOrWhiteSpace(cfg))
        {
            string[] p = cfg.Split(',', StringSplitOptions.TrimEntries);
            if (p.Length == 4
                && double.TryParse(p[0], out x) && double.TryParse(p[1], out y)
                && double.TryParse(p[2], out hw) && double.TryParse(p[3], out hh))
            {
                x = Math.Clamp(x, 0, 1); y = Math.Clamp(y, 0, 1);
                hw = Math.Clamp(hw, 0, 1 - x); hh = Math.Clamp(hh, 0, 1 - y);
            }
            else
            {
                x = y = 0; hw = hh = 1;
            }
        }
        ScrimTop.Height = y * h;
        ScrimBottom.Height = Math.Max(0, 1 - y - hh) * h;
        ScrimLeft.Width = x * w;
        ScrimLeft.Height = hh * h;
        ScrimLeft.Margin = new Thickness(0, y * h, 0, 0);
        ScrimRight.Width = Math.Max(0, 1 - x - hw) * w;
        ScrimRight.Height = hh * h;
        ScrimRight.Margin = new Thickness(0, y * h, 0, 0);
    }

    public void UpdateDragRectangles()
    {
        try
        {
            double x = Border_CurrentGameIcon.Visibility == Visibility.Visible
                ? Border_CurrentGameIcon.ActualWidth
                : 0;
            XamlRoot? root = this.XamlRoot;
            if (root is null) return;

            if (TryGetGameIconsAreaSpan(out double left, out double right, includeSwitcher: true) && right > left)
            {
                var rects = new List<Rect>();
                if (left > x) rects.Add(new Rect(x, 0, left - x, 48));
                double tail = Math.Max(0, 10000 - right);
                if (tail > 0) rects.Add(new Rect(right, 0, tail, 48));
                root.SetWindowDragRectangles(rects.ToArray());
                return;
            }

            root.SetWindowDragRectangles(new Rect(x, 0, 10000, 48));
        }
        catch { }
    }

    private bool TryGetGameIconsAreaSpan(out double left, out double right, bool includeSwitcher = false)
    {
        left = 0;
        right = 0;
        if (InstalledPanel.Visibility == Visibility.Visible
            || (!includeSwitcher && IsFullBackgroundOpen)
            || !GameIconsAreaVisible
            || Grid_GameIconsArea.ActualWidth <= 0) return false;
        try
        {
            GeneralTransform transform = Grid_GameIconsArea.TransformToVisual(this);
            Rect bounds = transform.TransformBounds(
                new Rect(0, 0, Grid_GameIconsArea.ActualWidth, Grid_GameIconsArea.ActualHeight));
            left = bounds.X;
            right = bounds.X + bounds.Width;
            return right > left;
        }
        catch
        {
            return false;
        }
    }

    public bool GameIconsAreaVisible
    {
        get => Grid_GameIconsArea.Translation == Vector3.Zero;
        set
        {
            Grid_GameIconsArea.Translation = value ? Vector3.Zero : new Vector3(0, -100, 0);
            GameIconsInteractive = value;
            UpdateDragRectangles();
        }
    }

    private bool GameIconsInteractive
    {
        get => Grid_GameIconsArea.IsHitTestVisible;
        set => Grid_GameIconsArea.IsHitTestVisible = value;
    }

    private void Border_CurrentGameIcon_PointerExited(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (FullBackgroundVisible || IsPinned) return;
        GameIconsAreaVisible = false;
    }

    private void GameIconsHoverStrip_PointerEntered(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (IsFullBackgroundOpen) return;
        GameIconsAreaVisible = true;
    }

    private void GameIconsHoverStrip_PointerExited(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (IsFullBackgroundOpen || IsPinned) return;
        Point point = e.GetCurrentPoint(this).Position;
        DispatcherQueue.TryEnqueue(() => HideGameIconsIfOutside(point));
    }

    private void Grid_GameIconsArea_PointerExited(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (IsFullBackgroundOpen || IsPinned) return;
        Point point = e.GetCurrentPoint(this).Position;
        DispatcherQueue.TryEnqueue(() => HideGameIconsIfOutside(point));
    }

    private void HideGameIconsIfOutside(Point point)
    {
        if (IsFullBackgroundOpen || IsPinned) return;
        if (IsPointInside(Grid_GameIconsArea, point) || IsPointInside(GameIconsHoverStrip, point)) return;
        GameIconsAreaVisible = false;
    }

    private bool IsPointInside(FrameworkElement element, Point point)
    {
        try
        {
            GeneralTransform transform = element.TransformToVisual(this);
            Rect bounds = transform.TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
            return bounds.Contains(point);
        }
        catch
        {
            return false;
        }
    }


    private void Grid_GameIconsArea_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateDragRectangles();
    }

    private void Grid_GameIcon_Tapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is GameBizIcon icon)
        {
            e.Handled = true;
            if (!SelectIcon(icon))
            {
                CurrentGameChanged?.Invoke(this, CurrentGameBiz ?? icon.Biz);
            }
            if (IsFullBackgroundOpen)
            {
                HideFullBackground();
            }
        }
    }


    private void Grid_GameIcon_PointerEntered(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is GameBizIcon icon && !icon.IsSelected)
        {
            icon.MaskOpacity = 0;
        }
    }


    private void Grid_GameIcon_PointerExited(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is GameBizIcon icon && !icon.IsSelected)
        {
            icon.MaskOpacity = 1;
        }
    }

    [RelayCommand]
    private void Pin()
    {
        IsPinned = !IsPinned;
        if (IsPinned)
        {
            GameIconsAreaVisible = true;
        }
        else
        {

            var temp = CurrentGameBizIcon;
            CurrentGameBizIcon = null;
            CurrentGameBizIcon = temp;
            if (!FullBackgroundVisible)
            {
                GameIconsAreaVisible = false;
            }
        }
        AppConfig.SetConfig("GameBizSelectorPinned", IsPinned ? "1" : null);
    }

    private void ApplyGameIconsAreaPlacement(bool inSwitcher)
    {
        if (inSwitcher)
        {
            Grid_GameIconsArea.HorizontalAlignment = HorizontalAlignment.Center;
            Grid_GameIconsArea.Margin = new Thickness(0);
        }
        else
        {
            Grid_GameIconsArea.HorizontalAlignment = HorizontalAlignment.Left;
            Grid_GameIconsArea.Margin = new Thickness(56, 0, 0, 0);
        }
        DispatcherQueue.TryEnqueue(UpdateDragRectangles);
    }

    private void GameBizIcons_CollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        try
        {
            AppConfig.SetConfig("PinnedGames", string.Join(",", GameBizIcons.Select(i => i.Key)));
            SyncSelection();
        }
        catch { }
    }

    private bool SelectIcon(GameBizIcon icon)
    {
        return SelectCore(GameRegistry.FindEntry(icon.Key) ?? GameRegistry.GetEntry(icon.Biz));
    }

    private bool SelectCore(GameEntry entry)
    {
        if (CurrentGameEntry is { } cur && cur.Key == entry.Key)
        {
            return false;
        }
        CurrentGameBiz = entry.Biz;
        CurrentGameEntry = entry;
        AppConfig.SetConfig("CurrentGameBiz", entry.Key);
        SyncSelection();
        CurrentGameChanged?.Invoke(this, entry.Biz);
        return true;
    }

    public bool FullBackgroundVisible => Border_FullBackground.Opacity > 0;


    private DispatcherQueueTimer? _hideFullBackgroundTimer;

    [RelayCommand]
    private void ToggleFullBackground()
    {
        if (IsFullBackgroundOpen)
        {
            if (_cardsOpen)
            {
                CloseCards();
            }
            else if (_installedOpen)
            {
                InstalledClose();
            }
            else
            {
                HideFullBackground();
            }
            return;
        }
        ShowFullBackground();
    }

    [RelayCommand]
    private async void ShowFullBackground()
    {

        DismissSelectGameTip();
        _hideFullBackgroundTimer?.Stop();
        _hideFullBackgroundTimer = null;
        IsFullBackgroundOpen = true;

        ShowCarLogo = false;

        SyncSelection();

        _carHeroDecodedSource = null;
        _carHeroPreloadedIndex = -1;
        if (_carouselMode && GameBizDisplays is { Count: > 0 } displays)
        {
            int index = CarDisplayIndexOfCurrent();
            ImageSource? source = ResolveSwitcherHeroArt(index, displays[index].EffectivePanoramaArt);
            if (source is BitmapImage bmp && bmp.UriSource is Uri uri && uri.IsFile && File.Exists(uri.LocalPath))
            {
                var decoded = new BitmapImage();
                try
                {
                    using FileStream stream = File.OpenRead(uri.LocalPath);
                    await decoded.SetSourceAsync(stream.AsRandomAccessStream());
                    _carHeroDecodedSource = decoded;
                    _carHeroPreloadedIndex = index;
                }
                catch { }
            }
            CarHeroImage.Source = _carHeroDecodedSource ?? source;
            CarHeroImage.UpdateLayout();
        }

        _cardsOpen = false;
        CardsStage.Visibility = Visibility.Collapsed;
        InstalledPanel.Visibility = Visibility.Collapsed;
        _installedOpen = false;
        Border_CurrentGameIcon.Visibility = Visibility.Visible;
        if (_carouselMode)
        {
            PanoStage.Visibility = Visibility.Collapsed;
            CarouselStage.Visibility = Visibility.Visible;
            CarouselReload();
        }
        else
        {
            CarouselStage.Visibility = Visibility.Collapsed;
            CardsHideServerPanel(immediate: true);
            ShowCarLogo = false;
            PanoStage.Visibility = Visibility.Visible;

            PanoReload();
        }

        if (_carouselMode)
        {

            Border_FullBackground.OpacityTransition = null;
            Border_FullBackground.Visibility = Visibility.Visible;
            Border_FullBackground.Opacity = 1;
            Border_FullBackground.UpdateLayout();
        }
        else
        {
            Border_FullBackground.OpacityTransition = new ScalarTransition();
            Border_FullBackground.Opacity = 1;
            Border_FullBackground.Visibility = Visibility.Visible;
        }
        Border_FullBackground.IsHitTestVisible = true;
        GameIconsHoverStrip.IsHitTestVisible = false;
        ApplyGameIconsAreaPlacement(inSwitcher: true);
        GameIconsAreaVisible = true;

        ApplyBottomLeftEntries();

        Border_FullBackground.UpdateLayout();
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
            new Microsoft.UI.Dispatching.DispatcherQueueHandler(ApplyScrimHole));
    }


    private void HideFullBackground()
    {
        IsFullBackgroundOpen = false;
        GameIconsHoverStrip.IsHitTestVisible = true;

        Border_FullBackground.OpacityTransition = new ScalarTransition();
        Border_FullBackground.Opacity = 0;
        Border_FullBackground.IsHitTestVisible = false;
        _cardsOpen = false;
        _isGameBizDisplayPressed = false;
        ShowCarLogo = false;
        CardsStage.Visibility = Visibility.Collapsed;

        bool keepCarousel = _carouselMode;
        CarouselStage.Visibility = keepCarousel ? Visibility.Visible : Visibility.Collapsed;
        PanoStage.Visibility = keepCarousel ? Visibility.Collapsed : Visibility.Visible;
        CardsHideServerPanel(immediate: true);
        InstalledPanel.Visibility = Visibility.Collapsed;
        _installedOpen = false;
        Border_CurrentGameIcon.Visibility = Visibility.Visible;
        InstalledArrowButton.Visibility = Visibility.Collapsed;

        _hideFullBackgroundTimer?.Stop();
        DispatcherQueueTimer timer = DispatcherQueue.CreateTimer();
        _hideFullBackgroundTimer = timer;
        timer.Interval = TimeSpan.FromMilliseconds(200);
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (ReferenceEquals(_hideFullBackgroundTimer, timer))
            {
                Border_FullBackground.Visibility = Visibility.Collapsed;

                CarouselStage.Visibility = Visibility.Collapsed;
                PanoStage.Visibility = Visibility.Visible;

                ApplyGameIconsAreaPlacement(inSwitcher: false);
            }
        };
        timer.Start();
        if (!IsPinned)
        {
            GameIconsAreaVisible = false;
        }
    }

    private bool _cardsOpen;

    private void OpenCards(int index)
    {
        if (_cardsOpen || GameBizDisplays is null || index < 0 || index >= GameBizDisplays.Count) return;
        _cardsOpen = true;

        FlipToCards(index);
    }

    private void CloseCards()
    {
        if (!_cardsOpen) return;
        _cardsOpen = false;
        CardsHideServerPanel(immediate: true);

        FlipToPano(_cardsActive);
    }

    private void CardsBack_Click(object sender, RoutedEventArgs e) => CloseCards();

    private void PanoBack_Click(object sender, RoutedEventArgs e)
    {
        HideFullBackground();
    }

    private void InstalledBar_Click(object sender, RoutedEventArgs e)
    {

        if (_installedOpen) { InstalledClose(); return; }
        InstalledOpen();
    }

    private void InstalledClose_Click(object sender, RoutedEventArgs e) => InstalledClose();

    private void Expander_InstalledGamesActualSize_Tapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        e.Handled = true;
    }

    private void Button_GameServer_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is FrameworkElement fe && fe.DataContext is GameBizIcon server)
            {
                SelectCore(GameRegistry.FindEntry(server.Key) ?? GameRegistry.GetEntry(server.Biz));

                if (VisualTreeHelper.GetOpenPopupsForXamlRoot(this.XamlRoot).FirstOrDefault() is Popup popup)
                {
                    popup.IsOpen = false;
                }
                HideFullBackground();
            }
        }
        catch { }
    }

    private void Button_PinGameBiz_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is GameBizIcon server)
        {
            TogglePin(server);
        }
    }


    private void TogglePin(GameBizIcon server)
    {
        string key = server.Key;
        if (GameBizIcons.FirstOrDefault(x => x.Key == key) is GameBizIcon icon)
        {
            GameBizIcons.Remove(icon);
            server.IsPinned = false;
        }
        else
        {
            GameBizIcons.Add(server);
            server.IsPinned = true;
            IconPlayEnter(server);
        }

    }

    private void IconPlayEnter(GameBizIcon icon)
    {

        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            try
            {
                GameIconsList.UpdateLayout();
                if (GameIconsList.ContainerFromItem(icon) is not FrameworkElement container)
                {
                    return;
                }
                Visual vis = ElementCompositionPreview.GetElementVisual(container);
                Compositor compositor = vis.Compositor;
                vis.CenterPoint = new Vector3(20f, 20f, 0f);
                vis.Scale = Vector3.One;
                vis.Opacity = 0f;

                var scale = compositor.CreateVector3KeyFrameAnimation();
                scale.InsertKeyFrame(0f, new Vector3(0.3f, 0.3f, 1f));
                scale.InsertKeyFrame(1f, Vector3.One, FlipEnsureEase());
                scale.Duration = TimeSpan.FromMilliseconds(260);
                vis.StartAnimation("Scale", scale);

                var opacity = compositor.CreateScalarKeyFrameAnimation();
                opacity.InsertKeyFrame(0f, 0f);
                opacity.InsertKeyFrame(1f, 1f);
                opacity.Duration = TimeSpan.FromMilliseconds(200);
                vis.StartAnimation("Opacity", opacity);
            }
            catch { }
        });
    }

    private CancellationTokenSource? _initializeInstalledGamesCancellationTokenSource;

    private string? _installedSignature;

    private static string? ConfiguredExePathFor(GameBizIcon server)
    {
        GameEntry? entry = GameRegistry.FindEntry(server.Key);
        if (entry?.Pack is { } pack)
        {
            return pack.ExePath is { Length: > 0 } path && File.Exists(path) ? path : null;
        }
        return GameRegistry.GetConfiguredExePath(server.Biz);
    }

    [RelayCommand]
    private async Task InitializeInstalledGamesAsync()
    {
        const double GB = 1 << 30;
        try
        {
            _initializeInstalledGamesCancellationTokenSource?.Cancel();
            _initializeInstalledGamesCancellationTokenSource = new CancellationTokenSource();
            CancellationToken token = _initializeInstalledGamesCancellationTokenSource.Token;

            var allServers = GameBizDisplays.SelectMany(x => x.Servers).ToList();
            var exes = allServers.Select(ConfiguredExePathFor).ToList();
            string signature = string.Join("|", exes);
            if (signature == _installedSignature && InstalledGamesActualSize is not null)
            {
                return;
            }
            _installedSignature = signature;

            InstalledGames.Clear();
            InstalledGamesActualSize = null;
            var dirSizes = new Dictionary<string, long>();
            var shownDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (GameBizIcon server in allServers)
            {
                string? exe = ConfiguredExePathFor(server);
                if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
                {
                    continue;
                }
                string dir = Path.GetFullPath(Path.GetDirectoryName(exe)!).TrimEnd('\\', '/').ToLowerInvariant();
                server.InstallPath = exe;
                if (!dirSizes.TryGetValue(dir, out long size))
                {
                    size = await Task.Run(() =>
                    {
                        try
                        {

                            var options = new EnumerationOptions
                            {
                                IgnoreInaccessible = true,
                                RecurseSubdirectories = true,
                            };
                            long t = 0;
                            foreach (var f in new DirectoryInfo(Path.GetDirectoryName(exe)!).EnumerateFiles("*", options))
                            {
                                t += f.Length;
                            }
                            return t;
                        }
                        catch
                        {
                            return 0;
                        }
                    }, token);
                    dirSizes[dir] = size;
                }
                server.TotalSize = size;
                if (token.IsCancellationRequested)
                {
                    return;
                }

                if (shownDirs.Add(dir))
                {
                    InstalledGames.Add(server);
                }
            }
            InstalledGamesActualSize = $"{dirSizes.Values.Sum() / GB:F2}GB";
        }
        catch (OperationCanceledException) { }
        catch { }
    }

    [RelayCommand]
    private async Task AutoSearchInstalledGamesAsync()
    {
        await Task.Run(() =>
        {
            foreach (var group in GameRegistry.Groups)
            {
                foreach (var server in group.Servers)
                {

                    GameEntry? entry = GameRegistry.FindEntry(server.Key);
                    if (entry?.Pack is { } pack)
                    {
                        if (!string.IsNullOrWhiteSpace(pack.ExePath) && File.Exists(pack.ExePath))
                        {
                            continue;
                        }
                        try
                        {
                            string? found = Features.GamePacks.GamePackService.SearchExe(pack);
                            if (found is not null)
                            {
                                Features.GamePacks.GamePackService.SetExePath(pack, found);
                            }
                        }
                        catch { }
                        continue;
                    }

                    string key = GameRegistry.GetExePathConfigKey(server.Biz);
                    string? exe = AppConfig.GetConfig(key);
                    if (!string.IsNullOrWhiteSpace(exe) && File.Exists(exe))
                    {
                        continue;
                    }
                    try
                    {
                        string? result = GameAutoSearch.FindGame(server.Biz);
                        if (result is not null)
                        {
                            AppConfig.SetConfig(key, result);
                        }
                    }
                    catch { }
                }
            }
        });
        await InitializeInstalledGamesAsync();
    }

}
