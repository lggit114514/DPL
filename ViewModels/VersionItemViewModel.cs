using System.Windows.Input;
using Avalonia.Media;
using DPL.Models;
using DPL.Services;

namespace DPL.ViewModels;

/// <summary>
/// 版本列表中的单个条目，封装显示信息与“安装 / 启动”操作。
/// </summary>
public sealed class VersionItemViewModel : ViewModelBase
{
    private readonly Func<bool>? _canLaunchNow;
    private readonly Func<bool>? _canOpenInstallNow;
    private bool _isInstalled;
    private bool _isBusy;
    private bool _isFavorite;
    private string _statusText = string.Empty;

    /// <summary>
    /// 创建版本条目。
    /// </summary>
    /// <param name="info">版本数据模型。</param>
    /// <param name="installHandler">安装操作；为 null 表示该列表不允许安装。</param>
    /// <param name="launchHandler">启动操作；为 null 表示该列表不允许启动。</param>
    /// <param name="openFolderHandler">打开该版本文件夹的操作；为 null 表示不支持。</param>
    /// <param name="openInstallHandler">打开“安装/模组加载器选择”页面的操作；为 null 表示不支持。</param>
    /// <param name="toggleFavoriteHandler">切换收藏状态的操作；为 null 表示该条目不可收藏（例如在线列表）。</param>
    /// <param name="isFavorite">初始是否已收藏。</param>
    public VersionItemViewModel(
        MinecraftVersionInfo info,
        Func<VersionItemViewModel, Task>? installHandler,
        Func<VersionItemViewModel, Task>? launchHandler,
        Action<VersionItemViewModel>? openFolderHandler = null,
        Func<VersionItemViewModel, Task>? openInstallHandler = null,
        Action<VersionItemViewModel>? toggleFavoriteHandler = null,
        bool isFavorite = false,
        Func<bool>? canLaunchNow = null,
        Func<bool>? canOpenInstallNow = null)
    {
        _canLaunchNow = canLaunchNow;
        _canOpenInstallNow = canOpenInstallNow;
        Name = info.Name;
        Kind = info.Kind;
        ReleaseTime = info.ReleaseTime;
        _isInstalled = info.IsInstalled;
        _isFavorite = isFavorite;

        TypeText = Kind switch
        {
            GameVersionKind.Release => Language.Get("Lang_MainWindowViewModel_015"),
            GameVersionKind.Snapshot => Language.Get("Lang_MainWindowViewModel_016"),
            GameVersionKind.Old => Language.Get("Lang_MainWindowViewModel_017"),
            _ => Language.Get("Lang_SettingsView_010"),
        };

        CanInstall = installHandler is not null;
        CanLaunch = launchHandler is not null;
        CanOpenFolder = openFolderHandler is not null;
        CanOpenInstall = openInstallHandler is not null;

        InstallCommand = new AsyncRelayCommand(
            _ => installHandler is null ? Task.CompletedTask : installHandler(this));
        LaunchCommand = new AsyncRelayCommand(
            _ => launchHandler is null ? Task.CompletedTask : launchHandler(this),
            _ => IsLaunchEnabled);
        OpenFolderCommand = new RelayCommand(
            _ => openFolderHandler?.Invoke(this));
        OpenInstallCommand = new AsyncRelayCommand(
            _ => openInstallHandler is null ? Task.CompletedTask : openInstallHandler(this),
            _ => IsOpenInstallEnabled);
        ToggleFavoriteCommand = new RelayCommand(
            _ => toggleFavoriteHandler?.Invoke(this),
            _ => toggleFavoriteHandler is not null);

        CanFavorite = toggleFavoriteHandler is not null;
    }

    /// <summary>版本名称。</summary>
    public string Name { get; }

    /// <summary>版本分类。</summary>
    public GameVersionKind Kind { get; }

    /// <summary>版本发布时间。</summary>
    public DateTimeOffset ReleaseTime { get; }

    /// <summary>分类的中文名称。</summary>
    public string TypeText { get; }

    /// <summary>是否是正式版（供标签样式的类选择器使用）。</summary>
    public bool IsRelease => Kind == GameVersionKind.Release;

    /// <summary>是否是快照（供标签样式的类选择器使用）。</summary>
    public bool IsSnapshot => Kind == GameVersionKind.Snapshot;

    /// <summary>是否是远古版本（供标签样式的类选择器使用）。</summary>
    public bool IsOld => Kind == GameVersionKind.Old;

    /// <summary>发布时间的显示文本，本地无法确定的版本显示为短横线。</summary>
    public string ReleaseTimeText => ReleaseTime.Year <= 1
        ? "—"
        : ReleaseTime.LocalDateTime.ToString("yyyy-MM-dd");

    /// <summary>是否允许执行安装。</summary>
    public bool CanInstall { get; }

    /// <summary>是否允许执行启动。</summary>
    public bool CanLaunch { get; }

    /// <summary>是否支持打开该版本的文件夹。</summary>
    public bool CanOpenFolder { get; }

    /// <summary>是否支持打开“安装/模组加载器选择”页面。</summary>
    public bool CanOpenInstall { get; }

    /// <summary>该条目是否支持收藏（只有本地版本列表支持）。</summary>
    public bool CanFavorite { get; }

    /// <summary>该版本是否已收藏。</summary>
    public bool IsFavorite
    {
        get => _isFavorite;
        set
        {
            if (SetProperty(ref _isFavorite, value))
                OnPropertyChanged(nameof(FavoriteToolTip));
        }
    }

    /// <summary>爱心按钮的提示文字。</summary>
    public string FavoriteToolTip => IsFavorite ? Language.Get("Lang_VersionItemViewModel_001") : Language.Get("Lang_VersionItemViewModel_002");

    /// <summary>该版本是否已安装到本地游戏目录。</summary>
    public bool IsInstalled
    {
        get => _isInstalled;
        set
        {
            if (SetProperty(ref _isInstalled, value))
            {
                OnPropertyChanged(nameof(InstallButtonVisible));
                OnPropertyChanged(nameof(LaunchButtonVisible));
                OnPropertyChanged(nameof(OpenFolderVisible));
                NotifyLaunchAvailabilityChanged();
            }
        }
    }

    /// <summary>安装按钮是否可见（未安装且允许安装）。</summary>
    public bool InstallButtonVisible => CanInstall && !IsInstalled;

    /// <summary>启动按钮是否可见（已安装且允许启动）。</summary>
    public bool LaunchButtonVisible => CanLaunch && IsInstalled;

    /// <summary>“打开版本文件夹”按钮是否可见（已安装且支持打开）。</summary>
    public bool OpenFolderVisible => CanOpenFolder && IsInstalled;

    /// <summary>该条目是否正在执行安装或启动操作。</summary>
    public bool IsBusy
    {
        get => _isBusy;
        set
        {
            if (SetProperty(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(IsIdle));
                NotifyLaunchAvailabilityChanged();
            }
        }
    }

    /// <summary>是否处于空闲状态（该卡片自身没有任务）。</summary>
    public bool IsIdle => !IsBusy;

    /// <summary>
    /// 当前这张卡片能否启动。只由本卡片的 IsBusy/IsInstalled 和启动协调器
    /// （同一时间只允许一个游戏进程）决定，不绑定外层的列表加载 IsBusy。
    /// </summary>
    public bool IsLaunchEnabled =>
        CanLaunch &&
        IsInstalled &&
        !IsBusy &&
        (_canLaunchNow?.Invoke() ?? true);

    /// <summary>在线列表卡片当前能否进入安装页。</summary>
    public bool IsOpenInstallEnabled =>
        CanOpenInstall &&
        !IsBusy &&
        (_canOpenInstallNow?.Invoke() ?? true);

    /// <summary>通知卡片刷新启动 / 安装按钮的可用状态。</summary>
    public void NotifyLaunchAvailabilityChanged()
    {
        OnPropertyChanged(nameof(IsLaunchEnabled));
        OnPropertyChanged(nameof(IsOpenInstallEnabled));
        (LaunchCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (OpenInstallCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
    }

    /// <summary>条目上的状态提示文字，例如“下载中…”。</summary>
    public string StatusText
    {
        get => _statusText;
        set
        {
            if (SetProperty(ref _statusText, value))
                OnPropertyChanged(nameof(HasStatusText));
        }
    }

    /// <summary>是否存在状态提示文字。</summary>
    public bool HasStatusText => !string.IsNullOrEmpty(StatusText);

    /// <summary>安装命令。</summary>
    public ICommand InstallCommand { get; }

    /// <summary>启动命令。</summary>
    public ICommand LaunchCommand { get; }

    /// <summary>打开该版本所在文件夹的命令。</summary>
    public ICommand OpenFolderCommand { get; }

    /// <summary>打开“安装/模组加载器选择”页面的命令。</summary>
    public ICommand OpenInstallCommand { get; }

    /// <summary>切换收藏状态的命令。</summary>
    public ICommand ToggleFavoriteCommand { get; }
}
