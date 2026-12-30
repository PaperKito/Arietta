using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Arietta.Frameworks;
using Arietta.Localization;
using Vanara.PInvoke;
using System;
using System.IO;
using System.Threading.Tasks;
using Windows.Graphics;

namespace Arietta.Features.ViewHost;

public sealed partial class MainWindow : WindowEx
{

    public static new MainWindow Current { get; private set; }


    public MainWindow()
    {
        Current = this;
        MainWindowId = AppWindow.Id;
        this.InitializeComponent();
        InitializeMainWindow();

        if (AppConfig.GetConfig("WelcomeShown") != "1")
        {
            WelcomeOverlayHost.Visibility = Visibility.Visible;
            WelcomeOverlayHost.PlayEntrance();

            WelcomeOverlayHost.FlipToLauncher += WelcomeOverlay_FlipToLauncher;

            Activated += (_, e) =>
            {
                if (e.WindowActivationState != WindowActivationState.Deactivated
                    && WelcomeOverlayHost.Visibility == Visibility.Visible)
                {
                    WelcomeOverlayHost.RestoreWelcomeFocus();
                }
            };
        }
    }

    private void WelcomeOverlay_FlipToLauncher(object? sender, double startScale)
    {
        FlipCarryScale.ScaleX = FlipCarryScale.ScaleY = startScale;
        FlipCarryImage.Visibility = Visibility.Visible;

        var sb = new Storyboard();
        foreach (string prop in new[] { "ScaleX", "ScaleY" })
        {
            var anim = new DoubleAnimation
            {
                To = 1,
                Duration = new Duration(TimeSpan.FromMilliseconds(700)),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            };
            Storyboard.SetTarget(anim, FlipCarryScale);
            Storyboard.SetTargetProperty(anim, prop);
            sb.Children.Add(anim);
        }
        sb.Completed += (_, _) => FlipCarryImage.Visibility = Visibility.Collapsed;
        sb.Begin();
    }


    private void InitializeMainWindow()
    {

#if DEBUG
        Title = $"Arietta ({File.GetLastWriteTime(typeof(MainWindow).Assembly.Location):MM-dd HH:mm})";
#else
        Title = "Arietta";
#endif
        AppWindow.TitleBar.ExtendsContentIntoTitleBar = true;
        AppWindow.TitleBar.IconShowOptions = IconShowOptions.ShowIconAndSystemMenu;
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;

        var (windowWidth, windowHeight) = WindowSizeSettings.GetSize(WindowSizeSettings.Current);
        CenterInScreen(windowWidth, windowHeight);
        AdaptTitleBarButtonColorToActuallTheme();
        SetDragRectangles(new RectInt32(0, 0, 100000, (int)(48 * UIScale)));

        SetWindowIcon(Path.Combine("Assets", "Image", "aria-icon.ico"));
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsMaximizable = false;
            presenter.IsResizable = false;
        }

        AppWindow.Closing += (s, e) =>
        {
            if (AppConfig.GetConfig("CloseWindowAsked") != "1")
            {
                e.Cancel = true;
                AskCloseActionOnce();
                return;
            }
            if (AppConfig.GetConfig("CloseWindowAction") != "Exit")
            {
                e.Cancel = true;
                Hide();
                return;
            }
            App.Current.ExitApp();
        };
    }

    private bool _closeAsking;

    private async void AskCloseActionOnce()
    {
        if (_closeAsking) return;
        _closeAsking = true;
        try
        {

            var dialog = new CloseWindowDialog
            {
                XamlRoot = Content.XamlRoot,
            };
            await dialog.ShowAsync();

            if (dialog.Confirmed)
            {
                AppConfig.SetConfig("CloseWindowAction", dialog.ExitOnConfirm ? "Exit" : "Tray");

                AppConfig.SetConfig("CloseWindowAsked", "1");
                if (dialog.ExitOnConfirm)
                {
                    App.Current.ExitApp();
                }
                else
                {
                    Hide();
                }
            }
        }
        finally
        {
            _closeAsking = false;
        }
    }


    public override void Hide()
    {

        Arietta.Features.DynamicBackground.DynamicBackgroundHost.Current?.SetWindowVisible(false);
        base.Hide();

        try { SetProcessWorkingSetSize(-1, -1, -1); } catch { }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool SetProcessWorkingSetSize(nint hProcess, nint min, nint max);

    public override void Show()
    {
        base.Show();
        Arietta.Features.DynamicBackground.DynamicBackgroundHost.Current?.SetWindowVisible(true);
    }

    protected override nint WindowSubclassProc(Vanara.PInvoke.HWND hWnd, uint uMsg, nint wParam, nint lParam, nuint uIdSubclass, nint dwRefData)
    {
        if (uMsg == 0x0112)
        {
            if (wParam == 0xF030)
            {

                return IntPtr.Zero;
            }
        }
        else if (uMsg == 0x0005)
        {
            var host = Arietta.Features.DynamicBackground.DynamicBackgroundHost.Current;
            if (wParam == 1)
            {
                host?.SetWindowVisible(false);
            }
            else if (wParam == 0)
            {
                host?.SetWindowVisible(true);
            }
        }
        return base.WindowSubclassProc(hWnd, uMsg, wParam, lParam, uIdSubclass, dwRefData);
    }

}
