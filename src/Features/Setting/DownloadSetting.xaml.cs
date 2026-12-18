using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Arietta.Frameworks;
using System;

namespace Arietta.Features.Setting;

public sealed partial class DownloadSetting : PageBase
{

    private bool _restoringDownload;


    public DownloadSetting()
    {
        this.InitializeComponent();

        this.AddHandler(UIElement.PointerPressedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler(Page_PointerPressed), false);

        this.AddHandler(UIElement.KeyDownEvent, new Microsoft.UI.Xaml.Input.KeyEventHandler(Page_KeyDown), true);
    }


    protected override void OnLoaded()
    {
        base.OnLoaded();
        RefreshSystemUnzip();
        RefreshSpeedLimit();
        RefreshThreads();
        RefreshExtractCores();

        _ = PackSettingSections.AttachAsync(Panel_PackSections, "download");
    }


    private void RefreshSystemUnzip()
    {
        _restoringDownload = true;
        Toggle_SystemUnzip.IsOn = AppConfig.GetConfig(GameLauncher.GameUpdate.GameUpdateService.UseSystemUnzipConfigKey) == "1";
        _restoringDownload = false;
        UpdateExtractCoresVisibility();
    }


    private void RefreshSpeedLimit()
    {
        _restoringDownload = true;
        Box_SpeedLimit.Value = SavedSpeedLimit();
        _restoringDownload = false;
    }

    private double SavedSpeedLimit()
        => double.TryParse(AppConfig.GetConfig(GameLauncher.GameUpdate.GameUpdateService.SpeedLimitConfigKey), out double mb)
            ? mb
            : 0;


    private void RefreshThreads()
    {
        _restoringDownload = true;

        bool auto = !int.TryParse(AppConfig.GetConfig(GameLauncher.GameUpdate.GameUpdateService.DownloadThreadsConfigKey), out int manual)
                    || manual == 0;
        Slider_Threads.Minimum = GameLauncher.GameUpdate.GameUpdateService.DownloadThreadsMin;
        Slider_Threads.Maximum = GameLauncher.GameUpdate.GameUpdateService.DownloadThreadsMax;
        Slider_Threads.Value = GameLauncher.GameUpdate.GameUpdateService.DownloadThreads;
        Slider_Threads.Visibility = auto ? Visibility.Collapsed : Visibility.Visible;
        (auto ? Radio_ThreadsAuto : Radio_ThreadsManual).IsChecked = true;
        _restoringDownload = false;
    }


    private void Toggle_SystemUnzip_Toggled(object sender, RoutedEventArgs e)
    {
        if (_restoringDownload)
        {
            return;
        }
        AppConfig.SetConfig(GameLauncher.GameUpdate.GameUpdateService.UseSystemUnzipConfigKey,
            Toggle_SystemUnzip.IsOn ? "1" : "0");
        UpdateExtractCoresVisibility();
    }

    private bool SpeedLimitBoxHasFocus
    {
        get
        {
            if (Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(XamlRoot) is not DependencyObject focused)
            {
                return false;
            }
            for (DependencyObject? d = focused; d is not null; d = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(d))
            {
                if (ReferenceEquals(d, Box_SpeedLimit))
                {
                    return true;
                }
            }
            return false;
        }
    }


    private void LeaveSpeedLimitBox()
    {

        FocusSink.Focus(FocusState.Programmatic);
    }


    private void Page_PointerPressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {

        for (DependencyObject? d = e.OriginalSource as DependencyObject; d is not null; d = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(d))
        {
            if (ReferenceEquals(d, Box_SpeedLimit))
            {
                return;
            }
        }
        if (SpeedLimitBoxHasFocus)
        {
            LeaveSpeedLimitBox();
        }
    }


    private void Page_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {

        if (e.Key == Windows.System.VirtualKey.Enter && SpeedLimitBoxHasFocus)
        {
            LeaveSpeedLimitBox();
        }
    }


    private void Box_SpeedLimit_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_restoringDownload)
        {
            return;
        }

        if (!SpeedLimitBoxHasFocus)
        {
            sender.Value = SavedSpeedLimit();
            return;
        }

        double mb = double.IsNaN(sender.Value) ? 0 : Math.Floor(sender.Value);
        if (sender.Value != mb)
        {
            sender.Value = mb;
            return;
        }
        AppConfig.SetConfig(GameLauncher.GameUpdate.GameUpdateService.SpeedLimitConfigKey,
            ((long)mb).ToString());
    }


    private void Radio_Threads_ModeChanged(object sender, RoutedEventArgs e)
    {

        if (_restoringDownload || sender is not RadioButton { IsChecked: true })
        {
            return;
        }

        bool auto = Radio_ThreadsAuto.IsChecked == true;
        AppConfig.SetConfig(GameLauncher.GameUpdate.GameUpdateService.DownloadThreadsConfigKey,
            auto ? "0" : ManualThreadsValue().ToString());
        Slider_Threads.Visibility = auto ? Visibility.Collapsed : Visibility.Visible;
    }


    private void Slider_Threads_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_restoringDownload)
        {
            return;
        }
        AppConfig.SetConfig(GameLauncher.GameUpdate.GameUpdateService.DownloadThreadsConfigKey,
            ManualThreadsValue().ToString());
    }


    private int ManualThreadsValue()
        => (int)Math.Round(Slider_Threads.Value);


    private void RefreshExtractCores()
    {
        _restoringDownload = true;

        int cores = Environment.ProcessorCount;
        Slider_ExtractCores.Minimum = 1;
        Slider_ExtractCores.Maximum = cores;
        Slider_ExtractCores.TickFrequency = Math.Max(1, (int)Math.Ceiling(cores / 16.0));
        Slider_ExtractCores.Value = GameLauncher.GameUpdate.GameUpdateService.ExtractCores;
        _restoringDownload = false;
    }


    private void Slider_ExtractCores_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_restoringDownload)
        {
            return;
        }
        AppConfig.SetConfig(GameLauncher.GameUpdate.GameUpdateService.ExtractCoresConfigKey,
            ((int)Math.Round(Slider_ExtractCores.Value)).ToString());
    }

    private void UpdateExtractCoresVisibility()
        => Panel_ExtractCores.Visibility = Toggle_SystemUnzip.IsOn ? Visibility.Collapsed : Visibility.Visible;

}
