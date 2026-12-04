using System.Diagnostics;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using DPL.Services.Multiplayer;
using DPL.Services;

namespace DPL.ViewModels;

/// <summary>
/// “联机”页面 ViewModel：只负责 UI 状态、命令与 Terracotta 进程管理器的衔接，
/// 不实现任何 P2P / EasyTier 逻辑。
/// </summary>
public sealed class MultiplayerViewModel : ViewModelBase
{
    private readonly TerracottaProcessManager _manager;
    private readonly Func<string> _playerNameProvider;
    private readonly Action<string> _log;

    private CancellationTokenSource? _operationCts;
    private TerracottaPhase _phase = TerracottaPhase.Idle;
    private bool _isActive;
    private bool _isHostMode = true;
    private bool _isBusy;
    private bool _isError;
    private bool _friendJoined;
    private bool _isCoreMissing;
    private bool _isCoreChecking;
    private bool _coreChecked;
    private string _statusText = Language.Get("Lang_MultiplayerViewModel_001");
    private string _statusDetail = string.Empty;
    private string _roomCode = string.Empty;
    private string _roomCodeInput = string.Empty;
    private string _serverAddress = string.Empty;
    private string _copyHint = string.Empty;
    private string _coreStatusText = Language.Get("Lang_MultiplayerViewModel_002");
    private bool _disposed;

    /// <summary>创建联机页 ViewModel。</summary>
    /// <param name="playerNameProvider">读取当前玩家名（用于 Terracotta 成员显示）。</param>
    /// <param name="log">启动器日志回调。</param>
    public MultiplayerViewModel(Func<string> playerNameProvider, Action<string> log)
    {
        _playerNameProvider = playerNameProvider;
        _log = log;
        _manager = new TerracottaProcessManager();
        _manager.StatusChanged += OnManagerStatusChanged;
        _manager.LogReceived += line => _log(line);

        SwitchToHostCommand = new RelayCommand(
            _ =>
            {
                if (CanSwitchMode)
                    IsHostMode = true;
            },
            _ => CanSwitchMode);
        SwitchToGuestCommand = new RelayCommand(
            _ =>
            {
                if (CanSwitchMode)
                    IsHostMode = false;
            },
            _ => CanSwitchMode);

        CreateRoomCommand = new AsyncRelayCommand(_ => CreateRoomAsync())
        {
            ErrorHandler = ex => SetError(ex.Message),
        };
        JoinRoomCommand = new AsyncRelayCommand(_ => JoinRoomAsync())
        {
            ErrorHandler = ex => SetError(ex.Message),
        };
        StopCommand = new AsyncRelayCommand(_ => StopAsync())
        {
            ErrorHandler = ex => SetError(ex.Message),
        };
        CopyRoomCodeCommand = new AsyncRelayCommand(_ => CopyTextAsync(RoomCode, Language.Get("Lang_MultiplayerViewModel_003")))
        {
            ErrorHandler = ex => SetError(ex.Message),
        };
        CopyServerAddressCommand = new AsyncRelayCommand(_ => CopyTextAsync(ServerAddress, Language.Get("Lang_MultiplayerViewModel_004")))
        {
            ErrorHandler = ex => SetError(ex.Message),
        };
        DownloadCoreCommand = new RelayCommand(_ => OpenUrl(TerracottaBinaryProvider.DownloadUrl));
        OpenNpcapCommand = new RelayCommand(_ => OpenUrl(TerracottaBinaryProvider.NpcapDownloadUrl));
        RefreshCoreCommand = new AsyncRelayCommand(_ => RefreshCoreAsync());
    }

    /// <summary>页面是否处于激活状态；由主 ViewModel 在切换页面时设置。</summary>
    public bool IsActive
    {
        get => _isActive;
        set
        {
            if (!SetProperty(ref _isActive, value))
                return;

            if (value)
                _ = OnShownAsync();
        }
    }

    /// <summary>当前是否为“创建房间”模式。</summary>
    public bool IsHostMode
    {
        get => _isHostMode;
        set
        {
            if (SetProperty(ref _isHostMode, value))
                OnPropertyChanged(nameof(IsGuestMode));
        }
    }

    /// <summary>当前是否为“加入房间”模式。</summary>
    public bool IsGuestMode => !IsHostMode;

    /// <summary>是否有命令正在执行。</summary>
    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(CanSwitchMode));
                OnPropertyChanged(nameof(CanCreateRoom));
                OnPropertyChanged(nameof(CanJoinRoom));
                OnPropertyChanged(nameof(CanStop));
                OnPropertyChanged(nameof(ShowStopButton));
            }
        }
    }

    /// <summary>当前状态是否错误。</summary>
    public bool IsError
    {
        get => _isError;
        private set
        {
            if (SetProperty(ref _isError, value))
            {
                OnPropertyChanged(nameof(CanCreateRoom));
                OnPropertyChanged(nameof(CanJoinRoom));
            }
        }
    }

    /// <summary>联机是否已经成功（房主房间已创建，或加入方连接成功）。</summary>
    public bool IsConnected => _phase is TerracottaPhase.HostReady or TerracottaPhase.GuestReady;

    /// <summary>是否应显示底部联机成功提示。</summary>
    public bool ShowMultiplayerHint =>
        _phase == TerracottaPhase.GuestReady ||
        (_phase == TerracottaPhase.HostReady && FriendJoined);

    /// <summary>状态文本。</summary>
    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    /// <summary>错误详情 / 进程输出。</summary>
    public string StatusDetail
    {
        get => _statusDetail;
        private set
        {
            if (SetProperty(ref _statusDetail, value))
                OnPropertyChanged(nameof(HasStatusDetail));
        }
    }

    /// <summary>是否有错误详情。</summary>
    public bool HasStatusDetail => !string.IsNullOrWhiteSpace(StatusDetail);

    /// <summary>房间码（标准 <c>U/XXXX-XXXX-XXXX-XXXX</c> 格式）。</summary>
    public string RoomCode
    {
        get => _roomCode;
        private set
        {
            if (SetProperty(ref _roomCode, value))
                OnPropertyChanged(nameof(HasRoomCode));
        }
    }

    /// <summary>是否已拿到房间码。</summary>
    public bool HasRoomCode => !string.IsNullOrWhiteSpace(RoomCode);

    /// <summary>用户输入的房间码。</summary>
    public string RoomCodeInput
    {
        get => _roomCodeInput;
        set => SetProperty(ref _roomCodeInput, value);
    }

    /// <summary>加入成功后 Terracotta 暴露的本地服务器地址。</summary>
    public string ServerAddress
    {
        get => _serverAddress;
        private set
        {
            if (SetProperty(ref _serverAddress, value))
            {
                OnPropertyChanged(nameof(HasServerAddress));
                OnPropertyChanged(nameof(ServerAddressHint));
            }
        }
    }

    /// <summary>是否已拿到本地服务器地址。</summary>
    public bool HasServerAddress => !string.IsNullOrWhiteSpace(ServerAddress);

    /// <summary>地址提示文本。</summary>
    public string ServerAddressHint => HasServerAddress
        ? Language.Format("Lang_MultiplayerViewModel_014", ServerAddress)
        : string.Empty;

    /// <summary>好友是否已加入（房主视角）。</summary>
    public bool FriendJoined
    {
        get => _friendJoined;
        private set => SetProperty(ref _friendJoined, value);
    }

    /// <summary>复制操作的临时提示。</summary>
    public string CopyHint
    {
        get => _copyHint;
        private set
        {
            if (SetProperty(ref _copyHint, value))
                OnPropertyChanged(nameof(HasCopyHint));
        }
    }

    /// <summary>是否显示复制提示。</summary>
    public bool HasCopyHint => !string.IsNullOrWhiteSpace(CopyHint);

    /// <summary>联机核心是否缺失。</summary>
    public bool IsCoreMissing
    {
        get => _isCoreMissing;
        private set => SetProperty(ref _isCoreMissing, value);
    }

    /// <summary>是否正在检查 / 部署联机核心。</summary>
    public bool IsCoreChecking
    {
        get => _isCoreChecking;
        private set => SetProperty(ref _isCoreChecking, value);
    }

    /// <summary>联机核心状态文本。</summary>
    public string CoreStatusText
    {
        get => _coreStatusText;
        private set => SetProperty(ref _coreStatusText, value);
    }

    /// <summary>是否允许切换创建 / 加入模式。</summary>
    public bool CanSwitchMode => !IsBusy && _phase == TerracottaPhase.Idle;

    /// <summary>是否可以创建房间。</summary>
    public bool CanCreateRoom => !IsBusy && (!IsRunning || IsError);

    /// <summary>是否可以加入房间。</summary>
    public bool CanJoinRoom => !IsBusy && (!IsRunning || IsError);

    /// <summary>是否可以停止联机。</summary>
    public bool CanStop => IsRunning || IsBusy;

    /// <summary>当前是否有联机进程（或处于非空闲状态）。</summary>
    public bool IsRunning => _phase != TerracottaPhase.Idle;

    /// <summary>是否显示“停止联机”按钮。</summary>
    public bool ShowStopButton => IsRunning || IsBusy;

    /// <summary>是否已连接到房间。</summary>
    public bool IsRoomReady => _phase is TerracottaPhase.HostReady or TerracottaPhase.GuestReady;

    /// <summary>是否为加入方连接成功。</summary>
    public bool IsGuestReady => _phase == TerracottaPhase.GuestReady;

    /// <summary>是否为房主房间已建立。</summary>
    public bool IsHostReady => _phase == TerracottaPhase.HostReady;

    /// <summary>切换到创建房间模式。</summary>
    public ICommand SwitchToHostCommand { get; }

    /// <summary>切换到加入房间模式。</summary>
    public ICommand SwitchToGuestCommand { get; }

    /// <summary>创建房间。</summary>
    public ICommand CreateRoomCommand { get; }

    /// <summary>加入房间。</summary>
    public ICommand JoinRoomCommand { get; }

    /// <summary>停止联机。</summary>
    public ICommand StopCommand { get; }

    /// <summary>复制房间码。</summary>
    public ICommand CopyRoomCodeCommand { get; }

    /// <summary>复制服务器地址。</summary>
    public ICommand CopyServerAddressCommand { get; }

    /// <summary>打开联机核心下载页。</summary>
    public ICommand DownloadCoreCommand { get; }

    /// <summary>打开 Npcap 下载页。</summary>
    public ICommand OpenNpcapCommand { get; }

    /// <summary>重新检查联机核心。</summary>
    public ICommand RefreshCoreCommand { get; }

    /// <summary>页面首次显示时检查联机核心是否可用。</summary>
    public async Task OnShownAsync()
    {
        if (_coreChecked || _disposed)
            return;

        _coreChecked = true;
        await RefreshCoreAsync().ConfigureAwait(true);
    }

    /// <summary>重新检查 / 部署联机核心。</summary>
    public async Task RefreshCoreAsync()
    {
        if (IsCoreChecking || _disposed)
            return;

        IsCoreChecking = true;
        CoreStatusText = Language.Get("Lang_MultiplayerViewModel_002");
        try
        {
            var available = await Task.Run(() => TerracottaBinaryProvider.EnsureInstalledAsync())
                .ConfigureAwait(true);

            IsCoreMissing = !available;
            CoreStatusText = available
                ? Language.Format("Lang_MultiplayerViewModel_015", TerracottaBinaryProvider.BinaryPath)
                : Language.Get("Lang_MultiplayerView_006");
        }
        catch (Exception ex)
        {
            IsCoreMissing = true;
            CoreStatusText = Language.Get("Lang_MultiplayerViewModel_005") + ex.Message;
        }
        finally
        {
            IsCoreChecking = false;
        }
    }

    private async Task CreateRoomAsync()
    {
        if (!CanCreateRoom)
            return;

        if (IsCoreMissing)
            await RefreshCoreAsync().ConfigureAwait(true);

        if (IsCoreMissing)
        {
            SetError(Language.Get("Lang_MultiplayerView_006"));
            return;
        }

        ResetForStart();
        IsBusy = true;
        _operationCts?.Dispose();
        _operationCts = new CancellationTokenSource();

        try
        {
            StatusText = Language.Get("Lang_MultiplayerViewModel_006");
            await _manager.StartHostAsync(_playerNameProvider(), _operationCts.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            StatusText = Language.Get("Lang_MultiplayerViewModel_007");
        }
        catch (TerracottaBinaryMissingException ex)
        {
            IsCoreMissing = true;
            SetError(ex.Message, ex.Detail);
        }
        catch (Exception ex)
        {
            SetError(ex.Message, (ex as TerracottaException)?.Detail);
        }
        finally
        {
            IsBusy = false;
            _operationCts?.Dispose();
            _operationCts = null;
        }
    }

    private async Task JoinRoomAsync()
    {
        if (!CanJoinRoom)
            return;

        var normalized = TerracottaProcessManager.NormalizeRoomCode(RoomCodeInput);
        if (normalized is null)
        {
            SetError(Language.Get("Lang_MultiplayerViewModel_008"));
            return;
        }

        if (IsCoreMissing)
            await RefreshCoreAsync().ConfigureAwait(true);

        if (IsCoreMissing)
        {
            SetError(Language.Get("Lang_MultiplayerView_006"));
            return;
        }

        ResetForStart();
        RoomCode = TerracottaProcessManager.FormatRoomCode(normalized) ?? string.Empty;
        IsBusy = true;
        _operationCts?.Dispose();
        _operationCts = new CancellationTokenSource();

        try
        {
            StatusText = Language.Get("Lang_MultiplayerViewModel_006");
            await _manager
                .StartGuestAsync(normalized, _playerNameProvider(), _operationCts.Token)
                .ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            StatusText = Language.Get("Lang_MultiplayerViewModel_009");
        }
        catch (TerracottaBinaryMissingException ex)
        {
            IsCoreMissing = true;
            SetError(ex.Message, ex.Detail);
        }
        catch (Exception ex)
        {
            SetError(ex.Message, (ex as TerracottaException)?.Detail);
        }
        finally
        {
            IsBusy = false;
            _operationCts?.Dispose();
            _operationCts = null;
        }
    }

    private async Task StopAsync()
    {
        _operationCts?.Cancel();
        IsBusy = true;

        try
        {
            await _manager.StopAsync().ConfigureAwait(true);
            ResetUi();
        }
        catch (Exception ex)
        {
            SetError(ex.Message, (ex as TerracottaException)?.Detail);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void ResetForStart()
    {
        IsError = false;
        StatusDetail = string.Empty;
        RoomCode = string.Empty;
        ServerAddress = string.Empty;
        FriendJoined = false;
        CopyHint = string.Empty;
    }

    private void ResetUi()
    {
        _phase = TerracottaPhase.Idle;
        IsError = false;
        StatusText = Language.Get("Lang_MultiplayerViewModel_001");
        StatusDetail = string.Empty;
        RoomCode = string.Empty;
        ServerAddress = string.Empty;
        FriendJoined = false;
        CopyHint = string.Empty;
        NotifyPhaseProperties();
    }

    private void SetError(string message, string? detail = null)
    {
        StatusText = string.IsNullOrWhiteSpace(message) ? Language.Get("Lang_MultiplayerViewModel_010") : message;
        StatusDetail = detail ?? string.Empty;
        IsError = true;
    }

    private void OnManagerStatusChanged(TerracottaStatus status)
    {
        if (_disposed)
            return;

        Dispatcher.UIThread.Post(() => ApplyStatus(status), DispatcherPriority.Background);
    }

    private void ApplyStatus(TerracottaStatus status)
    {
        if (_disposed)
            return;

        _phase = status.Phase;
        StatusText = status.Message;

        if (status.Detail is not null)
            StatusDetail = status.Detail;
        else if (status.Phase is TerracottaPhase.Idle or TerracottaPhase.HostReady or TerracottaPhase.GuestReady)
            StatusDetail = string.Empty;

        if (!string.IsNullOrWhiteSpace(status.RoomCode))
            RoomCode = status.RoomCode!;

        if (!string.IsNullOrWhiteSpace(status.ServerAddress))
            ServerAddress = status.ServerAddress!;

        if (status.Phase == TerracottaPhase.HostReady)
            FriendJoined = status.FriendJoined;

        if (status.Phase == TerracottaPhase.Idle)
        {
            RoomCode = string.Empty;
            ServerAddress = string.Empty;
            FriendJoined = false;
            CopyHint = string.Empty;
        }

        IsError = status.Phase == TerracottaPhase.Failed;
        NotifyPhaseProperties();
    }

    private void NotifyPhaseProperties()
    {
        OnPropertyChanged(nameof(IsConnected));
        OnPropertyChanged(nameof(ShowMultiplayerHint));
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(CanSwitchMode));
        OnPropertyChanged(nameof(CanCreateRoom));
        OnPropertyChanged(nameof(CanJoinRoom));
        OnPropertyChanged(nameof(CanStop));
        OnPropertyChanged(nameof(ShowStopButton));
        OnPropertyChanged(nameof(IsRoomReady));
        OnPropertyChanged(nameof(IsHostReady));
        OnPropertyChanged(nameof(IsGuestReady));
    }

    private async Task CopyTextAsync(string text, string successText)
    {
        if (string.IsNullOrWhiteSpace(text))
            return;

        var window = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)
            ?.MainWindow;
        var clipboard = window?.Clipboard;
        if (clipboard is null)
        {
            SetError(Language.Get("Lang_MultiplayerViewModel_011"));
            return;
        }

        try
        {
            await clipboard.SetTextAsync(text);
            CopyHint = successText;

            await Task.Delay(1500);
            if (CopyHint == successText)
                CopyHint = string.Empty;
        }
        catch (Exception ex)
        {
            SetError(Language.Get("Lang_MultiplayerViewModel_012") + ex.Message);
        }
    }

    private void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            SetError(Language.Get("Lang_MultiplayerViewModel_013") + ex.Message);
        }
    }

    /// <summary>窗口退出时同步停止联机进程，避免留下孤儿进程。</summary>
    public void Shutdown()
    {
        if (_disposed)
            return;

        _disposed = true;
        try
        {
            _operationCts?.Cancel();
            _manager.StopAsync().GetAwaiter().GetResult();
        }
        catch (Exception)
        {
            // 退出阶段不抛异常。
        }
        finally
        {
            _operationCts?.Dispose();
            _operationCts = null;
            _manager.Dispose();
        }
    }
}
