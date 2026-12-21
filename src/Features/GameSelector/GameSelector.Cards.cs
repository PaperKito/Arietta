using System;
using System.Collections.Generic;
using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace Arietta.Features.GameSelector;

public sealed partial class GameSelector
{

    private const double CardsSpeed = 500;

    private static readonly Vector2 CardsEasePoint1 = new(0.42f, 0.0f);
    private static readonly Vector2 CardsEasePoint2 = new(0.58f, 1.0f);
    private CompositionEasingFunction? _cardsEase;
    private CompositionEasingFunction CardsEnsureEase()
        => _cardsEase ??= ElementCompositionPreview.GetElementVisual(CardsCanvas).Compositor
            .CreateCubicBezierEasingFunction(CardsEasePoint1, CardsEasePoint2);
    private static double CardsEaseY(double t)
    {
        if (t <= 0) return 0;
        if (t >= 1) return 1;

        double low = 0, high = 1, s = t;
        for (int i = 0; i < 20; i += 1)
        {
            s = (low + high) * 0.5;
            if (CardsBezier(s, CardsEasePoint1.X, CardsEasePoint2.X) < t) low = s;
            else high = s;
        }
        return CardsBezier(s, CardsEasePoint1.Y, CardsEasePoint2.Y);
    }
    private static double CardsBezier(double t, double c1, double c2)
    {
        double inv = 1 - t;
        return 3 * inv * inv * t * c1 + 3 * inv * t * t * c2 + t * t * t;
    }

    private const double CardsWidth = 324;
    private const double CardsHeight = 205.2;
    private const double CardsCornerRadius = 12;

    private const double CardsWheelLockMs = 550;

    private const double CardsTouchAngle = 45;

    private const double CardsDragThresholdSquared = 25;

    private const double CardsDragSnapRatio = 0.18;
    private const double CardsDragFastSnapPx = 12;
    private const long CardsDragFastSnapMs = 300;

    private const double CardsProgressLimit = 4;

    private const byte CardsShadowAlpha = 64;

    private const double CardsRiseSeconds = 0.5;
    private const float CardsRiseOffsetY = 22f;

    private static readonly Windows.UI.Color CardsBackdrop =
        Windows.UI.Color.FromArgb(255, 16, 19, 26);
    private static readonly Windows.UI.Color CardsSelectedFill =
        Windows.UI.Color.FromArgb(26, 0, 194, 172);
    private static readonly Windows.UI.Color CardsSelectedStroke =
        Windows.UI.Color.FromArgb(115, 0, 194, 172);

    private sealed class CardsSlide
    {
        public Border Card = null!;
        public Visual Vis = null!;
        public Grid Shadow = null!;
        public double Y, Z, R;
        public double FromY, FromZ, FromR;
        public int Order = int.MinValue;
    }

    private sealed class CardsServerRow
    {
        public GameBizIcon Server = null!;
        public Border Row = null!;
        public TextBlock Name = null!;
        public TextBlock Sub = null!;
        public FontIcon PinOn = null!;
    }

    private readonly List<CardsSlide> _cardSlides = [];

    private readonly List<CardsSlide> _cardsLayerOrder = [];
    private readonly List<CardsSlide> _cardsOrderScratch = [];
    private readonly List<CardsServerRow> _serverRows = [];
    private bool _cardsServerPanelOpen;
    private DispatcherQueueTimer? _cardsServerPanelTimer;
    private int _cardsActive;
    private int _cardsActiveSlot;
    private int _cardsRing;
    private double _cardsTranslate;
    private double _cardsTranslateFrom;
    private double _cardsPoseStart;
    private double _cardsPoseDuration;

    private long _cardsWheelUnlockAt;

    private bool _cardsDragActive;
    private uint _cardsDragPointerId = uint.MaxValue;
    private bool _cardsDragIsMouse;
    private double _cardsDragStartX;
    private double _cardsDragStartY;
    private double _cardsDragCurrentY;
    private double _cardsDragStartTranslate;
    private long _cardsDragStartTime;
    private bool? _cardsDragIsScrolling;
    private bool _cardsDragMoved;

    private readonly List<DispatcherQueueTimer> _flipTimers = [];
    private CompositionEasingFunction? _cardsRiseEase;

    private bool _cardsFrameHooked;

    private static int CardsMod(int value, int length) => ((value % length) + length) % length;

    private void CardsReload(int index)
    {
        CardsClear();
        if (GameBizDisplays is not { Count: > 0 } displays) return;

        int games = displays.Count;
        _cardsRing = Math.Max(8, games);
        while (_cardsRing % games != 0) _cardsRing += 1;

        for (int slot = 0; slot < _cardsRing; slot += 1)
        {
            CardsSlide slide = CardsCreateCard(displays[CardsMod(slot, games)]);
            _cardSlides.Add(slide);
            CardsCanvas.Children.Add(slide.Card);
        }

        _cardsActive = Math.Clamp(index, 0, games - 1);
        _cardsActiveSlot = _cardsActive;
        _cardsTranslate = -_cardsActiveSlot * CardsHeight;
        _cardsTranslateFrom = _cardsTranslate;
        _cardsPoseDuration = 0;
        _cardsWheelUnlockAt = 0;
        CardsApply(animated: false);
        CardsSyncGame();
    }

    private void CardsClear()
    {
        CardsUnhookFrames();
        CardsCanvas.Children.Clear();
        _cardSlides.Clear();
        _cardsLayerOrder.Clear();
        _cardsOrderScratch.Clear();
        _serverRows.Clear();
        CardsServerList.Children.Clear();
        CardsHideServerPanel(immediate: true);
        _cardsWheelUnlockAt = 0;
        _cardsPoseDuration = 0;
        _cardsDragActive = false;
        _cardsDragPointerId = uint.MaxValue;
        _cardsDragMoved = false;
    }

    private CardsSlide CardsCreateCard(GameBizDisplay display)
    {
        var front = new Grid();
        front.Children.Add(new Image { Source = display.EffectiveCardFrontArt, Stretch = Stretch.UniformToFill });
        if (display.ShowReservationBadge)
        {
            front.Children.Add(CreateReservationBadge());
        }

        var back = new Grid();

        back.Children.Add(new Image
        {
            Source = display.EffectiveCardBackArt,
            Stretch = Stretch.UniformToFill,
        });

        var shadow = new Grid
        {
            Background = new SolidColorBrush(
                Windows.UI.Color.FromArgb(CardsShadowAlpha, 0, 0, 0)),
            Opacity = 0,
        };

        var card = new Border
        {
            Width = CardsWidth,
            Height = CardsHeight,
            CornerRadius = new CornerRadius(CardsCornerRadius),
            Background = new SolidColorBrush(CardsBackdrop),
            Child = new Grid { Children = { back, front, shadow } },
        };
        Canvas.SetLeft(card, 0);
        Canvas.SetTop(card, 0);

        Visual vis = ElementCompositionPreview.GetElementVisual(card);
        vis.CenterPoint = new Vector3((float)(CardsWidth / 2), (float)(CardsHeight / 2), 0f);
        vis.RotationAxis = new Vector3(1, 0, 0);

        Visual frontVisual = ElementCompositionPreview.GetElementVisual(front);
        frontVisual.BackfaceVisibility = CompositionBackfaceVisibility.Hidden;
        frontVisual.CenterPoint = vis.CenterPoint;

        Visual backVisual = ElementCompositionPreview.GetElementVisual(back);
        backVisual.BackfaceVisibility = CompositionBackfaceVisibility.Hidden;
        backVisual.CenterPoint = vis.CenterPoint;
        backVisual.RotationAxis = new Vector3(0, 1, 0);
        backVisual.RotationAngleInDegrees = 180f;

        return new CardsSlide { Card = card, Vis = vis, Shadow = shadow };

    }

    private double CardsTranslateNow()
    {
        if (_cardsPoseDuration <= 0) return _cardsTranslate;
        double t = (Environment.TickCount64 - _cardsPoseStart) / _cardsPoseDuration;
        if (t <= 0) return _cardsTranslateFrom;
        if (t >= 1) return _cardsTranslate;
        return _cardsTranslateFrom + (_cardsTranslate - _cardsTranslateFrom) * CardsEaseY(t);
    }

    private void CardsApply(bool animated, double speed = CardsSpeed)
    {
        if (_cardSlides.Count == 0) return;

        double now = Environment.TickCount64;
        bool inFlight = _cardsPoseDuration > 0 && now - _cardsPoseStart < _cardsPoseDuration;
        double progressOfAnimation = inFlight
            ? CardsEaseY((now - _cardsPoseStart) / _cardsPoseDuration)
            : 1;

        int count = _cardSlides.Count;
        double halfRing = _cardsRing / 2.0;

        double activePos = -_cardsTranslate / CardsHeight;

        for (int i = 0; i < count; i += 1)
        {
            CardsSlide slide = _cardSlides[i];

            double progress = CardsProgressAt(activePos, i, count, halfRing);
            double d = Math.Clamp(progress, -CardsProgressLimit, CardsProgressLimit);
            CardsPose(d, out double y, out double z, out double rotateX);

            slide.FromY = inFlight ? slide.FromY + (slide.Y - slide.FromY) * progressOfAnimation : slide.Y;
            slide.FromZ = inFlight ? slide.FromZ + (slide.Z - slide.FromZ) * progressOfAnimation : slide.Z;
            slide.FromR = inFlight ? slide.FromR + (slide.R - slide.FromR) * progressOfAnimation : slide.R;

            slide.Y = y;
            slide.Z = z;
            slide.R = rotateX;
        }

        for (int i = 0; i < count; i += 1)
            CardsApplyPose(_cardSlides[i], animated, speed);

        CardsSyncOrder(-(animated && speed > 0 ? _cardsTranslateFrom : _cardsTranslate) / CardsHeight);

        _cardsPoseStart = now;
        _cardsPoseDuration = animated && speed > 0 ? speed : 0;

        if (_cardsPoseDuration > 0) CardsHookFrames();
        else CardsUnhookFrames();
    }

    private static double CardsProgressAt(double activePos, int slot, int count, double halfRing)
    {
        double rel = activePos - slot;
        return rel - Math.Floor((rel + halfRing) / count) * count;
    }

    private static void CardsPose(double d, out double y, out double z, out double rotateX)
    {

        double half = CardsHeight / 2;
        y = 0;
        z = 0;
        rotateX = 0;

        if (d < 0)
        {

            double abs = Math.Abs(d);
            double angle = -Math.Min(2, abs) * Math.PI / 2;
            z = half * Math.Cos(angle) - half;
            y -= half * Math.Sin(angle);
            double n = Math.Min(4, abs * 2);
            double rotateY = -Math.Max(-180, -n * 80);
            rotateX = -rotateY;
        }
        else if (d > 0)
        {

            double abs = Math.Abs(d);
            double angle = Math.Min(4, abs) * Math.PI / 4;
            z = half * Math.Cos(angle) - half;
            y -= half * Math.Sin(angle);
            rotateX = -(abs * 20);
        }
    }

    private void CardsSyncOrder(double activePos)
    {
        int count = _cardSlides.Count;
        double halfRing = _cardsRing / 2.0;
        bool orderChanged = false;

        for (int i = 0; i < count; i += 1)
        {
            CardsSlide slide = _cardSlides[i];
            double progress = CardsProgressAt(activePos, i, count, halfRing);
            double d = Math.Clamp(progress, -CardsProgressLimit, CardsProgressLimit);

            CardsPose(d, out _, out double depth, out _);
            int rank = CardsOrderBase - (int)Math.Abs(CardsJsRound(progress));
            int order = rank * CardsOrderDepthSpan + CardsDepthKey(depth);
            if (slide.Order != order)
            {
                slide.Order = order;
                orderChanged = true;
            }

            slide.Shadow.Opacity = Math.Clamp((Math.Abs(d) - 0.5) / 0.5, 0, 1);

            float opacity = (float)Math.Clamp((2.5 - Math.Abs(progress)) / 0.5, 0, 1);
            if (slide.Vis.Opacity != opacity) slide.Vis.Opacity = opacity;
        }

        if (orderChanged) CardsApplyLayerOrder();
    }

    private void CardsApplyLayerOrder()
    {
        if (_cardsLayerOrder.Count != _cardSlides.Count)
        {
            _cardsLayerOrder.Clear();
            _cardsLayerOrder.AddRange(_cardSlides);
            _cardsLayerOrder.Sort(static (a, b) => a.Order.CompareTo(b.Order));
            for (int i = 0; i < _cardsLayerOrder.Count; i += 1)
            {
                CardsSlide s = _cardsLayerOrder[i];
                int idx = CardsCanvas.Children.IndexOf(s.Card);
                if (idx < 0 || idx == i) continue;
                CardsCanvas.Children.RemoveAt(idx);
                CardsCanvas.Children.Insert(i, s.Card);
            }
            return;
        }

        _cardsOrderScratch.Clear();
        _cardsOrderScratch.AddRange(_cardSlides);
        _cardsOrderScratch.Sort(static (a, b) => a.Order.CompareTo(b.Order));

        for (int i = 0; i < _cardsOrderScratch.Count; i += 1)
        {
            if (ReferenceEquals(_cardsLayerOrder[i], _cardsOrderScratch[i])) continue;

            int from = _cardsLayerOrder.IndexOf(_cardsOrderScratch[i]);
            if (from < 0) continue;
            CardsSlide moved = _cardsLayerOrder[from];
            _cardsLayerOrder.RemoveAt(from);
            _cardsLayerOrder.Insert(i, moved);

            int idx = CardsCanvas.Children.IndexOf(moved.Card);
            if (idx < 0) continue;
            CardsCanvas.Children.RemoveAt(idx);
            CardsCanvas.Children.Insert(i, moved.Card);
        }
    }

    private static double CardsJsRound(double value) => Math.Floor(value + 0.5);

    private static int CardsDepthKey(double z)
    {
        int key = (int)Math.Round(z + CardsHeight);
        return Math.Clamp(key, 0, CardsOrderDepthSpan - 1);
    }

    private int CardsOrderBase => _cardSlides.Count + 16;

    private const int CardsOrderDepthSpan = 256;

    private void CardsHookFrames()
    {
        if (_cardsFrameHooked) return;
        _cardsFrameHooked = true;
        CompositionTarget.Rendering += CardsOnFrame;
    }

    private void CardsUnhookFrames()
    {
        if (!_cardsFrameHooked) return;
        _cardsFrameHooked = false;
        CompositionTarget.Rendering -= CardsOnFrame;
    }

    private void CardsOnFrame(object? sender, object e)
    {
        if (!_cardsOpen || _cardSlides.Count == 0)
        {
            CardsUnhookFrames();
            return;
        }

        long now = Environment.TickCount64;
        if (_cardsPoseDuration <= 0 || now - _cardsPoseStart >= _cardsPoseDuration)
        {

            _cardsPoseDuration = 0;
            CardsApply(animated: false);
            CardsUnhookFrames();
            return;
        }

        CardsSyncOrder(-CardsTranslateNow() / CardsHeight);
    }

    private void CardsApplyPose(CardsSlide slide, bool animated, double speed)
    {
        var to = new Vector3(0f, (float)slide.Y, (float)slide.Z);
        float toRotation = (float)slide.R;

        if (!animated || speed <= 0)
        {

            slide.Vis.StopAnimation("Offset");
            slide.Vis.StopAnimation("RotationAngleInDegrees");
            slide.Vis.Offset = to;
            slide.Vis.RotationAngleInDegrees = toRotation;
            return;
        }

        CompositionEasingFunction ease = CardsEnsureEase();
        var from = new Vector3(0f, (float)slide.FromY, (float)slide.FromZ);

        var translation = slide.Vis.Compositor.CreateVector3KeyFrameAnimation();
        translation.InsertKeyFrame(0f, from);
        translation.InsertKeyFrame(1f, to, ease);
        translation.Duration = TimeSpan.FromMilliseconds(speed);
        slide.Vis.StartAnimation("Offset", translation);

        var rotation = slide.Vis.Compositor.CreateScalarKeyFrameAnimation();
        rotation.InsertKeyFrame(0f, (float)slide.FromR);
        rotation.InsertKeyFrame(1f, toRotation, ease);
        rotation.Duration = TimeSpan.FromMilliseconds(speed);
        slide.Vis.StartAnimation("RotationAngleInDegrees", rotation);
    }

    private void CardsSlideToSlot(int slot, double speed)
    {
        if (_cardSlides.Count == 0) return;

        _cardsTranslateFrom = CardsTranslateNow();
        _cardsActiveSlot = slot;
        _cardsTranslate = -slot * CardsHeight;
        _cardsActive = CardsMod(slot, Math.Max(1, GameBizDisplays?.Count ?? 1));
        CardsApply(animated: speed > 0, speed);
        CardsSyncGame();
    }

    private void CardsStage_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        if (!_cardsOpen || _cardSlides.Count == 0) return;
        if (CardsIsInServerUi(e.OriginalSource)) return;
        int wheelDelta = e.GetCurrentPoint(this).Properties.MouseWheelDelta;
        if (wheelDelta == 0) return;
        e.Handled = true;
        if (Environment.TickCount64 < _cardsWheelUnlockAt) return;
        if (_cardsDragActive) return;

        int direction = wheelDelta < 0 ? 1 : -1;

        _cardsWheelUnlockAt = Environment.TickCount64 + (long)CardsWheelLockMs;
        CardsSlideToSlot(_cardsActiveSlot + direction, CardsSpeed);
    }

    private void CardsStage_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!_cardsOpen || _cardSlides.Count == 0) return;

        if (CardsIsInServerUi(e.OriginalSource)) return;
        if (_cardsServerPanelOpen)
        {
            CardsHideServerPanel();
            return;
        }

        var point = e.GetCurrentPoint(CardsStage);
        bool isMouse = e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse;
        if (isMouse && !point.Properties.IsLeftButtonPressed) return;

        _cardsDragActive = true;
        _cardsDragPointerId = e.Pointer.PointerId;
        _cardsDragIsMouse = isMouse;
        _cardsDragStartX = point.Position.X;
        _cardsDragStartY = point.Position.Y;
        _cardsDragCurrentY = point.Position.Y;
        _cardsDragStartTime = Environment.TickCount64;
        _cardsDragIsScrolling = null;
        _cardsDragMoved = false;

        double current = CardsTranslateNow();
        _cardsDragStartTranslate = current;
        foreach (CardsSlide slide in _cardSlides)
        {
            slide.Vis.StopAnimation("Offset");
            slide.Vis.StopAnimation("RotationAngleInDegrees");
        }
        _cardsTranslateFrom = current;
        _cardsTranslate = current;
        _cardsPoseDuration = 0;
        CardsApply(animated: false);
    }

    private void CardsStage_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_cardsDragActive || e.Pointer.PointerId != _cardsDragPointerId) return;
        var point = e.GetCurrentPoint(CardsStage);
        if (_cardsDragIsMouse && !point.Properties.IsLeftButtonPressed)
        {
            CardsStage_PointerReleased(sender, e);
            return;
        }

        double dx = point.Position.X - _cardsDragStartX;
        double dy = point.Position.Y - _cardsDragStartY;

        if (_cardsDragIsScrolling is null && dx * dx + dy * dy >= CardsDragThresholdSquared)
        {

            double angle = Math.Atan2(Math.Abs(dx), Math.Abs(dy)) * 180 / Math.PI;
            _cardsDragIsScrolling = angle > CardsTouchAngle;
        }
        if (_cardsDragIsScrolling == true)
        {
            _cardsDragActive = false;
            try { CardsStage.ReleasePointerCapture(e.Pointer); } catch { }
            return;
        }

        if (!_cardsDragMoved && dx * dx + dy * dy >= CardsDragThresholdSquared)
        {
            _cardsDragMoved = true;
            CardsStage.CapturePointer(e.Pointer);
        }
        if (!_cardsDragMoved) return;

        e.Handled = true;
        _cardsDragCurrentY = point.Position.Y;

        double currentTranslate = _cardsDragStartTranslate + dy;
        _cardsTranslateFrom = currentTranslate;
        _cardsTranslate = currentTranslate;
        _cardsPoseDuration = 0;
        CardsApply(animated: false);
    }

    private void CardsStage_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_cardsDragActive || e.Pointer.PointerId != _cardsDragPointerId) return;
        bool wasMoved = _cardsDragMoved;
        double dy = _cardsDragCurrentY - _cardsDragStartY;
        long elapsed = Environment.TickCount64 - _cardsDragStartTime;

        _cardsDragActive = false;
        _cardsDragPointerId = uint.MaxValue;
        _cardsDragMoved = false;
        try { CardsStage.ReleasePointerCapture(e.Pointer); } catch { }
        if (!wasMoved || Math.Abs(dy) < 1) return;
        e.Handled = true;

        _cardsWheelUnlockAt = Environment.TickCount64 + (long)CardsWheelLockMs;

        int nearest = (int)Math.Round(-CardsTranslateNow() / CardsHeight, MidpointRounding.AwayFromZero);

        bool fast = elapsed <= CardsDragFastSnapMs && Math.Abs(dy) >= CardsDragFastSnapPx;
        if (fast && nearest == _cardsActiveSlot)
        {
            int direction = dy < 0 ? 1 : -1;
            nearest = _cardsActiveSlot + direction;
        }

        CardsSlideToSlot(nearest, CardsSpeed);
    }

    private void CardsStage_PointerCanceled(object sender, PointerRoutedEventArgs e)
        => CardsStage_PointerReleased(sender, e);

    private void CardsStage_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (_cardsDragActive) CardsStage_PointerReleased(sender, e);
    }

    private void CardsSyncGame()
    {
        if (GameBizDisplays is not { } displays || _cardsActive < 0 || _cardsActive >= displays.Count) return;
        GameBizDisplay display = displays[_cardsActive];

        CardsHeroImage.Source = ResolveSwitcherHeroArt(_cardsActive, display.EffectivePanoramaArt);
        HeroGameIcon.Source = display.Icon;

        CardsLogo.Source = display.Logo;
        CardsLogo.Visibility = display.ShowCardsLogo && display.Logo is not null
            ? Visibility.Visible : Visibility.Collapsed;
        ShowCarLogo = false;
        UpdateCardsLogoWidth();
        HeroName.Text = display.GameName;
        HeroIntro.Text = display.Intro;

        bool keepServerPanel = _cardsServerPanelOpen && display.Servers.Count > 0;
        if (!keepServerPanel) CardsHideServerPanel(immediate: true);

        CardsServerTab.Visibility = display.Servers.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        CardsBuildServerRows(display);
        if (keepServerPanel)
        {

            for (int i = 0; i < _serverRows.Count; i += 1)
                CardsRise(_serverRows[i].Row, 0.04 + i * 0.05, 0.36, 16f);
        }
        CardsRise(HeroBody, 0.1);
        CardsRise(HeroIntro, 0.16);
    }

    private void CardsServerTab_Tapped(object sender, TappedRoutedEventArgs e)
    {
        e.Handled = true;
        if (_cardsServerPanelOpen) CardsHideServerPanel();
        else CardsShowServerPanel();
    }

    private void CardsServerTab_PointerEntered(object sender, PointerRoutedEventArgs e)
        => CardsServerTabHover.Opacity = 1;

    private void CardsServerTab_PointerExited(object sender, PointerRoutedEventArgs e)
        => CardsServerTabHover.Opacity = 0;

    private void CardsShowServerPanel()
    {
        if (_cardsServerPanelOpen) return;
        _cardsServerPanelOpen = true;
        CardsStopServerPanelTimer();
        CardsSetServerTabState(true);

        CardsServerPanel.Visibility = Visibility.Visible;
        CardsServerPanel.UpdateLayout();
        CardsAnimateServerPanel(show: true);

        for (int i = 0; i < _serverRows.Count; i += 1)
            CardsRise(_serverRows[i].Row, 0.04 + i * 0.05, 0.36, 16f);
    }

    private void CardsHideServerPanel(bool immediate = false)
    {
        bool wasOpen = _cardsServerPanelOpen;
        _cardsServerPanelOpen = false;
        CardsSetServerTabState(false);
        CardsStopServerPanelTimer();

        if (immediate || !wasOpen || CardsServerPanel.Visibility != Visibility.Visible)
        {
            CardsServerPanel.Visibility = Visibility.Collapsed;
            return;
        }

        CardsAnimateServerPanel(show: false);
        var timer = DispatcherQueue.CreateTimer();
        _cardsServerPanelTimer = timer;
        timer.Interval = TimeSpan.FromMilliseconds(150);
        timer.IsRepeating = false;
        timer.Tick += (sender, _) =>
        {
            ((DispatcherQueueTimer)sender).Stop();
            if (ReferenceEquals(_cardsServerPanelTimer, sender)) _cardsServerPanelTimer = null;
            if (!_cardsServerPanelOpen) CardsServerPanel.Visibility = Visibility.Collapsed;
        };
        timer.Start();
    }

    private void CardsStopServerPanelTimer()
    {
        if (_cardsServerPanelTimer is not { } timer) return;
        timer.Stop();
        _cardsServerPanelTimer = null;
    }

    private void CardsSetServerTabState(bool open)
    {
        CardsServerTabActive.Opacity = open ? 1 : 0;
        CardsServerTabGlyph.Glyph = open ? "\uE76C" : "\uE76B";
    }

    private void CardsAnimateServerPanel(bool show)
    {
        ElementCompositionPreview.SetIsTranslationEnabled(CardsServerPanel, true);
        Visual vis = ElementCompositionPreview.GetElementVisual(CardsServerPanel);
        vis.StopAnimation("Translation");
        vis.StopAnimation("Opacity");

        CompositionEasingFunction ease = CardsEnsureRiseEase();
        if (show)
        {
            vis.Opacity = 1f;
            var translation = vis.Compositor.CreateVector3KeyFrameAnimation();
            translation.InsertKeyFrame(0f, new Vector3(18f, 0f, 32f));
            translation.InsertKeyFrame(1f, new Vector3(0f, 0f, 32f), ease);
            translation.Duration = TimeSpan.FromMilliseconds(190);
            vis.StartAnimation("Translation", translation);

            var opacity = vis.Compositor.CreateScalarKeyFrameAnimation();
            opacity.InsertKeyFrame(0f, 0f);
            opacity.InsertKeyFrame(1f, 1f, ease);
            opacity.Duration = TimeSpan.FromMilliseconds(140);
            vis.StartAnimation("Opacity", opacity);
        }
        else
        {
            var translation = vis.Compositor.CreateVector3KeyFrameAnimation();
            translation.InsertKeyFrame(0f, new Vector3(0f, 0f, 32f));
            translation.InsertKeyFrame(1f, new Vector3(14f, 0f, 32f), ease);
            translation.Duration = TimeSpan.FromMilliseconds(140);
            vis.StartAnimation("Translation", translation);

            var opacity = vis.Compositor.CreateScalarKeyFrameAnimation();
            opacity.InsertKeyFrame(0f, 1f);
            opacity.InsertKeyFrame(1f, 0f, ease);
            opacity.Duration = TimeSpan.FromMilliseconds(130);
            vis.StartAnimation("Opacity", opacity);
        }
    }

    private bool CardsIsInServerUi(object? source)
    {
        if (source is not DependencyObject node) return false;
        while (node is not null)
        {
            if (ReferenceEquals(node, CardsServerPanel) || ReferenceEquals(node, CardsServerTab)) return true;
            node = VisualTreeHelper.GetParent(node);
        }
        return false;
    }

    private void CardsBuildServerRows(GameBizDisplay display)
    {
        CardsServerList.Children.Clear();
        _serverRows.Clear();

        for (int i = 0; i < display.Servers.Count; i += 1)
        {
            GameBizIcon server = display.Servers[i];
            string sub = server.ServerCode;

            var badge = new Grid
            {
                Width = 32,
                Height = 32,
                CornerRadius = new CornerRadius(4),
                VerticalAlignment = VerticalAlignment.Center,
            };
            badge.Children.Add(new Image
            {
                Source = server.ServerIcon,
                Stretch = Stretch.Uniform,
                Visibility = server.HasServerBadge ? Visibility.Visible : Visibility.Collapsed,
            });
            badge.Children.Add(new TextBlock
            {
                Text = sub,
                FontSize = 11,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsTextScaleFactorEnabled = false,
                Visibility = server.HasServerCode ? Visibility.Visible : Visibility.Collapsed,
            });

            var name = new TextBlock
            {
                Text = server.ServerName,
                FontSize = 15.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
                VerticalAlignment = VerticalAlignment.Center,
                IsTextScaleFactorEnabled = false,
           };
            var subText = new TextBlock
            {
                Text = sub,
                FontSize = 12,
                Margin = new Thickness(0, 2, 0, 0),
                Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(184, 255, 255, 255)),
                IsTextScaleFactorEnabled = false,
                Visibility = Visibility.Collapsed,
            };

            var body = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, VerticalAlignment = VerticalAlignment.Center };
            body.Children.Add(badge);
            body.Children.Add(name);

            var pinOn = new FontIcon
            {
                Glyph = "\uE841",
                FontSize = 16,
                Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
                IsTextScaleFactorEnabled = false,
                Visibility = server.IsPinned ? Visibility.Visible : Visibility.Collapsed,
            };
            var pin = new Button
            {
                Width = 28,
                Height = 28,
                Padding = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Right,
                Style = (Microsoft.UI.Xaml.Style)Microsoft.UI.Xaml.Application.Current
                    .Resources["DateTimePickerFlyoutButtonStyle"],
                Content = new Grid
                {
                    Children =
                    {
                        new FontIcon
                        {
                            Glyph = "\uE718",
                            FontSize = 16,
                            Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(184, 255, 255, 255)),
                            IsTextScaleFactorEnabled = false,
                        },
                        pinOn,
                    },
                },
            };
            ToolTipService.SetToolTip(pin, Arietta.Localization.Lang.Instance.GameSelector_PinBar);
            pin.Tapped += (_, args) => args.Handled = true;
            pin.Click += (_, _) =>
            {
                TogglePin(server);
                CardsUpdateServerSelection();
            };

            var layout = new Grid { ColumnSpacing = 12 };
            layout.ColumnDefinitions.Add(new ColumnDefinition());
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            layout.Children.Add(body);
            Grid.SetColumn(pin, 1);
            layout.Children.Add(pin);

            var row = new Border
            {
                Padding = new Thickness(12, 10, 12, 10),
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1),
                BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                Margin = new Thickness(0, 0, 0, 4),
                Child = layout,
            };
            row.Tapped += (_, args) =>
            {
                args.Handled = true;
                SelectIcon(server);
                CardsUpdateServerSelection();
            };
            row.PointerEntered += (_, _) =>
            {
                if (!IsServerRowSelected(server))
                {
                    row.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(13, 255, 255, 255));
                }
            };
            row.PointerExited += (_, _) => CardsPaintServerRow(row, server);

            CardsServerList.Children.Add(row);
            _serverRows.Add(new CardsServerRow
            {
                Server = server, Row = row, Name = name, Sub = subText, PinOn = pinOn,
            });
        }

        CardsUpdateServerSelection();
    }

    private void CardsUpdateServerSelection()
    {
        foreach (CardsServerRow row in _serverRows)
        {
            CardsPaintServerRow(row.Row, row.Server);
        }
    }

    private bool IsServerRowSelected(GameBizIcon server)
    {
        string? key = CurrentGameEntry?.Key;
        return key is not null && string.Equals(server.Key, key, StringComparison.Ordinal);
    }

    private void CardsPaintServerRow(Border row, GameBizIcon server)
    {
        CardsServerRow? entry = _serverRows.Find(r => ReferenceEquals(r.Row, row));
        bool selected = IsServerRowSelected(server);

        row.Background = new SolidColorBrush(selected ? CardsSelectedFill : Microsoft.UI.Colors.Transparent);
        row.BorderBrush = new SolidColorBrush(selected ? CardsSelectedStroke : Microsoft.UI.Colors.Transparent);

        if (entry is null) return;
        entry.PinOn.Visibility = server.IsPinned ? Visibility.Visible : Visibility.Collapsed;
    }

    private void CardsRise(
        FrameworkElement element,
        double delay = 0,
        double seconds = CardsRiseSeconds,
        float offsetY = CardsRiseOffsetY)
    {
        ElementCompositionPreview.SetIsTranslationEnabled(element, true);
        Visual vis = ElementCompositionPreview.GetElementVisual(element);
        vis.Opacity = 1f;

        double total = delay + seconds;
        float hold = (float)(delay / total);
        CompositionEasingFunction ease = CardsEnsureRiseEase();

        var translation = vis.Compositor.CreateVector3KeyFrameAnimation();
        translation.InsertKeyFrame(0f, new Vector3(0f, offsetY, 0f));
        translation.InsertKeyFrame(hold, new Vector3(0f, offsetY, 0f));
        translation.InsertKeyFrame(1f, Vector3.Zero, ease);
        translation.Duration = TimeSpan.FromSeconds(total);
        vis.StartAnimation("Translation", translation);

        var opacity = vis.Compositor.CreateScalarKeyFrameAnimation();
        opacity.InsertKeyFrame(0f, 0f);
        opacity.InsertKeyFrame(hold, 0f);
        opacity.InsertKeyFrame(1f, 1f, ease);
        opacity.Duration = TimeSpan.FromSeconds(total);
        vis.StartAnimation("Opacity", opacity);
    }

    private CompositionEasingFunction CardsEnsureRiseEase()
    {
        return _cardsRiseEase ??= ElementCompositionPreview
            .GetElementVisual(CardsCanvas)
            .Compositor
            .CreateCubicBezierEasingFunction(PanoEnterEasePoint1, PanoEnterEasePoint2);
    }

    private const double FlipSeconds = 0.55;

    private const double FlipOpenSwitchMs = 570;

    private const double FlipBackCleanupMs = 620;

    private const float FlipBackRotateY = -32f;
    private const float FlipBackScale = 0.92f;

    private static readonly Vector2 FlipEasePoint1 = new(0.5f, 0.05f);
    private static readonly Vector2 FlipEasePoint2 = new(0.2f, 1f);

    private bool _flipRunning;
    private CompositionEasingFunction? _flipEase;

    private Rect CardsStackRect() => new(
        CardsPileHost.Margin.Left * _cardsScale,
        CardsPileHost.Margin.Top * _cardsScale,
        CardsWidth * _cardsScale, CardsHeight * _cardsScale);

    private Rect PanoActiveCardRect()
    {
        double cx = PanoCanvas.ActualWidth / 2;
        double cy = PanoCanvas.ActualHeight / 2;
        double scale = PanoPerspective / (PanoPerspective + PanoDepth);

        (double cardX, _, _) = PanoPose(_panoActiveIndex, PanoTranslateNow());
        return new Rect(
            cx + (cardX - cx) * scale,
            cy + (_panoTop - cy) * scale,
            _panoCardW * scale,
            _panoCardH * scale);
    }

    private void FlipToCards(int index)
    {
        if (_flipRunning || !_panoReady || _panoSlides.Count == 0)
        {
            SwitchToCards(index);
            return;
        }

        _flipRunning = true;
        ImageSource? art = GameBizDisplays is { } displays && index < displays.Count
            ? displays[index].EffectivePanoramaArt
            : null;
        Rect from = PanoActiveCardRect();
        Rect to = CardsStackRect();

        PanoSlide source = _panoSlides[_panoActiveIndex];
        source.Card.Visibility = Visibility.Collapsed;

        Border clone = CardsCreateFlipClone(art, to);
        double scale = from.Width / to.Width;
        var offset = new Vector3(
            (float)((from.X + from.Width / 2) - (to.X + to.Width / 2)),
            (float)((from.Y + from.Height / 2) - (to.Y + to.Height / 2)),
            0f);
        FlipAnimateClone(clone, scale, offset, 0f);

        FlipDelay(FlipOpenSwitchMs, () =>
        {
            source.Card.Visibility = Visibility.Visible;
            SwitchToCards(index);
            FlipDelay(FlipSeconds * 1000, () =>
            {
                FlipLayer.Children.Remove(clone);
                _flipRunning = false;
            });
        });
    }

    private void FlipToPano(int index)
    {
        if (_flipRunning || _cardSlides.Count == 0 || !_panoReady)
        {
            SwitchToPano(index);
            return;
        }

        _flipRunning = true;
        ImageSource? art = GameBizDisplays is { } displays && index < displays.Count
            ? displays[index].EffectiveCardFrontArt
            : null;
        Rect from = CardsStackRect();

        SwitchToPano(index);
        Rect to = PanoActiveCardRect();
        PanoSlide target = _panoSlides[_panoActiveIndex];
        target.Card.Visibility = Visibility.Collapsed;

        Border clone = CardsCreateFlipClone(art, to);
        double scale = from.Width / to.Width * FlipBackScale;
        var offset = new Vector3(
            (float)((from.X + from.Width / 2) - (to.X + to.Width / 2)),
            (float)((from.Y + from.Height / 2) - (to.Y + to.Height / 2)),
            0f);
        FlipAnimateClone(clone, scale, offset, FlipBackRotateY);

        FlipDelay(FlipBackCleanupMs, () =>
        {
            FlipLayer.Children.Remove(clone);
            target.Card.Visibility = Visibility.Visible;
            _flipRunning = false;
        });
    }

    private Border CardsCreateFlipClone(ImageSource? art, Rect rect)
    {
        var clone = new Border
        {
            Width = rect.Width,
            Height = rect.Height,
            CornerRadius = new CornerRadius(12),
            Background = new SolidColorBrush(CardsBackdrop),
            Child = new Image { Source = art, Stretch = Stretch.UniformToFill },
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(clone, rect.X);
        Canvas.SetTop(clone, rect.Y);
        ElementCompositionPreview.SetIsTranslationEnabled(clone, true);
        FlipLayer.Children.Add(clone);
        return clone;
    }

    private void FlipAnimateClone(Border clone, double startScale, Vector3 startOffset, float startRotateY)
    {
        Visual vis = ElementCompositionPreview.GetElementVisual(clone);
        vis.CenterPoint = new Vector3((float)(clone.Width / 2), (float)(clone.Height / 2), 0f);
        vis.RotationAxis = new Vector3(0, 1, 0);
        vis.Scale = Vector3.One;
        vis.RotationAngleInDegrees = 0f;
        clone.Translation = Vector3.Zero;

        CompositionEasingFunction ease = FlipEnsureEase();
        var compositor = vis.Compositor;
        var duration = TimeSpan.FromSeconds(FlipSeconds);

        var scale = compositor.CreateVector3KeyFrameAnimation();
        scale.InsertKeyFrame(0f, new Vector3((float)startScale, (float)startScale, 1f));
        scale.InsertKeyFrame(1f, Vector3.One, ease);
        scale.Duration = duration;
        vis.StartAnimation("Scale", scale);

        var move = compositor.CreateVector3KeyFrameAnimation();
        move.InsertKeyFrame(0f, startOffset);
        move.InsertKeyFrame(1f, Vector3.Zero, ease);
        move.Duration = duration;
        vis.StartAnimation("Translation", move);

        if (Math.Abs(startRotateY) > 0.01f)
        {
            var rotation = compositor.CreateScalarKeyFrameAnimation();
            rotation.InsertKeyFrame(0f, startRotateY);
            rotation.InsertKeyFrame(1f, 0f, ease);
            rotation.Duration = duration;
            vis.StartAnimation("RotationAngleInDegrees", rotation);
        }
    }

    private CompositionEasingFunction FlipEnsureEase()
    {
        return _flipEase ??= ElementCompositionPreview
            .GetElementVisual(FlipLayer)
            .Compositor
            .CreateCubicBezierEasingFunction(FlipEasePoint1, FlipEasePoint2);
    }

    private void FlipDelay(double milliseconds, Action action)
    {
        var timer = DispatcherQueue.CreateTimer();
        _flipTimers.Add(timer);
        timer.Interval = TimeSpan.FromMilliseconds(milliseconds);
        timer.IsRepeating = false;
        timer.Tick += (sender, _) =>
        {
            sender.Stop();
            _flipTimers.Remove((DispatcherQueueTimer)sender);
            action();
        };
        timer.Start();
    }

    private void SwitchToCards(int index)
    {
        ShowCarLogo = false;
        PanoStage.Visibility = Visibility.Collapsed;
        CardsStage.Visibility = Visibility.Visible;

        InstalledArrowButton.Visibility = Visibility.Collapsed;
        CardsReload(index);
    }

    private void SwitchToPano(int index)
    {
        ShowCarLogo = false;
        CardsStage.Visibility = Visibility.Collapsed;
        PanoStage.Visibility = Visibility.Visible;
        if (IsFullBackgroundOpen) InstalledArrowButton.Visibility = Visibility.Visible;
        CardsClear();
        PanoSlideTo(Math.Clamp(index, 0, Math.Max(0, _panoSlides.Count - 1)), 0);
        PanoPlayEnter();
    }

}
