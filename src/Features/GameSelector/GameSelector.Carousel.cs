using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace Arietta.Features.GameSelector;

public sealed partial class GameSelector
{

    private const double CarEntryDurationMs = 900;
    private const double CarEntryStaggerMs = 100;

    private const double CarCardWidth = 256;
    private const double CarCardHeight = 144;

    private const double CarFocusBorderSeconds = 1.0;
    private const double CarFocusCornerRadius = 8;

    private const float CarFocusScale = 1.04f;
    private const double CarFocusScaleSeconds = 0.22;

    private bool _carouselMode = true;

    private int _carIndex = -1;

    private bool _isGameBizDisplayPressed;

    private FlyoutBase? _carActiveFlyout;

    private double _cardsScale = 1.0;

    private Grid? _carFocusCard;
    private Canvas? _carFocusOverlay;
    private readonly List<FrameworkElement> _carFocusEdges = [];
    private readonly List<Storyboard> _carFocusStoryboards = [];

    private void CarouselReload()
    {
        _carIndex = -1;
        _isGameBizDisplayPressed = false;
        CarHideServerFlyout();
        CarStopFocusBorder();
        CarSelect(CarDisplayIndexOfCurrent());
        CarPlayEntry();
        CarPlayInfoEntry();
    }

    private int CarDisplayIndexOfCurrent()
    {
        if (GameBizDisplays is not { Count: > 0 } displays)
        {
            return 0;
        }
        string? key = CurrentGameEntry?.Key;
        if (key is not null)
        {
            for (int i = 0; i < displays.Count; i += 1)
            {
                if (displays[i].Servers.Any(s => string.Equals(s.Key, key, StringComparison.Ordinal)))
                {
                    return i;
                }
            }
        }
        return 0;
    }

    private Grid? CarContainer(int index)
    {

        return CarFindCardRoot(CarList.ContainerFromIndex(index));
    }

    private static Grid? CarFindCardRoot(DependencyObject? node)
    {
        if (node is null)
        {
            return null;
        }
        if (node is Grid grid && grid.Name == "Grid_GameBizDisplay")
        {
            return grid;
        }
        int count = VisualTreeHelper.GetChildrenCount(node);
        for (int i = 0; i < count; i += 1)
        {
            if (CarFindCardRoot(VisualTreeHelper.GetChild(node, i)) is Grid found)
            {
                return found;
            }
        }
        return null;
    }

    private void CarSelect(int index)
    {
        if (GameBizDisplays is not { Count: > 0 } displays)
        {
            return;
        }
        index = Math.Clamp(index, 0, displays.Count - 1);
        _carIndex = index;
        GameBizDisplay display = displays[index];

        CarHeroImage.Source = _carHeroPreloadedIndex == index && _carHeroDecodedSource is not null
            ? _carHeroDecodedSource
            : ResolveSwitcherHeroArt(index, display.EffectivePanoramaArt);

        SetTopLeftLogo(display.ShowTopLeftLogo ? display.Logo : null);
        ShowCarLogo = display.ShowTopLeftLogo;
        CarIntroText.Text = display.Intro;
        CarBuildTitle(display);
        CarPlayFocusBorder(index);
        CarPlayFocusScale(index, displays.Count);

        CarEnsureVisible(index);
    }

    private void CarBuildTitle(GameBizDisplay display)
    {
        CarTitlePanel.Children.Clear();
        if (display.Icon is not null)
        {
            CarTitlePanel.Children.Add(new Image
            {
                Source = display.Icon,
                Width = 46,
                Height = 46,
                Stretch = Stretch.UniformToFill,
                VerticalAlignment = VerticalAlignment.Center,
            });
        }
        CarTitlePanel.Children.Add(new TextBlock
        {
            Text = display.GameName,
            FontSize = 32,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
            VerticalAlignment = VerticalAlignment.Center,
            IsTextScaleFactorEnabled = false,
        });
    }

    private int _carEnsureRetries;

    private void CarEnsureVisible(int index)
    {
        if (CarContainer(index) is not FrameworkElement card)
        {

            if (_carEnsureRetries < 3)
            {
                _carEnsureRetries += 1;
                CarScheduleAfterLayout(() => CarEnsureVisible(index));
            }
            return;
        }
        _carEnsureRetries = 0;
        try
        {
            GeneralTransform transform = card.TransformToVisual(CarScroll);
            Rect bounds = transform.TransformBounds(
                new Rect(0, 0, card.ActualWidth, card.ActualHeight));
            double offset = CarScroll.HorizontalOffset;
            double viewWidth = CarScroll.ViewportWidth;

            const double focusPad = 18;

            if (bounds.X < focusPad)
            {
                CarScroll.ChangeView(offset + bounds.X - focusPad, null, null);
            }
            else if (bounds.X + bounds.Width > viewWidth - focusPad)
            {
                CarScroll.ChangeView(offset + (bounds.X + bounds.Width - viewWidth + focusPad), null, null);
            }
        }
        catch { }
    }

    private void CarPlayFocusBorder(int index)
    {
        try
        {
            CarStopFocusBorder();
            CarList.UpdateLayout();
            if (CarContainer(index) is not Grid card)
            {
                CarScheduleAfterLayout(() => CarPlayFocusBorder(index));
                return;
            }
            _carFocusCard = card;
            Brush accent = Application.Current.Resources.ContainsKey("AccentFillColorDefaultBrush")
                && Application.Current.Resources["AccentFillColorDefaultBrush"] is Brush brush
                ? brush : new SolidColorBrush(Microsoft.UI.Colors.White);

            var overlay = new Canvas
            {
                Width = CarCardWidth,
                Height = CarCardHeight,
                IsHitTestVisible = false,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
            };
            card.Children.Add(overlay);
            _carFocusOverlay = overlay;

            var paths = new[]
            {
                CarCreateFocusPath(bottomRight: true, accent),
                CarCreateFocusPath(bottomRight: false, accent),
            };
            foreach ((Path path, double length) in paths)
            {
                path.StrokeDashArray = new DoubleCollection { length, length };
                path.StrokeDashOffset = length;
                overlay.Children.Add(path);
                _carFocusEdges.Add(path);

                var storyboard = new Storyboard();
                var grow = new DoubleAnimation
                {
                    From = length,
                    To = 0,
                    Duration = TimeSpan.FromSeconds(CarFocusBorderSeconds),
                    EnableDependentAnimation = true,
                };
                Storyboard.SetTarget(grow, path);
                Storyboard.SetTargetProperty(grow, "StrokeDashOffset");
                storyboard.Children.Add(grow);
                storyboard.Begin();
                _carFocusStoryboards.Add(storyboard);
            }
        }
        catch { }
    }

    private static (Path Path, double Length) CarCreateFocusPath(bool bottomRight, Brush stroke)
    {
        double w = CarCardWidth;
        double h = CarCardHeight;
        double r = CarFocusCornerRadius;
        double t = 1;
        double straight = w + h - 4 * r;
        double arc = Math.PI * r / 2;
        var figure = new PathFigure { IsClosed = false };
        var geometry = new PathGeometry();

        figure.StartPoint = new Point(t, h - r);
        if (bottomRight)
        {
            figure.Segments.Add(new ArcSegment
            {
                Point = new Point(r, h - t),
                Size = new Size(r, r),
                SweepDirection = SweepDirection.Counterclockwise,
                IsLargeArc = false,
            });
            figure.Segments.Add(new LineSegment { Point = new Point(w - r, h - t) });
            figure.Segments.Add(new ArcSegment
            {
                Point = new Point(w - t, h - r),
                Size = new Size(r, r),
                SweepDirection = SweepDirection.Counterclockwise,
                IsLargeArc = false,
            });
            figure.Segments.Add(new LineSegment { Point = new Point(w - t, r) });
            figure.Segments.Add(new ArcSegment
            {
                Point = new Point(w - r, t),
                Size = new Size(r, r),
                SweepDirection = SweepDirection.Counterclockwise,
                IsLargeArc = false,
            });
        }
        else
        {
            figure.Segments.Add(new LineSegment { Point = new Point(t, r) });
            figure.Segments.Add(new ArcSegment
            {
                Point = new Point(r, t),
                Size = new Size(r, r),
                SweepDirection = SweepDirection.Clockwise,
                IsLargeArc = false,
            });
            figure.Segments.Add(new LineSegment { Point = new Point(w - r, t) });
        }
        geometry.Figures.Add(figure);
        var path = new Path
        {
            Data = geometry,
            Stroke = stroke,
            StrokeThickness = 2,
            StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Stretch = Stretch.None,
            IsHitTestVisible = false,
        };
        return (path, straight + arc * (bottomRight ? 3 : 1));
    }

    private void CarStopFocusBorder()
    {
        foreach (Storyboard storyboard in _carFocusStoryboards)
        {
            try { storyboard.Stop(); } catch { }
        }
        foreach (FrameworkElement edge in _carFocusEdges)
        {
            if (edge.Parent is Panel panel)
            {
                panel.Children.Remove(edge);
            }
        }
        _carFocusEdges.Clear();
        _carFocusStoryboards.Clear();
        if (_carFocusOverlay?.Parent is Panel overlayPanel)
        {
            overlayPanel.Children.Remove(_carFocusOverlay);
        }
        _carFocusOverlay = null;
        _carFocusCard = null;
    }

    private void CarPlayFocusScale(int focusIndex, int count)
    {
        try
        {
            if (count <= 0) return;

            if (CarContainer(0) is null)
            {
                CarScheduleAfterLayout(() => CarPlayFocusScale(focusIndex, count));
                return;
            }

            for (int i = 0; i < count; i += 1)
            {
                if (CarContainer(i) is not FrameworkElement card) continue;

                if (card.RenderTransform is not CompositeTransform transform)
                {
                    transform = new CompositeTransform
                    {

                        CenterX = CarCardWidth / 2.0,
                        CenterY = CarCardHeight / 2.0,
                    };
                    card.RenderTransform = transform;
                }

                double from = transform.ScaleX;
                double to = i == focusIndex ? CarFocusScale : 1.0;
                var storyboard = new Storyboard();
                foreach (string property in new[] { "ScaleX", "ScaleY" })
                {
                    var anim = new DoubleAnimation
                    {
                        From = from,
                        To = to,
                        Duration = TimeSpan.FromSeconds(CarFocusScaleSeconds),
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                    };
                    Storyboard.SetTarget(anim, transform);
                    Storyboard.SetTargetProperty(anim, property);
                    storyboard.Children.Add(anim);
                }
                storyboard.Begin();
            }
        }
        catch { }
    }

    private void CarScheduleAfterLayout(Action action)
    {
        if (GameBizDisplays is not { Count: > 0 }) return;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
            new Microsoft.UI.Dispatching.DispatcherQueueHandler(() => action()));
    }

    private void CarPlayEntry()
    {
        try
        {
            CarList.UpdateLayout();
            if (CarContainer(0) is null)
            {
                CarScheduleAfterLayout(CarPlayEntry);
                return;
            }

            Compositor compositor = ElementCompositionPreview.GetElementVisual(CarList).Compositor;
            CompositionEasingFunction ease = compositor.CreateCubicBezierEasingFunction(
                new Vector2(0.2f, 0.7f), new Vector2(0.3f, 1f));

            int count = GameBizDisplays?.Count ?? 0;
            for (int i = 0; i < count; i += 1)
            {
                if (CarContainer(i) is not FrameworkElement card)
                {
                    continue;
                }

                ElementCompositionPreview.SetIsTranslationEnabled(card, true);
                Visual vis = ElementCompositionPreview.GetElementVisual(card);

                double delay = i * CarEntryStaggerMs;
                double total = delay + CarEntryDurationMs;
                float hold = (float)(delay / total);
                TimeSpan totalDuration = TimeSpan.FromMilliseconds(total);

                vis.Opacity = 0f;
                ScalarKeyFrameAnimation opacity = compositor.CreateScalarKeyFrameAnimation();
                opacity.InsertKeyFrame(0f, 0f);
                if (hold > 0f) opacity.InsertKeyFrame(hold, 0f);
                opacity.InsertKeyFrame(1f, 1f, ease);
                opacity.Duration = totalDuration;
                vis.StartAnimation("Opacity", opacity);

                Vector3KeyFrameAnimation move = compositor.CreateVector3KeyFrameAnimation();
                move.InsertKeyFrame(0f, new Vector3(0f, 12f, 0f));
                if (hold > 0f) move.InsertKeyFrame(hold, new Vector3(0f, 12f, 0f));
                move.InsertKeyFrame(1f, Vector3.Zero, ease);
                move.Duration = totalDuration;
                vis.StartAnimation("Translation", move);
            }
        }
        catch { }
    }

    private void CarPlayInfoEntry()
    {
        try
        {
            Compositor compositor = ElementCompositionPreview.GetElementVisual(CarInfoPanel).Compositor;
            CompositionEasingFunction ease = compositor.CreateCubicBezierEasingFunction(
                new Vector2(0.2f, 0.7f), new Vector2(0.3f, 1f));

            Vector3[] froms = [new(0f, -12f, 0f), new(-70f, 0f, 0f), new(-70f, 0f, 0f)];
            FrameworkElement[] elements = [TopLeftLogo, CarTitlePanel, CarIntroText];
            for (int i = 0; i < elements.Length; i += 1)
            {
                FrameworkElement element = elements[i];
                ElementCompositionPreview.SetIsTranslationEnabled(element, true);
                Visual vis = ElementCompositionPreview.GetElementVisual(element);
                Vector3 from = froms[i];

                double delay = i * CarEntryStaggerMs;
                double total = delay + CarEntryDurationMs;
                float hold = (float)(delay / total);
                TimeSpan totalDuration = TimeSpan.FromMilliseconds(total);

                vis.Opacity = 0f;
                ScalarKeyFrameAnimation opacity = compositor.CreateScalarKeyFrameAnimation();
                opacity.InsertKeyFrame(0f, 0f);
                if (hold > 0f) opacity.InsertKeyFrame(hold, 0f);
                opacity.InsertKeyFrame(1f, 1f, ease);
                opacity.Duration = totalDuration;
                vis.StartAnimation("Opacity", opacity);

                Vector3KeyFrameAnimation move = compositor.CreateVector3KeyFrameAnimation();
                move.InsertKeyFrame(0f, from);
                if (hold > 0f) move.InsertKeyFrame(hold, from);
                move.InsertKeyFrame(1f, Vector3.Zero, ease);
                move.Duration = totalDuration;
                vis.StartAnimation("Translation", move);
            }
        }
        catch { }
    }

    private void CarHideServerFlyout()
    {
        _carActiveFlyout?.Hide();
        _carActiveFlyout = null;
    }

    private void Grid_GameBizDisplay_Tapped(object sender, TappedRoutedEventArgs e)
    {
        if (sender is not FrameworkElement ele)
        {
            return;
        }
        e.Handled = true;

        CarStopFocusBorder();
        FlyoutBase? tappedFlyout = FlyoutBase.GetAttachedFlyout(ele);

        if (ele.DataContext is GameBizDisplay display && GameBizDisplays is { } displays)
        {
            int index = displays.IndexOf(display);
            if (index >= 0)
            {
                CarSelect(index);
            }

            if (display.Servers.Count == 0)
            {
                _isGameBizDisplayPressed = false;
                CarHideServerFlyout();
                return;
            }
        }

        _isGameBizDisplayPressed = !_isGameBizDisplayPressed;

        if (_isGameBizDisplayPressed)
        {
            _carActiveFlyout = tappedFlyout;
            tappedFlyout?.ShowAt(ele, new FlyoutShowOptions
            {
                Placement = FlyoutPlacementMode.Bottom,
                ShowMode = FlyoutShowMode.Transient,
            });
        }
        else
        {
            CarHideServerFlyout();
        }
    }

    private void Grid_GameBizDisplay_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not FrameworkElement ele)
        {
            return;
        }

        bool hasServers = ele.DataContext is GameBizDisplay { Servers.Count: > 0 };
        if (_isGameBizDisplayPressed && !hasServers)
        {
            CarHideServerFlyout();
        }

        if (ele.DataContext is GameBizDisplay display && GameBizDisplays is { } displays)
        {
            int index = displays.IndexOf(display);
            if (index >= 0)
            {
                CarSelect(index);
            }
        }

        if (_isGameBizDisplayPressed && hasServers)
        {
            FlyoutBase? flyout = FlyoutBase.GetAttachedFlyout(ele);
            _carActiveFlyout = flyout;
            flyout?.ShowAt(ele, new FlyoutShowOptions
            {
                Placement = FlyoutPlacementMode.Bottom,
                ShowMode = FlyoutShowMode.Transient,
            });
        }
    }

    private void ApplySwitcherMode()
    {
        if (!IsFullBackgroundOpen)
        {
            return;
        }

        if (_carouselMode)
        {
            _cardsOpen = false;
            _isGameBizDisplayPressed = false;
            CarHideServerFlyout();
            CarStopFocusBorder();
            PanoStage.Visibility = Visibility.Collapsed;
            CardsStage.Visibility = Visibility.Collapsed;
            CarouselStage.Visibility = Visibility.Visible;
            CarouselReload();
        }
        else
        {
            _isGameBizDisplayPressed = false;
            CarHideServerFlyout();
            CarStopFocusBorder();
            CarouselStage.Visibility = Visibility.Collapsed;
            CardsStage.Visibility = Visibility.Collapsed;
            CardsHideServerPanel(immediate: true);
            ShowCarLogo = false;
            PanoStage.Visibility = Visibility.Visible;
            PanoReload();
        }

        ApplyBottomLeftEntries();
    }

    private void StylePanoBox_Click(object sender, RoutedEventArgs e) => SetSwitcherMode(carousel: false);

    private void StyleCarouselBox_Click(object sender, RoutedEventArgs e) => SetSwitcherMode(carousel: true);

    private void SetSwitcherMode(bool carousel)
    {
        StylePanoBox.IsChecked = !carousel;
        StyleCarouselBox.IsChecked = carousel;
        CardsScalePanel.Visibility = carousel ? Visibility.Collapsed : Visibility.Visible;

        if (carousel != _carouselMode)
        {
            _carouselMode = carousel;
            ApplySwitcherMode();
        }
    }

    private void CardsScaleSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        _cardsScale = Math.Clamp(e.NewValue / 100.0, 0.5, 1.0);
        ApplyCardsScale();
    }

    private void ApplyCardsScale()
    {
        if (CardsPileScale is null || CardsPileTranslate is null)
        {
            return;
        }
        CardsPileScale.ScaleX = _cardsScale;
        CardsPileScale.ScaleY = _cardsScale;
        CardsPileTranslate.X = CardsPileHost.Margin.Left * (_cardsScale - 1);
        CardsPileTranslate.Y = CardsPileHost.Margin.Top * (_cardsScale - 1);
    }

    private void ApplyBottomLeftEntries()
    {
        bool open = IsFullBackgroundOpen && !_cardsOpen;
        InstalledArrowButton.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        UpdateInstalledArrowGlyph();
    }

    private void UpdateInstalledArrowGlyph()
    {

        InstalledArrowGlyph.Glyph = _installedOpen ? "\uE74B" : "\uE74A";
    }

}
