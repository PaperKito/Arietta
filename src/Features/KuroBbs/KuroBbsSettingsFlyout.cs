using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Text;
using Arietta.Helpers;
using Arietta.Localization;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;

namespace Arietta.Features.KuroBbs;

public sealed class KuroBbsSettingsFlyout
{
    private readonly Flyout _flyout;
    private readonly bool _pgr;
    private readonly StackPanel _accountRows = new() { Spacing = 2 };
    private readonly ToggleSwitch _toggleCommunity;
    private readonly Button _signButton;
    private readonly FontIcon _signButtonIcon;
    private readonly TextBlock _signButtonText;
    private Border? _card;
    private TaskCompletionSource<bool>? _closed;
    private bool _userNamesRefreshed;
    private bool _signing;


    public KuroBbsSettingsFlyout(bool pgr)
    {
        _pgr = pgr;

        var root = new StackPanel
        {
            Width = 380,
            Padding = new Thickness(16, 14, 16, 12),
            Spacing = 4,
        };

        root.Children.Add(BuildHeader());
        root.Children.Add(MakeSectionLabel(Lang.Instance.KuroBbs_SettingsAccount));
        _card = KuroBbsUi.KuroCard(padding: new Thickness(13), cornerRadius: 12);
        RebuildCard();
        root.Children.Add(_card);

        root.Children.Add(MakeSectionLabel(Lang.Instance.KuroBbs_SettingsAccount));
        root.Children.Add(_accountRows);
        RebuildAccountRows();

        _toggleCommunity = new ToggleSwitch
        {
            OnContent = null,
            OffContent = null,
            MinWidth = 0,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _toggleCommunity.IsOn = AppConfig.GetConfig(KuroBbsAutoSignService.KeySwitchCommunity) != "0";
        _toggleCommunity.Toggled += (_, _) =>
            AppConfig.SetConfig(KuroBbsAutoSignService.KeySwitchCommunity, _toggleCommunity.IsOn ? "1" : "0");

        _signButtonIcon = new FontIcon { Glyph = "\uE945", FontSize = 14 };
        _signButtonText = new TextBlock
        {
            Text = Lang.Instance.KuroBbs_SignIn,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
        };
        _signButton = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 7,
                Children = { _signButtonIcon, _signButtonText },
            },
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            MinHeight = 38,
            Margin = new Thickness(0, 10, 0, 0),
        };
        _signButton.Click += async (_, _) => await RunSignAsync();

        root.Children.Add(MakeSectionLabel(Lang.Instance.KuroBbs_SignIn));
        root.Children.Add(BuildSignCard());
        UpdateSignButton();

        _flyout = new Flyout
        {
            Placement = FlyoutPlacementMode.TopEdgeAlignedLeft,
            Content = new ScrollViewer
            {
                MaxHeight = 620,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = root,
            },
        };
        _flyout.Closed += (_, _) => _closed?.TrySetResult(true);
        TryPresenterStyle();

        _ = RefreshUserNamesAsync();
    }

    public async Task ShowAsync(FrameworkElement anchor)
    {
        _closed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            _flyout.ShowAt(anchor);
            await _closed.Task;
        }
        catch
        {
            _closed.TrySetResult(true);
        }
    }


    public void Hide() => _flyout.Hide();


    private void TryPresenterStyle()
    {
        try
        {
            var style = new Style(typeof(FlyoutPresenter));
            style.Setters.Add(new Setter(FlyoutPresenter.PaddingProperty, new Thickness(0)));
            style.Setters.Add(new Setter(FlyoutPresenter.CornerRadiusProperty, new CornerRadius(14)));
            _flyout.FlyoutPresenterStyle = style;
        }
        catch { }
    }


    private FrameworkElement BuildHeader()
    {
        var title = new StackPanel { Spacing = 1, Margin = new Thickness(0, 0, 0, 4) };
        title.Children.Add(new TextBlock
        {
            Text = Lang.Instance.KuroBbs_Settings,
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
        });
        title.Children.Add(new TextBlock
        {
            Text = Lang.Instance.KuroBbs_SettingsAccount,
            FontSize = 10,
            Foreground = SecondaryBrush(),
        });
        return title;
    }

    private void RebuildCard()
    {
        if (_card is not null)
        {
            _card.Child = BuildCardInner();
        }
    }

    private FrameworkElement BuildCardInner()
    {
        var account = KuroBbsAccountStore.Load(_pgr);
        if (account is null)
        {
            return new TextBlock
            {
                Text = Lang.Instance.DataTerminal_NoAccount,
                FontSize = 12,
                Foreground = SecondaryBrush(),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 6, 0, 6),
            };
        }

        string name = DisplayName(account);
        var grid = new Grid { ColumnSpacing = 11 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var avatar = BuildAvatar(account, name, 44);
        Grid.SetColumn(avatar, 0);
        grid.Children.Add(avatar);

        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 3 };
        info.Children.Add(new TextBlock
        {
            Text = name,
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });

        var uidRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
        uidRow.Children.Add(new TextBlock
        {
            Text = account.UserId,
            FontSize = 11,
            Foreground = SecondaryBrush(),
            VerticalAlignment = VerticalAlignment.Center,
        });
        if (!string.IsNullOrEmpty(account.UserId))
        {
            var copy = new Button
            {
                Content = Lang.Instance.KuroBbs_Copy,
                FontSize = 10,
                Padding = new Thickness(5, 1, 5, 1),
                MinHeight = 0,
                MinWidth = 0,
                BorderThickness = new Thickness(0),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                Foreground = (Brush)Application.Current.Resources["AccentTextFillColorPrimaryBrush"],
            };
            copy.Click += (_, _) => CopyUid(account.UserId);
            uidRow.Children.Add(copy);
        }
        info.Children.Add(uidRow);

        var roles = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        roles.Children.Add(new TextBlock { Text = WwRoleText(account), FontSize = 10.5, Foreground = SecondaryBrush() });
        roles.Children.Add(new TextBlock { Text = PgrRoleText(account), FontSize = 10.5, Foreground = SecondaryBrush() });
        info.Children.Add(roles);

        Grid.SetColumn(info, 1);
        grid.Children.Add(info);
        return grid;
    }

    private static string WwRoleText(KuroBbsAccount a)
        => string.IsNullOrEmpty(a.RoleName) ? Lang.Instance.GameBiz_Wuwa
            : $"{Lang.Instance.GameBiz_Wuwa} {a.RoleName}{(a.Level > 0 ? $" · Lv.{a.Level}" : "")}";

    private static string PgrRoleText(KuroBbsAccount a)
    {
        string game = Lang.Instance.GameBiz_Pgr;
        if (a.HasPgrRole == false || string.IsNullOrEmpty(a.PgrRoleName))
        {
            return $"{game} · {Lang.Instance.KuroBbs_PgrNotBound}";
        }
        return $"{game} {a.PgrRoleName}{(a.PgrLevel > 0 ? $" · Lv.{a.PgrLevel}" : "")}";
    }

    private void CopyUid(string uid)
    {
        try
        {
            var package = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
            package.SetText(uid);
            Clipboard.SetContent(package);
        }
        catch { }
        InAppToast.MainWindow?.Success(string.Format(Lang.Instance.KuroBbs_UidCopied, uid));
    }

    private void RebuildAccountRows()
    {
        _accountRows.Children.Clear();
        var accounts = KuroBbsAccountStore.Accounts;
        if (accounts.Count == 0)
        {
            _accountRows.Children.Add(new TextBlock
            {
                Text = Lang.Instance.DataTerminal_NoAccount,
                FontSize = 12,
                Foreground = SecondaryBrush(),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(4, 2, 4, 2),
            });
            return;
        }

        int current = KuroBbsAccountStore.GetIndex(_pgr);
        for (int i = 0; i < accounts.Count; i++)
        {
            _accountRows.Children.Add(BuildAccountRow(accounts[i], i, i == current));
        }
    }

    private FrameworkElement BuildAccountRow(KuroBbsAccount account, int index, bool isCurrent)
    {
        string name = DisplayName(account, index);
        string sub = string.IsNullOrEmpty(account.UserId)
            ? (string.IsNullOrEmpty(account.RoleName) ? Lang.Instance.KuroBbs_NoLevel : account.RoleName)
            : $"UID {account.UserId}";

        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var avatar = BuildAvatar(account, name, 28);
        Grid.SetColumn(avatar, 0);
        row.Children.Add(avatar);

        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 1 };
        info.Children.Add(new TextBlock
        {
            Text = name,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        info.Children.Add(new TextBlock
        {
            Text = sub,
            FontSize = 10,
            Foreground = SecondaryBrush(),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        Grid.SetColumn(info, 1);
        row.Children.Add(info);

        var button = new Button
        {
            Content = row,
            Tag = index,
            Padding = new Thickness(8, 6, 8, 6),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            BorderThickness = new Thickness(0),
            Background = isCurrent
                ? (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"]
                : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            CornerRadius = new CornerRadius(8),
        };
        button.Click += (_, _) => SwitchAccount(index);
        return button;
    }

    private void SwitchAccount(int index)
    {
        var accounts = KuroBbsAccountStore.Accounts;
        if (index < 0 || index >= accounts.Count)
        {
            return;
        }
        if (index != KuroBbsAccountStore.GetIndex(_pgr))
        {
            KuroBbsAccountStore.SwitchTo(index, _pgr);
            KuroBbsEvents.RaiseAccountChanged();
        }
        RebuildCard();
        RebuildAccountRows();
        UpdateSignButton();
    }

    private FrameworkElement BuildSignCard()
    {
        var stack = new StackPanel { Spacing = 0 };

        var head = new Grid { ColumnSpacing = 8 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var title = new TextBlock
        {
            Text = Lang.Instance.KuroBbs_SignCardTitle,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(title, 0);
        head.Children.Add(title);

        var auto = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 7,
            VerticalAlignment = VerticalAlignment.Center,
        };
        auto.Children.Add(new TextBlock
        {
            Text = Lang.Instance.KuroBbs_AutoSignSection,
            FontSize = 10,
            Foreground = SecondaryBrush(),
            VerticalAlignment = VerticalAlignment.Center,
        });
        Grid.SetColumn(auto, 1);
        head.Children.Add(auto);

        stack.Children.Add(head);
        stack.Children.Add(_signButton);
        return KuroBbsUi.KuroCard(child: stack, cornerRadius: 14, padding: new Thickness(12));
    }


    private async Task RunSignAsync()
    {
        if (_signing)
        {
            return;
        }
        var account = KuroBbsAccountStore.Load(_pgr);
        if (account is null)
        {
            return;
        }
        _signing = true;
        UpdateSignButton();
        try
        {
            var (ok, detail) = await KuroBbsAutoSignService.RunCommunitySignInNowAsync(account);
            if (ok)
            {
                InAppToast.MainWindow?.Success($"{DisplayName(account)}：{Lang.Instance.KuroBbs_SignOk}");
            }
            else
            {
                InAppToast.MainWindow?.Error($"{DisplayName(account)}：{Lang.Instance.KuroBbs_SignFail}", detail);
            }
        }
        catch (Exception ex)
        {
            KuroBbsUi.HandleException(ex, Lang.Instance.KuroBbs_SignFail);
        }
        finally
        {
            _signing = false;
            RebuildCard();
            RebuildAccountRows();
            UpdateSignButton();
        }
    }

    private void UpdateSignButton()
    {
        var account = KuroBbsAccountStore.Load(_pgr);
        bool done = account is not null && KuroBbsAutoSignService.IsDoneToday(account, KuroBbsAutoSignService.ItemCommunity);

        _signButtonText.Text = _signing ? Lang.Instance.KuroBbs_Signing
            : done ? Lang.Instance.KuroBbs_SignDoneToday
            : Lang.Instance.KuroBbs_SignIn;
        _signButtonIcon.Glyph = done && !_signing ? "\uE73E" : "\uE945";

        if (done && !_signing)
        {

            _signButton.Style = null;
            _signButton.IsEnabled = false;
        }
        else
        {
            try
            {
                _signButton.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
            }
            catch { }
            _signButton.IsEnabled = !_signing;
        }
    }

    private async Task RefreshUserNamesAsync()
    {
        if (_userNamesRefreshed)
        {
            return;
        }
        _userNamesRefreshed = true;
        foreach (var account in KuroBbsAccountStore.Accounts.ToList())
        {
            try
            {
                await KuroBbsPage.BackfillKuroUserNameAsync(account);
            }
            catch
            {

            }
        }
        RebuildCard();
        RebuildAccountRows();
        UpdateSignButton();
    }

    private static string DisplayName(KuroBbsAccount a, int i = -1)
        => !string.IsNullOrWhiteSpace(a.UserName) ? a.UserName.Trim()
            : !string.IsNullOrEmpty(a.RoleName) ? a.RoleName
            : !string.IsNullOrEmpty(a.PgrRoleName) ? a.PgrRoleName
            : !string.IsNullOrEmpty(a.UserId) ? a.UserId
            : i >= 0 ? $"#{i + 1}" : "?";

    private static Brush SecondaryBrush() => (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];

    private static TextBlock MakeSectionLabel(string text) => new()
    {
        Text = text,
        FontSize = 11,
        FontWeight = FontWeights.SemiBold,
        Foreground = SecondaryBrush(),
        Margin = new Thickness(2, 10, 0, 3),
    };

    private static Border BuildAvatar(ImageSource? source, string fallbackName, double size)
    {
        var border = new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(100),

            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        };
        if (source is not null)
        {
            border.Child = new Image { Source = source, Stretch = Stretch.UniformToFill };
        }
        else
        {
            border.Child = new TextBlock
            {
                Text = string.IsNullOrEmpty(fallbackName) ? "?" : fallbackName[..1],
                FontSize = size / 2,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
        }
        return border;
    }

    private Border BuildAvatar(KuroBbsAccount account, string fallbackName, double size)
    {
        ImageSource? source = null;
        try
        {

            string url = account.KuroAvatarUrl;
            if (!string.IsNullOrEmpty(url))
            {
                source = new BitmapImage(new Uri(url));
            }
        }
        catch { }
        return BuildAvatar(source, fallbackName, size);
    }
}
