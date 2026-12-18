using System;
using System.Collections.Generic;
using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Media3D;
using Windows.Foundation;

namespace Arietta.Features.GameSelector;

public sealed partial class GameSelector
{

    private const double PanoRotate = 45;
    private const double PanoDepth = 200;

    private const double PanoSpeed = 600;

    private const double PanoPerspective = 1200;

    private const double PanoCardBaseWidth = 600;
    private const double PanoCardBaseWindow = 1440;
    private const double PanoCardMinWidth = 300;
    private const double PanoCardAspect = 380.0 / 600.0;

    private static readonly Windows.UI.Color PanoAccent = Windows.UI.Color.FromArgb(255, 0, 194, 172);

    private const float PanoZSign = 1f;
    private const float PanoRotationSign = 1f;

    private sealed class PanoSlide
    {
        public Border Card = null!;
        public Grid Inner = null!;
        public Visual Vis = null!;
    }

    private readonly List<PanoSlide> _panoSlides = [];
    private readonly List<double> _panoSlideOffsets = [];
    private readonly List<double> _slidesSizesGrid = [];
    private readonly List<double> _slidesGrid = [];
    private readonly List<double> _snapGrid = [];
    private double _panoCardW = PanoCardBaseWidth;
    private double _panoCardH = PanoCardBaseWidth * PanoCardAspect;
    private double _panoTop;

    private double _panoTranslate;
    private double _panoAnimFrom;
    private long _panoAnimStartTick;
    private double _panoAnimDuration;

    private SpriteVisual? _panoDrive;
    private int _panoActiveIndex;
    private bool _panoReady;

    private long _panoAnimatingUntil;
    private bool PanoIsAnimating => Environment.TickCount64 < _panoAnimatingUntil;

    private double _panoLastScrollTime;
    private readonly List<(double Time, double Delta, int Direction)> _panoWheelEvents = [];

    private bool _panoDragActive;
    private uint _panoDragPointerId;
    private bool _panoDragIsMouse;
    private double _panoDragStartX, _panoDragCurrentX;
    private double _panoDragStartY, _panoDragCurrentY;
    private double _panoDragStartTranslate;
    private double _panoDragCurrentTranslate;
    private long _panoDragStartTime;
    private bool? _panoDragIsScrolling;
    private bool _panoDragStartMoving;
    private bool _panoDragMoved;
    private int _panoDragSwipeDirection;

    private long _panoSuppressTapUntil;

    private long _panoLastActivateTick;
    private bool _panoActivateHookHooked;

    private static readonly Vector2 PanoEasePoint1 = new(0.25f, 0.1f);
    private static readonly Vector2 PanoEasePoint2 = new(0.25f, 1f);

    private static readonly Vector2 PanoEnterEasePoint1 = new(0.2f, 0.7f);
    private static readonly Vector2 PanoEnterEasePoint2 = new(0.3f, 1f);

    private void PanoReload()
    {
        PanoHookWindowActivation();
        PanoCanvas.Children.Clear();
        _panoSlides.Clear();
        _panoReady = false;
        _panoActiveIndex = 0;
        _panoWheelEvents.Clear();

        _panoDragActive = false;
        _panoDragMoved = false;
        _panoDragStartMoving = false;
        _panoSuppressTapUntil = 0;

        if (GameBizDisplays is { Count: > 0 } displays)
        {
            foreach (GameBizDisplay display in displays)
            {
                PanoSlide slide = PanoCreateCard(display);
                _panoSlides.Add(slide);
                PanoCanvas.Children.Add(slide.Card);
            }
        }

        PanoUpdateSlides();
        if (_panoReady)
        {
            PanoSlideTo(0, 0);
            PanoPlayEnter();
        }
    }

    private PanoSlide PanoCreateCard(GameBizDisplay display)
    {

        var inner = new Grid { Width = _panoCardW, Height = _panoCardH };
        inner.Children.Add(new Image
        {
            Source = display.EffectivePanoramaArt,
            Stretch = Stretch.UniformToFill,
        });
        if (display.ShowReservationBadge)
        {
            inner.Children.Add(CreateReservationBadge());
        }

        ElementCompositionPreview.SetIsTranslationEnabled(inner, true);

        var card = new Border
        {
            Width = _panoCardW,
            Height = _panoCardH,
            CornerRadius = new CornerRadius(14),

            BorderThickness = new Thickness(2),
            BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Child = inner,
        };

        Canvas.SetLeft(card, 0);
        Canvas.SetTop(card, 0);

        Visual vis = ElementCompositionPreview.GetElementVisual(card);
        vis.RotationAxis = new Vector3(0, 1, 0);

        return new PanoSlide { Card = card, Inner = inner, Vis = vis };
    }

    private void PanoUpdateSlides()
    {
        double swiperSize = PanoCanvas.ActualWidth;
        double stageHeight = PanoCanvas.ActualHeight;

        if (swiperSize <= 0 || stageHeight <= 0 || _panoSlides.Count == 0) return;

        _panoCardW = Math.Clamp(swiperSize * PanoCardBaseWidth / PanoCardBaseWindow, PanoCardMinWidth, PanoCardBaseWidth);
        _panoCardH = _panoCardW * PanoCardAspect;
        _panoTop = (stageHeight - _panoCardH) / 2;

        _panoSlideOffsets.Clear();
        _slidesSizesGrid.Clear();
        _slidesGrid.Clear();
        _snapGrid.Clear();
        for (int i = 0; i < _panoSlides.Count; i += 1)
        {
            _panoSlideOffsets.Add(i * _panoCardW);
        }

        double slidePosition = 0;
        double prevSlideSize = 0;
        for (int i = 0; i < _panoSlides.Count; i += 1)
        {
            double slideSize = _panoCardW;
            _slidesSizesGrid.Add(slideSize);

            slidePosition += slideSize / 2 + prevSlideSize / 2;
            if (prevSlideSize == 0 && i != 0) slidePosition -= swiperSize / 2;
            if (i == 0) slidePosition -= swiperSize / 2;
            if (Math.Abs(slidePosition) < 1 / 1000.0) slidePosition = 0;

            _snapGrid.Add(slidePosition);
            _slidesGrid.Add(slidePosition);
            prevSlideSize = slideSize;
        }

        foreach (PanoSlide slide in _panoSlides)
        {
            slide.Card.Width = _panoCardW;
            slide.Card.Height = _panoCardH;

            slide.Inner.Width = _panoCardW;
            slide.Inner.Height = _panoCardH;

            slide.Vis.CenterPoint = new Vector3((float)(_panoCardW / 2), (float)(_panoCardH / 2), 0f);
        }

        PanoCanvas.Transform3D = new PerspectiveTransform3D { Depth = PanoPerspective };

        _panoReady = true;

        PanoBindAll();

        PanoSlideTo(_panoActiveIndex, 0);
    }

    private void PanoCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => PanoUpdateSlides();

    private void PanoEnsureDrive()
    {
        if (_panoDrive is not null) return;
        ContainerVisual host = (ContainerVisual)ElementCompositionPreview.GetElementVisual(PanoCanvas);
        SpriteVisual drive = host.Compositor.CreateSpriteVisual();
        drive.Size = new Vector2(0f, 0f);
        drive.Offset = new Vector3((float)_panoTranslate, 0f, 0f);
        host.Children.InsertAtTop(drive);
        _panoDrive = drive;
    }

    private double PanoTranslateNow()
    {
        if (_panoAnimDuration <= 0) return _panoTranslate;
        double t = (Environment.TickCount64 - _panoAnimStartTick) / _panoAnimDuration;
        if (t <= 0) return _panoAnimFrom;
        if (t >= 1) return _panoTranslate;
        return _panoAnimFrom + (_panoTranslate - _panoAnimFrom) * PanoEaseY(t);
    }

    private double PanoDriveValue() => PanoTranslateNow();

    private void PanoBindAll()
    {
        if (!_panoReady || _panoSlides.Count == 0 || _snapGrid.Count == 0) return;
        PanoEnsureDrive();

        double minT = -_snapGrid[0];
        double cardW = _panoCardW;
        double halfRad = (PanoRotate * Math.PI) / 180 / 2;
        double aK = PanoRotate / 180.0;
        double zBase = cardW * 0.5 / Math.Sin(halfRad) - PanoDepth;
        double xK = cardW / 3.0;

        for (int i = 0; i < _panoSlides.Count; i += 1)
        {
            PanoSlide slide = _panoSlides[i];
            Visual vis = slide.Vis;
            double slideOffset = _panoSlideOffsets[i];

            string u = $"((-drive.Offset.X + {F(minT)} - {F(slideOffset)}) / {F(cardW)})";
            string d = $"(1 - cos({u} * {F(aK)} * {F(Math.PI)}))";
            string x = $"({F(slideOffset)} + drive.Offset.X + {F(xK)} * {u} * {d})";
            string z = $"({F(zBase)} * {d} * {F(PanoZSign)})";
            string rot = $"({u} * {F(PanoRotate)} * {F(PanoRotationSign)})";

            var offsetAnim = vis.Compositor.CreateExpressionAnimation(
                $"Vector3({x}, {F(_panoTop)}, {z})");
            offsetAnim.SetReferenceParameter("drive", _panoDrive!);
            vis.StartAnimation("Offset", offsetAnim);

            var rotAnim = vis.Compositor.CreateExpressionAnimation(rot);
            rotAnim.SetReferenceParameter("drive", _panoDrive!);
            vis.StartAnimation("RotationAngleInDegrees", rotAnim);
        }
    }

    private (double X, double Z, double R) PanoPose(int index, double translate)
    {
        double cardW = _panoCardW;
        double slideOffset = _panoSlideOffsets[index];
        double minT = -_snapGrid[0];
        double u = (-translate + minT - slideOffset) / cardW;
        double d = 1 - Math.Cos(u * (PanoRotate / 180.0) * Math.PI);
        double x = slideOffset + translate + cardW / 3.0 * u * d;
        double z = (cardW * 0.5 / Math.Sin(PanoRotate * Math.PI / 180 / 2) - PanoDepth) * d * PanoZSign;
        double r = u * PanoRotate * PanoRotationSign;
        return (x, z, r);
    }

    private static string F(double v)
        => v.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture);

    private void PanoAnimateTranslate(double target, double speed)
    {
        PanoEnsureDrive();
        if (speed <= 0)
        {
            _panoDrive!.StopAnimation("Offset");
            _panoDrive.Offset = new Vector3((float)target, 0f, 0f);
            _panoTranslate = target;
            _panoAnimDuration = 0;
            return;
        }

        double from = PanoTranslateNow();
        var anim = _panoDrive!.Compositor.CreateVector3KeyFrameAnimation();
        anim.InsertKeyFrame(0f, new Vector3((float)from, 0f, 0f));
        anim.InsertKeyFrame(1f, new Vector3((float)target, 0f, 0f), PanoEnsureEase());
        anim.Duration = TimeSpan.FromMilliseconds(speed);
        _panoDrive.StartAnimation("Offset", anim);

        _panoAnimFrom = from;
        _panoAnimStartTick = Environment.TickCount64;
        _panoAnimDuration = speed;
        _panoTranslate = target;
    }

    private void PanoSlideTo(int index, double speed)
    {
        if (!_panoReady || _snapGrid.Count == 0) return;

        if (index < 0) index = 0;
        if (index >= _panoSlides.Count) index = _panoSlides.Count - 1;

        int skip = Math.Min(0, index);
        int snapIndex = skip + (int)Math.Floor((index - skip) / 1.0);
        if (snapIndex >= _snapGrid.Count) snapIndex = _snapGrid.Count - 1;

        double target = -_snapGrid[snapIndex];

        PanoAnimateTranslate(target, speed);

        _panoActiveIndex = index;
        PanoUpdateClasses();

        _panoAnimatingUntil = speed > 0 ? Environment.TickCount64 + (long)speed : 0;
    }

    private void PanoUpdateClasses()
    {
        for (int i = 0; i < _panoSlides.Count; i += 1)
        {
            PanoSlide slide = _panoSlides[i];
            bool active = i == _panoActiveIndex;
            slide.Card.BorderBrush = active
                ? new SolidColorBrush(PanoAccent)
                : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            Canvas.SetZIndex(slide.Card, active ? 20 : i);
        }

    }

    private double PanoMinTranslate => _snapGrid.Count == 0 ? 0 : -_snapGrid[0];
    private double PanoMaxTranslate => _snapGrid.Count == 0 ? 0 : -_snapGrid[^1];
    private bool PanoIsBeginning => Math.Abs(_panoTranslate - PanoMinTranslate) < 1;
    private bool PanoIsEnd => Math.Abs(_panoTranslate - PanoMaxTranslate) < 1;

    private void PanoCanvas_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        if (!_panoReady || _cardsOpen) return;
        int wheelDelta = e.GetCurrentPoint(this).Properties.MouseWheelDelta;
        if (wheelDelta == 0) return;
        e.Handled = true;

        double delta = wheelDelta;
        double now = Environment.TickCount64;
        var newEvent = (Time: now, Delta: Math.Abs(delta), Direction: Math.Sign(delta));

        if (_panoWheelEvents.Count >= 2) _panoWheelEvents.RemoveAt(0);
        bool hasPrevious = _panoWheelEvents.Count > 0;
        var previous = hasPrevious ? _panoWheelEvents[^1] : default;
        _panoWheelEvents.Add(newEvent);

        bool shouldAnimate = !hasPrevious
            || newEvent.Direction != previous.Direction
            || newEvent.Delta > previous.Delta
            || newEvent.Time > previous.Time + 150;
        if (shouldAnimate) PanoAnimateSlider(newEvent);
    }

    private void PanoAnimateSlider((double Time, double Delta, int Direction) wheel)
    {

        if (wheel.Delta >= 6 && Environment.TickCount64 - _panoLastScrollTime < 60) return;

        if (wheel.Direction < 0)
        {
            if (!PanoIsEnd && !PanoIsAnimating)
            {
                PanoSlideTo(_panoActiveIndex + 1, PanoSpeed);
            }
        }
        else if (!PanoIsBeginning && !PanoIsAnimating)
        {
            PanoSlideTo(_panoActiveIndex - 1, PanoSpeed);
        }

        _panoLastScrollTime = Environment.TickCount64;
    }

    private void PanoCanvas_Tapped(object sender, TappedRoutedEventArgs e)
    {

        if (Environment.TickCount64 < _panoSuppressTapUntil) { _panoSuppressTapUntil = 0; return; }
        if (!_panoReady || _cardsOpen) return;

        Point point = e.GetPosition(PanoCanvas);

        double translate = PanoTranslateNow();
        int best = -1;
        double bestDistance = double.MaxValue;
        for (int i = 0; i < _panoSlides.Count; i += 1)
        {
            (double x, double z, _) = PanoPose(i, translate);

            double scale = PanoPerspective / (PanoPerspective - z);
            double halfW = _panoCardW * scale / 2;
            double halfH = _panoCardH * scale / 2;
            double centerX = x + halfW;
            double centerY = _panoTop + halfH;

            if (Math.Abs(point.X - centerX) > halfW || Math.Abs(point.Y - centerY) > halfH) continue;

            double dx = point.X - centerX;
            double dy = point.Y - centerY;
            double distance = Math.Sqrt(dx * dx + dy * dy);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = i;
            }
        }

        if (best < 0) return;
        e.Handled = true;

        if (best == _panoActiveIndex) OpenCards(best);
        else PanoSlideTo(best, PanoSpeed);
    }

    private const double PanoLongSwipesMs = 300;
    private const double PanoLongSwipesRatio = 0.5;
    private const double PanoTouchAngle = 45;
    private const double PanoResistanceRatio = 0.85;
    private const long PanoActivateClickMs = 300;
    private const long PanoSuppressTapMs = 1000;

    private void PanoHookWindowActivation()
    {
        if (_panoActivateHookHooked) return;
        ViewHost.MainWindow? window = ViewHost.MainWindow.Current;
        if (window is null) return;
        _panoActivateHookHooked = true;
        window.Activated += (_, args) =>
        {
            if (args.WindowActivationState == WindowActivationState.Deactivated) return;
            _panoLastActivateTick = Environment.TickCount64;
        };
    }

    private void PanoCanvas_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!_panoReady || _cardsOpen) return;

        var point = e.GetCurrentPoint(PanoCanvas);
        bool isMouse = e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse;

        if (isMouse && !point.Properties.IsLeftButtonPressed) return;

        _panoDragActive = true;
        _panoDragPointerId = e.Pointer.PointerId;
        _panoDragIsMouse = isMouse;
        _panoDragStartX = point.Position.X;
        _panoDragCurrentX = _panoDragStartX;
        _panoDragStartY = point.Position.Y;
        _panoDragCurrentY = _panoDragStartY;
        _panoDragStartTranslate = PanoDriveValue();
        _panoDragCurrentTranslate = _panoDragStartTranslate;
        _panoDragStartTime = Environment.TickCount64;
        _panoDragIsScrolling = null;
        _panoDragStartMoving = false;
        _panoDragMoved = false;
        _panoDragSwipeDirection = 0;

        _panoSuppressTapUntil = 0;

        if (Environment.TickCount64 - _panoLastActivateTick < PanoActivateClickMs)
        {
            _panoSuppressTapUntil = Environment.TickCount64 + PanoSuppressTapMs;
        }

    }

    private void PanoCanvas_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_panoDragActive || e.Pointer.PointerId != _panoDragPointerId) return;

        var point = e.GetCurrentPoint(PanoCanvas);

        if (_panoDragIsMouse && !point.Properties.IsLeftButtonPressed)
        {
            PanoEndDrag(e);
            return;
        }

        _panoDragCurrentX = point.Position.X;
        _panoDragCurrentY = point.Position.Y;

        double diffX = _panoDragCurrentX - _panoDragStartX;
        double diffY = _panoDragCurrentY - _panoDragStartY;

        if (_panoDragIsScrolling is null && diffX * diffX + diffY * diffY >= 25)
        {
            double angle = Math.Atan2(Math.Abs(diffY), Math.Abs(diffX)) * 180 / Math.PI;
            _panoDragIsScrolling = angle > PanoTouchAngle;
        }
        if (_panoDragIsScrolling == true)
        {

            _panoDragActive = false;
            PanoCanvas.ReleasePointerCapture(e.Pointer);
            return;
        }

        if (!_panoDragStartMoving && (diffX != 0 || diffY != 0)) _panoDragStartMoving = true;
        if (!_panoDragStartMoving) return;

        e.Handled = true;

        if (!_panoDragMoved)
        {
            _panoDragMoved = true;

            _panoDragStartTranslate = PanoDriveValue();
            _panoAnimatingUntil = 0;
            PanoSetTranslate(_panoDragStartTranslate);
            PanoCanvas.CapturePointer(e.Pointer);
        }

        double diff = diffX;
        _panoDragSwipeDirection = diff > 0 ? 1 : -1;

        double minT = PanoMinTranslate;
        double maxT = PanoMaxTranslate;

        bool allowPrev = Math.Abs(_panoDragStartTranslate - minT) > 1;
        bool allowNext = Math.Abs(_panoDragStartTranslate - maxT) > 1;

        double current = _panoDragStartTranslate + diff;
        if (diff > 0 && current > minT)
        {

            current = minT - 1 + Math.Pow(-minT + _panoDragStartTranslate + diff, PanoResistanceRatio);
        }
        else if (diff < 0 && current < maxT)
        {

            current = maxT + 1 - Math.Pow(maxT - _panoDragStartTranslate - diff, PanoResistanceRatio);
        }

        if (!allowNext && _panoDragSwipeDirection < 0 && current < _panoDragStartTranslate)
        {
            current = _panoDragStartTranslate;
        }
        if (!allowPrev && _panoDragSwipeDirection > 0 && current > _panoDragStartTranslate)
        {
            current = _panoDragStartTranslate;
        }

        _panoDragCurrentTranslate = current;
        PanoSetTranslate(current);
    }

    private void PanoCanvas_PointerReleased(object sender, PointerRoutedEventArgs e)
        => PanoEndDrag(e);

    private void PanoCanvas_PointerCanceled(object sender, PointerRoutedEventArgs e)
        => PanoEndDrag(e);

    private void PanoCanvas_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (_panoDragActive) PanoEndDrag(e);
    }

    private void PanoEndDrag(PointerRoutedEventArgs e)
    {
        bool wasActive = _panoDragActive;
        bool wasMoved = _panoDragMoved;

        _panoDragActive = false;
        _panoDragMoved = false;
        _panoDragStartMoving = false;
        try { PanoCanvas.ReleasePointerCapture(e.Pointer); } catch { }

        if (!wasActive) return;

        if (wasMoved) _panoSuppressTapUntil = Environment.TickCount64 + PanoSuppressTapMs;
        if (!wasMoved || _panoSlides.Count == 0 || _slidesGrid.Count == 0) return;

        long timeDiff = Environment.TickCount64 - _panoDragStartTime;

        double currentPos = -_panoDragCurrentTranslate;

        bool swipeToLast = currentPos >= -PanoMaxTranslate;
        int stopIndex = 0;
        double groupSize = _slidesSizesGrid.Count > 0 ? _slidesSizesGrid[0] : _panoCardW;
        for (int i = 0; i < _slidesGrid.Count; i += 1)
        {
            if (i + 1 < _slidesGrid.Count)
            {
                if (swipeToLast || (currentPos >= _slidesGrid[i] && currentPos < _slidesGrid[i + 1]))
                {
                    stopIndex = i;
                    groupSize = _slidesGrid[i + 1] - _slidesGrid[i];
                }
            }
            else if ((swipeToLast || currentPos >= _slidesGrid[i]) && i >= 1)
            {
                stopIndex = i;
                groupSize = _slidesGrid[i] - _slidesGrid[i - 1];
            }
        }

        double ratio = groupSize > 0 ? (currentPos - _slidesGrid[stopIndex]) / groupSize : 0;
        bool isNext = _panoDragSwipeDirection < 0;

        int target;
        if (timeDiff > PanoLongSwipesMs)
        {

            if (isNext) target = ratio >= PanoLongSwipesRatio ? stopIndex + 1 : stopIndex;
            else target = ratio > 1 - PanoLongSwipesRatio ? stopIndex + 1 : stopIndex;
        }
        else
        {

            target = isNext ? stopIndex + 1 : stopIndex;
        }

        target = Math.Clamp(target, 0, _panoSlides.Count - 1);
        PanoSlideTo(target, PanoSpeed);
    }

    private void PanoSetTranslate(double value)
    {
        _panoTranslate = value;
        _panoAnimDuration = 0;
        if (_panoDrive is null) return;
        _panoDrive.StopAnimation("Offset");
        _panoDrive.Offset = new Vector3((float)value, 0f, 0f);
    }

    private void PanoPlayEnter()
    {
        if (!_panoReady) return;

        CompositionEasingFunction ease = ElementCompositionPreview
            .GetElementVisual(PanoCanvas)
            .Compositor
            .CreateCubicBezierEasingFunction(PanoEnterEasePoint1, PanoEnterEasePoint2);

        for (int i = 0; i < _panoSlides.Count; i += 1)
        {
            PanoSlide slide = _panoSlides[i];
            double delay = 0.08 + i * 0.12;
            const double duration = 0.75;
            double total = delay + duration;
            float delayFraction = (float)(delay / total);
            float from = i % 2 == 0 ? -120f : 120f;

            Visual inner = ElementCompositionPreview.GetElementVisual(slide.Inner);
            inner.Opacity = 1f;

            var translation = inner.Compositor.CreateVector3KeyFrameAnimation();
            translation.InsertKeyFrame(0f, new Vector3(from, 0f, 0f));
            translation.InsertKeyFrame(delayFraction, new Vector3(from, 0f, 0f));
            translation.InsertKeyFrame(1f, new Vector3(0f, 0f, 0f), ease);
            translation.Duration = TimeSpan.FromSeconds(total);
            inner.StartAnimation("Translation", translation);

            var opacity = inner.Compositor.CreateScalarKeyFrameAnimation();
            opacity.InsertKeyFrame(0f, 0f);
            opacity.InsertKeyFrame(delayFraction, 0f);
            opacity.InsertKeyFrame(1f, 1f, ease);
            opacity.Duration = TimeSpan.FromSeconds(total);
            inner.StartAnimation("Opacity", opacity);
        }
    }

    internal static double PanoEaseY(double t)
    {
        if (t <= 0) return 0;
        if (t >= 1) return 1;
        double low = 0, high = 1, s = t;
        for (int i = 0; i < 20; i += 1)
        {
            s = (low + high) * 0.5;
            if (PanoBezier(s, PanoEasePoint1.X, PanoEasePoint2.X) < t) low = s;
            else high = s;
        }
        return PanoBezier(s, PanoEasePoint1.Y, PanoEasePoint2.Y);
    }

    private static double PanoBezier(double s, double control1, double control2)
    {
        double inverse = 1 - s;
        return 3 * inverse * inverse * s * control1
             + 3 * inverse * s * s * control2
             + s * s * s;
    }

    internal CompositionEasingFunction PanoEnsureEase()
        => PanoEaseCache ??= ElementCompositionPreview.GetElementVisual(PanoCanvas).Compositor
            .CreateCubicBezierEasingFunction(PanoEasePoint1, PanoEasePoint2);
    private CompositionEasingFunction? PanoEaseCache;

}
