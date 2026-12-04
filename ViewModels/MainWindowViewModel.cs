using System.Collections.ObjectModel;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using DPL.Models;
using DPL.Services;
using DPL.Services.Modpacks;
using DPL.Services.Mods;
using DPL.Services.ResourcePacks;
using DPL.Views;

namespace DPL.ViewModels;

/// <summary>
/// 主窗口的 ViewModel：负责页面切换、版本列表、下载进度与启动流程的协调。
/// </summary>
public sealed partial class MainWindowViewModel : ViewModelBase
{
    private readonly ISettingsService _settingsService;
    private readonly IMinecraftService _minecraftService;
    private readonly IMicrosoftAuthService _microsoftAuthService;
    private readonly IFabricApiService _fabricApiService;
    private readonly LauncherSettings _settings;
    private readonly IProgress<InstallProgressInfo> _installProgress;
    private readonly JavaRuntimeManager _javaRuntimeManager;
    private readonly DownloadManagerService _downloadManager;

    private CancellationTokenSource? _activeCts;

    private int _currentPageIndex;
    private string _gameDirectory;
    private string _versionsDirectory;
    private string _playerName;
    private string _javaPath;
    private string _javaRuntimeDirectory;
    private bool _autoDownloadJava;
    private int _maxMemoryMb;
    private int _downloadThreadCount = 8;
    private bool _checkFilesBeforeLaunch;
    private bool _useVersionIsolation;
    private bool _statusIsError;
    private JavaCandidate? _selectedJava;
    private VersionItemViewModel? _selectedLocalVersion;
    private int _selectedTypeFilterIndex = 1;
    private string _searchText = string.Empty;
    private bool _isFavoriteSectionExpanded = true;
    private bool _isAllSectionExpanded = true;
    private string _statusMessage = Language.Get("Lang_MainWindowViewModel_001");
    private string _installStageText = string.Empty;
    private string _installSizeText = string.Empty;
    private string _installSpeedText = string.Empty;
    private long _lastInstallBytes;
    private DateTime _lastInstallSpeedAt = DateTime.UtcNow;
    private string _installFileText = string.Empty;
    private double _installPercent;
    private bool _isInstalling;
    private bool _isBusy;
    private bool _isGameRunning;
    private bool _isLaunchInProgress;
    private bool _useMicrosoftAccount;
    private bool _isOfflineNameEditorVisible;
    private string _microsoftAccountId = string.Empty;
    private AccountProfile? _selectedMicrosoftAccount;
    private AccountProfile? _selectedAccount;
    private bool _isMicrosoftLoggingIn;
    private string _microsoftLoginStatus = Language.Get("Lang_MainWindowViewModel_002");

    private string _curseForgeApiKey = string.Empty;
    private int _themeIndex;

    private VersionItemViewModel? _installTargetVersion;
    private ModLoaderKind _selectedLoaderKind = ModLoaderKind.Fabric;
    private bool _isLoaderLoading;
    private bool _loaderSupported;
    private string _loaderStatusText = string.Empty;
    private ModLoaderVersionInfo? _selectedLoaderVersion;
    private bool _includeFabricApi = true;
    private bool _isFabricApiLoading;
    private string _fabricApiStatusText = string.Empty;
    private FabricApiRelease? _recommendedFabricApi;

    private string _installVersionName = string.Empty;
    private string? _autoInstallName;
    private string _installNameError = string.Empty;
    private bool _isInstallNameValid;

    /// <summary>加载器查询代号：每次切换加载器 +1，用于丢弃过期的查询结果。</summary>
    private int _loaderQueryGeneration;

    /// <summary>版本名称中不允许出现的字符（跨平台统一限制）。</summary>
    private static readonly char[] InvalidInstallVersionChars =
    {
        '\\', '/', ':', '*', '?', '"', '<', '>', '|',
    };

    /// <summary>文件路径比较：Windows 忽略大小写，macOS/Linux 区分大小写。</summary>
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>
    /// 创建主窗口 ViewModel 并加载本地设置。
    /// </summary>
    /// <param name="settingsService">设置读写服务。</param>
    /// <param name="minecraftService">Minecraft 核心服务。</param>
    /// <param name="microsoftAuthService">微软正版登录服务。</param>
    /// <param name="fabricApiService">Fabric API 模组下载服务。</param>
    /// <param name="downloadManager">全局下载任务管理器；为空时使用应用单例。</param>
    public MainWindowViewModel(
        ISettingsService settingsService,
        IMinecraftService minecraftService,
        IMicrosoftAuthService microsoftAuthService,
        IFabricApiService fabricApiService,
        DownloadManagerService? downloadManager = null)
    {
        _settingsService = settingsService;
        _minecraftService = minecraftService;
        _microsoftAuthService = microsoftAuthService;
        _fabricApiService = fabricApiService;
        _downloadManager = downloadManager ?? DownloadManagerService.Instance;

        _settings = settingsService.Load();

        // 便携目录创建失败并回退到系统目录时，把提示写进启动器日志。
        if (!string.IsNullOrWhiteSpace(_settingsService.LastWarning))
            AppendAppLog("[DPL] " + _settingsService.LastWarning);

        _minecraftService.UseGameDirectory(_settings.GameDirectory);
        _minecraftService.UseVersionsDirectory(_settings.VersionsDirectory);

        _gameDirectory = _settings.GameDirectory;
        _versionsDirectory = _settings.VersionsDirectory;
        _playerName = _settings.PlayerName;
        _offlineSkinMode = _settings.OfflineSkinMode;
        _offlineSkinMojangId = _settings.OfflineSkinMojangId ?? string.Empty;
        _offlineSkinCustomPath = _settings.OfflineSkinCustomPath ?? string.Empty;
        _javaPath = _settings.JavaPath;
        _javaRuntimeDirectory = string.IsNullOrWhiteSpace(_settings.JavaRuntimeDirectory)
            ? GetDefaultJavaRuntimeDirectory()
            : _settings.JavaRuntimeDirectory.Trim().Trim('"');
        _autoDownloadJava = _settings.AutoDownloadJava;
        _maxMemoryMb = _settings.MaxMemoryMb;
        _minecraftService.UseJavaRuntimeDirectory(_javaRuntimeDirectory);
        _downloadThreadCount = Math.Clamp(_settings.DownloadThreadCount, 1, 32);
        _checkFilesBeforeLaunch = _settings.CheckFilesBeforeLaunch;
        _useVersionIsolation = _settings.UseVersionIsolation;
        _useMicrosoftAccount = _settings.UseMicrosoftAccount;
        _microsoftAccountId = _settings.MicrosoftAccountId ?? string.Empty;
        _curseForgeApiKey = _settings.CurseForgeApiKey ?? string.Empty;
        _themeIndex = ThemeManager.IndexOf(_settings.Theme);
        ThemeManager.Apply(_settings.Theme);

        foreach (var name in _settings.OfflineNameHistory ?? new List<string>())
            OfflineNameHistory.Add(name);

        _installProgress = new UiProgress<InstallProgressInfo>(OnInstallProgressChanged);

        // 下载管理页观察全局单例的任务集合；入口只有右下角悬浮球，不再自动跳转。
        DownloadManager = new DownloadManagerViewModel(_downloadManager, () => CurrentPageIndex = 0);

        // Java 运行时自动管理：检测、下载、解压、递归定位 bin/java。
        _javaRuntimeManager = new JavaRuntimeManager(() => JavaRuntimeDirectory);
        _javaRuntimeManager.LogWritten += AppendAppLog;

        // NeoForge 官方源在国内经常连不上，下载会自动切换镜像；这里把每次尝试写进日志面板方便排查。
        MirrorHttpHandler.LogWritten += AppendMirrorLog;

        // ---------- 模组加载器安装页：加载器选项与命令 ----------
        LoaderOptions.Add(new LoaderOptionViewModel(
            ModLoaderKind.Vanilla, Language.Get("Lang_MainWindowViewModel_003"), string.Empty,
            Language.Get("Lang_MainWindowViewModel_004"),
            new AsyncRelayCommand(_ => SelectLoaderAsync(ModLoaderKind.Vanilla), _ => !IsInstalling)));
        LoaderOptions.Add(new LoaderOptionViewModel(
            ModLoaderKind.Fabric, "Fabric", Language.Get("Lang_ModLoaderInstallView_010"),
            Language.Get("Lang_MainWindowViewModel_005"),
            new AsyncRelayCommand(_ => SelectLoaderAsync(ModLoaderKind.Fabric), _ => !IsInstalling)));
        LoaderOptions.Add(new LoaderOptionViewModel(
            ModLoaderKind.Quilt, "Quilt", string.Empty,
            Language.Get("Lang_MainWindowViewModel_006"),
            new AsyncRelayCommand(_ => SelectLoaderAsync(ModLoaderKind.Quilt), _ => !IsInstalling)));
        LoaderOptions.Add(new LoaderOptionViewModel(
            ModLoaderKind.Forge, "Forge", string.Empty,
            Language.Get("Lang_MainWindowViewModel_007"),
            new AsyncRelayCommand(_ => SelectLoaderAsync(ModLoaderKind.Forge), _ => !IsInstalling)));
        LoaderOptions.Add(new LoaderOptionViewModel(
            ModLoaderKind.NeoForge, "NeoForge", string.Empty,
            Language.Get("Lang_MainWindowViewModel_008"),
            new AsyncRelayCommand(_ => SelectLoaderAsync(ModLoaderKind.NeoForge), _ => !IsInstalling)));

        StartInstallCommand = new AsyncRelayCommand(_ => StartInstallAsync())
        {
            ErrorHandler = ex =>
            {
                StatusIsError = true;
                StatusMessage = Language.Format("Lang_MainWindowViewModel_088", ex.Message);
            },
        };
        BackToDownloadListCommand = new RelayCommand(_ => ShowDownloadHub());
        RefreshLoaderOptionsCommand = CreateCommand(async _ => await SelectLoaderAsync(SelectedLoaderKind));

        ShowLocalPageCommand = new RelayCommand(_ => CurrentPageIndex = 0);
        ShowDownloadPageCommand = new RelayCommand(_ => ShowDownloadHub());
        ShowDownloadManagerCommand = new RelayCommand(_ => CurrentPageIndex = 5);
        ShowSettingsPageCommand = new RelayCommand(_ => CurrentPageIndex = 2);
        ShowResourcePackPageCommand = new AsyncRelayCommand(_ => ShowResourcePackPageAsync())
        {
            ErrorHandler = ex =>
            {
                StatusIsError = true;
                StatusMessage = Language.Format("Lang_MainWindowViewModel_089", ex.Message);
            },
        };
        ShowModsPageCommand = new AsyncRelayCommand(_ => ShowModsPageAsync())
        {
            ErrorHandler = ex =>
            {
                StatusIsError = true;
                StatusMessage = Language.Format("Lang_MainWindowViewModel_090", ex.Message);
            },
        };

        InitializeMultiplayer();

        // 模组下载页：目标实例取自“本地启动”页当前选中的版本。
        ModBrowser = new ModBrowserViewModel(
            () => ModTargetResolver.Resolve(_minecraftService, SelectedLocalVersion?.Name, GameDirectory),
            () => CurseForgeApiKey,
            line => AppendAppLog(line),
            () => DownloadThreadCount,
            _downloadManager);

        // 资源包下载页：独立 ViewModel / 服务链路，与模组下载完全分开。
        ResourcePackBrowser = new ResourcePackBrowserViewModel(
            () => ResourcePackTargetResolver.Resolve(_minecraftService, SelectedLocalVersion?.Name, GameDirectory),
            line => AppendAppLog(line),
            _downloadManager);

        InitializeDownloadHub();
        InitializeAccountUi();

        RefreshLocalVersionsCommand = CreateCommand(_ => RefreshLocalVersionsAsync());
        RefreshOnlineVersionsCommand = CreateCommand(_ => RefreshOnlineVersionsAsync());
        ToggleFavoriteSectionCommand = new RelayCommand(
            _ => IsFavoriteSectionExpanded = !IsFavoriteSectionExpanded);
        ToggleAllSectionCommand = new RelayCommand(
            _ => IsAllSectionExpanded = !IsAllSectionExpanded);
        CancelInstallCommand = new RelayCommand(_ => CancelActiveOperation(), _ => IsInstalling);
        SaveSettingsCommand = new RelayCommand(_ => SaveSettings(withFeedback: true));

        BrowseGameDirectoryCommand = CreateCommand(async _ => await BrowseGameDirectoryAsync());
        BrowseJavaCommand = CreateCommand(async _ => await BrowseJavaAsync());
        BrowseJavaRuntimeDirectoryCommand = CreateCommand(async _ => await BrowseJavaRuntimeDirectoryAsync());
        AutoDetectJavaCommand = CreateCommand(async _ => await RefreshJavaCandidatesAsync());
        OpenGameDirectoryCommand = new RelayCommand(_ => OpenGameDirectory());
        UseDefaultGameDirectoryCommand = CreateCommand(async _ =>
            await ChangeGameDirectoryAsync(MinecraftPathDefault));

        BrowseVersionsDirectoryCommand = CreateCommand(async _ => await BrowseVersionsDirectoryAsync());
        UseDefaultVersionsDirectoryCommand = CreateCommand(async _ =>
            await ChangeVersionsDirectoryAsync(string.Empty));
        OpenVersionsDirectoryCommand = new RelayCommand(_ => OpenVersionsDirectory());
        OpenSelectedVersionFolderCommand = new RelayCommand(_ => OpenVersionFolder(SelectedLocalVersion?.Name),
            _ => SelectedLocalVersion is not null);

        ClearLogCommand = new RelayCommand(_ => GameLogs.Clear());
        ClearAppLogCommand = new RelayCommand(_ => AppLogs.Clear());

        // ---------- 账号相关命令 ----------
        LoginMicrosoftCommand = new AsyncRelayCommand(_ => LoginMicrosoftAsync())
        {
            ErrorHandler = ex =>
            {
                StatusIsError = true;
                MicrosoftLoginStatus = Language.Format("Lang_MainWindowViewModel_091", ex.Message);
                StatusMessage = Language.Format("Lang_MainWindowViewModel_092", ex.Message);
            },
        };
        SignOutMicrosoftCommand = CreateCommand(async _ => await SignOutMicrosoftAsync());
        SelectOfflineAccountCommand = new RelayCommand(_ => UseMicrosoftAccount = false);
        SelectMicrosoftAccountCommand = new RelayCommand(_ => UseMicrosoftAccount = true);
        RefreshMicrosoftAccountsCommand = CreateCommand(async _ => await LoadMicrosoftAccountsAsync());
        ClearOfflineHistoryCommand = new RelayCommand(_ => ClearOfflineHistory());
        OpenAccountsFileFolderCommand = new RelayCommand(_ => OpenAccountsFolder());
        OpenLogsFolderCommand = new RelayCommand(_ => OpenLogsFolder());

        MinimizeWindowCommand = new RelayCommand(_ => MinimizeRequested?.Invoke());
        MaximizeWindowCommand = new RelayCommand(_ => MaximizeRequested?.Invoke());
        CloseWindowCommand = new RelayCommand(_ => CloseRequested?.Invoke());

        // 启动命令不能受“读取列表 / 获取在线清单”这类忙碌状态影响，
        // 否则用户在列表加载期间点“启动”就会出现“按钮点了没反应”的现象。
        // 真正的冲突（已在启动 / 正在安装）由 LaunchVersionAsync 内部判断并给出提示。
        LaunchSelectedCommand = new AsyncRelayCommand(_ => LaunchVersionAsync(SelectedLocalVersion))
        {
            ErrorHandler = ex =>
            {
                StatusIsError = true;
                StatusMessage = Language.Format("Lang_MainWindowViewModel_093", ex.Message);
            },
        };
    }

    #region 页面状态

    /// <summary>当前页面索引：0 = 本地启动，1 = 下载中心，2 = 设置，3 = 加载器安装，5 = 下载管理，6 = 联机。</summary>
    public int CurrentPageIndex
    {
        get => _currentPageIndex;
        set
        {
            if (SetProperty(ref _currentPageIndex, value))
            {
                OnPropertyChanged(nameof(IsLocalPage));
                OnPropertyChanged(nameof(IsDownloadPage));
                OnPropertyChanged(nameof(IsSettingsPage));
                OnPropertyChanged(nameof(IsInstallPage));
                OnPropertyChanged(nameof(IsDownloadManagerPage));
                OnPropertyChanged(nameof(IsMultiplayerPage));
                OnPropertyChanged(nameof(IsNavPage));
                OnPropertyChanged(nameof(NavIndicatorMargin));

                NotifyDownloadState();
                SyncDownloadActivation();

                if (Multiplayer is not null)
                    Multiplayer.IsActive = value == 6;
            }
        }
    }

    /// <summary>当前页面是否属于侧边栏导航（安装、下载管理页没有对应导航项）。</summary>
    public bool IsNavPage => CurrentPageIndex is 0 or 1 or 2 or 6;

    /// <summary>
    /// 侧边栏高亮滑块的唯一位置来源。
    /// 用单个属性一次性给出目标位移，避免四个 Classes 绑定先后变化时
    /// 短暂落到“无选中项”的 0 位置。
    /// </summary>
    public Thickness NavIndicatorMargin => new(
        0,
        CurrentPageIndex switch
        {
            0 => 0,    // 本地启动
            1 => 92,   // 下载中心
            2 => 138,  // 设置
            6 => 46,   // 联机
            _ => 0,
        },
        0,
        0);

    /// <summary>是否处于“本地启动”页面。</summary>
    public bool IsLocalPage => CurrentPageIndex == 0;

    /// <summary>是否处于“下载中心”页面。</summary>
    public bool IsDownloadPage => CurrentPageIndex == 1;

    /// <summary>是否处于“设置”页面。</summary>
    public bool IsSettingsPage => CurrentPageIndex == 2;

    /// <summary>是否处于“选择模组加载器并安装”页面。</summary>
    public bool IsInstallPage => CurrentPageIndex == 3;

    /// <summary>是否处于“下载管理”页面。</summary>
    public bool IsDownloadManagerPage => CurrentPageIndex == 5;

    /// <summary>下载管理页的 ViewModel。</summary>
    public DownloadManagerViewModel DownloadManager { get; }

    /// <summary>兼容旧代码：下载中心当前是否显示模组页。</summary>
    public bool IsModsPage => IsDownloadPage && DownloadSubPage == DownloadSubPageKind.Mod;

    /// <summary>兼容旧代码：下载中心当前是否显示资源包页。</summary>
    public bool IsResourcePackPage =>
        IsDownloadPage && DownloadSubPage == DownloadSubPageKind.ResourcePack;

    /// <summary>是否处于“联机”页面。</summary>
    public bool IsMultiplayerPage => CurrentPageIndex == 6;

    #endregion

    #region 模组加载器安装

    /// <summary>
    /// 可选的模组加载器卡片（原版 / Fabric / Quilt）。
    /// </summary>
    public ObservableCollection<LoaderOptionViewModel> LoaderOptions { get; } = new();

    /// <summary>
    /// 当前加载器可选的版本列表。
    /// </summary>
    public ObservableCollection<ModLoaderVersionInfo> LoaderVersions { get; } = new();

    /// <summary>当前正在安装的 Minecraft 版本条目。</summary>
    public VersionItemViewModel? InstallTargetVersion
    {
        get => _installTargetVersion;
        private set
        {
            if (!SetProperty(ref _installTargetVersion, value))
                return;

            OnPropertyChanged(nameof(InstallTargetVersionName));
            OnPropertyChanged(nameof(InstallPageTitle));
            OnPropertyChanged(nameof(InstallPageSubtitle));
            OnPropertyChanged(nameof(InstallSummaryText));
        }
    }

    /// <summary>目标 Minecraft 版本号。</summary>
    public string InstallTargetVersionName => _installTargetVersion?.Name ?? "—";

    /// <summary>安装页标题。</summary>
    public string InstallPageTitle => Language.Format("Lang_MainWindowViewModel_094", InstallTargetVersionName);

    /// <summary>安装页副标题。</summary>
    public string InstallPageSubtitle =>
        Language.Get("Lang_MainWindowViewModel_009");

    /// <summary>
    /// 自定义版本（实例）名称，也就是 versions 下的文件夹名。
    /// 默认按“原版版本号-加载器”生成，用户可修改。
    /// </summary>
    public string InstallVersionName
    {
        get => _installVersionName;
        set
        {
            if (!SetProperty(ref _installVersionName, value ?? string.Empty))
                return;

            ValidateInstallVersionName();
        }
    }

    /// <summary>版本名称校验失败时的提示；为空表示名称可用。</summary>
    public string InstallNameError
    {
        get => _installNameError;
        private set
        {
            if (SetProperty(ref _installNameError, value))
                OnPropertyChanged(nameof(HasInstallNameError));
        }
    }

    /// <summary>是否显示版本名称错误提示。</summary>
    public bool HasInstallNameError => !string.IsNullOrWhiteSpace(InstallNameError);

    /// <summary>版本名称是否通过校验（非空、无非法字符、未与已有实例重名）。</summary>
    public bool IsInstallNameValid
    {
        get => _isInstallNameValid;
        private set
        {
            if (SetProperty(ref _isInstallNameValid, value))
                OnPropertyChanged(nameof(CanStartInstall));
        }
    }

    /// <summary>当前选中的加载器类型。</summary>
    public ModLoaderKind SelectedLoaderKind
    {
        get => _selectedLoaderKind;
        private set
        {
            if (!SetProperty(ref _selectedLoaderKind, value))
                return;

            OnPropertyChanged(nameof(IsVanillaLoaderSelected));
            OnPropertyChanged(nameof(IsLoaderVersionVisible));
            OnPropertyChanged(nameof(IsFabricApiCardVisible));
            OnPropertyChanged(nameof(IsForgeLikeLoaderSelected));
            OnPropertyChanged(nameof(SelectedLoaderName));
            OnPropertyChanged(nameof(InstallSummaryText));
            OnPropertyChanged(nameof(CanStartInstall));

            foreach (var option in LoaderOptions)
                option.IsSelected = option.Kind == value;
        }
    }

    /// <summary>是否选择了原版（不安装加载器）。</summary>
    public bool IsVanillaLoaderSelected => SelectedLoaderKind == ModLoaderKind.Vanilla;

    /// <summary>是否需要选择加载器版本（原版模式下不需要）。</summary>
    public bool IsLoaderVersionVisible => SelectedLoaderKind != ModLoaderKind.Vanilla;

    /// <summary>是否显示 Fabric API 卡片（只在 Fabric 模式下显示）。</summary>
    public bool IsFabricApiCardVisible => SelectedLoaderKind == ModLoaderKind.Fabric;

    /// <summary>是否选择了需要运行官方安装器的加载器（Forge / NeoForge）。</summary>
    public bool IsForgeLikeLoaderSelected =>
        SelectedLoaderKind is ModLoaderKind.Forge or ModLoaderKind.NeoForge;

    /// <summary>当前加载器的显示名称。</summary>
    public string SelectedLoaderName => SelectedLoaderKind switch
    {
        ModLoaderKind.Fabric => "Fabric",
        ModLoaderKind.Quilt => "Quilt",
        ModLoaderKind.Forge => "Forge",
        ModLoaderKind.NeoForge => "NeoForge",
        _ => Language.Get("Lang_MainWindowViewModel_010"),
    };

    /// <summary>是否正在加载加载器版本列表。</summary>
    public bool IsLoaderLoading
    {
        get => _isLoaderLoading;
        private set
        {
            if (SetProperty(ref _isLoaderLoading, value))
                OnPropertyChanged(nameof(InstallSummaryText));
        }
    }

    /// <summary>当前选择是否受支持（该 Minecraft 版本有对应的加载器）。</summary>
    public bool LoaderSupported
    {
        get => _loaderSupported;
        private set
        {
            if (!SetProperty(ref _loaderSupported, value))
                return;

            OnPropertyChanged(nameof(InstallSummaryText));
            OnPropertyChanged(nameof(CanStartInstall));
        }
    }

    /// <summary>加载器版本列表的提示信息。</summary>
    public string LoaderStatusText
    {
        get => _loaderStatusText;
        private set => SetProperty(ref _loaderStatusText, value);
    }

    /// <summary>当前选中的加载器版本。</summary>
    public ModLoaderVersionInfo? SelectedLoaderVersion
    {
        get => _selectedLoaderVersion;
        set
        {
            if (!SetProperty(ref _selectedLoaderVersion, value))
                return;

            OnPropertyChanged(nameof(InstallSummaryText));
            OnPropertyChanged(nameof(CanStartInstall));
        }
    }

    /// <summary>是否已获取到可用的加载器版本。</summary>
    public bool HasLoaderVersions => LoaderVersions.Count > 0;

    /// <summary>是否自动一起安装 Fabric API。</summary>
    public bool IncludeFabricApi
    {
        get => _includeFabricApi;
        set
        {
            if (SetProperty(ref _includeFabricApi, value))
                OnPropertyChanged(nameof(InstallSummaryText));
        }
    }

    /// <summary>是否推荐到了可用的 Fabric API 版本（决定卡片能否勾选）。</summary>
    public bool CanIncludeFabricApi => _recommendedFabricApi is not null;

    /// <summary>Fabric API 的推荐版本文字。</summary>
    public string FabricApiVersionText => _recommendedFabricApi?.DisplayText ?? Language.Get("Lang_MainWindowViewModel_011");

    /// <summary>Fabric API 卡片的状态提示。</summary>
    public string FabricApiStatusText
    {
        get => _fabricApiStatusText;
        private set => SetProperty(ref _fabricApiStatusText, value);
    }

    /// <summary>是否正在查询 Fabric API 版本。</summary>
    public bool IsFabricApiLoading
    {
        get => _isFabricApiLoading;
        private set => SetProperty(ref _isFabricApiLoading, value);
    }

    /// <summary>底部“将要安装什么”的汇总文字。</summary>
    public string InstallSummaryText
    {
        get
        {
            if (_installTargetVersion is null)
                return string.Empty;

            if (SelectedLoaderKind == ModLoaderKind.Vanilla)
                return $"将安装：{InstallTargetVersionName}（原版）";

            // 查询还没结束时先不提示“没有可用版本”，避免闪一下误导性的文字。
            if (!IsLoaderLoading && (!LoaderSupported || SelectedLoaderVersion is null))
                return Language.Format("Lang_MainWindowViewModel_095", SelectedLoaderName);

            var loaderName = SelectedLoaderName;
            var loaderVersion = SelectedLoaderVersion?.Version ?? Language.Get("Lang_MainWindowViewModel_012");
            var fabricApiPart = SelectedLoaderKind == ModLoaderKind.Fabric && IncludeFabricApi && CanIncludeFabricApi
                ? $" + Fabric API {_recommendedFabricApi?.VersionNumber}"
                : string.Empty;

            return Language.Format("Lang_MainWindowViewModel_096", InstallTargetVersionName, loaderName, loaderVersion, fabricApiPart);
        }
    }

    /// <summary>安装按钮文字。</summary>
    public string InstallActionText => IsInstalling ? Language.Get("Lang_MainWindowViewModel_013") : Language.Get("Lang_ModpackNameDialog_007");

    /// <summary>
    /// 是否可以开始安装：版本名称必须有效，原版随时可以，
    /// 加载器需要已查询到可用版本。
    /// </summary>
    public bool CanStartInstall => !IsInstalling &&
                                   IsInstallNameValid &&
                                   (IsVanillaLoaderSelected || (LoaderSupported && SelectedLoaderVersion is not null));

    #endregion

    #region 版本列表

    /// <summary>本地已安装的全部版本（收藏 + 未收藏），供“全部版本”列表绑定。</summary>
    public ObservableCollection<VersionItemViewModel> LocalVersions { get; } = new();

    /// <summary>本地已安装且已收藏的版本列表（是 <see cref="LocalVersions"/> 的子集）。</summary>
    public ObservableCollection<VersionItemViewModel> FavoriteLocalVersions { get; } = new();

    /// <summary>从 Mojang 获取的在线版本完整列表。</summary>
    public ObservableCollection<VersionItemViewModel> OnlineVersions { get; } = new();

    /// <summary>经过搜索与筛选后的在线版本列表，供界面直接绑定。</summary>
    public ObservableCollection<VersionItemViewModel> FilteredOnlineVersions { get; } = new();

    /// <summary>当前选中的本地版本。</summary>
    public VersionItemViewModel? SelectedLocalVersion
    {
        get => _selectedLocalVersion;
        set
        {
            if (SetProperty(ref _selectedLocalVersion, value))
            {
                OnPropertyChanged(nameof(SelectedVersionText));
                OnPropertyChanged(nameof(HasSelectedVersion));
            }
        }
    }

    /// <summary>是否已选中本地版本。</summary>
    public bool HasSelectedVersion => SelectedLocalVersion is not null;

    /// <summary>底部栏显示的已选版本名称。</summary>
    public string SelectedVersionText => SelectedLocalVersion?.Name ?? Language.Get("Lang_MainWindowViewModel_014");

    /// <summary>收藏区块是否展开。</summary>
    public bool IsFavoriteSectionExpanded
    {
        get => _isFavoriteSectionExpanded;
        set
        {
            if (SetProperty(ref _isFavoriteSectionExpanded, value))
                OnPropertyChanged(nameof(FavoriteSectionMaxHeight));
        }
    }

    /// <summary>全部版本区块是否展开。</summary>
    public bool IsAllSectionExpanded
    {
        get => _isAllSectionExpanded;
        set
        {
            if (SetProperty(ref _isAllSectionExpanded, value))
                OnPropertyChanged(nameof(AllSectionMaxHeight));
        }
    }

    /// <summary>收藏区块展开后的高度上限；按条目数计算，避免固定 2000 把列表截断。</summary>
    public double FavoriteSectionMaxHeight
        => IsFavoriteSectionExpanded
            ? CalculateSectionHeight(FavoriteLocalVersions.Count)
            : 0d;

    /// <summary>全部版本区块展开后的高度上限；按全量条目数计算。</summary>
    public double AllSectionMaxHeight
        => IsAllSectionExpanded
            ? CalculateSectionHeight(LocalVersions.Count)
            : 0d;

    /// <summary>
    /// 按条目数估算展开高度。每行约 70px，这里取 88px 留足余量；
    /// 上限大于真实内容高度时不会参与布局裁剪，只会让动画更快到达完整高度。
    /// </summary>
    private static double CalculateSectionHeight(int count)
        => count <= 0 ? 0d : count * 88d + 24d;

    /// <summary>是否存在收藏的本地版本（决定收藏区块是否整体显示）。</summary>
    public bool HasFavoriteLocalVersions => FavoriteLocalVersions.Count > 0;

    /// <summary>本地列表是否为空。</summary>
    public bool HasLocalVersions => LocalVersions.Count > 0;

    /// <summary>本地列表是否为空（用于显示空状态提示）。</summary>
    public bool IsLocalListEmpty => !HasLocalVersions;

    /// <summary>在线列表是否为空。</summary>
    public bool IsOnlineListEmpty => FilteredOnlineVersions.Count == 0;

    /// <summary>在线版本数量提示文本。</summary>
    public string OnlineCountText => $"共 {FilteredOnlineVersions.Count} 个版本";

    /// <summary>收藏区块的数量提示。</summary>
    public string FavoriteCountText => Language.Format("Lang_MainWindowViewModel_097", FavoriteLocalVersions.Count);

    /// <summary>“全部版本”区块的数量提示（收藏 + 未收藏）。</summary>
    public string AllCountText => Language.Format("Lang_MainWindowViewModel_097", LocalVersions.Count);

    /// <summary>本地版本数量提示文本。</summary>
    public string LocalCountText => Language.Format("Lang_MainWindowViewModel_098", LocalVersions.Count);

    /// <summary>可用的版本类型筛选项。</summary>
    public IReadOnlyList<string> TypeFilters { get; } = [Language.Get("Lang_LocalLaunchView_008"), Language.Get("Lang_MainWindowViewModel_015"), Language.Get("Lang_MainWindowViewModel_016"), Language.Get("Lang_MainWindowViewModel_017")];

    /// <summary>当前选中的版本类型筛选索引。</summary>
    public int SelectedTypeFilterIndex
    {
        get => _selectedTypeFilterIndex;
        set
        {
            if (SetProperty(ref _selectedTypeFilterIndex, value))
                ApplyOnlineFilter();
        }
    }

    /// <summary>在线版本的搜索关键字。</summary>
    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value))
                ApplyOnlineFilter();
        }
    }

    #endregion

    #region 设置项

    /// <summary>主题下拉项（深色 / 白色 / 浅蓝毛玻璃 / 浅粉毛玻璃）。</summary>
    public ObservableCollection<string> ThemeOptions { get; } =
        new(ThemeManager.Options.Select(option => option.DisplayName));

    /// <summary>当前主题索引；切换后立即生效并写入设置。</summary>
    public int SelectedThemeIndex
    {
        get => _themeIndex;
        set
        {
            if (value < 0 || value >= ThemeOptions.Count)
                return;

            if (!SetProperty(ref _themeIndex, value))
                return;

            ThemeManager.Apply(ThemeManager.KeyAt(value));
            _settings.Theme = ThemeManager.CurrentKey;
            SaveSettings();

            OnPropertyChanged(nameof(IsGlassTheme));
            OnPropertyChanged(nameof(IsBlueGlassTheme));
            StatusMessage = $"已切换主题：{ThemeOptions[value]}";
        }
    }

    /// <summary>当前是否是毛玻璃主题（控制壁纸光晕层是否显示）。</summary>
    public bool IsGlassTheme => ThemeManager.IsGlass;

    /// <summary>当前是否是浅蓝毛玻璃主题（显示壁纸）。</summary>
    public bool IsBlueGlassTheme =>
        string.Equals(ThemeManager.CurrentKey, ThemeManager.BlueGlassKey, StringComparison.OrdinalIgnoreCase);

    /// <summary>CurseForge API Key（保存在设置文件里，不硬编码在源码中）。</summary>
    public string CurseForgeApiKey
    {
        get => _curseForgeApiKey;
        set => SetProperty(ref _curseForgeApiKey, value);
    }

    /// <summary>游戏目录（.minecraft）路径。</summary>
    public string GameDirectory
    {
        get => _gameDirectory;
        set
        {
            if (SetProperty(ref _gameDirectory, value))
                OnPropertyChanged(nameof(VersionsDirectoryText));
        }
    }

    /// <summary>
    /// 自定义版本目录（versions）路径；为空表示使用游戏目录下的 versions 目录。
    /// </summary>
    public string VersionsDirectory
    {
        get => _versionsDirectory;
        set
        {
            if (SetProperty(ref _versionsDirectory, value))
            {
                OnPropertyChanged(nameof(VersionsDirectoryText));
                OnPropertyChanged(nameof(IsCustomVersionsDirectory));
            }
        }
    }

    /// <summary>实际生效的版本目录路径（未自定义时为 &lt;游戏目录&gt;/versions）。</summary>
    public string VersionsDirectoryText => string.IsNullOrWhiteSpace(VersionsDirectory)
        ? Path.Combine(string.IsNullOrWhiteSpace(GameDirectory) ? "." : GameDirectory, "versions")
        : VersionsDirectory;

    /// <summary>是否使用了自定义版本目录。</summary>
    public bool IsCustomVersionsDirectory => !string.IsNullOrWhiteSpace(VersionsDirectory);

    /// <summary>离线会话使用的玩家名称。</summary>
    public string PlayerName
    {
        get => _playerName;
        set
        {
            if (SetProperty(ref _playerName, value))
            {
                NotifyAccountStateChanged();
                QueueAvatarLoad();
            }
        }
    }

    /// <summary>自定义 Java 路径；为空表示自动检测。</summary>
    public string JavaPath
    {
        get => _javaPath;
        set
        {
            if (SetProperty(ref _javaPath, value))
                OnPropertyChanged(nameof(JavaPathText));
        }
    }

    /// <summary>Java 路径的展示文本。</summary>
    public string JavaPathText => string.IsNullOrWhiteSpace(JavaPath) ? Language.Get("Lang_SettingsView_020") : JavaPath;

    /// <summary>Java 运行库存储目录；自动下载的 Java 会解压到该目录。</summary>
    public string JavaRuntimeDirectory
    {
        get => _javaRuntimeDirectory;
        set
        {
            var normalized = string.IsNullOrWhiteSpace(value)
                ? GetDefaultJavaRuntimeDirectory()
                : value.Trim().Trim('"');

            if (!SetProperty(ref _javaRuntimeDirectory, normalized))
                return;
        }
    }

    /// <summary>是否允许自动下载缺失的 Java。</summary>
    public bool AutoDownloadJava
    {
        get => _autoDownloadJava;
        set
        {
            if (!SetProperty(ref _autoDownloadJava, value))
                return;

            SaveSettings();
        }
    }

    private static string GetDefaultJavaRuntimeDirectory() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "DPL",
        "runtime");

    /// <summary>最大内存（MB）。</summary>
    public int MaxMemoryMb
    {
        get => _maxMemoryMb;
        set
        {
            if (!SetProperty(ref _maxMemoryMb, value))
                return;

            OnPropertyChanged(nameof(MaxMemoryMbSlider));
            OnPropertyChanged(nameof(MemoryText));
        }
    }

    /// <summary>供滑块绑定的最大内存值（double 类型）。</summary>
    public double MaxMemoryMbSlider
    {
        get => MaxMemoryMb;
        set => MaxMemoryMb = (int)Math.Round(value / 512d) * 512;
    }

    /// <summary>内存数值的展示文本。</summary>
    public string MemoryText => $"{MaxMemoryMb} MB";

    /// <summary>下载线程数（1-32）；修改后立即保存到设置。</summary>
    public int DownloadThreadCount
    {
        get => _downloadThreadCount;
        set
        {
            var clamped = Math.Clamp(value, 1, 32);
            if (!SetProperty(ref _downloadThreadCount, clamped))
                return;

            OnPropertyChanged(nameof(DownloadThreadCountSlider));
            OnPropertyChanged(nameof(DownloadThreadText));
            SaveSettings();
        }
    }

    /// <summary>供 Slider 绑定的下载线程数（double 类型）。</summary>
    public double DownloadThreadCountSlider
    {
        get => DownloadThreadCount;
        set => DownloadThreadCount = (int)Math.Round(value);
    }

    /// <summary>下载线程数的展示文本。</summary>
    public string DownloadThreadText => Language.Format("Lang_MainWindowViewModel_099", DownloadThreadCount);

    /// <summary>启动前是否校验并补全游戏文件。</summary>
    public bool CheckFilesBeforeLaunch
    {
        get => _checkFilesBeforeLaunch;
        set => SetProperty(ref _checkFilesBeforeLaunch, value);
    }

    /// <summary>
    /// 版本隔离：勾选后，如果版本文件夹内含有 mods / saves / options.txt 等文件
    /// （PCL2、HMCL 的隔离实例），就把该文件夹作为游戏目录，从而加载该版本自己的模组与存档。
    /// </summary>
    public bool UseVersionIsolation
    {
        get => _useVersionIsolation;
        set => SetProperty(ref _useVersionIsolation, value);
    }

    /// <summary>本机检测到的 Java 运行时列表（已校验可用性，不可用的会在名称后标注）。</summary>
    public ObservableCollection<JavaCandidate> JavaCandidates { get; } = new();

    /// <summary>当前选中的 Java 运行时。</summary>
    public JavaCandidate? SelectedJava
    {
        get => _selectedJava;
        set
        {
            if (SetProperty(ref _selectedJava, value) && value is not null)
                JavaPath = value.Path;
        }
    }

    /// <summary>Java 检测结果提示。</summary>
    public string JavaDetectedText =>
        JavaCandidates.Count == 0
            ? "未检测到本机安装的 Java，启动时将由 CmlLib 自动下载官方运行时"
            : $"已检测到 {JavaCandidates.Count} 个 Java，可用 {JavaCandidates.Count(c => c.IsUsable)} 个";

    /// <summary>启动时使用的 Java 路径（为空表示由服务自动解析）。</summary>
    private string? JavaPathForLaunch => string.IsNullOrWhiteSpace(JavaPath) ? null : JavaPath;

    #endregion

    #region 账号

    /// <summary>账号模式选项：索引 0 = 离线登录，1 = 微软正版登录。</summary>
    public IReadOnlyList<string> AccountModes { get; } = [Language.Get("Lang_MainWindowViewModel_018"), Language.Get("Lang_MainWindowViewModel_019")];

    /// <summary>当前账号模式索引（0 = 离线，1 = 微软正版）。</summary>
    public int AccountModeIndex
    {
        get => UseMicrosoftAccount ? 1 : 0;
        set
        {
            var useMicrosoft = value == 1;
            if (useMicrosoft == UseMicrosoftAccount)
                return;

            UseMicrosoftAccount = useMicrosoft;
            OnPropertyChanged();
            RefreshAccountSelection();

            // 记住用户的选择，下次启动仍是同一个账号模式。
            SaveSettings();
        }
    }

    /// <summary>是否使用微软正版账号（false 表示离线账号）。</summary>
    public bool UseMicrosoftAccount
    {
        get => _useMicrosoftAccount;
        set
        {
            if (!SetProperty(ref _useMicrosoftAccount, value))
                return;

            SetOfflineNameEditorVisible(!value && !HasOfflineName);
            NotifyAccountStateChanged();
            QueueAvatarLoad();
            SaveSettings();
        }
    }

    /// <summary>是否处于离线模式；两段式玻璃滑块用它决定 Thumb 停在左侧还是右侧。</summary>
    public bool IsOfflineMode => !UseMicrosoftAccount;

    /// <summary>是否处于离线账号模式（用于控制离线输入区域的显示）。</summary>
    public bool IsOfflineAccountMode => !UseMicrosoftAccount;

    /// <summary>是否处于微软正版账号模式（用于控制正版区域显示）。</summary>
    public bool IsMicrosoftAccountMode => UseMicrosoftAccount;

    /// <summary>已保存的离线账号名称历史（最近使用在前）。</summary>
    public ObservableCollection<string> OfflineNameHistory { get; } = new();

    /// <summary>下拉框选中的历史名称；选中后自动填入离线名称输入框。</summary>
    public string? SelectedHistoryName
    {
        // 该属性只用于“点一下就填入”，因此始终返回 null（下拉框保持未选中状态，便于重复点击）。
        get => null;
        set
        {
            if (string.IsNullOrWhiteSpace(value))
                return;

            // 用户从历史记录中选择时，直接把名称填进离线账号输入框。
            PlayerName = value;
            UseMicrosoftAccount = false;

            OnPropertyChanged(nameof(PlayerName));
            OnPropertyChanged(nameof(CurrentAccountText));
            OnPropertyChanged(nameof(CurrentAccountDetail));
            OnPropertyChanged(nameof(AccountModeIndex));

            // 通知下拉框回到未选中状态，这样同一个名称也可以反复点选。
            OnPropertyChanged(nameof(SelectedHistoryName));
            RefreshAccountSelection();
            StatusMessage = $"已选择离线账号名称：{value}";
        }
    }

    /// <summary>已保存的微软正版账号列表（只读取本地账号文件）。</summary>
    public ObservableCollection<AccountProfile> MicrosoftAccounts { get; } = new();

    /// <summary>当前选中的微软正版账号。</summary>
    public AccountProfile? SelectedMicrosoftAccount
    {
        get => _selectedMicrosoftAccount;
        set
        {
            if (!SetProperty(ref _selectedMicrosoftAccount, value))
                return;

            if (value is not null)
            {
                _microsoftAccountId = value.Identifier ?? string.Empty;
                UseMicrosoftAccount = true;
            }

            NotifyAccountStateChanged();
            RefreshAccountSelection();

            // 记住选择，下次启动仍然使用同一个正版账号。
            SaveSettings();
            QueueAvatarLoad();
        }
    }

    /// <summary>
    /// 快速切换用的账号列表（离线历史名称 + 已登录微软账号），
    /// 直接在下拉框里选择即可切换启动使用的账号。
    /// </summary>
    public ObservableCollection<AccountProfile> Accounts { get; } = new();

    /// <summary>快速切换下拉框选中的账号。</summary>
    public AccountProfile? SelectedAccount
    {
        get => _selectedAccount;
        set
        {
            // 由 RefreshAccountSelection 主动设置时不再回写，避免循环触发。
            if (value is null || ReferenceEquals(value, _selectedAccount))
                return;

            SetProperty(ref _selectedAccount, value);

            if (value.Kind == AccountKind.Microsoft)
            {
                UseMicrosoftAccount = true;
                var matched = MicrosoftAccounts.FirstOrDefault(a =>
                    string.Equals(a.Identifier, value.Identifier, StringComparison.OrdinalIgnoreCase));
                if (matched is not null)
                    _selectedMicrosoftAccount = matched;
            }
            else
            {
                UseMicrosoftAccount = false;
                PlayerName = value.Name;
                OnPropertyChanged(nameof(PlayerName));
            }

            OnPropertyChanged(nameof(AccountModeIndex));
            OnPropertyChanged(nameof(SelectedMicrosoftAccount));
            OnPropertyChanged(nameof(CurrentAccountText));
            OnPropertyChanged(nameof(CurrentAccountDetail));
        }
    }

    /// <summary>当前将用于启动的账号名称文本。</summary>
    public string CurrentAccountText => UseMicrosoftAccount
        ? SelectedMicrosoftAccount?.Name ?? string.Empty
        : (PlayerName ?? string.Empty).Trim();

    /// <summary>当前账号的补充说明。</summary>
    public string CurrentAccountDetail => UseMicrosoftAccount
        ? (HasMicrosoftAccount ? Language.Get("Lang_MainWindowViewModel_020") : Language.Get("Lang_MainWindowViewModel_021"))
        : (HasOfflineName ? Language.Get("Lang_MainWindowViewModel_022") : Language.Get("Lang_MainWindowViewModel_023"));

    /// <summary>当前是否有可用的离线名字。</summary>
    public bool HasOfflineName => !string.IsNullOrWhiteSpace(PlayerName);

    /// <summary>是否已选中一个微软正版账号。</summary>
    public bool HasMicrosoftAccount => SelectedMicrosoftAccount is not null;

    /// <summary>是否应该显示头像和名字（编辑离线名字时先不显示，提交后再显示）。</summary>
    public bool HasAccountVisual =>
        UseMicrosoftAccount ? HasMicrosoftAccount : HasOfflineName && !_isOfflineNameEditorVisible;

    /// <summary>是否显示账号名字文本。</summary>
    public bool ShowAccountNameText => HasAccountVisual;

    /// <summary>是否显示空账号占位头像。</summary>
    public bool ShowAccountPlaceholder => !HasAccountVisual;

    /// <summary>是否显示离线名字输入框。</summary>
    public bool ShowOfflineNameInput => !UseMicrosoftAccount && _isOfflineNameEditorVisible;

    /// <summary>是否显示“登录正版账号”按钮。</summary>
    public bool ShowMicrosoftLoginButton => UseMicrosoftAccount && !HasMicrosoftAccount;

    /// <summary>刷新所有由账号模式 / 名字 / 正版登录状态派生的可见性。</summary>
    private void NotifyAccountStateChanged()
    {
        OnPropertyChanged(nameof(IsOfflineAccountMode));
        OnPropertyChanged(nameof(IsMicrosoftAccountMode));
        OnPropertyChanged(nameof(IsOfflineMode));
        OnPropertyChanged(nameof(AccountModeIndex));
        OnPropertyChanged(nameof(CurrentAccountText));
        OnPropertyChanged(nameof(CurrentAccountDetail));
        OnPropertyChanged(nameof(HasOfflineName));
        OnPropertyChanged(nameof(HasMicrosoftAccount));
        OnPropertyChanged(nameof(HasAccountVisual));
        OnPropertyChanged(nameof(ShowAccountNameText));
        OnPropertyChanged(nameof(ShowAccountPlaceholder));
        OnPropertyChanged(nameof(ShowOfflineNameInput));
        OnPropertyChanged(nameof(ShowMicrosoftLoginButton));
        OnPropertyChanged(nameof(HasMicrosoftAccounts));
    }

    /// <summary>切换离线名字输入框的显示状态。</summary>
    private void SetOfflineNameEditorVisible(bool visible)
    {
        if (_isOfflineNameEditorVisible == visible)
            return;

        _isOfflineNameEditorVisible = visible;
        OnPropertyChanged(nameof(HasAccountVisual));
        OnPropertyChanged(nameof(ShowAccountNameText));
        OnPropertyChanged(nameof(ShowAccountPlaceholder));
        OnPropertyChanged(nameof(ShowOfflineNameInput));
    }

    /// <summary>是否正在登录微软账号。</summary>
    public bool IsMicrosoftLoggingIn
    {
        get => _isMicrosoftLoggingIn;
        set => SetProperty(ref _isMicrosoftLoggingIn, value);
    }

    /// <summary>微软登录状态提示。</summary>
    public string MicrosoftLoginStatus
    {
        get => _microsoftLoginStatus;
        set => SetProperty(ref _microsoftLoginStatus, value);
    }

    /// <summary>是否有可用的已登录微软账号。</summary>
    public bool HasMicrosoftAccounts => MicrosoftAccounts.Count > 0;

    #endregion

    #region 运行状态

    /// <summary>界面状态栏文本。</summary>
    public string StatusMessage
    {
        get => _statusMessage;
        set => SetProperty(ref _statusMessage, value);
    }

    /// <summary>状态栏当前文本表示的是一次失败（用于把文字显示为红色）。</summary>
    public bool StatusIsError
    {
        get => _statusIsError;
        set => SetProperty(ref _statusIsError, value);
    }

    /// <summary>是否有耗时任务正在执行（读取列表、安装等）。</summary>
    public bool IsBusy
    {
        get => _isBusy;
        set
        {
            if (SetProperty(ref _isBusy, value))
                OnPropertyChanged(nameof(IsIdle));
        }
    }

    /// <summary>当前是否空闲。</summary>
    public bool IsIdle => !IsBusy && !IsInstalling;

    /// <summary>是否正在下载 / 安装。</summary>
    public bool IsInstalling
    {
        get => _isInstalling;
        set
        {
            if (!SetProperty(ref _isInstalling, value))
                return;

            if (value)
            {
                _lastInstallBytes = 0;
                _lastInstallSpeedAt = DateTime.UtcNow;
            }

            OnPropertyChanged(nameof(IsIdle));
            OnPropertyChanged(nameof(InstallActionText));
            OnPropertyChanged(nameof(CanStartInstall));
            (CancelInstallCommand as RelayCommand)?.RaiseCanExecuteChanged();
            NotifyLaunchAvailabilityChanged();
        }
    }

    /// <summary>下载进度百分比（0 ~ 100）。</summary>
    public double InstallPercent
    {
        get => _installPercent;
        set => SetProperty(ref _installPercent, value);
    }

    /// <summary>下载阶段文字。</summary>
    public string InstallStageText
    {
        get => _installStageText;
        set => SetProperty(ref _installStageText, value);
    }

    /// <summary>下载数量文字，例如“12.3 MB / 240 MB”。</summary>
    public string InstallSizeText
    {
        get => _installSizeText;
        set => SetProperty(ref _installSizeText, value);
    }

    /// <summary>实时下载速度文字，例如“12.5 MB/s”。</summary>
    public string InstallSpeedText
    {
        get => _installSpeedText;
        set => SetProperty(ref _installSpeedText, value);
    }

    /// <summary>当前正在处理的文件名。</summary>
    public string InstallFileText
    {
        get => _installFileText;
        set => SetProperty(ref _installFileText, value);
    }

    /// <summary>游戏日志（最多保留 300 行）。</summary>
    public ObservableCollection<string> GameLogs { get; } = new();

    // 崩溃诊断需要比 UI 日志更完整的进程输出；UI 只保留 300 行，这里单独保留诊断缓冲。
    private const int MaxGameOutputBufferLines = 4000;
    private readonly object _gameOutputSync = new();
    private readonly List<string> _gameOutputBuffer = new();

    /// <summary>
    /// 启动器自身日志（网络/下载/安装/模组搜索等）。
    /// 与 <see cref="GameLogs"/> 分开，避免混进游戏进程输出。
    /// </summary>
    public ObservableCollection<string> AppLogs { get; } = new();

    /// <summary>游戏进程是否正在运行。</summary>
    public bool IsGameRunning
    {
        get => _isGameRunning;
        set
        {
            if (SetProperty(ref _isGameRunning, value))
                NotifyLaunchAvailabilityChanged();
        }
    }

    /// <summary>
    /// 是否已有一次启动流程（认证、校验、等待进程）在进行。
    /// 这是启动操作自身的互斥状态，不是列表加载状态。
    /// </summary>
    public bool IsLaunchInProgress
    {
        get => _isLaunchInProgress;
        private set
        {
            if (SetProperty(ref _isLaunchInProgress, value))
                NotifyLaunchAvailabilityChanged();
        }
    }

    /// <summary>
    /// 只刷新版本卡片自己的启动可用状态；不改变列表加载/搜索等无关控件。
    /// </summary>
    private void NotifyLaunchAvailabilityChanged()
    {
        foreach (var item in LocalVersions)
            item.NotifyLaunchAvailabilityChanged();

        foreach (var item in OnlineVersions)
            item.NotifyLaunchAvailabilityChanged();
    }

    /// <summary>需要外部提供的最小化窗口动作。</summary>
    public Action? MinimizeRequested { get; set; }

    /// <summary>需要外部提供的最大化 / 还原窗口动作。</summary>
    public Action? MaximizeRequested { get; set; }

    /// <summary>需要外部提供的关闭窗口动作。</summary>
    public Action? CloseRequested { get; set; }

    /// <summary>文件选择服务，由主窗口在初始化时注入。</summary>
    public IFilePickerService? FilePicker { get; set; }

    #endregion

    #region 命令

    /// <summary>切换到“本地启动”页面。</summary>
    public ICommand ShowLocalPageCommand { get; }

    /// <summary>切换到“下载游戏”页面。</summary>
    public ICommand ShowDownloadPageCommand { get; }

    /// <summary>切换到“下载管理”页面。</summary>
    public ICommand ShowDownloadManagerCommand { get; }

    /// <summary>切换到“设置”页面。</summary>
    public ICommand ShowSettingsPageCommand { get; }

    /// <summary>刷新本地版本列表。</summary>
    public ICommand RefreshLocalVersionsCommand { get; }

    /// <summary>展开 / 收起收藏区块。</summary>
    public ICommand ToggleFavoriteSectionCommand { get; }

    /// <summary>展开 / 收起全部版本区块。</summary>
    public ICommand ToggleAllSectionCommand { get; }

    /// <summary>刷新在线版本列表。</summary>
    public ICommand RefreshOnlineVersionsCommand { get; }

    /// <summary>取消当前安装任务。</summary>
    public ICommand CancelInstallCommand { get; }

    /// <summary>保存设置。</summary>
    public ICommand SaveSettingsCommand { get; }

    /// <summary>选择游戏目录。</summary>
    public ICommand BrowseGameDirectoryCommand { get; }

    /// <summary>手动选择 Java 可执行文件。</summary>
    public ICommand BrowseJavaCommand { get; }

    /// <summary>重新扫描本机 Java。</summary>
    public ICommand AutoDetectJavaCommand { get; }

    /// <summary>选择 Java 运行库存储目录。</summary>
    public ICommand BrowseJavaRuntimeDirectoryCommand { get; }

    /// <summary>在文件管理器中打开游戏目录。</summary>
    public ICommand OpenGameDirectoryCommand { get; }

    /// <summary>恢复默认游戏目录。</summary>
    public ICommand UseDefaultGameDirectoryCommand { get; }

    /// <summary>选择自定义版本目录（versions）。</summary>
    public ICommand BrowseVersionsDirectoryCommand { get; }

    /// <summary>恢复为游戏目录下的默认版本目录。</summary>
    public ICommand UseDefaultVersionsDirectoryCommand { get; }

    /// <summary>在文件管理器中打开版本目录。</summary>
    public ICommand OpenVersionsDirectoryCommand { get; }

    /// <summary>在文件管理器中打开当前选中版本的文件夹。</summary>
    public ICommand OpenSelectedVersionFolderCommand { get; }

    /// <summary>清空游戏日志。</summary>
    public ICommand ClearLogCommand { get; }

    /// <summary>清空启动器日志。</summary>
    public ICommand ClearAppLogCommand { get; }

    /// <summary>最小化窗口。</summary>
    public ICommand MinimizeWindowCommand { get; }

    /// <summary>最大化 / 还原窗口。</summary>
    public ICommand MaximizeWindowCommand { get; }

    /// <summary>关闭窗口。</summary>
    public ICommand CloseWindowCommand { get; }

    /// <summary>启动当前选中的本地版本。</summary>
    public ICommand LaunchSelectedCommand { get; }

    /// <summary>登录新的微软正版账号（弹窗完成微软登录）。</summary>
    public ICommand LoginMicrosoftCommand { get; }

    /// <summary>点击“离线账号”文字时切到离线模式。</summary>
    public ICommand SelectOfflineAccountCommand { get; }

    /// <summary>点击“正版账号”文字时切到正版模式。</summary>
    public ICommand SelectMicrosoftAccountCommand { get; }

    /// <summary>退出当前选中的微软账号。</summary>
    public ICommand SignOutMicrosoftCommand { get; }

    /// <summary>重新读取已保存的微软账号列表。</summary>
    public ICommand RefreshMicrosoftAccountsCommand { get; }

    /// <summary>清空离线账号名称历史。</summary>
    public ICommand ClearOfflineHistoryCommand { get; }

    /// <summary>打开保存微软账号文件的目录。</summary>
    public ICommand OpenAccountsFileFolderCommand { get; }

    /// <summary>打开运行日志文件夹。</summary>
    public ICommand OpenLogsFolderCommand { get; }

    /// <summary>按当前选择开始安装（原版 / 加载器 / 可选 Fabric API）。</summary>
    public ICommand StartInstallCommand { get; }

    /// <summary>从安装页返回下载列表。</summary>
    public ICommand BackToDownloadListCommand { get; }

    /// <summary>切换到“模组下载”页面。</summary>
    public ICommand ShowModsPageCommand { get; }

    /// <summary>打开资源包下载页。</summary>
    public ICommand ShowResourcePackPageCommand { get; }

    /// <summary>模组下载页的 ViewModel。</summary>
    public ModBrowserViewModel ModBrowser { get; }

    /// <summary>资源包下载页（独立于模组下载）。</summary>
    public ResourcePackBrowserViewModel ResourcePackBrowser { get; }

    /// <summary>重新查询当前加载器类型的可用版本。</summary>
    public ICommand RefreshLoaderOptionsCommand { get; }

    #endregion

    /// <summary>
    /// 初始化启动器：扫描 Java、加载本地版本、读取已保存的微软账号，并在后台拉取在线版本列表。
    /// </summary>
    public async Task InitializeAsync()
    {
        await RefreshJavaCandidatesAsync().ConfigureAwait(true);
        await LoadMicrosoftAccountsAsync().ConfigureAwait(true);
        await RefreshLocalVersionsAsync().ConfigureAwait(true);
        await RefreshOnlineVersionsAsync().ConfigureAwait(true);
        QueueAvatarLoad();
    }

    /// <summary>
    /// 把界面上的设置写回磁盘。
    /// </summary>
    public void SaveSettings(bool withFeedback = false)
    {
        _settings.GameDirectory = GameDirectory;
        _settings.VersionsDirectory = VersionsDirectory;
        _settings.PlayerName = NormalizeOfflineName(PlayerName);
        _settings.OfflineSkinMode = OfflineSkinMode;
        _settings.OfflineSkinMojangId = OfflineSkinMojangId;
        _settings.OfflineSkinCustomPath = OfflineSkinCustomPath;
        _settings.JavaPath = JavaPath;
        _settings.JavaRuntimeDirectory = JavaRuntimeDirectory;
        _settings.AutoDownloadJava = AutoDownloadJava;
        _settings.MaxMemoryMb = MaxMemoryMb;
        _settings.VersionMemoryMb = _settings.VersionMemoryMb ?? new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        _settings.DownloadThreadCount = DownloadThreadCount;
        _settings.CheckFilesBeforeLaunch = CheckFilesBeforeLaunch;
        _settings.UseVersionIsolation = UseVersionIsolation;
        _settings.UseMicrosoftAccount = UseMicrosoftAccount;
        _settings.MicrosoftAccountId = SelectedMicrosoftAccount?.Identifier ?? _microsoftAccountId;
        _settings.OfflineNameHistory = OfflineNameHistory.ToList();
        _settings.CurseForgeApiKey = CurseForgeApiKey;

        // 只规范化收藏列表，不从当前本地列表反向重建，避免删掉“未安装但仍想保留”的收藏名称。
        _settings.FavoriteVersions = (_settings.FavoriteVersions ?? new List<string>())
            .Select(name => name?.Trim() ?? string.Empty)
            .Where(name => name.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        _settings.Theme = ThemeManager.CurrentKey;

        _minecraftService.UseJavaRuntimeDirectory(JavaRuntimeDirectory);
        _settingsService.Save(_settings);

        if (withFeedback)
            StatusMessage = Language.Get("Lang_MainWindowViewModel_024");
    }

    /// <summary>
    /// 读取已保存的微软账号列表（仅本地文件，不访问网络），并刷新账号下拉框。
    /// </summary>
    private async Task LoadMicrosoftAccountsAsync()
    {
        try
        {
            var accounts = await _microsoftAuthService.GetSavedAccountsAsync().ConfigureAwait(true);

            MicrosoftAccounts.Clear();
            foreach (var account in accounts)
                MicrosoftAccounts.Add(account);

            // 恢复上次选择的账号；找不到时退化为最近使用的账号。
            _selectedMicrosoftAccount = MicrosoftAccounts.FirstOrDefault(a =>
                                         !string.IsNullOrWhiteSpace(_microsoftAccountId) &&
                                         string.Equals(a.Identifier, _microsoftAccountId, StringComparison.OrdinalIgnoreCase))
                                     ?? MicrosoftAccounts.FirstOrDefault();

            if (MicrosoftAccounts.Count == 0)
            {
                MicrosoftLoginStatus = "尚未登录微软账号";
            }
            else
            {
                MicrosoftLoginStatus = Language.Format("Lang_MainWindowViewModel_100", MicrosoftAccounts.Count);
            }

            OnPropertyChanged(nameof(SelectedMicrosoftAccount));
            NotifyAccountStateChanged();
            RefreshAccountSelection();
        }
        catch (Exception ex)
        {
            MicrosoftLoginStatus = Language.Format("Lang_MainWindowViewModel_101", ex.Message);
        }
    }

    /// <summary>
    /// 交互式登录微软账号，成功后保存账号并切换为正版模式。
    /// </summary>
    private async Task LoginMicrosoftAsync()
    {
        if (IsMicrosoftLoggingIn)
            return;

        IsMicrosoftLoggingIn = true;
        StatusIsError = false;
        MicrosoftLoginStatus = Language.Get("Lang_MainWindowViewModel_025");
        StatusMessage = Language.Get("Lang_MainWindowViewModel_026");

        try
        {
            // 登录过程可能在后台线程回调状态，必须切回 UI 线程再更新界面属性。
            var account = await _microsoftAuthService
                .LoginInteractivelyAsync(message =>
                    Dispatcher.UIThread.Post(() => MicrosoftLoginStatus = message))
                .ConfigureAwait(true);

            await LoadMicrosoftAccountsAsync().ConfigureAwait(true);

            var matched = MicrosoftAccounts.FirstOrDefault(a =>
                              string.Equals(a.Identifier, account.Identifier, StringComparison.OrdinalIgnoreCase))
                          ?? MicrosoftAccounts.FirstOrDefault(a =>
                              string.Equals(a.Name, account.Name, StringComparison.OrdinalIgnoreCase));

            if (matched is not null)
            {
                _selectedMicrosoftAccount = matched;
                OnPropertyChanged(nameof(SelectedMicrosoftAccount));
            }

            UseMicrosoftAccount = true;
            MicrosoftLoginStatus = Language.Format("Lang_MainWindowViewModel_102", account.Name);
            StatusMessage = Language.Format("Lang_MainWindowViewModel_103", account.Name);
            SaveSettings();
        }
        catch (OperationCanceledException)
        {
            StatusIsError = false;
            MicrosoftLoginStatus = Language.Get("Lang_MainWindowViewModel_027");
            StatusMessage = Language.Get("Lang_MainWindowViewModel_027");
        }
        catch (Exception ex)
        {
            StatusIsError = true;
            var friendly = DescribeMicrosoftLoginError(ex);
            MicrosoftLoginStatus = Language.Format("Lang_MainWindowViewModel_091", friendly);
            StatusMessage = Language.Format("Lang_MainWindowViewModel_092", friendly);
        }
        finally
        {
            IsMicrosoftLoggingIn = false;
        }
    }

    /// <summary>
    /// 把微软登录过程中抛出的异常翻译成用户能看懂的提示。
    /// </summary>
    /// <param name="exception">登录异常。</param>
    private static string DescribeMicrosoftLoginError(Exception exception)
    {
        var typeName = exception.GetType().Name;
        var message = exception.Message;

        // 库有时会抛出没有消息的异常（Message 只有默认文本），这里给出更具体的原因。
        if (string.IsNullOrWhiteSpace(message) || message.StartsWith("Exception of type", StringComparison.Ordinal))
        {
            return typeName switch
            {
                "AuthCodeException" => Language.Get("Lang_MainWindowViewModel_028"),
                "MicrosoftOAuthException" => Language.Get("Lang_MainWindowViewModel_029"),
                "JEAuthException" => Language.Get("Lang_MainWindowViewModel_030"),
                "XboxAuthException" => Language.Get("Lang_MainWindowViewModel_031"),
                _ => $"{typeName}（{message}）",
            };
        }

        return message;
    }

    /// <summary>
    /// 退出当前选中的微软账号（清除保存的令牌）。
    /// </summary>
    private async Task SignOutMicrosoftAsync()
    {
        var target = SelectedMicrosoftAccount ?? MicrosoftAccounts.FirstOrDefault();
        if (target is null)
        {
            MicrosoftLoginStatus = Language.Get("Lang_MainWindowViewModel_032");
            return;
        }

        await SignOutMicrosoftAccountAsync(target).ConfigureAwait(true);
    }

    /// <summary>
    /// 清空离线账号名称历史。
    /// </summary>
    private void ClearOfflineHistory()
    {
        OfflineNameHistory.Clear();
        RefreshAccountSelection();
        SaveSettings();
        StatusMessage = Language.Get("Lang_MainWindowViewModel_033");
    }

    /// <summary>
    /// 打开保存微软账号信息的目录。
    /// </summary>
    private void OpenAccountsFolder()
    {
        var directory = Path.GetDirectoryName(_microsoftAuthService.AccountsFilePath);
        if (string.IsNullOrWhiteSpace(directory) || !SystemIntegration.OpenDirectory(directory))
            StatusMessage = Language.Get("Lang_MainWindowViewModel_034");
    }

    /// <summary>
    /// 打开运行日志文件夹，方便用户把 latest.log 提供给开发者。
    /// </summary>
    private void OpenLogsFolder()
    {
        try
        {
            Directory.CreateDirectory(LauncherLogWriter.LogDirectory);
        }
        catch (Exception)
        {
            // 目录不可写时交给 OpenDirectory 给出失败提示。
        }

        if (!SystemIntegration.OpenDirectory(LauncherLogWriter.LogDirectory))
            StatusMessage = Language.Get("Lang_MainWindowViewModel_035");
    }

    /// <summary>
    /// 记录一个离线账号名称到历史列表（最近使用的排在最前，去重，最多保留 10 条）。
    /// </summary>
    private void RecordOfflineName(string name)
    {
        name = NormalizeOfflineName(name);
        if (name.Length == 0)
            return;

        var existing = OfflineNameHistory.FirstOrDefault(n =>
            string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
            OfflineNameHistory.Remove(existing);

        OfflineNameHistory.Insert(0, name);
        while (OfflineNameHistory.Count > 10)
            OfflineNameHistory.RemoveAt(OfflineNameHistory.Count - 1);

        RefreshAccountSelection();

        // 立即持久化，保证下次启动时历史记录仍然存在。
        SaveSettings();
    }

    /// <summary>
    /// 重建“快速切换”账号列表，并把当前使用的账号设为选中项。
    /// </summary>
    private void RefreshAccountSelection()
    {
        var current = CurrentAccountText;
        var currentOffline = (PlayerName ?? string.Empty).Trim();

        Accounts.Clear();

        // 切换账号窗口要求正版账号全部置顶。
        foreach (var account in MicrosoftAccounts)
            Accounts.Add(account);

        foreach (var name in OfflineNameHistory)
        {
            Accounts.Add(new AccountProfile
            {
                Kind = AccountKind.Offline,
                Name = name,
            });
        }

        if (!string.IsNullOrWhiteSpace(currentOffline) &&
            !Accounts.Any(a => a.Kind == AccountKind.Offline &&
                               string.Equals(a.Name, currentOffline, StringComparison.OrdinalIgnoreCase)))
        {
            Accounts.Add(new AccountProfile { Kind = AccountKind.Offline, Name = currentOffline });
        }

        var selected = UseMicrosoftAccount
            ? Accounts.FirstOrDefault(a => a.Kind == AccountKind.Microsoft &&
                                           string.Equals(a.Name, current, StringComparison.OrdinalIgnoreCase))
              ?? Accounts.FirstOrDefault(a => a.Kind == AccountKind.Microsoft)
            : string.IsNullOrWhiteSpace(currentOffline)
                ? null
                : Accounts.FirstOrDefault(a => a.Kind == AccountKind.Offline &&
                                                string.Equals(a.Name, currentOffline, StringComparison.OrdinalIgnoreCase))
                  ?? Accounts.FirstOrDefault(a => a.Kind == AccountKind.Offline);

        _selectedAccount = selected;
        NotifyAccountStateChanged();

        if (UseMicrosoftAccount)
            SetOfflineNameEditorVisible(false);
        else
            SetOfflineNameEditorVisible(string.IsNullOrWhiteSpace(currentOffline));

        QueueAvatarLoad();
    }

    /// <summary>
    /// 读取本地已安装版本并刷新列表。
    /// </summary>
    private async Task RefreshLocalVersionsAsync()
    {
        if (IsBusy)
            return;

        IsBusy = true;
        try
        {
            // 用户可能手动修改了目录，这里统一应用一次（目录未变化时不会有任何开销）。
            if (!string.Equals(_minecraftService.GameDirectory, GameDirectory, PathComparison))
                _minecraftService.UseGameDirectory(GameDirectory);

            _minecraftService.UseVersionsDirectory(VersionsDirectory);

            StatusMessage = Language.Get("Lang_MainWindowViewModel_036");

            var versions = await _minecraftService.GetLocalVersionsAsync().ConfigureAwait(true);
            var previousName = SelectedLocalVersion?.Name;

            var favoriteNames = new HashSet<string>(
                (_settings.FavoriteVersions ?? new List<string>())
                    .Select(name => name?.Trim() ?? string.Empty)
                    .Where(name => name.Length > 0),
                StringComparer.OrdinalIgnoreCase);

            FavoriteLocalVersions.Clear();
            LocalVersions.Clear();

            foreach (var version in versions)
            {
                var isFavorite = favoriteNames.Contains(version.Name);
                var item = CreateVersionItem(version, allowInstall: false, isFavorite);

                // 全量集合始终包含每一个本地版本；收藏只是它的一个子集。
                LocalVersions.Add(item);

                if (isFavorite)
                    FavoriteLocalVersions.Add(item);
            }

            var allVersions = GetAllLocalVersions();
            SelectedLocalVersion = allVersions
                                       .FirstOrDefault(v => string.Equals(
                                           v.Name, previousName, StringComparison.OrdinalIgnoreCase))
                                   ?? allVersions.FirstOrDefault();

            NotifyLocalCollectionsChanged();

            StatusMessage = allVersions.Count == 0
                ? "未发现本地版本，请前往“下载游戏”页面安装原版游戏"
                : $"已加载 {allVersions.Count} 个本地版本";
        }
        catch (Exception ex)
        {
            StatusMessage = Language.Format("Lang_MainWindowViewModel_104", ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// 取得全部本地版本的稳定快照（收藏与未收藏都在其中）。
    /// </summary>
    public IReadOnlyList<VersionItemViewModel> GetAllLocalVersions()
        => LocalVersions.ToList();

    /// <summary>通知界面本地集合的可见性、数量与展开高度发生变化。</summary>
    private void NotifyLocalCollectionsChanged()
    {
        OnPropertyChanged(nameof(HasFavoriteLocalVersions));
        OnPropertyChanged(nameof(HasLocalVersions));
        OnPropertyChanged(nameof(IsLocalListEmpty));
        OnPropertyChanged(nameof(FavoriteCountText));
        OnPropertyChanged(nameof(AllCountText));
        OnPropertyChanged(nameof(LocalCountText));
        OnPropertyChanged(nameof(FavoriteSectionMaxHeight));
        OnPropertyChanged(nameof(AllSectionMaxHeight));
    }

    /// <summary>
    /// 切换一个本地版本的收藏状态：更新设置、保存到磁盘，并把它加入 / 移出收藏集合。
    /// “全部版本”使用的 <see cref="LocalVersions"/> 始终保留该条目。
    /// </summary>
    /// <param name="item">被点击爱心的本地版本。</param>
    private void ToggleFavorite(VersionItemViewModel item)
    {
        var next = !item.IsFavorite;
        item.IsFavorite = next;

        var favorites = _settings.FavoriteVersions ??= new List<string>();
        var existing = favorites.FirstOrDefault(name =>
            string.Equals((name ?? string.Empty).Trim(), item.Name, StringComparison.OrdinalIgnoreCase));

        if (next)
        {
            if (existing is null)
                favorites.Add(item.Name);
        }
        else if (existing is not null)
        {
            favorites.Remove(existing);
        }

        // 立即持久化；SaveSettings 只规范化 FavoriteVersions，不会丢掉未安装的收藏名称。
        SaveSettings();

        var wasSelected = ReferenceEquals(SelectedLocalVersion, item);

        if (next)
        {
            if (!FavoriteLocalVersions.Contains(item))
                FavoriteLocalVersions.Add(item);
        }
        else
        {
            FavoriteLocalVersions.Remove(item);
        }

        NotifyLocalCollectionsChanged();

        // 两个 ListBox 共用 SelectedLocalVersion；条目移动后恢复并强制刷新一次绑定，
        // 让目标列表重新选中同一个版本，同时不改变右侧启动面板。
        if (wasSelected)
        {
            SelectedLocalVersion = item;
            OnPropertyChanged(nameof(SelectedLocalVersion));
        }
    }

    /// <summary>
    /// 从 Mojang 获取在线版本列表并刷新筛选结果。
    /// </summary>
    private async Task RefreshOnlineVersionsAsync()
    {
        if (IsBusy)
            return;

        IsBusy = true;
        try
        {
            StatusMessage = Language.Get("Lang_MainWindowViewModel_037");

            IReadOnlyList<MinecraftVersionInfo>? versions = null;
            Exception? lastError = null;

            // 清单会被缓存到版本目录下的 json 文件，若同时有其他启动器占用该文件会抛 IOException，
            // 这里做一次短暂重试，避免把“文件被占用”误报成网络问题。
            for (var attempt = 1; attempt <= 3 && versions is null; attempt++)
            {
                try
                {
                    versions = await _minecraftService.GetOnlineVersionsAsync().ConfigureAwait(true);
                }
                catch (IOException ex)
                {
                    lastError = ex;
                    StatusMessage = Language.Format("Lang_MainWindowViewModel_105", attempt);
                    await Task.Delay(1200).ConfigureAwait(true);
                }
                catch (UnauthorizedAccessException ex)
                {
                    lastError = ex;
                    StatusMessage = Language.Format("Lang_MainWindowViewModel_106", attempt);
                    await Task.Delay(1200).ConfigureAwait(true);
                }
            }

            if (versions is null)
                throw lastError ?? new InvalidOperationException(Language.Get("Lang_MainWindowViewModel_038"));

            OnlineVersions.Clear();
            foreach (var version in versions)
                OnlineVersions.Add(CreateVersionItem(version, allowInstall: true));

            ApplyOnlineFilter();

            // 不要覆盖正在进行的安装 / 启动流程，也不要覆盖错误提示。
            if (!IsInstalling && !IsGameRunning && !StatusIsError)
                StatusMessage = Language.Format("Lang_MainWindowViewModel_107", OnlineVersions.Count);
        }
        catch (IOException ex)
        {
            StatusMessage = Language.Format("Lang_MainWindowViewModel_108", ex.Message);
        }
        catch (Exception ex)
        {
            StatusMessage = Language.Format("Lang_MainWindowViewModel_109", ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// 按关键字与类型筛选在线版本列表。
    /// </summary>
    private void ApplyOnlineFilter()
    {
        IEnumerable<VersionItemViewModel> query = OnlineVersions;

        query = SelectedTypeFilterIndex switch
        {
            1 => query.Where(v => v.Kind == GameVersionKind.Release),
            2 => query.Where(v => v.Kind == GameVersionKind.Snapshot),
            3 => query.Where(v => v.Kind == GameVersionKind.Old),
            _ => query,
        };

        var keyword = (SearchText ?? string.Empty).Trim();
        if (keyword.Length > 0)
            query = query.Where(v => v.Name.Contains(keyword, StringComparison.OrdinalIgnoreCase));

        FilteredOnlineVersions.Clear();
        foreach (var item in query)
            FilteredOnlineVersions.Add(item);

        OnPropertyChanged(nameof(IsOnlineListEmpty));
        OnPropertyChanged(nameof(OnlineCountText));
    }

    /// <summary>
    /// 创建版本条目，并为其绑定安装 / 启动 / 打开版本文件夹 / 打开安装页面的回调。
    /// </summary>
    private VersionItemViewModel CreateVersionItem(
        MinecraftVersionInfo info,
        bool allowInstall,
        bool isFavorite = false)
        => new(
            info,
            allowInstall ? InstallVersionAsync : null,
            LaunchVersionAsync,
            item => _ = OpenVersionSettingsAsync(item),
            allowInstall ? OpenInstallPageAsync : null,
            allowInstall ? null : ToggleFavorite,
            isFavorite,
            () => !IsGameRunning && !IsInstalling && !IsLaunchInProgress,
            () => !IsInstalling);

    /// <summary>
    /// 打开“选择模组加载器”安装页面，并自动加载默认加载器（Fabric）的可用版本与 Fabric API 推荐版本。
    /// </summary>
    /// <param name="item">要安装的 Minecraft 版本条目。</param>
    private async Task OpenInstallPageAsync(VersionItemViewModel? item)
    {
        if (item is null)
            return;

        if (IsInstalling)
        {
            StatusMessage = Language.Get("Lang_MainWindowViewModel_039");
            return;
        }

        InstallTargetVersion = item;
        StatusIsError = false;

        // 每次从下载页进入安装页都重新生成默认实例名，避免沿用上一个版本的名称。
        _autoInstallName = null;
        ApplyDefaultInstallName(ModLoaderKind.Fabric, force: true);

        // 先切到安装页，让用户马上看到界面（加载器版本与 Fabric API 在后台查询）。
        CurrentPageIndex = 3;
        StatusMessage = Language.Format("Lang_MainWindowViewModel_110", item.Name);

        // 默认选中 Fabric：这是最常见的选择，同时会自动推荐 Fabric API。
        await SelectLoaderAsync(ModLoaderKind.Fabric).ConfigureAwait(true);
    }

    /// <summary>
    /// 根据原版版本与加载器生成默认实例名；用户手动改过名称时不覆盖。
    /// </summary>
    /// <param name="kind">加载器类型。</param>
    /// <param name="force">true 表示强制重置为默认名称（进入安装页时使用）。</param>
    private void ApplyDefaultInstallName(ModLoaderKind kind, bool force = false)
    {
        var defaultName = BuildDefaultInstallName(kind);

        // 只有当前名称为空、仍然是上次自动生成的值、或强制重置时才更新，
        // 避免用户手动改名后，切换加载器又把输入覆盖掉。
        if (force ||
            string.IsNullOrWhiteSpace(_installVersionName) ||
            string.Equals(_installVersionName, _autoInstallName, StringComparison.Ordinal))
        {
            InstallVersionName = defaultName;
            _autoInstallName = defaultName;
        }
    }

    /// <summary>生成默认实例名，例如 1.20.1-fabric、1.20.1-forge。</summary>
    private string BuildDefaultInstallName(ModLoaderKind kind)
    {
        var version = InstallTargetVersionName;

        return kind switch
        {
            ModLoaderKind.Fabric => $"{version}-fabric",
            ModLoaderKind.Quilt => $"{version}-quilt",
            ModLoaderKind.Forge => $"{version}-forge",
            ModLoaderKind.NeoForge => $"{version}-neoforge",
            _ => version,
        };
    }

    /// <summary>
    /// 校验版本名称：非空、不含非法字符、不与 versions 下已有实例重名。
    /// </summary>
    private void ValidateInstallVersionName()
    {
        var name = (_installVersionName ?? string.Empty).Trim();
        string error;

        if (name.Length == 0)
        {
            error = "版本名称不能为空";
        }
        else if (name.IndexOfAny(InvalidInstallVersionChars) >= 0)
        {
            error = Language.Get("Lang_MainWindowViewModel_040");
        }
        else if (!IsVanillaLoaderSelected &&
                 string.Equals(name, InstallTargetVersionName, PathComparison))
        {
            // 加载器安装会先把纯原版装到 versions/<原版号>；实例名不能占用这个目录。
            error = Language.Get("Lang_MainWindowViewModel_041");
        }
        else if (name is "." or "..")
        {
            error = Language.Get("Lang_MainWindowViewModel_042");
        }
        else
        {
            try
            {
                var directory = _minecraftService.GetVersionDirectory(name);
                error = Directory.Exists(directory) || File.Exists(directory)
                    ? Language.Get("Lang_MainWindowViewModel_041")
                    : string.Empty;
            }
            catch (Exception)
            {
                error = Language.Get("Lang_MainWindowViewModel_042");
            }
        }

        InstallNameError = error;
        IsInstallNameValid = error.Length == 0;
    }

    /// <summary>
    /// 选择加载器类型，并加载该类型在目标 Minecraft 版本下的可用版本列表。
    /// </summary>
    /// <param name="kind">加载器类型。</param>
    private async Task SelectLoaderAsync(ModLoaderKind kind)
    {
        SelectedLoaderKind = kind;
        ApplyDefaultInstallName(kind);

        // 加载器类型变化会影响“不能占用原版目录”的校验，即使名称没变也要重新校验。
        ValidateInstallVersionName();

        // 即使类型没有变化（例如首次打开页面默认就是 Fabric），也要同步卡片选中状态。
        foreach (var option in LoaderOptions)
            option.IsSelected = option.Kind == kind;

        LoaderVersions.Clear();
        SelectedLoaderVersion = null;
        OnPropertyChanged(nameof(HasLoaderVersions));

        _recommendedFabricApi = null;
        OnPropertyChanged(nameof(CanIncludeFabricApi));
        OnPropertyChanged(nameof(FabricApiVersionText));
        OnPropertyChanged(nameof(InstallSummaryText));

        if (kind == ModLoaderKind.Vanilla)
        {
            LoaderSupported = true;
            LoaderStatusText = Language.Get("Lang_MainWindowViewModel_043");
            FabricApiStatusText = string.Empty;
            return;
        }

        var minecraftVersion = InstallTargetVersionName;
        var loaderName = SelectedLoaderName;
        var generation = ++_loaderQueryGeneration;

        IsLoaderLoading = true;
        LoaderStatusText = Language.Format("Lang_MainWindowViewModel_111", minecraftVersion, loaderName);

        try
        {
            var query = await _minecraftService
                .QueryModLoaderVersionsAsync(kind, minecraftVersion)
                .ConfigureAwait(true);

            // 用户已经切换到别的加载器：丢弃这次结果，避免旧数据覆盖新选择。
            if (generation != _loaderQueryGeneration)
                return;

            var versions = query.Versions;

            // 稳定版优先，其次按构建号从新到旧。
            var ordered = versions
                .OrderByDescending(v => v.IsStable)
                .ThenByDescending(v => v.Build)
                .ToList();

            foreach (var version in ordered)
                LoaderVersions.Add(version);

            OnPropertyChanged(nameof(HasLoaderVersions));

            LoaderSupported = ordered.Count > 0;

            if (ordered.Count == 0)
            {
                LoaderStatusText = string.IsNullOrWhiteSpace(query.ErrorText)
                    ? $"该 Minecraft 版本没有可用的 {loaderName} 版本，请改选其他加载器。"
                    : query.ErrorText!;
            }
            else
            {
                // 默认选中最新的稳定版（列表已把稳定版排在前面）。
                SelectedLoaderVersion = ordered[0];
                var badge = string.IsNullOrWhiteSpace(ordered[0].Badge) ? Language.Get("Lang_MainWindowViewModel_044") : ordered[0].Badge;
                LoaderStatusText = Language.Format("Lang_MainWindowViewModel_112", ordered.Count, loaderName, ordered[0].Version, badge);
            }
        }
        catch (Exception ex)
        {
            if (generation != _loaderQueryGeneration)
                return;

            LoaderSupported = false;
            LoaderStatusText = $"查询 {loaderName} 版本失败：{ex.Message}";
        }
        finally
        {
            // 只有仍然是最新一次查询时才关掉加载状态。
            if (generation == _loaderQueryGeneration)
            {
                IsLoaderLoading = false;
                OnPropertyChanged(nameof(InstallSummaryText));
            }
        }

        // Fabric 模式下顺便查询推荐一起安装的 Fabric API。
        if (kind == ModLoaderKind.Fabric && generation == _loaderQueryGeneration)
            await LoadRecommendedFabricApiAsync(minecraftVersion, generation).ConfigureAwait(true);
    }

    /// <summary>
    /// 查询与该 Minecraft 版本匹配的 Fabric API，默认勾选一起安装。
    /// </summary>
    /// <param name="minecraftVersion">Minecraft 版本号。</param>
    /// <param name="generation">发起查询时的加载器代号。</param>
    private async Task LoadRecommendedFabricApiAsync(string minecraftVersion, int generation)
    {
        IsFabricApiLoading = true;
        FabricApiStatusText = Language.Get("Lang_MainWindowViewModel_045");

        try
        {
            var release = await _fabricApiService
                .GetRecommendedAsync(minecraftVersion, SelectedLoaderVersion?.Version)
                .ConfigureAwait(true);

            // 期间又切换了加载器：丢弃这次推荐结果。
            if (generation != _loaderQueryGeneration)
                return;

            _recommendedFabricApi = release;

            if (release is null)
            {
                IncludeFabricApi = false;
                FabricApiStatusText = Language.Get("Lang_MainWindowViewModel_046");
            }
            else
            {
                IncludeFabricApi = true;
                FabricApiStatusText = Language.Format("Lang_MainWindowViewModel_113", release.VersionNumber);
            }
        }
        catch (Exception ex)
        {
            IncludeFabricApi = false;
            FabricApiStatusText = Language.Format("Lang_MainWindowViewModel_114", ex.Message);
        }
        finally
        {
            IsFabricApiLoading = false;
            OnPropertyChanged(nameof(CanIncludeFabricApi));
            OnPropertyChanged(nameof(FabricApiVersionText));
            OnPropertyChanged(nameof(InstallSummaryText));
        }
    }

    /// <summary>
    /// 按当前选择执行安装：原版 / 原版 + 加载器 / 原版 + 加载器 + Fabric API。
    /// </summary>
    private async Task StartInstallAsync()
    {
        var target = _installTargetVersion;
        if (target is null)
        {
            StatusIsError = true;
            StatusMessage = Language.Get("Lang_MainWindowViewModel_047");
            return;
        }

        if (IsInstalling)
        {
            StatusMessage = Language.Get("Lang_MainWindowViewModel_039");
            return;
        }

        if (SelectedLoaderKind != ModLoaderKind.Vanilla && (!LoaderSupported || SelectedLoaderVersion is null))
        {
            StatusIsError = true;
            StatusMessage = Language.Get("Lang_MainWindowViewModel_048");
            return;
        }

        var installName = (InstallVersionName ?? string.Empty).Trim();
        if (!IsInstallNameValid)
        {
            StatusIsError = true;
            StatusMessage = string.IsNullOrWhiteSpace(InstallNameError)
                ? Language.Get("Lang_MainWindowViewModel_049")
                : InstallNameError;
            return;
        }

        SaveSettings();

        _activeCts?.Dispose();
        _activeCts = new CancellationTokenSource();
        var cancellationToken = _activeCts.Token;

        var minecraftVersion = target.Name;
        var loaderName = SelectedLoaderName;

        IsInstalling = true;
        StatusIsError = false;
        target.IsBusy = true;
        target.StatusText = Language.Get("Lang_MainWindowViewModel_050");
        InstallPercent = 0;
        InstallSizeText = string.Empty;
        InstallSpeedText = string.Empty;
        InstallFileText = string.Empty;
        InstallStageText = SelectedLoaderKind == ModLoaderKind.Vanilla
            ? $"正在安装 {minecraftVersion}"
            : $"正在安装 {minecraftVersion} + {loaderName} {SelectedLoaderVersion?.Version}";
        StatusMessage = InstallStageText;

        DownloadTask downloadTask = _downloadManager.CreateTask(
            string.IsNullOrWhiteSpace(installName) ? minecraftVersion : installName);
        var trackedProgress = new UiProgress<InstallProgressInfo>(info =>
        {
            OnInstallProgressChanged(info);
            ReportInstallProgress(downloadTask, info);
        });
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken, downloadTask.CancellationToken);
        var downloadToken = linkedCts.Token;

        try
        {
            // 原版与加载器都走同一个入口：服务内部负责在安装完成后应用自定义名称，
            // 原版会复制实例，加载器版本则移动/重命名目录。
            var installedVersionName = await _minecraftService
                .InstallModLoaderAsync(
                    SelectedLoaderKind,
                    minecraftVersion,
                    SelectedLoaderKind == ModLoaderKind.Vanilla
                        ? null
                        : SelectedLoaderVersion?.Version,
                    installName,
                    trackedProgress,
                    downloadToken)
                .ConfigureAwait(true);

            // 可选：一起下载 Fabric API 到该版本的 mods 文件夹。
            var fabricApiRelease = _recommendedFabricApi;
            if (SelectedLoaderKind == ModLoaderKind.Fabric && IncludeFabricApi && fabricApiRelease is not null)
            {
                InstallStageText = Language.Format("Lang_MainWindowViewModel_115", fabricApiRelease.VersionNumber);
                InstallPercent = 0;
                StatusMessage = InstallStageText;

                var modsFolder = Path.Combine(
                    _minecraftService.GetVersionDirectory(installedVersionName), "mods");

                var downloadProgress = new UiProgress<double>(ratio =>
                {
                    InstallPercent = Math.Round(Math.Clamp(ratio, 0d, 1d) * 100d, 1);
                    InstallSizeText = $"{(int)InstallPercent}%";
                });

                var savedPath = await _fabricApiService
                    .DownloadAsync(fabricApiRelease, modsFolder, downloadProgress, downloadToken)
                    .ConfigureAwait(true);

                InstallFileText = Path.GetFileName(savedPath);
            }

            // 刷新列表，并把新版本设为当前选中版本。
            await RefreshLocalVersionsAsync().ConfigureAwait(true);

            var installedItem = GetAllLocalVersions().FirstOrDefault(v =>
                string.Equals(v.Name, installedVersionName, StringComparison.OrdinalIgnoreCase));
            if (installedItem is not null)
                SelectedLocalVersion = installedItem;

            // 在线列表里的原版条目同步标记为已安装。
            foreach (var online in OnlineVersions.Where(v =>
                         string.Equals(v.Name, minecraftVersion, StringComparison.OrdinalIgnoreCase)))
            {
                online.IsInstalled = true;
            }

            target.IsInstalled = true;
            target.StatusText = Language.Get("Lang_MainWindowViewModel_051");

            StatusIsError = false;
            StatusMessage = SelectedLoaderKind == ModLoaderKind.Vanilla
                ? $"{installedVersionName} 安装完成，可以直接启动游戏"
                : $"{installedVersionName} 安装完成，已切换到本地版本列表，可直接启动";

            _downloadManager.CompleteTask(downloadTask.TaskId);
        }
        catch (OperationCanceledException)
        {
            StatusMessage = Language.Get("Lang_MainWindowViewModel_052");
            target.StatusText = Language.Get("Lang_MainWindowViewModel_053");
            _downloadManager.CancelTask(downloadTask.TaskId);
        }
        catch (Exception ex)
        {
            StatusIsError = true;
            StatusMessage = Language.Format("Lang_MainWindowViewModel_088", ex.Message);
            target.StatusText = Language.Get("Lang_MainWindowViewModel_054");
            _downloadManager.FailTask(downloadTask.TaskId, ex.Message);
        }
        finally
        {
            IsInstalling = false;
            target.IsBusy = false;
            InstallPercent = 0;
            _activeCts?.Dispose();
            _activeCts = null;
        }
    }

    /// <summary>
    /// 拖入的文件不是 .zip / .mrpack 时给出提示。
    /// </summary>
    public void NotifyUnsupportedModpackDrop()
    {
        StatusIsError = true;
        StatusMessage = Language.Get("Lang_MainWindowViewModel_055");
    }

    /// <summary>
    /// 校验整合包实例名（供命名弹窗调用）。返回 null 表示有效。
    /// </summary>
    /// <param name="name">用户输入的实例名。</param>
    public string? ValidateModpackInstanceName(string name)
        => ModpackInstallService.ValidateInstanceName(name, _minecraftService.VersionsDirectory);

    /// <summary>
    /// 从拖拽进来的整合包安装一个新的本地实例。
    /// 解析、版本安装、并发下载和 overrides 覆盖全部由 <see cref="ModpackInstallService"/> 完成。
    /// </summary>
    /// <param name="archivePath">整合包文件路径。</param>
    /// <param name="instanceName">用户确认后的实例名称。</param>
    public async Task InstallModpackAsync(string archivePath, string instanceName)
    {
        if (IsInstalling)
        {
            StatusIsError = true;
            StatusMessage = Language.Get("Lang_MainWindowViewModel_039");
            return;
        }

        if (string.IsNullOrWhiteSpace(archivePath) || !File.Exists(archivePath))
        {
            StatusIsError = true;
            StatusMessage = Language.Get("Lang_MainWindowViewModel_056");
            return;
        }

        // 与本地列表刷新保持一致：先把设置页里的目录同步给核心服务，
        // 避免用户刚改过 versions 目录就拖入整合包时仍装到旧目录。
        if (!string.Equals(_minecraftService.GameDirectory, GameDirectory, PathComparison))
            _minecraftService.UseGameDirectory(GameDirectory);
        _minecraftService.UseVersionsDirectory(VersionsDirectory);

        var name = (instanceName ?? string.Empty).Trim();
        var nameError = ValidateModpackInstanceName(name);
        if (nameError is not null)
        {
            StatusIsError = true;
            StatusMessage = nameError;
            return;
        }

        _activeCts?.Dispose();
        _activeCts = new CancellationTokenSource();
        var cancellationToken = _activeCts.Token;

        IsInstalling = true;
        StatusIsError = false;
        InstallPercent = 0;
        InstallSizeText = string.Empty;
        InstallSpeedText = string.Empty;
        InstallFileText = Path.GetFileName(archivePath);
        InstallStageText = Language.Get("Lang_MainWindowViewModel_057");
        StatusMessage = InstallStageText;

        var downloadTask = _downloadManager.CreateTask(Path.GetFileName(archivePath));
        var progress = new UiProgress<ModpackInstallProgress>(info =>
        {
            OnModpackInstallProgressChanged(info);
            ReportModpackProgress(downloadTask, info);
        });
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken, downloadTask.CancellationToken);
        var downloadToken = linkedCts.Token;

        try
        {
            // 让本次安装使用设置页当前填写、但可能还没点“保存”的 CurseForge Key。
            _settings.CurseForgeApiKey = CurseForgeApiKey;
            var config = ModConfig.FromSettings(_settings);

            using var installer = new ModpackInstallService(_minecraftService, config);
            installer.LogWritten += AppendAppLog;

            var result = await installer
                .InstallAsync(archivePath, name, progress, downloadToken)
                .ConfigureAwait(true);

            await RefreshLocalVersionsAsync().ConfigureAwait(true);

            var installedItem = GetAllLocalVersions().FirstOrDefault(item =>
                string.Equals(item.Name, result.InstanceName, PathComparison));
            if (installedItem is not null)
                SelectedLocalVersion = installedItem;

            foreach (var online in OnlineVersions.Where(item =>
                         string.Equals(item.Name, result.MinecraftVersion, PathComparison)))
            {
                online.IsInstalled = true;
            }

            var loaderText = result.LoaderKind == ModLoaderKind.Vanilla
                ? "原版"
                : result.LoaderKind.ToString();
            var loaderVersionText = string.IsNullOrWhiteSpace(result.LoaderVersion)
                ? string.Empty
                : " " + result.LoaderVersion;

            StatusIsError = false;
            StatusMessage = Language.Format("Lang_MainWindowViewModel_116", result.InstanceName) +
                            $"{result.MinecraftVersion} + {loaderText}{loaderVersionText}，" +
                            Language.Format("Lang_MainWindowViewModel_117", result.DownloadedFiles, result.OverridesCopied);

            InstallStageText = Language.Get("Lang_MainWindowViewModel_058");
            InstallPercent = 100;
            InstallFileText = string.Empty;
            _downloadManager.CompleteTask(downloadTask.TaskId);
        }
        catch (OperationCanceledException)
        {
            StatusIsError = false;
            StatusMessage = Language.Get("Lang_MainWindowViewModel_059");
            InstallStageText = Language.Get("Lang_MainWindowViewModel_059");
            _downloadManager.CancelTask(downloadTask.TaskId);
        }
        catch (Exception ex)
        {
            StatusIsError = true;
            StatusMessage = Language.Format("Lang_MainWindowViewModel_118", ex.Message);
            InstallStageText = Language.Get("Lang_MainWindowViewModel_060");
            _downloadManager.FailTask(downloadTask.TaskId, ex.Message);
        }
        finally
        {
            IsInstalling = false;
            InstallPercent = 0;
            InstallSizeText = string.Empty;
            InstallSpeedText = string.Empty;
            InstallFileText = string.Empty;
            _activeCts?.Dispose();
            _activeCts = null;
        }
    }

    /// <summary>
    /// 整合包安装进度 → 全局状态栏进度。
    /// </summary>
    private void OnModpackInstallProgressChanged(ModpackInstallProgress progress)
    {
        // 进度回调来自后台，允许只前进不后退，避免少量迟到的 CmlLib 进度把进度条拉回去。
        InstallPercent = Math.Max(
            InstallPercent,
            Math.Round(Math.Clamp(progress.Percent, 0d, 100d), 1));

        if (!string.IsNullOrWhiteSpace(progress.Stage))
            InstallStageText = progress.Stage;

        InstallFileText = progress.CurrentFile ?? string.Empty;
        InstallSpeedText = string.Empty;

        if (progress.TotalFiles > 0)
            InstallSizeText = Language.Format("Lang_MainWindowViewModel_119", progress.CompletedFiles, progress.TotalFiles);
        else
            InstallSizeText = string.Empty;
    }

    /// <summary>
    /// 打开资源包下载页（下载中心二级页）。
    /// </summary>
    private Task ShowResourcePackPageAsync()
        => OpenDownloadSubPageAsync(DownloadSubPageKind.ResourcePack);

    /// <summary>
    /// 打开模组下载页（下载中心二级页）。
    /// </summary>
    private Task ShowModsPageAsync()
        => OpenDownloadSubPageAsync(DownloadSubPageKind.Mod);

    /// <summary>
    /// 下载并安装指定版本。
    /// </summary>
    private async Task InstallVersionAsync(VersionItemViewModel? item)
    {
        if (item is null)
            return;

        if (IsInstalling)
        {
            StatusMessage = Language.Get("Lang_MainWindowViewModel_039");
            return;
        }

        if (item.IsInstalled)
        {
            StatusMessage = Language.Format("Lang_MainWindowViewModel_120", item.Name);
            return;
        }

        SaveSettings();

        _activeCts?.Dispose();
        _activeCts = new CancellationTokenSource();
        var cancellationToken = _activeCts.Token;

        IsInstalling = true;
        item.IsBusy = true;
        item.StatusText = Language.Get("Lang_MainWindowViewModel_061");
        InstallPercent = 0;
        InstallStageText = Language.Format("Lang_MainWindowViewModel_121", item.Name);
        InstallSizeText = string.Empty;
        InstallSpeedText = string.Empty;
        InstallFileText = string.Empty;
        StatusMessage = Language.Format("Lang_MainWindowViewModel_122", item.Name);

        var downloadTask = _downloadManager.CreateTask(item.Name);
        var trackedProgress = new UiProgress<InstallProgressInfo>(info =>
        {
            OnInstallProgressChanged(info);
            ReportInstallProgress(downloadTask, info);
        });
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken, downloadTask.CancellationToken);
        var downloadToken = linkedCts.Token;

        try
        {
            await _minecraftService
                .InstallAsync(item.Name, trackedProgress, downloadToken)
                .ConfigureAwait(true);

            item.IsInstalled = true;
            item.StatusText = Language.Get("Lang_MainWindowViewModel_051");
            StatusMessage = Language.Format("Lang_MainWindowViewModel_123", item.Name);

            // 同步在线列表中同名条目的安装状态。
            foreach (var online in OnlineVersions.Where(v => v.Name == item.Name))
                online.IsInstalled = true;

            await RefreshLocalVersionsAsync().ConfigureAwait(true);
            SelectedLocalVersion = GetAllLocalVersions()
                                       .FirstOrDefault(v => v.Name == item.Name)
                                   ?? SelectedLocalVersion;
            _downloadManager.CompleteTask(downloadTask.TaskId);
        }
        catch (OperationCanceledException)
        {
            StatusMessage = Language.Format("Lang_MainWindowViewModel_124", item.Name);
            item.StatusText = Language.Get("Lang_MainWindowViewModel_053");
            _downloadManager.CancelTask(downloadTask.TaskId);
        }
        catch (Exception ex)
        {
            StatusMessage = Language.Format("Lang_MainWindowViewModel_125", item.Name, ex.Message);
            item.StatusText = Language.Get("Lang_MainWindowViewModel_054");
            _downloadManager.FailTask(downloadTask.TaskId, ex.Message);
        }
        finally
        {
            IsInstalling = false;
            item.IsBusy = false;
            InstallPercent = 0;
            _activeCts?.Dispose();
            _activeCts = null;
        }
    }

    /// <summary>
    /// 使用离线会话启动指定版本，并等待游戏进程退出。
    /// </summary>
    private async Task LaunchVersionAsync(VersionItemViewModel? item)
    {
        if (item is null)
        {
            StatusIsError = false;
            StatusMessage = Language.Get("Lang_MainWindowViewModel_062");
            return;
        }

        if (IsGameRunning)
        {
            StatusMessage = Language.Get("Lang_MainWindowViewModel_063");
            return;
        }

        if (IsInstalling)
        {
            StatusMessage = Language.Get("Lang_MainWindowViewModel_064");
            return;
        }

        if (IsLaunchInProgress)
        {
            StatusMessage = Language.Get("Lang_MainWindowViewModel_065");
            return;
        }

        SaveSettings();

        _activeCts?.Dispose();
        _activeCts = new CancellationTokenSource();
        var cancellationToken = _activeCts.Token;

        item.IsBusy = true;
        GameLogs.Clear();
        ClearGameOutputBuffer();
        StatusIsError = false;

        try
        {
            // 启动流程本身是互斥的：一旦开始，其他版本卡片同步变灰。
            // 这个状态只影响启动按钮，不影响搜索、下载、列表刷新等无关控件。
            IsLaunchInProgress = true;

            // ---------- 第 1 步：准备账号会话（先做，账号无效时不必浪费时间校验文件）----------
            CmlLib.Core.Auth.MSession? premiumSession = null;

            if (UseMicrosoftAccount)
            {
                item.StatusText = Language.Get("Lang_MainWindowViewModel_066");
                StatusMessage = Language.Format("Lang_MainWindowViewModel_126", SelectedMicrosoftAccount?.Name ?? string.Empty);

                try
                {
                    premiumSession = await _microsoftAuthService
                        .AuthenticateAsync(SelectedMicrosoftAccount?.Identifier, cancellationToken)
                        .ConfigureAwait(true);
                }
                catch (Exception ex)
                {
                    StatusIsError = true;
                    StatusMessage = Language.Format("Lang_MainWindowViewModel_127", ex.Message);
                    MicrosoftLoginStatus = Language.Format("Lang_MainWindowViewModel_128", ex.Message);
                    return;
                }

                MicrosoftLoginStatus = Language.Format("Lang_MainWindowViewModel_129", premiumSession.Username);
                StatusMessage = Language.Format("Lang_MainWindowViewModel_130", premiumSession.Username);
            }
            else
            {
                // 离线模式：记录玩家名到历史，供下次快速选择。
                RecordOfflineName(PlayerName);
            }

            // ---------- 第 2 步：校验并补全游戏文件（含 Java 运行时）----------
            // 这一阶段可能会下载缺失文件，必须把进度显示出来，否则用户会觉得“点了一下没反应”。
            if (CheckFilesBeforeLaunch)
            {
                IsInstalling = true;
                InstallPercent = 0;
                InstallSizeText = string.Empty;
                InstallSpeedText = string.Empty;
                InstallFileText = string.Empty;
                InstallStageText = Language.Format("Lang_MainWindowViewModel_131", item.Name);
                item.StatusText = Language.Get("Lang_MainWindowViewModel_067");
                StatusMessage = Language.Format("Lang_MainWindowViewModel_132", item.Name);

                await _minecraftService
                    .InstallAsync(item.Name, _installProgress, cancellationToken)
                    .ConfigureAwait(true);

                IsInstalling = false;
            }

            // ---------- 第 3 步：解析并校验 Java 运行时 ----------
            item.StatusText = Language.Get("Lang_MainWindowViewModel_068");
            StatusMessage = Language.Format("Lang_MainWindowViewModel_133", item.Name);

            var javaRuntime = await ResolveJavaRuntimeForLaunchAsync(item.Name, cancellationToken)
                .ConfigureAwait(true);

            // 自动下载失败且用户选择手动下载时，不再继续启动。
            if (javaRuntime is null)
                return;

            // ---------- 第 4 步：构建并启动游戏进程 ----------
            var request = new LaunchRequest
            {
                PlayerName = NormalizePlayerName(PlayerName),
                JavaPath = javaRuntime?.Path,
                MaxMemoryMb = GetVersionMemoryMb(item.Name),
                WindowWidth = 1280,
                WindowHeight = 720,
                // 文件已在第 1 步校验，这里不再重复校验。
                CheckFilesBeforeLaunch = false,
                InstanceDirectory = ResolveInstanceDirectory(item.Name),
                // 正版账号使用认证服务返回的会话；离线模式保持 null，由服务生成离线会话。
                Session = premiumSession,
            };

            var actualGameDirectory =
                !string.IsNullOrWhiteSpace(request.InstanceDirectory) &&
                Directory.Exists(request.InstanceDirectory)
                    ? request.InstanceDirectory
                    : _minecraftService.GameDirectory;

            // 原版离线皮肤注入：只在离线账号、且版本 <= 1.19.2 时由注入器处理。
            if (!UseMicrosoftAccount)
            {
                try
                {
                    await OfflineSkinInjector
                        .ApplyAsync(
                            item.Name,
                            actualGameDirectory,
                            OfflineSkinMode,
                            OfflineSkinMojangId,
                            OfflineSkinCustomPath,
                            AppendAppLog,
                            cancellationToken)
                        .ConfigureAwait(true);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    // 皮肤只是附加功能，注入失败不能阻止游戏启动，但必须留下明确日志。
                    AppendAppLog("[皮肤] 注入离线皮肤失败，本次按原版皮肤启动：" + ex.Message);
                }
            }

            item.StatusText = Language.Get("Lang_MainWindowViewModel_069");
            IsGameRunning = true;

            // 联机页已经拿到 Terracotta 暴露的本地地址时，把地址带进启动提示，
            // 方便玩家启动后直接在“多人游戏”里连接（不修改游戏文件、不注入进程）。
            var multiplayerAddress = Multiplayer.ServerAddress;
            var multiplayerHint = string.IsNullOrWhiteSpace(multiplayerAddress)
                ? string.Empty
                : Language.Format("Lang_MainWindowViewModel_134", multiplayerAddress);

            StatusMessage = premiumSession is null
                ? Language.Format("Lang_MainWindowViewModel_135", item.Name, request.PlayerName, javaRuntime?.MajorVersion, multiplayerHint)
                : Language.Format("Lang_MainWindowViewModel_136", item.Name, premiumSession.Username, javaRuntime?.MajorVersion, multiplayerHint);

            var startedAt = DateTime.UtcNow;
            var exitCode = await _minecraftService
                .LaunchAsync(item.Name, request, null, AppendGameLog, cancellationToken)
                .ConfigureAwait(true);

            var runningSeconds = (DateTime.UtcNow - startedAt).TotalSeconds;

            // 任何非零退出码都先做日志诊断；此时进程已经完全退出，latest.log 不再被 Java 锁定。
            if (exitCode != 0)
            {
                StatusIsError = true;
                StatusMessage = Language.Format("Lang_MainWindowViewModel_137", runningSeconds, exitCode);

                var diagnosis = await GameCrashDiagnosisService
                    .DiagnoseAsync(actualGameDirectory, SnapshotGameOutput(), cancellationToken)
                    .ConfigureAwait(true);

                AppendAppLog($"崩溃诊断：{diagnosis.Cause}；建议：{diagnosis.Suggestion}");
                await ShowCrashDiagnosticsDialogAsync(diagnosis).ConfigureAwait(true);
            }
            else
            {
                StatusMessage = Language.Format("Lang_MainWindowViewModel_140", exitCode, FormatDuration(runningSeconds));
            }
        }
        catch (OperationCanceledException)
        {
            StatusMessage = Language.Format("Lang_MainWindowViewModel_141", item.Name);
        }
        catch (Exception ex)
        {
            StatusIsError = true;
            StatusMessage = Language.Format("Lang_MainWindowViewModel_142", item.Name, ex.Message);
            AppendAppLog(Language.Format("Lang_MainWindowViewModel_143", ex.Message));

            await ShowLaunchFailureDialogAsync(
                    Language.Get("Lang_MainWindowViewModel_072"),
                    Language.Format("Lang_MainWindowViewModel_144", item.Name, ex.Message) +
                    Language.Get("Lang_MainWindowViewModel_074") +
                    Language.Get("Lang_MainWindowViewModel_075"))
                .ConfigureAwait(true);
        }
        finally
        {
            IsInstalling = false;
            IsGameRunning = false;
            item.IsBusy = false;
            item.StatusText = string.Empty;
            InstallPercent = 0;
            _activeCts?.Dispose();
            _activeCts = null;
            IsLaunchInProgress = false;
        }
    }

    /// <summary>
    /// 取消当前正在进行的安装 / 启动前校验任务。
    /// </summary>
    private void CancelActiveOperation()
    {
        if (_activeCts is null || _activeCts.IsCancellationRequested)
            return;

        StatusMessage = Language.Get("Lang_MainWindowViewModel_076");
        _activeCts.Cancel();
    }

    /// <summary>
    /// 解析启动所需 Java；缺少匹配版本时按设置自动下载，
    /// 全部镜像失败后提示用户前往 Oracle 手动下载。
    /// </summary>
    private async Task<JavaRuntimeInfo?> ResolveJavaRuntimeForLaunchAsync(
        string versionName,
        CancellationToken cancellationToken)
    {
        // 用户明确指定了 Java 路径时，保持原行为（即使版本偏低也按用户意图使用）。
        if (!string.IsNullOrWhiteSpace(JavaPathForLaunch))
        {
            return await _minecraftService
                .ResolveJavaRuntimeAsync(versionName, JavaPathForLaunch, cancellationToken)
                .ConfigureAwait(true);
        }

        var requiredMajor = await _minecraftService
            .GetRequiredJavaMajorVersionAsync(versionName, cancellationToken)
            .ConfigureAwait(true);

        if (requiredMajor <= 0)
        {
            return await _minecraftService
                .ResolveJavaRuntimeAsync(versionName, null, cancellationToken)
                .ConfigureAwait(true);
        }

        // 先复用现有解析链路：它会检查本机、CmlLib 自带 runtime 和启动器运行库。
        try
        {
            var existing = await _minecraftService
                .ResolveJavaRuntimeAsync(versionName, null, cancellationToken)
                .ConfigureAwait(true);

            if (existing is not null)
            {
                AppendAppLog(Language.Format("Lang_MainWindowViewModel_145", existing.MajorVersion, existing.Path));
                return existing;
            }
        }
        catch (InvalidOperationException)
        {
            // 没有匹配版本，继续自动下载。
        }

        var compatible = await _javaRuntimeManager
            .FindCompatibleAsync(requiredMajor, cancellationToken)
            .ConfigureAwait(true);

        if (compatible is not null)
        {
            AppendAppLog(Language.Format("Lang_MainWindowViewModel_145", compatible.MajorVersion, compatible.Path));
            return compatible;
        }

        if (!AutoDownloadJava)
        {
            await PromptManualJavaDownloadAsync(
                    requiredMajor,
                    Language.Get("Lang_MainWindowViewModel_077"))
                .ConfigureAwait(true);
            return null;
        }

        IsInstalling = true;
        InstallPercent = 0;
        InstallSizeText = string.Empty;
        InstallSpeedText = string.Empty;
        InstallFileText = string.Empty;
        InstallStageText = Language.Format("Lang_MainWindowViewModel_146", requiredMajor);
        StatusMessage = InstallStageText;
        StatusIsError = false;

        try
        {
            var installed = await _javaRuntimeManager
                .InstallAsync(requiredMajor, _installProgress, cancellationToken)
                .ConfigureAwait(true);

            await RefreshJavaCandidatesAsync().ConfigureAwait(true);
            InstallStageText = Language.Format("Lang_MainWindowViewModel_147", requiredMajor);
            StatusMessage = InstallStageText;
            AppendAppLog(Language.Format("Lang_MainWindowViewModel_148", installed.MajorVersion, installed.Path));
            return installed;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppendAppLog(Language.Format("Lang_MainWindowViewModel_149", ex.Message));
            await PromptManualJavaDownloadAsync(requiredMajor, ex.Message).ConfigureAwait(true);
            return null;
        }
        finally
        {
            IsInstalling = false;
            InstallPercent = 0;
            InstallSpeedText = string.Empty;
        }
    }

    /// <summary>
    /// 自动下载全部失败后，询问是否打开 Oracle 官方下载页。
    /// </summary>
    private async Task PromptManualJavaDownloadAsync(int requiredMajor, string reason)
    {
        StatusIsError = true;
        StatusMessage = Language.Format("Lang_MainWindowViewModel_150", requiredMajor, reason);

        var confirmed = await ConfirmDialog.ShowAsync(
                Language.Get("Lang_MainWindowViewModel_078"),
                Language.Format("Lang_MainWindowViewModel_151", requiredMajor, reason) +
                Language.Get("Lang_MainWindowViewModel_079"),
                Language.Get("Lang_MainWindowViewModel_080"),
                Language.Get("Lang_MicrosoftLoginDialog_011"))
            .ConfigureAwait(true);

        if (!confirmed)
        {
            StatusMessage = Language.Format("Lang_MainWindowViewModel_152", requiredMajor);
            return;
        }

        SystemIntegration.OpenUrl("https://www.oracle.com/java/technologies/downloads/");
        StatusMessage =
            Language.Get("Lang_MainWindowViewModel_081");
        AppendAppLog(Language.Get("Lang_MainWindowViewModel_082"));
    }

    /// <summary>
    /// 游戏崩溃诊断弹窗：展示可能原因、建议和关键堆栈，并提供日志/复制入口。
    /// </summary>
    private async Task ShowCrashDiagnosticsDialogAsync(GameCrashDiagnosis diagnosis)
    {
        await CrashDiagnosticsDialog.ShowAsync(diagnosis).ConfigureAwait(true);
    }

    /// <summary>
    /// 启动失败弹窗：提供“查看详细日志”入口，直接打开 latest.log 所在文件夹。
    /// </summary>
    private async Task ShowLaunchFailureDialogAsync(string title, string message)
    {
        var openLogs = await ConfirmDialog
            .ShowAsync(title, message, Language.Get("Lang_MainWindowViewModel_083"), Language.Get("Lang_MainWindow_005"))
            .ConfigureAwait(true);

        if (openLogs)
            OpenLogsFolder();
    }

    /// <summary>
    /// 判断该版本是否应使用“版本隔离”：勾选了隔离选项，且版本文件夹看起来是独立实例
    /// （包含 mods / saves / options.txt 等，典型的 PCL2、HMCL 隔离实例）。
    /// </summary>
    /// <param name="versionName">版本名称。</param>
    /// <returns>作为游戏目录的文件夹；不需要隔离时返回 null。</returns>
    private string? ResolveInstanceDirectory(string versionName)
    {
        if (!UseVersionIsolation)
            return null;

        if (!_minecraftService.LooksLikeIsolatedInstance(versionName))
            return null;

        var directory = _minecraftService.GetVersionDirectory(versionName);
        AppendAppLog(Language.Format("Lang_MainWindowViewModel_153", directory));
        return directory;
    }

    /// <summary>
    /// 把秒数格式化为便于阅读的时长文本。
    /// </summary>
    private static string FormatDuration(double seconds)
        => seconds < 60
            ? Language.Format("Lang_MainWindowViewModel_154", seconds)
            : Language.Format("Lang_MainWindowViewModel_155", seconds / 60);

    /// <summary>
    /// 选择新的游戏目录并刷新版本列表。
    /// </summary>
    private async Task BrowseGameDirectoryAsync()
    {
        if (FilePicker is null)
            return;

        var directory = await FilePicker.PickFolderAsync(Language.Get("Lang_MainWindowViewModel_084")).ConfigureAwait(true);
        if (!string.IsNullOrWhiteSpace(directory))
            await ChangeGameDirectoryAsync(directory).ConfigureAwait(true);
    }

    /// <summary>
    /// 让用户手动选择 Java 可执行文件。
    /// </summary>
    private async Task BrowseJavaAsync()
    {
        if (FilePicker is null)
            return;

        var javaPath = await FilePicker.PickJavaExecutableAsync().ConfigureAwait(true);
        if (string.IsNullOrWhiteSpace(javaPath))
            return;

        JavaPath = javaPath;
        SelectedJava = JavaCandidates.FirstOrDefault(c =>
            string.Equals(c.Path, javaPath, PathComparison));
        StatusMessage = $"已选择 Java：{javaPath}";
    }

    /// <summary>
    /// 选择新的 Java 运行库存储目录。
    /// </summary>
    private async Task BrowseJavaRuntimeDirectoryAsync()
    {
        if (FilePicker is null)
            return;

        var directory = await FilePicker
            .PickFolderAsync(Language.Get("Lang_MainWindowViewModel_085"))
            .ConfigureAwait(true);

        if (string.IsNullOrWhiteSpace(directory))
            return;

        JavaRuntimeDirectory = directory;
        SaveSettings();
        StatusMessage = Language.Format("Lang_MainWindowViewModel_156", directory);
    }

    /// <summary>
    /// 切换到指定游戏目录。
    /// </summary>
    private async Task ChangeGameDirectoryAsync(string directory)
    {
        directory = directory.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(directory))
            return;

        try
        {
            Directory.CreateDirectory(directory);
        }
        catch (Exception ex)
        {
            StatusMessage = Language.Format("Lang_MainWindowViewModel_157", ex.Message);
            return;
        }

        GameDirectory = directory;
        _minecraftService.UseGameDirectory(directory);
        SaveSettings();

        await RefreshLocalVersionsAsync().ConfigureAwait(true);
    }

    /// <summary>
    /// 在系统文件管理器中打开游戏目录。
    /// </summary>
    private void OpenGameDirectory()
    {
        try
        {
            Directory.CreateDirectory(GameDirectory);
        }
        catch (Exception)
        {
            // 目录无法创建时仍尝试打开，由系统返回失败提示。
        }

        if (!SystemIntegration.OpenDirectory(GameDirectory))
            StatusMessage = Language.Format("Lang_MainWindowViewModel_158", GameDirectory);
    }

    /// <summary>
    /// 让用户选择自定义的版本目录（versions）。
    /// </summary>
    private async Task BrowseVersionsDirectoryAsync()
    {
        if (FilePicker is null)
            return;

        var directory = await FilePicker.PickFolderAsync(Language.Get("Lang_MainWindowViewModel_086")).ConfigureAwait(true);
        if (!string.IsNullOrWhiteSpace(directory))
            await ChangeVersionsDirectoryAsync(directory).ConfigureAwait(true);
    }

    /// <summary>
    /// 切换版本目录；传入空字符串表示恢复为游戏目录下的默认 versions 目录。
    /// </summary>
    private async Task ChangeVersionsDirectoryAsync(string directory)
    {
        directory = directory.Trim().Trim('"');

        if (!string.IsNullOrWhiteSpace(directory))
        {
            try
            {
                Directory.CreateDirectory(directory);
            }
            catch (Exception ex)
            {
                StatusMessage = Language.Format("Lang_MainWindowViewModel_159", ex.Message);
                return;
            }
        }

        VersionsDirectory = directory;
        _minecraftService.UseVersionsDirectory(directory);
        SaveSettings();

        await RefreshLocalVersionsAsync().ConfigureAwait(true);

        StatusMessage = string.IsNullOrWhiteSpace(directory)
            ? Language.Format("Lang_MainWindowViewModel_160", VersionsDirectoryText)
            : Language.Format("Lang_MainWindowViewModel_161", directory);
    }

    /// <summary>
    /// 在系统文件管理器中打开版本目录。
    /// </summary>
    private void OpenVersionsDirectory()
    {
        var directory = VersionsDirectoryText;

        try
        {
            Directory.CreateDirectory(directory);
        }
        catch (Exception)
        {
            // 目录无法创建时仍尝试打开，由系统返回失败提示。
        }

        if (!SystemIntegration.OpenDirectory(directory))
            StatusMessage = Language.Format("Lang_MainWindowViewModel_162", directory);
    }

    /// <summary>
    /// 在系统文件管理器中打开指定版本的文件夹。
    /// </summary>
    /// <param name="versionName">版本名称；为空时不做任何操作。</param>
    private void OpenVersionFolder(string? versionName)
    {
        if (string.IsNullOrWhiteSpace(versionName))
        {
            StatusMessage = Language.Get("Lang_MainWindowViewModel_062");
            return;
        }

        var directory = _minecraftService.GetVersionDirectory(versionName);

        if (!Directory.Exists(directory))
        {
            StatusMessage = Language.Format("Lang_MainWindowViewModel.VersionSettings_003", directory);
            return;
        }

        if (SystemIntegration.OpenDirectory(directory))
            StatusMessage = Language.Format("Lang_MainWindowViewModel_163", directory);
        else
            StatusMessage = Language.Format("Lang_MainWindowViewModel_164", directory);
    }

    /// <summary>
    /// 重新扫描本机 Java 运行时，并逐个实际执行 <c>java -version</c> 校验可用性与版本号。
    /// 磁盘上存在 java.exe 并不等于可用（运行时文件残缺时 JVM 会直接拒绝启动），必须校验。
    /// </summary>
    private async Task RefreshJavaCandidatesAsync()
    {
        var rawCandidates = _minecraftService.FindJavaCandidates();

        JavaCandidates.Clear();

        foreach (var raw in rawCandidates)
        {
            var info = await JavaRuntimeProbe.ProbeAsync(raw.Path).ConfigureAwait(true);

            var displayName = info is null
                ? Language.Format("Lang_MainWindowViewModel_165", raw.DisplayName)
                : $"{raw.DisplayName}（Java {info.MajorVersion}）";

            JavaCandidates.Add(new JavaCandidate(raw.Path, displayName)
            {
                IsUsable = info is not null,
                MajorVersion = info?.MajorVersion ?? 0,
            });
        }

        if (!string.IsNullOrWhiteSpace(JavaPath))
        {
            _selectedJava = JavaCandidates.FirstOrDefault(c =>
                string.Equals(c.Path, JavaPath, PathComparison));
            OnPropertyChanged(nameof(SelectedJava));
        }

        OnPropertyChanged(nameof(JavaDetectedText));
    }

    /// <summary>
    /// 接收安装进度并更新界面状态。
    /// </summary>
    private void OnInstallProgressChanged(InstallProgressInfo info)
    {
        InstallPercent = Math.Round(Math.Clamp(info.Ratio, 0d, 1d) * 100d, 1);

        if (!string.IsNullOrWhiteSpace(info.Stage))
            InstallStageText = info.Stage;

        InstallSizeText = info.SizeText;

        // 优先使用下载器直接给出的速度；CmlLib 不提供速度时按字节增量计算。
        var speedText = info.SpeedText;
        var now = DateTime.UtcNow;
        var elapsed = (now - _lastInstallSpeedAt).TotalSeconds;
        if (info.ProgressedBytes < _lastInstallBytes)
            _lastInstallBytes = 0;

        if (string.IsNullOrEmpty(speedText) && info.ProgressedBytes > 0 && elapsed >= 0.25)
        {
            var delta = info.ProgressedBytes - _lastInstallBytes;
            if (delta > 0)
                speedText = DownloadSpeedFormatter.Format(delta / elapsed);
        }

        if (info.ProgressedBytes > 0 && elapsed >= 0.25)
        {
            _lastInstallBytes = info.ProgressedBytes;
            _lastInstallSpeedAt = now;
        }

        InstallSpeedText = speedText;

        if (string.IsNullOrWhiteSpace(info.CurrentFile))
        {
            InstallFileText = info.TotalTasks > 0
                ? Language.Format("Lang_MainWindowViewModel_119", info.ProgressedTasks, info.TotalTasks)
                : string.Empty;
        }
        else
        {
            var fileName = Path.GetFileName(info.CurrentFile);
            InstallFileText = info.TotalTasks > 0
                ? Language.Format("Lang_MainWindowViewModel_166", info.ProgressedTasks, info.TotalTasks, fileName)
                : fileName;
        }
    }

    /// <summary>
    /// 追加一行镜像日志（下载源切换 / 失败原因），显示在日志面板里。
    /// </summary>
    /// <param name="message">镜像处理器给出的一行说明。</param>
    private void AppendMirrorLog(string message)
        => AppendAppLog(string.IsNullOrWhiteSpace(message) ? Language.Get("Lang_MainWindowViewModel_087") : Language.Format("Lang_MainWindowViewModel_167", message));

    /// <summary>
    /// 追加一行启动器日志（网络 / 下载 / 模组搜索等），写进独立的 <see cref="AppLogs"/>。
    /// </summary>
    private void AppendAppLog(string line)
    {
        if (string.IsNullOrEmpty(line))
            return;

        LauncherLogWriter.Write("[APP] " + line);

        Dispatcher.UIThread.Post(() =>
        {
            AppLogs.Add(line);
            while (AppLogs.Count > 300)
                AppLogs.RemoveAt(0);
        }, DispatcherPriority.Background);
    }

    /// <summary>
    /// 追加一行游戏日志（自动切换回 UI 线程，并限制日志长度）。
    /// </summary>
    private void AppendGameLog(string line)
    {
        if (string.IsNullOrEmpty(line))
            return;

        LauncherLogWriter.Write("[GAME] " + line);

        lock (_gameOutputSync)
        {
            _gameOutputBuffer.Add(line);
            if (_gameOutputBuffer.Count > MaxGameOutputBufferLines)
                _gameOutputBuffer.RemoveRange(0, _gameOutputBuffer.Count - MaxGameOutputBufferLines);
        }

        Dispatcher.UIThread.Post(() =>
        {
            GameLogs.Add(line);
            while (GameLogs.Count > 300)
                GameLogs.RemoveAt(0);
        }, DispatcherPriority.Background);
    }

    private void ClearGameOutputBuffer()
    {
        lock (_gameOutputSync)
            _gameOutputBuffer.Clear();
    }

    private IReadOnlyList<string> SnapshotGameOutput()
    {
        lock (_gameOutputSync)
            return _gameOutputBuffer.ToArray();
    }

    /// <summary>
    /// 规范化离线会话名称：仅保留字母、数字和下划线，长度限制为 3 ~ 16。
    /// </summary>
    private static string NormalizeOfflineName(string? name)
    {
        var cleaned = new string((name ?? string.Empty)
            .Where(c => char.IsLetterOrDigit(c) || c == '_')
            .ToArray());

        if (cleaned.Length > 16)
            cleaned = cleaned[..16];

        return cleaned;
    }

    private static string NormalizePlayerName(string? name)
    {
        var cleaned = NormalizeOfflineName(name);
        return cleaned.Length == 0 ? "Steve" : cleaned;
    }

    /// <summary>
    /// 创建带异常兜底的异步命令。
    /// </summary>
    private AsyncRelayCommand CreateCommand(Func<object?, Task> execute)
        => new(execute, _ => !IsBusy && !IsInstalling)
        {
            ErrorHandler = ex => StatusMessage = Language.Format("Lang_MainWindowViewModel_168", ex.Message),
        };

    /// <summary>
    /// 各平台默认的游戏目录路径。
    /// </summary>
    private static string MinecraftPathDefault => CmlLib.Core.MinecraftPath.GetOSDefaultPath();
}
