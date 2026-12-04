using DPL.Models;
using DPL.Services.Modpacks;

namespace DPL.ViewModels;

/// <summary>
/// 主 ViewModel 的全局下载任务辅助部分：统一上报进度 / 结束任务。
/// 下载管理页只通过右下角悬浮球进入，不再自动切换页面。
/// </summary>
public sealed partial class MainWindowViewModel
{
    private void ReportInstallProgress(DownloadTask task, InstallProgressInfo info)
    {
        _downloadManager.ReportProgress(
            task,
            info.Ratio * 100d,
            info.ProgressedBytes,
            info.TotalBytes);
    }

    private void ReportModpackProgress(DownloadTask task, ModpackInstallProgress progress)
    {
        _downloadManager.ReportProgress(
            task,
            progress.Percent,
            progress.DownloadedBytes,
            progress.TotalBytes);
    }
}
