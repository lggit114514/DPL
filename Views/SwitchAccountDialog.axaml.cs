using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using DPL.Models;
using DPL.Services;

namespace DPL.Views;

/// <summary>切换启动账号的覆盖层卡片：正版账号置顶，支持删除离线账号和退出正版账号。</summary>
public partial class SwitchAccountDialog : OverlayDialog
{
    /// <inheritdoc />
    public override double DialogWidth => 480;

    private readonly ObservableCollection<AccountProfile> _accounts = new();
    private readonly Func<AccountProfile, Task<bool>>? _removeOffline;
    private readonly Func<AccountProfile, Task<bool>>? _signOutMicrosoft;
    private bool _actionRunning;

    /// <summary>供设计器使用的无参构造函数。</summary>
    public SwitchAccountDialog()
    {
        InitializeComponent();
    }

    /// <summary>创建账号切换窗口。</summary>
    public SwitchAccountDialog(
        IEnumerable<AccountProfile> accounts,
        AccountProfile? selected,
        Func<AccountProfile, Task<bool>>? removeOffline,
        Func<AccountProfile, Task<bool>>? signOutMicrosoft)
        : this()
    {
        _removeOffline = removeOffline;
        _signOutMicrosoft = signOutMicrosoft;

        // 正版账号全部置顶，离线账号跟随在后。
        foreach (var account in accounts.OrderByDescending(a => a.IsMicrosoft))
            _accounts.Add(account);

        AccountsList.ItemsSource = _accounts;
        AccountsList.SelectedItem = selected is null
            ? null
            : _accounts.FirstOrDefault(item => item.Kind == selected.Kind &&
                                               string.Equals(item.Name, selected.Name, StringComparison.OrdinalIgnoreCase));
    }

    private async void OnDeleteOffline(object? sender, RoutedEventArgs e)
    {
        if (_actionRunning ||
            sender is not Button { DataContext: AccountProfile account } ||
            _removeOffline is null)
        {
            return;
        }

        await RunActionAsync(
            () => _removeOffline(account),
            account,
            Language.Get("Lang_SwitchAccountDialog.axaml_001")).ConfigureAwait(true);
    }

    private async void OnSignOutMicrosoft(object? sender, RoutedEventArgs e)
    {
        if (_actionRunning ||
            sender is not Button { DataContext: AccountProfile account } ||
            _signOutMicrosoft is null)
        {
            return;
        }

        await RunActionAsync(
            () => _signOutMicrosoft(account),
            account,
            Language.Get("Lang_SwitchAccountDialog.axaml_002")).ConfigureAwait(true);
    }

    private async Task RunActionAsync(
        Func<Task<bool>> action,
        AccountProfile account,
        string fallbackError)
    {
        _actionRunning = true;
        ErrorText.IsVisible = false;
        try
        {
            if (await action().ConfigureAwait(true))
                RemoveAccount(account);
            else
                ShowError(fallbackError);
        }
        catch (Exception ex)
        {
            ShowError($"{fallbackError}：{ex.Message}");
        }
        finally
        {
            _actionRunning = false;
        }
    }

    private void RemoveAccount(AccountProfile account)
    {
        var wasSelected = ReferenceEquals(AccountsList.SelectedItem, account);
        _accounts.Remove(account);

        if (wasSelected)
        {
            AccountsList.SelectedItem = _accounts.FirstOrDefault(a => a.Kind == account.Kind)
                                         ?? _accounts.FirstOrDefault();
        }
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.IsVisible = true;
    }

    private void OnConfirm(object? sender, RoutedEventArgs e)
    {
        if (AccountsList.SelectedItem is not AccountProfile selected)
        {
            ShowError(Language.Get("Lang_SwitchAccountDialog.axaml_003"));
            return;
        }

        Close(selected);
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);
}
