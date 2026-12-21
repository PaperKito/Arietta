using Arietta.Helpers;
using Arietta.PluginApi;
using Microsoft.UI.Xaml.Controls;

namespace Arietta.Features.PluginHost;

internal sealed class HostPackToast : IPackToast
{
    public void Show(string severity, string? title, string? message = null, int duration = 3000)
    {
        InfoBarSeverity level = (severity ?? "").ToLowerInvariant() switch
        {
            "success" => InfoBarSeverity.Success,
            "warning" => InfoBarSeverity.Warning,
            "error" => InfoBarSeverity.Error,
            _ => InfoBarSeverity.Informational,
        };

        InAppToast.MainWindow?.ShowSingle(level, title, message, duration);
    }
}
