using System.Windows.Input;

namespace DPL.ViewModels;

/// <summary>
/// 主 ViewModel 的联机页部分：负责组装联机 ViewModel 与侧边栏命令。
/// 拆成 partial 文件，避免把 Terracotta 相关代码混进启动流程。
/// </summary>
public sealed partial class MainWindowViewModel
{
    /// <summary>联机页面 ViewModel。</summary>
    public MultiplayerViewModel Multiplayer { get; private set; } = null!;

    /// <summary>打开“联机”页面。</summary>
    public ICommand ShowMultiplayerPageCommand { get; private set; } = null!;

    private void InitializeMultiplayer()
    {
        Multiplayer = new MultiplayerViewModel(
            () => PlayerName,
            line => AppendAppLog(line));

        ShowMultiplayerPageCommand = new AsyncRelayCommand(_ => ShowMultiplayerAsync());
    }

    private async Task ShowMultiplayerAsync()
    {
        CurrentPageIndex = 6;
        await Multiplayer.OnShownAsync().ConfigureAwait(true);
    }

    /// <summary>退出应用前停止联机进程（由 App 在 desktop.Exit 中调用）。</summary>
    public void ShutdownMultiplayer() => Multiplayer?.Shutdown();
}
