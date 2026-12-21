using System;
using Microsoft.UI.Composition;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;

namespace Arietta.Features.GameSelector;

public sealed partial class GameSelector
{

    private const double InstalledOpenSeconds = 0.55;
    private const double InstalledCloseSeconds = 0.45;
    private const double InstalledFadeSeconds = 0.6;
    private const float InstalledFadeOffsetY = 14f;

    private bool _installedOpen;
    private bool _installedRowsHooked;

    private void InstalledOpen()
    {
        if (_installedOpen) return;
        _installedOpen = true;

        Border_CurrentGameIcon.Visibility = Visibility.Collapsed;
        InstalledPanel.Visibility = Visibility.Visible;
        InstalledPanel.UpdateLayout();
        UpdateDragRectangles();

        if (!_installedRowsHooked)
        {
            _installedRowsHooked = true;

            InstalledGames.CollectionChanged += (_, _) => InstalledBuildRows();
        }
        _ = InitializeInstalledGamesAsync();
        InstalledBuildRows();

        StylePanoBox.IsChecked = !_carouselMode;
        StyleCarouselBox.IsChecked = _carouselMode;
        CardsScalePanel.Visibility = _carouselMode ? Visibility.Collapsed : Visibility.Visible;
        CardsScaleSlider.Value = _cardsScale * 100;
        UpdateInstalledArrowGlyph();

        InstalledAnimatePanel(opening: true, InstalledOpenSeconds, null);
        CardsRise(InstalledHead, 0.1, InstalledFadeSeconds, InstalledFadeOffsetY);
        ApplyCardsScale();
    }

    private void InstalledClose()
    {
        if (!_installedOpen) return;
        _installedOpen = false;
        UpdateInstalledArrowGlyph();
        InstalledAnimatePanel(opening: false, InstalledCloseSeconds, () =>
        {

            if (_installedOpen) return;
            InstalledPanel.Visibility = Visibility.Collapsed;

            Border_CurrentGameIcon.Visibility = Visibility.Visible;
            UpdateDragRectangles();

        });
    }

    private void InstalledToggle()
    {
        if (_installedOpen) InstalledClose();
        else InstalledOpen();
    }

    private void InstalledRefresh_Click(object sender, RoutedEventArgs e)
    {
        _installedSignature = null;
        _ = InitializeInstalledGamesAsync();
    }

    private void InstalledAnimatePanel(bool opening, double seconds, Action? done)
    {
        Visual vis = ElementCompositionPreview.GetElementVisual(InstalledPanel);
        vis.Clip = null;
        vis.Opacity = opening ? 1f : 0f;

        var opacity = vis.Compositor.CreateScalarKeyFrameAnimation();
        opacity.InsertKeyFrame(0f, opening ? 0f : 1f);
        opacity.InsertKeyFrame(1f, opening ? 1f : 0f, FlipEnsureEase());
        opacity.Duration = TimeSpan.FromSeconds(seconds);
        vis.StartAnimation("Opacity", opacity);

        if (done is not null) FlipDelay(seconds * 1000, done);
    }

    private void InstalledBuildRows()
    {
        InstalledList.Children.Clear();
        if (!_installedOpen) return;

        for (int i = 0; i < InstalledGames.Count; i += 1)
        {
            GameBizIcon game = InstalledGames[i];
            Border row = InstalledCreateRow(game);
            InstalledList.Children.Add(row);

            CardsRise(row, 0.18 + i * 0.12, InstalledFadeSeconds, InstalledFadeOffsetY);
        }
    }

    private void InstalledOpenPath(string? path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{path}\"",
                UseShellExecute = true,
            });
        }
        catch { }
    }

    private Border InstalledCreateRow(GameBizIcon game)
    {

        var badgeImage = new Image
        {
            Source = game.ServerIcon,
            Width = 20,
            Height = 20,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Visibility = game.HasServerBadge ? Visibility.Visible : Visibility.Collapsed,
        };
        var badgeCode = new Grid
        {
            Width = 20,
            Height = 20,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Visibility = game.HasServerCode ? Visibility.Visible : Visibility.Collapsed,
        };

        badgeCode.Children.Add(new TextBlock
        {
            Text = game.ServerCode,
            Margin = new Thickness(0, 1, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 11,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.Black),
            IsTextScaleFactorEnabled = false,
        });
        badgeCode.Children.Add(new TextBlock
        {
            Text = game.ServerCode,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 11,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
            IsTextScaleFactorEnabled = false,
        });

        var iconHost = new Grid { Width = 56, Height = 56 };
        iconHost.Children.Add(new Image
        {
            Source = game.GameIcon,
            Width = 56,
            Height = 56,
            Stretch = Stretch.UniformToFill,
        });
        iconHost.Children.Add(badgeImage);
        iconHost.Children.Add(badgeCode);

        var icon = new Border
        {
            Width = 56,
            Height = 56,
            CornerRadius = new CornerRadius(12),
            Child = iconHost,
        };

        var name = new TextBlock
        {
            Text = game.GameName,
            FontSize = 18,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
            TextTrimming = TextTrimming.CharacterEllipsis,
            IsTextScaleFactorEnabled = false,
        };

        AttachTrimmedToolTip(name, game.GameName);
        var company = new TextBlock
        {

            Text = game.Company,
            FontSize = 12.5,
            Margin = new Thickness(0, 4, 0, 0),
            Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 139, 147, 165)),
            TextTrimming = TextTrimming.CharacterEllipsis,
            IsTextScaleFactorEnabled = false,
        };
        var nameBlock = new StackPanel
        {

            Width = 220,
            VerticalAlignment = VerticalAlignment.Center,
        };
        nameBlock.Children.Add(name);
        nameBlock.Children.Add(company);

        var size = new TextBlock
        {
            Text = game.TotalSizeText,
            Width = 140,
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
            IsTextScaleFactorEnabled = false,
        };

        var folder = new FontIcon
        {
            Glyph = "\uE8B7",
            FontSize = 18,
            Opacity = 0.7,
            Margin = new Thickness(0, 0, 10, 0),
            Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 139, 147, 165)),
            IsTextScaleFactorEnabled = false,
        };
        var pathText = new TextBlock
        {
            Text = game.InstallPath ?? "",
            FontSize = 14,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 197, 204, 216)),
            TextTrimming = TextTrimming.CharacterEllipsis,
            IsTextScaleFactorEnabled = false,
        };
        var pathRoot = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };
        pathRoot.Children.Add(folder);
        pathRoot.Children.Add(pathText);

        var pathBlock = new Button
        {
            Padding = new Thickness(10, 6, 12, 6),
            Margin = new Thickness(-10, 0, 0, 0),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0)),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(8),
            HorizontalAlignment = HorizontalAlignment.Left,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Content = pathRoot,
            IsTabStop = true,
        };
        string? installPath = game.InstallPath;
        pathBlock.Click += (_, _) => InstalledOpenPath(installPath);

        var layout = new Grid
        {
            ColumnSpacing = 20,
            Padding = new Thickness(10, 10, 10, 10),
        };
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        layout.ColumnDefinitions.Add(new ColumnDefinition());
        layout.Children.Add(icon);
        Grid.SetColumn(nameBlock, 1);
        layout.Children.Add(nameBlock);
        Grid.SetColumn(size, 2);
        layout.Children.Add(size);
        Grid.SetColumn(pathBlock, 3);
        layout.Children.Add(pathBlock);

        return new Border { Child = layout };
    }

    private static void AttachTrimmedToolTip(TextBlock block, string fullText)
    {
        if (string.IsNullOrEmpty(fullText)) return;
        ToolTipService.SetToolTip(block, null);
        long token = block.RegisterPropertyChangedCallback(
            TextBlock.IsTextTrimmedProperty,
            (sender, _) =>
            {
                var tb = (TextBlock)sender;
                ToolTipService.SetToolTip(tb, tb.IsTextTrimmed ? fullText : null);
            });
        block.Unloaded += (_, _) => block.UnregisterPropertyChangedCallback(TextBlock.IsTextTrimmedProperty, token);

        block.Loaded += (_, _) => ToolTipService.SetToolTip(block, block.IsTextTrimmed ? fullText : null);
    }

}
