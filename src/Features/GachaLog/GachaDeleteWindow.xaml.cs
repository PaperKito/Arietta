using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Arietta.Features.ViewHost;
using Arietta.Frameworks;
using Arietta.Localization;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Windows.Graphics;

namespace Arietta.Features.GachaLog;

public sealed partial class GachaDeleteWindow : WindowEx
{

    private const int TitleBarHeight = 48;

    private readonly Action<IReadOnlyList<string>> _onDelete;

    private bool _closed;


    public GachaDeleteWindow(Action<IReadOnlyList<string>> onDelete)
    {
        _onDelete = onDelete;
        this.InitializeComponent();
        Title = Lang.Instance.GachaLogPage_DeletePlayer;

        SystemBackdrop = new Microsoft.UI.Xaml.Media.DesktopAcrylicBackdrop();
        AppWindow.TitleBar.ExtendsContentIntoTitleBar = true;

        AppWindow.TitleBar.IconShowOptions = IconShowOptions.HideIconAndSystemMenu;
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        AdaptTitleBarButtonColorToActuallTheme();
        CenterInScreen(720, 520);

        AppTitleBar.SizeChanged += (_, _) => UpdateDragRectangles();
        AppWindow.Changed += (_, _) =>
        {
            if (!_closed)
            {
                UpdateDragRectangles();
            }
        };
        RootGrid.ActualThemeChanged += (_, _) => AdaptTitleBarButtonColorToActuallTheme();
        RootGrid.Loaded += (_, _) =>
        {

            string icon = MainView.CurrentGameEntry?.GameIconPath ?? "ms-appx:///Assets/Image/Game/gameicon_wuwa.png";
            foreach (var archive in GachaStore.LoadPlayerArchives())
            {
                archive.IconPath = icon;
                Archives.Add(archive);
            }
        };
        this.Closed += (_, _) => _closed = true;
    }

    public ObservableCollection<GachaPlayerArchive> Archives { get; } = [];

    private void UpdateDragRectangles()
    {
        if (_closed)
        {
            return;
        }
        if (!AppWindowTitleBar.IsCustomizationSupported() || AppWindow.TitleBar.ExtendsContentIntoTitleBar != true)
        {
            return;
        }
        int height = (int)(TitleBarHeight * UIScale);
        if (height <= 0 || AppTitleBar.ActualWidth <= 0)
        {
            return;
        }
        SetDragRectangles(new RectInt32(0, 0, (int)(AppTitleBar.ActualWidth * UIScale), height));
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        List<string> selected = Archives.Where(a => a.IsSelected).Select(a => a.PlayerId).ToList();
        if (selected.Count == 0)
        {
            return;
        }
        var dialog = new ContentDialog
        {
            Title = Lang.Instance.GachaLogPage_DeletePlayer,
            Content = string.Format(Lang.Instance.GachaDeleteWindow_DeleteConfirmText, selected.Count),
            PrimaryButtonText = Lang.Instance.GachaLogPage_Delete,
            CloseButtonText = Lang.Instance.Common_Cancel,
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = Content.XamlRoot,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            _onDelete(selected);
            Close();
        }
    }

    private void CheckBox_Checked(object sender, RoutedEventArgs e)
    {
        Button_Delete.IsEnabled = Archives.Any(a => a.IsSelected);
    }
}
