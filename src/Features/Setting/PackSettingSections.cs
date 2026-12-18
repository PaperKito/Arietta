using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Arietta.Features.PluginHost;
using Arietta.Localization;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Arietta.Features.Setting;

public static class PackSettingSections
{

    public static async Task AttachAsync(Panel panel, string pageId)
    {
        try
        {

            panel.Children.Clear();

            foreach (KeyValuePair<string, PluginLoader.LoadedPlugin> entry in PluginLoader.All)
            {

                if (IsDisabledPack(entry.Key))
                {
                    continue;
                }

                Type? sectionType = entry.Value.ResolveSettingSection(pageId);
                if (sectionType is null)
                {
                    continue;
                }
                object? instance;
                try
                {
                    instance = Activator.CreateInstance(sectionType);
                }
                catch (Exception ex)
                {
                    try
                    {
                        AppConfig.GetLogger("GamePack").LogWarning(ex,
                            "Pack setting section {Type} could not be instantiated", sectionType.FullName);
                    }
                    catch { }
                    continue;
                }
                if (instance is not UIElement element)
                {
                    continue;
                }

                if (instance is Arietta.PluginApi.IPackSettingSection section)
                {
                    section.PackId = entry.Key;
                }

                panel.Children.Add(BuildLabeledDivider());
                panel.Children.Add(element);

                if (instance is Arietta.PluginApi.IPluginPageInitialize init)
                {
                    try
                    {
                        await init.InitializeAsync();
                    }
                    catch (Exception ex)
                    {
                        try
                        {
                            AppConfig.GetLogger("GamePack").LogWarning(ex,
                                "Pack setting section {Type} init failed", sectionType.FullName);
                        }
                        catch { }
                    }
                }
            }
        }
        catch (Exception ex)
        {

            try
            {
                AppConfig.GetLogger("GamePack").LogWarning(ex,
                    "Pack setting sections failed for page {Page}", pageId);
            }
            catch { }
        }
    }

    private static bool IsDisabledPack(string packId)
    {
        try
        {
            foreach (Arietta.Core.GamePack pack in Arietta.Features.GamePacks.GamePackService.Packs)
            {
                if (string.Equals(pack.Id, packId, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(pack.GroupId, packId, StringComparison.OrdinalIgnoreCase))
                {
                    return !Arietta.Features.GamePacks.GamePackService.IsEnabled(pack);
                }
            }
        }
        catch (Exception ex)
        {
            try
            {
                AppConfig.GetLogger("GamePack").LogWarning(ex,
                    "Failed to resolve enabled state for pack {Pack}", packId);
            }
            catch { }
        }
        return false;
    }

    private static FrameworkElement BuildLabeledDivider()
    {

        var grid = new Grid { ColumnSpacing = 12, Margin = new Thickness(0, 20, 0, 4) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        Brush line = ResourceBrush("DividerStrokeColorDefaultBrush");
        var left = new Border { Height = 1, VerticalAlignment = VerticalAlignment.Center, Background = line };
        var right = new Border { Height = 1, VerticalAlignment = VerticalAlignment.Center, Background = line };
        var label = new TextBlock
        {
            Text = Lang.Instance.PackSettingSectionLabel,
            FontSize = 12,
            Foreground = ResourceBrush("TextFillColorSecondaryBrush"),
            IsTextScaleFactorEnabled = false,
        };

        grid.Children.Add(left);
        Grid.SetColumn(left, 0);
        grid.Children.Add(label);
        Grid.SetColumn(label, 1);
        grid.Children.Add(right);
        Grid.SetColumn(right, 2);
        return grid;
    }

    private static Brush ResourceBrush(string key)
        => Application.Current.Resources.TryGetValue(key, out object? value) && value is Brush brush
            ? brush
            : new SolidColorBrush(Microsoft.UI.Colors.Gray);
}
