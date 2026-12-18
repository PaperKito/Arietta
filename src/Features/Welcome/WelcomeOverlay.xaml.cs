using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using Microsoft.UI.Dispatching;
using System.Diagnostics;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;
using Arietta.Core;
using Arietta.Localization;
using System;
using System.Collections.Generic;
using System.Linq;
using Windows.Foundation;

namespace Arietta.Features.Welcome;

[ObservableObject]
public sealed partial class WelcomeOverlay : UserControl
{

    public WelcomeOverlay()
    {
        InitializeComponent();
        DataFolderText = AppConfig.LocalFolder;
        RunChecks();

        this.RegisterPropertyChangedCallback(VisibilityProperty, OnVisibilityChanged);
        Loaded += (_, _) => BuildFragments();
        FragmentLayer.SizeChanged += (_, _) => BuildFragments();
    }

    private void BuildFragments()
    {
        double w = FragmentLayer.ActualWidth;
        double h = FragmentLayer.ActualHeight;
        if (w <= 0 || h <= 0) return;

        _slideWidth = w;

        SetFragment(FragL1Shape, FragL1Edge, left: true, rPct: 22.5, iPct: 7.5, w, h);
        SetFragment(FragL2Shape, FragL2Edge, left: true, rPct: 7.5, iPct: 15.0, w, h);
        SetFragment(FragL3Shape, FragL3Edge, left: true, rPct: 17.5, iPct: 5.0, w, h);
        SetFragment(FragR1Shape, FragR1Edge, left: false, rPct: 7.5, iPct: 25.0, w, h);
        SetFragment(FragR2Shape, FragR2Edge, left: false, rPct: 15.0, iPct: 7.5, w, h);
        SetFragment(FragR3Shape, FragR3Edge, left: false, rPct: 5.0, iPct: 20.0, w, h);

        SetFragment(Frag2L1Shape, Frag2L1Edge, left: true, rPct: 22.5, iPct: 7.5, w, h);
        SetFragment(Frag2L2Shape, Frag2L2Edge, left: true, rPct: 7.5, iPct: 15.0, w, h);
        SetFragment(Frag2L3Shape, Frag2L3Edge, left: true, rPct: 17.5, iPct: 5.0, w, h);
        SetFragment(Frag2R1Shape, Frag2R1Edge, left: false, rPct: 7.5, iPct: 25.0, w, h);
        SetFragment(Frag2R2Shape, Frag2R2Edge, left: false, rPct: 15.0, iPct: 7.5, w, h);
        SetFragment(Frag2R3Shape, Frag2R3Edge, left: false, rPct: 5.0, iPct: 20.0, w, h);
    }

    private static void SetFragment(Path shape, Path edge, bool left, double rPct, double iPct, double w, double h)
    {
        double r = rPct / 100.0 * w;
        double i = iPct / 100.0 * w;

        var polygon = new PathFigure
        {
            StartPoint = left ? new Point(0, 0) : new Point(w, 0),
            IsClosed = true
        };
        polygon.Segments.Add(new LineSegment { Point = left ? new Point(r, 0) : new Point(w - r, 0) });
        polygon.Segments.Add(new LineSegment { Point = left ? new Point(i, h) : new Point(w - i, h) });
        polygon.Segments.Add(new LineSegment { Point = left ? new Point(0, h) : new Point(w, h) });

        var geometry = new PathGeometry { FillRule = FillRule.Nonzero };
        geometry.Figures.Add(polygon);

        var fullBounds = new PathFigure { StartPoint = new Point(0, 0), IsClosed = true };
        fullBounds.Segments.Add(new LineSegment { Point = new Point(w, h) });
        geometry.Figures.Add(fullBounds);
        shape.Data = geometry;

        var line = new PathFigure
        {
            StartPoint = left ? new Point(r, 0) : new Point(w - r, 0),
            IsClosed = false
        };
        line.Segments.Add(new LineSegment { Point = left ? new Point(i, h) : new Point(w - i, h) });
        var edgeGeometry = new PathGeometry();
        edgeGeometry.Figures.Add(line);
        edge.Data = edgeGeometry;
    }

    public static bool IsShowing { get; private set; }

    public static event EventHandler? Dismissed;

    public event EventHandler<double>? FlipToLauncher;


    private static void OnVisibilityChanged(DependencyObject sender, DependencyProperty dp)
    {
        if (sender is not WelcomeOverlay overlay)
        {
            return;
        }
        if (overlay.Visibility == Visibility.Visible)
        {
            IsShowing = true;
        }
        else if (IsShowing)
        {
            IsShowing = false;
            Dismissed?.Invoke(overlay, EventArgs.Empty);
        }
    }


    public string DataFolderText { get; }

    public string WebView2Text { get; private set => SetProperty(ref field, value); } = "--";

    public Brush WebView2Brush { get; private set => SetProperty(ref field, value); } = NeutralBrush;

    public Brush TransparencyBrush { get; private set => SetProperty(ref field, value); } = NeutralBrush;

    public Brush AnimationBrush { get; private set => SetProperty(ref field, value); } = NeutralBrush;

    private bool _entranceStarted;
    private Storyboard? _zoomSb;

    private double _slideWidth = 1920;
    private double _pointerStartX;
    private double _dragProgress;
    private uint _dragPointerId;
    private bool _dragging;
    private bool _suppressTap;

    private (TranslateTransform Tr, ScaleTransform Sc, double Pct, double Scale)[] Slide0Fragments =>
    [
        (FragL1Translate, FragL1Scale, 0.30, 1.15), (FragL2Translate, FragL2Scale, 0.20, 1.20), (FragL3Translate, FragL3Scale, 0.10, 1.25),
        (FragR1Translate, FragR1Scale, 0.30, 1.15), (FragR2Translate, FragR2Scale, 0.20, 1.20), (FragR3Translate, FragR3Scale, 0.10, 1.25)
    ];

    private (TranslateTransform Tr, ScaleTransform Sc, double Pct, double Scale)[] Slide1Fragments =>
    [
        (Frag2L1Translate, Frag2L1Scale, 0.30, 1.15), (Frag2L2Translate, Frag2L2Scale, 0.20, 1.20), (Frag2L3Translate, Frag2L3Scale, 0.10, 1.25),
        (Frag2R1Translate, Frag2R1Scale, 0.30, 1.15), (Frag2R2Translate, Frag2R2Scale, 0.20, 1.20), (Frag2R3Translate, Frag2R3Scale, 0.10, 1.25)
    ];

    public void PlayEntrance()
    {

        if (_entranceStarted) return;
        _entranceStarted = true;
        if (!IsLoaded)
        {
            Loaded += (_, _) => RunEntrance();
            return;
        }
        RunEntrance();
    }

    private void RunEntrance()
    {

        if (!AnimationsEnabled)
        {

            Box0Scale.ScaleX = Box0Scale.ScaleY = 1.1;
            Box0Translate.X = 0;
            FragmentsScale.ScaleX = FragmentsScale.ScaleY = 0.95;
            FragmentsTranslate.X = 0;
            BgScale.ScaleX = 1; BgScale.ScaleY = 1;
            foreach (var pair in Slide0Fragments)
            {
                pair.Tr.X = 0;
                pair.Sc.ScaleX = pair.Sc.ScaleY = pair.Scale;
            }
            TitleScale.ScaleX = 1.4; TitleScale.ScaleY = 1.4;
            TitleContentOffset.X = 0.05 * _slideWidth; TitleRise.Y = 0;
            WelcomeTitle.Opacity = 1;
            return;
        }
        const int dur = 4000;

        Box0Scale.ScaleX = Box0Scale.ScaleY = 1.1;
        Box0Translate.X = 0;
        FragmentsScale.ScaleX = FragmentsScale.ScaleY = 0.95;
        FragmentsTranslate.X = 0;
        WelcomeTitle.Opacity = 0;
        TitleScale.ScaleX = 1; TitleScale.ScaleY = 1;
        TitleContentOffset.X = -0.05 * _slideWidth;
        TitleRise.Y = RiseHeight;

        var sb = new Storyboard();

        AddDouble(sb, FragL1Scale, "ScaleX", 1.15, dur);
        AddDouble(sb, FragL1Scale, "ScaleY", 1.15, dur);
        AddDouble(sb, FragL2Scale, "ScaleX", 1.2, dur);
        AddDouble(sb, FragL2Scale, "ScaleY", 1.2, dur);
        AddDouble(sb, FragL3Scale, "ScaleX", 1.25, dur);
        AddDouble(sb, FragL3Scale, "ScaleY", 1.25, dur);
        AddDouble(sb, FragR1Scale, "ScaleX", 1.15, dur);
        AddDouble(sb, FragR1Scale, "ScaleY", 1.15, dur);
        AddDouble(sb, FragR2Scale, "ScaleX", 1.2, dur);
        AddDouble(sb, FragR2Scale, "ScaleY", 1.2, dur);
        AddDouble(sb, FragR3Scale, "ScaleX", 1.25, dur);
        AddDouble(sb, FragR3Scale, "ScaleY", 1.25, dur);

        AddDouble(sb, TitleScale, "ScaleX", 1.4, dur);
        AddDouble(sb, TitleScale, "ScaleY", 1.4, dur);
        AddDouble(sb, TitleContentOffset, "X", 0.05 * _slideWidth, dur);

        AddDouble(sb, TitleRise, "Y", 0, 1000);
        AddDouble(sb, WelcomeTitle, "Opacity", 1, 1000);

        AddDouble(sb, BgScale, "ScaleX", 1.1, dur);
        AddDouble(sb, BgScale, "ScaleY", 1.1, dur);
        sb.Begin();
        _zoomSb = sb;
    }


    private static readonly Duration FadeDuration = new(TimeSpan.FromMilliseconds(500));
    private const double RiseHeight = 14;

    private static bool AnimationsEnabled
    {
        get
        {
            try { return new Windows.UI.ViewManagement.UISettings().AnimationsEnabled; }
            catch { return true; }
        }
    }

    private readonly List<Storyboard> _activeRises = new();

    private void Rise(FrameworkElement fe, double delay, TimeSpan Duration, double fromY = RiseHeight)
    {
        var translateY = new TranslateTransform { Y = fromY };
        fe.RenderTransform = translateY;
        fe.Opacity = 0;
        var sb = new Storyboard();
        var fade = new DoubleAnimation { From = 0, To = 1, Duration = Duration, BeginTime = TimeSpan.FromSeconds(delay) };
        var rise = new DoubleAnimation { From = fromY, To = 0, Duration = Duration, BeginTime = TimeSpan.FromSeconds(delay) };
        sb.Children.Add(fade); sb.Children.Add(rise);
        Storyboard.SetTarget(fade, fe); Storyboard.SetTargetProperty(fade, "Opacity");
        Storyboard.SetTarget(rise, translateY); Storyboard.SetTargetProperty(rise, "Y");

        _activeRises.Add(sb);
        sb.Begin();
    }

    private void StopAllRises()
    {
        foreach (var sb in _activeRises.ToList()) sb.Stop();
        _activeRises.Clear();
    }

    private int _pageIndex;
    private bool _flipping;

    private void Root_Tapped(object sender, TappedRoutedEventArgs e)
    {
        if (_suppressTap)
        {
            _suppressTap = false;
            return;
        }
        if (e.OriginalSource is DependencyObject linkSrc
            && FindParent<Hyperlink>(linkSrc) is not null)
        {
            return;
        }
        Advance();
    }

    private void Root_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.MouseWheelDelta < 0) Advance();
        else Back();
    }

    private void Back()
    {
        if (_flipping) return;
        if (_pageIndex == 1) FlipTo(0);
    }

    private void Root_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_flipping || _dragging) return;
        if (e.OriginalSource is DependencyObject src
            && FindParent<Hyperlink>(src) is not null)
            return;

        _dragging = true;
        _dragPointerId = e.Pointer.PointerId;
        _pointerStartX = e.GetCurrentPoint(this).Position.X;
        _dragProgress = _pageIndex;
        Root.CapturePointer(e.Pointer);

        PageOne.Visibility = Visibility.Visible;
        PageTwo.Visibility = Visibility.Visible;
        if (_pageIndex == 0)
        {
            HidePageTwoLines();
            ResetSlide0ForTransition();
        }
        else
        {
            Slide0.Visibility = Visibility.Visible;
        }
    }

    private void Root_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging || e.Pointer.PointerId != _dragPointerId) return;

        double dx = e.GetCurrentPoint(this).Position.X - _pointerStartX;
        double raw = _pageIndex == 0 ? -dx / _slideWidth : 1 - dx / _slideWidth;
        _dragProgress = Math.Clamp(raw, 0, 1);

        ApplySlide0Progress(_pageIndex == 0 ? _dragProgress : 1 - _dragProgress);
    }

    private void Root_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging || e.Pointer.PointerId != _dragPointerId) return;
        _dragging = false;
        try { Root.ReleasePointerCapture(e.Pointer); } catch { }

        double dx = e.GetCurrentPoint(this).Position.X - _pointerStartX;
        if (Math.Abs(dx) <= 5)
        {

            return;
        }
        _suppressTap = true;

        int target = _pageIndex;
        if (_pageIndex == 0 && _dragProgress >= 0.25) target = 1;
        else if (_pageIndex == 1 && _dragProgress <= 0.75) target = 0;

        if (target == _pageIndex)
        {

            _flipping = true;
            double backQ = _pageIndex == 0 ? 0 : 1;
            var sb = AnimateSlide0Q(backQ, 280);
            sb.Completed += (_, _) => _flipping = false;
            sb.Begin();
        }
        else
        {
            FlipTo(target, fromDrag: true);
        }
    }

    private void Root_PointerCanceled(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging || e.Pointer.PointerId != _dragPointerId) return;
        _dragging = false;
        _flipping = true;
        double backQ = _pageIndex == 0 ? 0 : 1;
        var sb = AnimateSlide0Q(backQ, 280);
        sb.Completed += (_, _) => _flipping = false;
        sb.Begin();
    }

    private static T? FindParent<T>(DependencyObject child) where T : DependencyObject
    {
        DependencyObject? cur = child;
        while (cur is not null)
        {
            if (cur is T match) return match;
            cur = VisualTreeHelper.GetParent(cur);
        }
        return null;
    }

    private void Advance()
    {
        if (_flipping) return;
        if (_pageIndex == 0) FlipTo(1);
        else Start();
    }

    private void ApplySlide0Progress(double q)
    {
        double w = _slideWidth;
        double p = 1 - q;
        Slide0X.X = -1.09 * w * q;

        Box0Scale.ScaleX = Box0Scale.ScaleY = 1.1;
        Box0Translate.X = 0;
        FragmentsScale.ScaleX = FragmentsScale.ScaleY = 0.95;
        FragmentsTranslate.X = 0.05 * w * q;

        Box1Scale.ScaleX = Box1Scale.ScaleY = 1.1 - 0.1 * p;
        Box1Translate.X = 0.20 * w * p;
        Fragments2Scale.ScaleX = Fragments2Scale.ScaleY = 0.95 + 0.05 * p;
        foreach (var pair in Slide1Fragments)
        {
            pair.Tr.X = pair.Pct * w * p;
        }
    }

    private Storyboard AnimateSlide0Q(double toQ, int ms)
    {
        double w = _slideWidth;
        double p = 1 - toQ;
        var sb = new Storyboard();
        AddDouble(sb, Slide0X, "X", -1.09 * w * toQ, ms, cssEase: true);
        AddDouble(sb, FragmentsTranslate, "X", 0.05 * w * toQ, ms, cssEase: true);

        AddDouble(sb, Box1Scale, "ScaleX", 1.1 - 0.1 * p, ms, cssEase: true);
        AddDouble(sb, Box1Scale, "ScaleY", 1.1 - 0.1 * p, ms, cssEase: true);
        AddDouble(sb, Box1Translate, "X", 0.20 * w * p, ms, cssEase: true);
        AddDouble(sb, Fragments2Scale, "ScaleX", 0.95 + 0.05 * p, ms, cssEase: true);
        AddDouble(sb, Fragments2Scale, "ScaleY", 0.95 + 0.05 * p, ms, cssEase: true);
        foreach (var pair in Slide1Fragments)
        {
            AddDouble(sb, pair.Tr, "X", pair.Pct * w * p, ms, cssEase: true);
        }

        sb.Completed += (_, _) =>
        {
            sb.Stop();
            ApplySlide0Progress(toQ);
        };
        return sb;
    }

    private void ResetSlide0ForTransition()
    {
        Box0Scale.ScaleX = Box0Scale.ScaleY = 1.1;
        Box0Translate.X = 0;
        FragmentsScale.ScaleX = FragmentsScale.ScaleY = 0.95;
        FragmentsTranslate.X = 0;
        foreach (var pair in Slide0Fragments)
        {
            pair.Tr.X = 0;
        }

        Box1Scale.ScaleX = Box1Scale.ScaleY = 1.0;
        Box1Translate.X = 0.20 * _slideWidth;
        Fragments2Scale.ScaleX = Fragments2Scale.ScaleY = 1.0;
        Fragments2Translate.X = 0;
        foreach (var pair in Slide1Fragments)
        {
            pair.Tr.X = pair.Pct * _slideWidth;
            pair.Sc.ScaleX = pair.Sc.ScaleY = 1;
        }
        Bg2Scale.ScaleX = Bg2Scale.ScaleY = 1;
        InfoContentOffset.X = -0.05 * _slideWidth;
        InfoScale.ScaleX = InfoScale.ScaleY = 1;
    }

    private Storyboard HStoryboardForSlide0()
    {

        BgScale.ScaleX = BgScale.ScaleY = 1;
        foreach (var pair in Slide0Fragments)
        {
            pair.Sc.ScaleX = pair.Sc.ScaleY = 1;
            pair.Tr.X = 0;
        }
        TitleContentOffset.X = -0.05 * _slideWidth;
        TitleScale.ScaleX = TitleScale.ScaleY = 1;

        var zoom = new Storyboard();
        foreach (var pair in Slide0Fragments)
        {
            AddDouble(zoom, pair.Sc, "ScaleX", pair.Scale, 4000);
            AddDouble(zoom, pair.Sc, "ScaleY", pair.Scale, 4000);
        }
        AddDouble(zoom, TitleContentOffset, "X", 0.05 * _slideWidth, 4000);
        AddDouble(zoom, TitleScale, "ScaleX", 1.4, 4000);
        AddDouble(zoom, TitleScale, "ScaleY", 1.4, 4000);
        AddDouble(zoom, BgScale, "ScaleX", 1.1, 4000);
        AddDouble(zoom, BgScale, "ScaleY", 1.1, 4000);
        return zoom;
    }

    private void HidePageTwoLines()
    {

        StopAllRises();
        foreach (object? child in PageTwo.Children)
        {
            if (child is FrameworkElement fe)
            {
                fe.Opacity = 0;
                fe.RenderTransform = new TranslateTransform { Y = 18 };
            }
        }
    }

    private void RunSlideForward(bool fromDrag, Action done)
    {

        if (!fromDrag)
        {
            Box1Scale.ScaleX = Box1Scale.ScaleY = 1.0;
            Box1Translate.X = 0.20 * _slideWidth;
            Fragments2Scale.ScaleX = Fragments2Scale.ScaleY = 1.0;
            Fragments2Translate.X = 0;
            foreach (var pair in Slide1Fragments)
            {
                pair.Sc.ScaleX = pair.Sc.ScaleY = 1;
                pair.Tr.X = pair.Pct * _slideWidth;
            }
            Bg2Scale.ScaleX = Bg2Scale.ScaleY = 1;

            InfoContentOffset.X = 0.05 * _slideWidth;
            InfoScale.ScaleX = InfoScale.ScaleY = 1.2;
        }

        var sb = AnimateSlide0Q(1, 1000);

        var zoom = new Storyboard();
        foreach (var pair in Slide1Fragments)
        {
            AddDouble(zoom, pair.Sc, "ScaleX", pair.Scale, 4000);
            AddDouble(zoom, pair.Sc, "ScaleY", pair.Scale, 4000);
        }
        AddDouble(zoom, Bg2Scale, "ScaleX", 1.1, 4000);
        AddDouble(zoom, Bg2Scale, "ScaleY", 1.1, 4000);

        if (fromDrag)
        {

            sb.Completed += (_, _) =>
            {
                zoom.Begin();
                _zoomSb = zoom;
                done();
            };
        }
        else
        {

            zoom.Begin();
            _zoomSb = zoom;
            sb.Completed += (_, _) => done();
        }
        sb.Begin();
    }

    private void RunSlideBackward(Action done)
    {

        _zoomSb?.Stop();
        Bg2Scale.ScaleX = Bg2Scale.ScaleY = 1;
        InfoContentOffset.X = 0.05 * _slideWidth;
        InfoScale.ScaleX = InfoScale.ScaleY = 1.2;
        foreach (var pair in Slide1Fragments)
        {
            pair.Sc.ScaleX = pair.Sc.ScaleY = 1;
        }

        var zoom = HStoryboardForSlide0();
        zoom.Begin();
        _zoomSb = zoom;

        var sb = AnimateSlide0Q(0, 1000);
        sb.Completed += (_, _) => done();
        sb.Begin();
    }

    private void FinishFlip(int page, bool forward)
    {
        _pageIndex = page;
        _flipping = false;

        if (!forward)
        {

            StopAllRises();
            PageTwo.Visibility = Visibility.Collapsed;
            HidePageTwoLines();

            WelcomeTitle.Opacity = 1;
            TitleRise.Y = 0;
            return;
        }

        Slide0.Visibility = Visibility.Collapsed;

        BgScale.ScaleX = BgScale.ScaleY = 1;
        foreach (var pair in Slide0Fragments)
        {
            pair.Sc.ScaleX = pair.Sc.ScaleY = 1;
            pair.Tr.X = 0;
        }

        int i = 0;
        double[] stagger = [0.10, 0.28, 0.46, 0.64, 0.82, 1.00, 1.18, 1.36, 1.54];
        foreach (object? child in PageTwo.Children)
        {
            if (child is FrameworkElement fe)
            {
                double d = i < stagger.Length ? stagger[i] : 1.54 + (i - 8) * 0.18;
                Rise(fe, d, TimeSpan.FromMilliseconds(750), fromY: 18);
                i++;
            }
        }
    }

    private void FlipTo(int page, bool fromDrag = false)
    {
        if (_flipping || page == _pageIndex) return;
        _flipping = true;
        _zoomSb?.Stop();

        if (!AnimationsEnabled)
        {
            ShowPageInstant(page);
            return;
        }

        if (page == 1)
        {
            PageTwo.Visibility = Visibility.Visible;
            HidePageTwoLines();
            RunSlideForward(fromDrag, () => FinishFlip(1, true));
        }
        else
        {
            Slide0.Visibility = Visibility.Visible;
            RunSlideBackward(() => FinishFlip(0, false));
        }
    }

    private void ShowPageInstant(int page)
    {
        if (page == 1)
        {

            Slide0.Visibility = Visibility.Collapsed;
            Slide0X.X = -1.09 * _slideWidth;
            Box0Scale.ScaleX = Box0Scale.ScaleY = 1.1;
            Box0Translate.X = 0;
            BgScale.ScaleX = BgScale.ScaleY = 1;
            FragmentsScale.ScaleX = FragmentsScale.ScaleY = 0.95;
            FragmentsTranslate.X = 0.05 * _slideWidth;
            foreach (var pair in Slide0Fragments)
            {
                pair.Tr.X = 0;
                pair.Sc.ScaleX = pair.Sc.ScaleY = 1;
            }
            TitleContentOffset.X = -0.05 * _slideWidth;
            TitleScale.ScaleX = TitleScale.ScaleY = 1;
            WelcomeTitle.Opacity = 0;
            PageTwo.Visibility = Visibility.Visible;
            PageTwo.Opacity = 1;
            Box1Scale.ScaleX = Box1Scale.ScaleY = 1.1;
            Box1Translate.X = 0;
            Bg2Scale.ScaleX = Bg2Scale.ScaleY = 1;
            Fragments2Scale.ScaleX = Fragments2Scale.ScaleY = 0.95;
            Fragments2Translate.X = 0;
            foreach (var pair in Slide1Fragments)
            {
                pair.Tr.X = 0;
                pair.Sc.ScaleX = pair.Sc.ScaleY = pair.Scale;
            }
            InfoContentOffset.X = 0.05 * _slideWidth;
            InfoScale.ScaleX = InfoScale.ScaleY = 1.2;
        }
        else
        {

            Slide0.Visibility = Visibility.Visible;
            Slide0X.X = 0;
            Box0Scale.ScaleX = Box0Scale.ScaleY = 1.1;
            Box0Translate.X = 0;
            BgScale.ScaleX = BgScale.ScaleY = 1;
            FragmentsScale.ScaleX = FragmentsScale.ScaleY = 0.95;
            FragmentsTranslate.X = 0;
            foreach (var pair in Slide0Fragments)
            {
                pair.Tr.X = 0;
                pair.Sc.ScaleX = pair.Sc.ScaleY = pair.Scale;
            }
            TitleContentOffset.X = 0.05 * _slideWidth;
            TitleScale.ScaleX = TitleScale.ScaleY = 1.4;
            WelcomeTitle.Opacity = 1;
            PageTwo.Visibility = Visibility.Collapsed;
            Box1Scale.ScaleX = Box1Scale.ScaleY = 1.0;
            Box1Translate.X = 0.20 * _slideWidth;
            Bg2Scale.ScaleX = Bg2Scale.ScaleY = 1;
            Fragments2Scale.ScaleX = Fragments2Scale.ScaleY = 1.0;
            Fragments2Translate.X = 0;
            foreach (var pair in Slide1Fragments)
            {
                pair.Tr.X = pair.Pct * _slideWidth;
                pair.Sc.ScaleX = pair.Sc.ScaleY = 1;
            }
            InfoContentOffset.X = -0.05 * _slideWidth;
            InfoScale.ScaleX = InfoScale.ScaleY = 1;
        }
        TitleRise.Y = 0;
        _flipping = false;
    }

    private static void AddDouble(Storyboard sb, DependencyObject target, string property, double to, int ms, int delayMs = 0, bool cssEase = false)
    {
        var anim = new DoubleAnimation { To = to, Duration = new Duration(TimeSpan.FromMilliseconds(ms)), BeginTime = TimeSpan.FromMilliseconds(delayMs) };
        if (cssEase)
        {

            anim.EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut };
        }
        sb.Children.Add(anim);
        Storyboard.SetTarget(anim, target);
        Storyboard.SetTargetProperty(anim, property);
    }

    public void RestoreWelcomeFocus() => Root.Focus(FocusState.Programmatic);

    private async void LaunchSettings(string uri, Microsoft.UI.Xaml.Documents.Hyperlink sender)
    {
        Root.Focus(FocusState.Programmatic);
        await Windows.System.Launcher.LaunchUriAsync(new Uri(uri));
    }

    private void OpenTransparencySettings(Microsoft.UI.Xaml.Documents.Hyperlink sender, Microsoft.UI.Xaml.Documents.HyperlinkClickEventArgs args) =>
        LaunchSettings("ms-settings:colors", sender);

    private void OpenAnimationSettings(Microsoft.UI.Xaml.Documents.Hyperlink sender, Microsoft.UI.Xaml.Documents.HyperlinkClickEventArgs args) =>
        LaunchSettings("ms-settings:easeofaccess-visualeffects", sender);


    [RelayCommand]
    private void Start()
    {

        AppConfig.SetConfig("WelcomeShown", "1");

        if (AnimationsEnabled)
        {

            double totalScale = Box1Scale.ScaleX * Bg2Scale.ScaleX;
            FlipToLauncher?.Invoke(this, totalScale);
            _zoomSb?.Stop();
            StopAllRises();
            Visibility = Visibility.Collapsed;
            return;
        }

        var fade = new DoubleAnimation { From = 1, To = 0, Duration = new Duration(TimeSpan.FromMilliseconds(300)) };
        Storyboard.SetTarget(fade, this);
        Storyboard.SetTargetProperty(fade, "Opacity");
        var sb = new Storyboard { Children = { fade } };
        sb.Completed += (_, _) => Visibility = Visibility.Collapsed;
        sb.Begin();
    }


    private void RunChecks()
    {

        try
        {
            WebView2Text = CoreWebView2Environment.GetAvailableBrowserVersionString();
            WebView2Brush = SuccessBrush;
        }
        catch (Exception)
        {
            WebView2Text = Lang.Instance.Welcome_NotInstalled;
            WebView2Brush = ErrorBrush;
        }

        try
        {
            int transparency = (int?)Registry.GetValue(
                @"HKEY_CURRENT_USER\SOFTWARE\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "EnableTransparency", 1) ?? 1;
            TransparencyBrush = transparency != 0 ? LinkBlueBrush : ErrorBrush;
        }
        catch (Exception)
        {

        }

        try
        {
            AnimationBrush = new Windows.UI.ViewManagement.UISettings().AnimationsEnabled ? LinkBlueBrush : ErrorBrush;
        }
        catch (Exception)
        {

        }
    }


    private static Brush NeutralBrush => (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];

    private static Brush LinkBlueBrush { get; } = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0x7A, 0xA2, 0xF7));

    private static Brush SuccessBrush => (Brush)Application.Current.Resources["SystemFillColorSuccessBrush"];

    private static Brush ErrorBrush => (Brush)Application.Current.Resources["SystemFillColorCriticalBrush"];

}
