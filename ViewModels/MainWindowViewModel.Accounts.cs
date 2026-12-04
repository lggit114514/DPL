using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using DPL.Models;
using DPL.Services;
using DPL.Views;

namespace DPL.ViewModels;

/// <summary>
/// 启动页右侧账号区的展示与交互：头像、改名、切换账号。
/// </summary>
public sealed partial class MainWindowViewModel
{
    private CancellationTokenSource? _avatarLoadCts;
    private string _avatarIdentity = string.Empty;

    /// <summary>Minecraft 官网的皮肤管理页（正版账号从这里更换皮肤）。</summary>
    private const string OfficialSkinPageUrl = "https://www.minecraft.net/en-us/profile/skin";
    private IImage? _accountAvatar;
    private OfflineSkinType _offlineSkinMode = OfflineSkinType.Steve;
    private string _offlineSkinMojangId = string.Empty;
    private string _offlineSkinCustomPath = string.Empty;

    /// <summary>当前账号的大头像。</summary>
    public IImage? AccountAvatar
    {
        get => _accountAvatar;
        private set => SetProperty(ref _accountAvatar, value);
    }

    /// <summary>离线皮肤来源。</summary>
    public OfflineSkinType OfflineSkinMode
    {
        get => _offlineSkinMode;
        set
        {
            if (SetProperty(ref _offlineSkinMode, value))
            {
                OnPropertyChanged(nameof(OfflineSkinSummary));
                QueueAvatarLoad();
            }
        }
    }

    /// <summary>正版皮肤模式使用的正版 ID。</summary>
    public string OfflineSkinMojangId
    {
        get => _offlineSkinMojangId;
        set
        {
            if (SetProperty(ref _offlineSkinMojangId, value ?? string.Empty))
                OnPropertyChanged(nameof(OfflineSkinSummary));
        }
    }

    /// <summary>自定义皮肤缓存路径。</summary>
    public string OfflineSkinCustomPath
    {
        get => _offlineSkinCustomPath;
        set
        {
            if (SetProperty(ref _offlineSkinCustomPath, value ?? string.Empty))
                OnPropertyChanged(nameof(OfflineSkinSummary));
        }
    }

    /// <summary>悬浮菜单/提示中展示的皮肤摘要。</summary>
    public string OfflineSkinSummary => _offlineSkinMode switch
    {
        OfflineSkinType.Random => "皮肤：随机（Steve / Alex）",
        OfflineSkinType.Steve => "皮肤：Steve",
        OfflineSkinType.Alex => "皮肤：Alex",
        OfflineSkinType.Mojang => string.IsNullOrWhiteSpace(_offlineSkinMojangId)
            ? "皮肤：正版（未填写 ID）"
            : "皮肤：正版 " + _offlineSkinMojangId,
        OfflineSkinType.Custom => string.IsNullOrWhiteSpace(_offlineSkinCustomPath)
            ? "皮肤：自定义（未选择）"
            : "皮肤：自定义",
        _ => "皮肤：未设置",
    };

    /// <summary>修改当前离线账号名字。</summary>
    public ICommand RenameAccountCommand { get; private set; } = null!;

    /// <summary>切换启动账号。</summary>
    public ICommand SwitchAccountCommand { get; private set; } = null!;

    /// <summary>打开离线皮肤设置。</summary>
    public ICommand OpenSkinSettingsCommand { get; private set; } = null!;

    private void InitializeAccountUi()
    {
        AccountAvatar = AccountAvatarService.SteveAvatar;
        RenameAccountCommand = new AsyncRelayCommand(_ => RenameAccountAsync());
        SwitchAccountCommand = new AsyncRelayCommand(_ => SwitchAccountAsync());
        OpenSkinSettingsCommand = new AsyncRelayCommand(_ => OpenSkinSettingsAsync());
    }

    private async Task OpenSkinSettingsAsync()
    {
        // 正版账号的皮肤由 Mojang 账号托管：直接打开官网的皮肤管理页，
        // 本地资源包注入只对离线账号有意义。
        if (!IsOfflineMode)
        {
            SystemIntegration.OpenUrl(OfficialSkinPageUrl);
            StatusMessage = "已在浏览器中打开 Minecraft 官方皮肤设置页面。";
            return;
        }

        var result = await OfflineSkinDialog
            .ShowAsync(OfflineSkinMode, OfflineSkinMojangId, OfflineSkinCustomPath)
            .ConfigureAwait(true);

        if (result is null)
            return;

        OfflineSkinMode = result.Mode;
        OfflineSkinMojangId = result.MojangId;
        OfflineSkinCustomPath = result.CustomPath;

        _avatarIdentity = string.Empty;
        SaveSettings();
        QueueAvatarLoad();
        StatusMessage = "离线皮肤设置已保存。";
    }

    /// <summary>账号变化后异步刷新头像；同一账号不会重复请求网络。</summary>
    private void QueueAvatarLoad()
    {
        _ = RefreshAccountAvatarAsync();
    }

    private async Task RefreshAccountAvatarAsync()
    {
        var account = UseMicrosoftAccount ? SelectedMicrosoftAccount : null;
        var identity = account is null
            ? $"offline:{NormalizePlayerName(PlayerName)}:{OfflineSkinMode}:{OfflineSkinMojangId}:{OfflineSkinCustomPath}"
            : "microsoft:" + (account.Uuid ?? account.Identifier ?? account.Name);

        // 只有已经拿到非 Steve 的头像时才跳过；请求失败回退 Steve 后允许下次重试。
        if (string.Equals(identity, _avatarIdentity, StringComparison.OrdinalIgnoreCase) &&
            AccountAvatar is not null &&
            !ReferenceEquals(AccountAvatar, AccountAvatarService.SteveAvatar))
        {
            AppendAppLog(Language.Get("Lang_MainWindowViewModel.Accounts_001"));
            return;
        }

        _avatarIdentity = identity;

        _avatarLoadCts?.Cancel();
        _avatarLoadCts?.Dispose();
        _avatarLoadCts = new CancellationTokenSource();
        var token = _avatarLoadCts.Token;

        AppendAppLog(
            Language.Format("Lang_MainWindowViewModel.Accounts_005", account?.Name ?? NormalizePlayerName(PlayerName)) +
            $"UUID={(string.IsNullOrWhiteSpace(account?.Uuid) ? "缺失" : account.Uuid)}");

        try
        {
            IImage? avatar = account is null
                ? await OfflineSkinService
                    .GetAvatarAsync(OfflineSkinMode, OfflineSkinMojangId, OfflineSkinCustomPath, token)
                    .ConfigureAwait(true)
                : await AccountAvatarService
                    .GetAvatarAsync(account, token, AppendAppLog)
                    .ConfigureAwait(true);

            if (token.IsCancellationRequested)
                return;

            AccountAvatar = avatar ?? AccountAvatarService.SteveAvatar;

            // SetProperty 已会通知；这里显式再通知一次，确保 Image.Source 一定刷新。
            OnPropertyChanged(nameof(AccountAvatar));
            AppendAppLog(
                $"[头像] UI 已更新：{(avatar is null ? "内置 Steve" : "离线 / 网络皮肤")}，" +
                Language.Format("Lang_MainWindowViewModel.Accounts_006", (AccountAvatar is null ? "null" : "Bitmap")));
        }
        catch (OperationCanceledException)
        {
            // 账号切换很快时丢弃旧请求。
        }
    }

    private async Task RenameAccountAsync()
    {
        if (UseMicrosoftAccount)
        {
            await ConfirmDialog.ShowAsync(
                    Language.Get("Lang_LocalLaunchView_013"),
                    Language.Get("Lang_MainWindowViewModel.Accounts_002") +
                    Language.Get("Lang_MainWindowViewModel.Accounts_003"),
                    Language.Get("Lang_MainWindowViewModel.Accounts_004"),
                    Language.Get("Lang_MainWindow_005"))
                .ConfigureAwait(true);
            return;
        }

        var dialog = new RenameAccountDialog(CurrentAccountText);
        var name = await DialogService.ShowAsync<string?>(dialog).ConfigureAwait(true);
        if (string.IsNullOrWhiteSpace(name))
            return;

        var normalized = NormalizePlayerName(name);
        PlayerName = normalized;
        UseMicrosoftAccount = false;
        RecordOfflineName(normalized);
        RefreshAccountSelection();
        SaveSettings();
        QueueAvatarLoad();
        StatusMessage = Language.Format("Lang_MainWindowViewModel.Accounts_007", normalized);
    }

    private async Task SwitchAccountAsync()
    {
        var dialog = new SwitchAccountDialog(
            Accounts,
            SelectedAccount,
            account => Task.FromResult(RemoveOfflineAccount(account)),
            SignOutMicrosoftAccountAsync);
        var selected = await DialogService.ShowAsync<AccountProfile?>(dialog).ConfigureAwait(true);
        if (selected is null)
            return;

        SelectedAccount = selected;
        UseMicrosoftAccount = selected.Kind == AccountKind.Microsoft;
        if (selected.Kind == AccountKind.Offline)
        {
            PlayerName = selected.Name;
            SetOfflineNameEditorVisible(false);
        }

        RefreshAccountSelection();
        SaveSettings();
        QueueAvatarLoad();
        StatusMessage = Language.Format("Lang_MainWindowViewModel.Accounts_008", CurrentAccountText);
    }

    /// <summary>提交右侧离线名字输入框（回车或失焦时调用）。</summary>
    public void CommitOfflineName()
    {
        if (UseMicrosoftAccount)
            return;

        var normalized = NormalizeOfflineName(PlayerName);
        if (string.IsNullOrWhiteSpace(normalized))
        {
            // 空名字不保存，保持输入框，等待玩家继续输入。
            if (!string.IsNullOrEmpty(PlayerName))
                PlayerName = string.Empty;
            SetOfflineNameEditorVisible(true);
            return;
        }

        if (!string.Equals(PlayerName, normalized, StringComparison.Ordinal))
            PlayerName = normalized;

        SetOfflineNameEditorVisible(false);
        RecordOfflineName(normalized);
        RefreshAccountSelection();
        SaveSettings();
        QueueAvatarLoad();
        StatusMessage = Language.Format("Lang_MainWindowViewModel.Accounts_009", normalized);
    }

    /// <summary>从历史记录删除一个离线账号；当前名字被删除时自动切到下一个或用输入框。</summary>
    public bool RemoveOfflineAccount(AccountProfile account)
    {
        if (account.Kind != AccountKind.Offline)
            return false;

        var name = (account.Name ?? string.Empty).Trim();
        var removed = false;

        for (var i = OfflineNameHistory.Count - 1; i >= 0; i--)
        {
            if (string.Equals(OfflineNameHistory[i], name, StringComparison.OrdinalIgnoreCase))
            {
                OfflineNameHistory.RemoveAt(i);
                removed = true;
            }
        }

        if (string.Equals((PlayerName ?? string.Empty).Trim(), name, StringComparison.OrdinalIgnoreCase))
        {
            PlayerName = OfflineNameHistory.FirstOrDefault() ?? string.Empty;
            removed = true;
        }

        if (!removed)
            return false;

        RefreshAccountSelection();
        SaveSettings();
        QueueAvatarLoad();
        SetOfflineNameEditorVisible(!UseMicrosoftAccount && !HasOfflineName);
        StatusMessage = Language.Format("Lang_MainWindowViewModel.Accounts_010", name);
        return true;
    }

    /// <summary>退出指定微软账号并清除令牌，供切换账号窗口的按钮调用。</summary>
    public async Task<bool> SignOutMicrosoftAccountAsync(AccountProfile account)
    {
        if (account.Kind != AccountKind.Microsoft)
            return false;

        try
        {
            await _microsoftAuthService.SignOutAsync(account.Identifier).ConfigureAwait(true);
            MicrosoftLoginStatus = Language.Format("Lang_MainWindowViewModel.Accounts_011", account.Name);
            StatusMessage = Language.Format("Lang_MainWindowViewModel.Accounts_012", account.Name);
            await LoadMicrosoftAccountsAsync().ConfigureAwait(true);
            SaveSettings();
            return true;
        }
        catch (Exception ex)
        {
            StatusIsError = true;
            MicrosoftLoginStatus = Language.Format("Lang_MainWindowViewModel.Accounts_013", ex.Message);
            return false;
        }
    }

    private static Window? GetOwnerWindow()
        => (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
}
