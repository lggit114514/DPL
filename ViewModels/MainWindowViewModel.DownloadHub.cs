using System.Windows.Input;

namespace DPL.ViewModels;

/// <summary>
/// 主 ViewModel 的下载中心路由部分。
/// ModBrowser / ResourcePackBrowser 实例在主构造函数中只创建一次，切页时只切换可见性。
/// </summary>
public sealed partial class MainWindowViewModel
{
    private DownloadSubPageKind _downloadSubPage = DownloadSubPageKind.Hub;

    /// <summary>下载中心当前二级页面。</summary>
    public DownloadSubPageKind DownloadSubPage
    {
        get => _downloadSubPage;
        set
        {
            if (!SetProperty(ref _downloadSubPage, value))
                return;

            NotifyDownloadState();
            SyncDownloadActivation();
        }
    }

    /// <summary>下载页当前是否显示大厅。</summary>
    public bool IsDownloadHub => IsDownloadPage && DownloadSubPage == DownloadSubPageKind.Hub;

    /// <summary>下载页当前是否显示游戏本体下载。</summary>
    public bool IsDownloadGame => IsDownloadPage && DownloadSubPage == DownloadSubPageKind.Game;

    /// <summary>下载页当前是否显示模组下载。</summary>
    public bool IsDownloadMod => IsDownloadPage && DownloadSubPage == DownloadSubPageKind.Mod;

    /// <summary>下载页当前是否显示资源包下载。</summary>
    public bool IsDownloadResourcePack =>
        IsDownloadPage && DownloadSubPage == DownloadSubPageKind.ResourcePack;

    /// <summary>是否显示“返回下载中心”栏。</summary>
    public bool IsDownloadSecondary => IsDownloadPage && DownloadSubPage != DownloadSubPageKind.Hub;

    /// <summary>打开游戏本体下载。</summary>
    public ICommand OpenDownloadGameCommand { get; private set; } = null!;

    /// <summary>打开模组下载。</summary>
    public ICommand OpenDownloadModsCommand { get; private set; } = null!;

    /// <summary>打开资源包下载。</summary>
    public ICommand OpenDownloadResourcePacksCommand { get; private set; } = null!;

    /// <summary>返回下载中心大厅。</summary>
    public ICommand BackToDownloadHubCommand { get; private set; } = null!;

    private void InitializeDownloadHub()
    {
        OpenDownloadGameCommand = new AsyncRelayCommand(
            _ => OpenDownloadSubPageAsync(DownloadSubPageKind.Game));
        OpenDownloadModsCommand = new AsyncRelayCommand(
            _ => OpenDownloadSubPageAsync(DownloadSubPageKind.Mod));
        OpenDownloadResourcePacksCommand = new AsyncRelayCommand(
            _ => OpenDownloadSubPageAsync(DownloadSubPageKind.ResourcePack));
        BackToDownloadHubCommand = new RelayCommand(_ => ShowDownloadHub());
    }

    /// <summary>切到下载大厅（侧边栏“下载”入口默认行为）。</summary>
    public void ShowDownloadHub()
    {
        DownloadSubPage = DownloadSubPageKind.Hub;
        CurrentPageIndex = 1;
    }

    /// <summary>切到下载中心的指定二级页面，并触发该页面的 OnShown 刷新。</summary>
    public async Task OpenDownloadSubPageAsync(DownloadSubPageKind subPage)
    {
        DownloadSubPage = subPage;
        CurrentPageIndex = 1;

        if (subPage == DownloadSubPageKind.Mod && ModBrowser is not null)
            await ModBrowser.OnShownAsync().ConfigureAwait(true);
        else if (subPage == DownloadSubPageKind.ResourcePack && ResourcePackBrowser is not null)
            await ResourcePackBrowser.OnShownAsync().ConfigureAwait(true);
    }

    /// <summary>下载页/二级页变化时同步模组与资源包页的激活状态。</summary>
    private void SyncDownloadActivation()
    {
        var onDownloadPage = CurrentPageIndex == 1;

        if (ModBrowser is not null)
            ModBrowser.IsActive = onDownloadPage && DownloadSubPage == DownloadSubPageKind.Mod;

        if (ResourcePackBrowser is not null)
            ResourcePackBrowser.IsActive = onDownloadPage &&
                                           DownloadSubPage == DownloadSubPageKind.ResourcePack;
    }

    /// <summary>通知所有下载中心路由属性。</summary>
    private void NotifyDownloadState()
    {
        OnPropertyChanged(nameof(IsDownloadHub));
        OnPropertyChanged(nameof(IsDownloadGame));
        OnPropertyChanged(nameof(IsDownloadMod));
        OnPropertyChanged(nameof(IsDownloadResourcePack));
        OnPropertyChanged(nameof(IsDownloadSecondary));
        OnPropertyChanged(nameof(IsModsPage));
        OnPropertyChanged(nameof(IsResourcePackPage));
    }
}
