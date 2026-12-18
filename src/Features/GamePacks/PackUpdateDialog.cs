using Arietta.Localization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace Arietta.Features.GamePacks;

public sealed class PackUpdateDialog
{

    private readonly ContentDialog _dialog;
    private readonly ProgressBar _bar = new() { Minimum = 0, Maximum = 100 };
    private readonly TextBlock _percent = new()
    {
        FontSize = 12,
        Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
    };
    private readonly TextBlock _error = new()
    {
        FontSize = 12,
        Foreground = (Brush)Application.Current.Resources["SystemFillColorCriticalBrush"],
        TextWrapping = TextWrapping.Wrap,
        Visibility = Visibility.Collapsed,
    };
    private readonly CancellationTokenSource _cts = new();
    private readonly PackUpdateService.PackUpdate _update;
    private bool _running;
    private bool _succeeded;

    public PackUpdateDialog(PackUpdateService.PackUpdate update, string packName, XamlRoot xamlRoot)
    {
        _update = update;

        var stack = new StackPanel { Spacing = 10, MinWidth = 360 };
        stack.Children.Add(new TextBlock
        {
            Text = update.Pack is null
                ? $"v{update.Entry.EffectiveVersion}"
                : $"v{update.Pack.Version ?? "1"}  →  v{update.Entry.EffectiveVersion}",
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
        });
        stack.Children.Add(_bar);
        stack.Children.Add(_percent);
        stack.Children.Add(_error);

        _dialog = new ContentDialog
        {
            Title = string.Format(
                update.Pack is null ? Lang.Instance.GamePackPage_Installing : Lang.Instance.GamePackPage_Updating,
                packName),
            Content = stack,
            CloseButtonText = Lang.Instance.Common_Cancel,
            PrimaryButtonText = update.Pack is null
                ? Lang.Instance.GamePackPage_DownloadButton
                : Lang.Instance.GamePackPage_UpdateButton,
            XamlRoot = xamlRoot,
        };
        _dialog.PrimaryButtonClick += async (_, args) =>
        {
            args.Cancel = true;
            await RunAsync();
        };
        _dialog.Closed += (_, _) => _cts.Cancel();
    }


    public async Task<bool> ShowAsync()
    {
        await _dialog.ShowAsync();
        return _succeeded;
    }


    private async Task RunAsync()
    {
        if (_running)
        {
            return;
        }
        _running = true;
        _dialog.IsPrimaryButtonEnabled = false;
        _error.Visibility = Visibility.Collapsed;
        var progress = new Progress<double>(p =>
        {
            _bar.Value = p * 100;
            _percent.Text = $"{p * 100:F0}%";
        });
        try
        {
            await PackUpdateService.UpdateAsync(_update, progress, _cts.Token);
            _succeeded = true;
            _running = false;
            _dialog.Hide();
        }
        catch (OperationCanceledException)
        {
            _running = false;
            _dialog.Hide();
        }
        catch (Exception ex)
        {
            _running = false;
            _dialog.IsPrimaryButtonEnabled = true;
            _error.Text = $"{Lang.Instance.GamePackPage_UpdateFailed}: {ex.Message}";
            _error.Visibility = Visibility.Visible;
        }
    }

}
