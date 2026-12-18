using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Arietta.Core;
using Arietta.Features.GamePacks;
using Arietta.Helpers;
using Arietta.Localization;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace Arietta.Features.GameLauncher;

[INotifyPropertyChanged]
public sealed partial class GameAccountSwitcher : UserControl
{

    public GameAccountSwitcher()
    {
        this.InitializeComponent();
        this.Loaded += GameAccountSwitcher_Loaded;
        this.Unloaded += GameAccountSwitcher_Unloaded;
    }

    private bool _refreshing;

    private string? _currentCuid;


    private void GameAccountSwitcher_Loaded(object sender, RoutedEventArgs e)
    {
        GameProcessMonitor.Changed += GameProcessMonitor_Changed;
        RefreshRunningState();
        UpdateAccounts();
    }


    private void GameAccountSwitcher_Unloaded(object sender, RoutedEventArgs e)
    {
        GameProcessMonitor.Changed -= GameProcessMonitor_Changed;
        SelectAccount = null;
        AccountList = null!;
    }


    private void GameProcessMonitor_Changed()
    {
        DispatcherQueue.TryEnqueue(RefreshRunningState);
    }

    public bool IsGameRunning { get; private set => SetProperty(ref field, value); }

    public string? GameRunningHint { get; private set => SetProperty(ref field, value); }

    public Core.GameBiz CurrentGameBiz
    {
        get;
        set
        {
            if (SetProperty(ref field, value))
            {
                RefreshRunningState();
            }
        }
    }

    public GamePack? CurrentPack
    {
        get;
        set
        {
            if (SetProperty(ref field, value))
            {
                OnPropertyChanged(nameof(EditToolTip));
                if (Button_Edit is not null)
                {
                    Button_Edit.Flyout = IsPackMode ? null : Flyout_AccountInfo;
                }
                RefreshRunningState();
                if (IsPackMode)
                {
                    UpdateAccounts();
                }
            }
        }
    }

    private bool IsPackMode => CurrentPack?.Capabilities.Accounts == true;

    public string EditToolTip => IsPackMode
        ? Lang.Instance.AccountSwitcher_SaveAccount
        : Lang.Instance.AccountSwitcher_AccountInfo;


    public List<KrSdkAccount> AccountList { get; set => SetProperty(ref field, value); }


    public KrSdkAccount? SelectAccount
    {
        get; set
        {
            if (SetProperty(ref field, value))
            {
                ShowUnsavedHint = value is not null && string.IsNullOrWhiteSpace(value.Nickname);
            }
        }
    }

    public bool ShowUnsavedHint { get; set => SetProperty(ref field, value); }

    public bool CanSwitchAccount { get; set => SetProperty(ref field, value); }


    private bool ShouldHideForPack()
    {
        GamePack? pack = CurrentPack ?? Features.ViewHost.MainView.CurrentGameEntry?.Pack;
        return pack is not null && !pack.Capabilities.Accounts;
    }


    public void UpdateAccounts()
    {
        if (IsPackMode)
        {

            Button_Edit.Flyout = null;
            _ = LoadPackAccountsAsync();
            return;
        }
        Button_Edit.Flyout = Flyout_AccountInfo;

        _ = UpdateAccountsAsync();
    }


    private async Task UpdateAccountsAsync()
    {

        if (ShouldHideForPack())
        {
            Visibility = Visibility.Collapsed;
            return;
        }
        if (_refreshing)
        {
            return;
        }
        _refreshing = true;
        try
        {
            var biz = CurrentGameBiz;

            var accounts = KrSdkAccountService.GetAccounts(biz);
            foreach (var acc in accounts)
            {
                KrSdkAccountStore.ApplyTo(biz, acc);
            }

            _currentCuid = KrSdkAccountService.GetCurrentCuid(biz);
            AccountList = FilterByRole(biz, accounts);
            SelectAccount = AccountList.FirstOrDefault(a => a.Cuid == _currentCuid) ?? AccountList.FirstOrDefault();
            UpdateCanSwitch();

            string? recentUid = await Task.Run(() => KrSdkAccountService.GetRecentlyLoginUid(biz));

            bool changed = await KrSdkAccountService.RefreshAccountInfosAsync(biz, accounts, recentUid);
            if (changed)
            {
                foreach (var acc in accounts)
                {
                    KrSdkAccountStore.ApplyTo(biz, acc);
                }

                AccountList = FilterByRole(biz, accounts);
                var selected = AccountList.FirstOrDefault(a => a.Cuid == _currentCuid) ?? AccountList.FirstOrDefault();
                SelectAccount = selected;
                ShowUnsavedHint = selected is not null && string.IsNullOrWhiteSpace(selected.Nickname);
                UpdateCanSwitch();
            }
        }
        catch (Exception ex)
        {
            InAppToast.MainWindow?.Error(ex, Lang.Instance.AccountSwitcher_AccountInfo);
        }
        finally
        {
            _refreshing = false;
        }
    }

    private async Task LoadPackAccountsAsync()
    {
        GamePack? pack = CurrentPack;
        if (pack is null || _refreshing)
        {
            return;
        }
        _refreshing = true;
        try
        {
            JsonElement result = await GamePackService.RunProviderAsync(
                pack, "accounts", new { server = pack.ServerCode }, 10);
            var accounts = new List<KrSdkAccount>();
            string currentId = "";
            if (result.ValueKind == JsonValueKind.Object
                && result.TryGetProperty("accounts", out JsonElement list)
                && list.ValueKind == JsonValueKind.Array)
            {
                int index = 0;
                foreach (JsonElement entry in list.EnumerateArray())
                {
                    string id = JsonStr(entry, "id");
                    if (id.Length == 0)
                    {
                        continue;
                    }
                    string name = JsonStr(entry, "name");
                    string uid = JsonStr(entry, "uid");
                    string display = JsonStr(entry, "display");
                    if (name.Length == 0 && uid.Length == 0)
                    {
                        name = display.Length > 0 ? display : $"#{++index}";
                    }
                    bool current = entry.ValueKind == JsonValueKind.Object
                        && entry.TryGetProperty("current", out JsonElement flag)
                        && flag.ValueKind == JsonValueKind.True;
                    accounts.Add(new KrSdkAccount
                    {
                        Cuid = id,
                        Nickname = name,
                        RoleId = uid,
                        RoleName = name,
                    });
                    if (current)
                    {
                        currentId = id;
                    }
                }
            }
            _currentCuid = currentId;
            AccountList = accounts;
            SelectAccount = accounts.FirstOrDefault(a => a.Cuid == currentId) ?? accounts.FirstOrDefault();
            ShowUnsavedHint = false;
            UpdateCanSwitch();
        }
        catch (Exception ex)
        {
            AppConfig.GetLogger("GamePack").LogWarning(ex, "Pack account list load failed");
            InAppToast.MainWindow?.Error(ex, Lang.Instance.AccountSwitcher_AccountInfo);
        }
        finally
        {
            _refreshing = false;
        }
    }

    private async Task SwitchPackAccountAsync(KrSdkAccount account)
    {
        GamePack? pack = CurrentPack;
        if (pack is null)
        {
            return;
        }
        try
        {
            await GamePackService.RunProviderAsync(
                pack, "account-switch", new { account = account.Cuid, server = pack.ServerCode }, 10);
            await LoadPackAccountsAsync();
        }
        catch (Exception ex)
        {
            AppConfig.GetLogger("GamePack").LogWarning(ex, "Pack account switch failed");
            InAppToast.MainWindow?.Error(ex, Lang.Instance.AccountSwitcher_SwitchAccount);
        }
    }

    private async void Button_Edit_Click(object sender, RoutedEventArgs e)
    {
        if (!IsPackMode)
        {
            return;
        }
        GamePack? pack = CurrentPack;
        if (pack is null)
        {
            return;
        }
        try
        {
            await GamePackService.RunProviderAsync(
                pack, "account-save", new { server = pack.ServerCode }, 10);
            await LoadPackAccountsAsync();
        }
        catch (Exception ex)
        {
            AppConfig.GetLogger("GamePack").LogWarning(ex, "Pack account save failed");
            InAppToast.MainWindow?.Error(ex, Lang.Instance.AccountSwitcher_SaveAccount);
        }
    }

    private static string JsonStr(JsonElement obj, string name)
        => obj.ValueKind == JsonValueKind.Object
           && obj.TryGetProperty(name, out JsonElement value)
           && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? "" : "";

    private List<KrSdkAccount> FilterByRole(Core.GameBiz biz, List<KrSdkAccount> accounts)
    {
        if (accounts.Count == 0)
        {
            return accounts;
        }
        var kept = accounts.Where(a => KrSdkAccountStore.Get(biz, a.Cuid)?.HasRole != false).ToList();
        return kept.Count == 0 ? accounts : kept;
    }

    private void ComboBox_GameAccount_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var selected = SelectAccount;
        ShowUnsavedHint = selected is not null && string.IsNullOrWhiteSpace(selected.Nickname);
        UpdateCanSwitch();
    }

    private void UpdateCanSwitch()
    {
        var selected = SelectAccount;
        CanSwitchAccount = !IsGameRunning && selected is not null && selected.Cuid != _currentCuid;
    }

    private void RefreshRunningState()
    {
        bool running = GameProcessMonitor.IsRunning(CurrentGameBiz);
        if (IsGameRunning == running)
        {
            return;
        }
        IsGameRunning = running;
        GameRunningHint = running ? Lang.Instance.AccountSwitcher_GameRunning : null;
        UpdateCanSwitch();
    }


    [RelayCommand]
    private void SwitchAccount()
    {
        try
        {

            if (SelectAccount is not null && CanSwitchAccount && !IsGameRunning)
            {
                if (IsPackMode)
                {
                    _ = SwitchPackAccountAsync(SelectAccount);
                    return;
                }
                KrSdkAccountService.SwitchTo(CurrentGameBiz, SelectAccount.Cuid);
                _currentCuid = SelectAccount.Cuid;
                CanSwitchAccount = false;
            }
        }
        catch (Exception ex)
        {
            InAppToast.MainWindow?.Error(ex, Lang.Instance.AccountSwitcher_SwitchAccount);
        }
    }


    [RelayCommand]
    private void SaveAccount()
    {
        try
        {
            if (SelectAccount is not null)
            {

                KrSdkAccountStore.SetNickname(CurrentGameBiz, SelectAccount.Cuid, string.IsNullOrWhiteSpace(SelectAccount.Nickname) ? null : SelectAccount.Nickname);
                ShowUnsavedHint = false;
                UpdateAccounts();
            }
        }
        catch (Exception ex)
        {
            InAppToast.MainWindow?.Error(ex, Lang.Instance.AccountSwitcher_Save);
        }
    }


    [RelayCommand]
    private void DeleteAccount()
    {
        try
        {
            if (SelectAccount is not null)
            {

                KrSdkAccountStore.Remove(CurrentGameBiz, SelectAccount.Cuid);
                SelectAccount.Nickname = null;
                SelectAccount.RoleId = null;
                SelectAccount.RoleName = null;
                SelectAccount.Level = 0;
                SelectAccount.ServerName = null;
                ShowUnsavedHint = true;
                UpdateAccounts();
            }
        }
        catch (Exception ex)
        {
            InAppToast.MainWindow?.Error(ex, Lang.Instance.AccountSwitcher_Delete);
        }
    }


}
