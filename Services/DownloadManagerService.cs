using System.Collections.ObjectModel;
using Avalonia.Threading;
using DPL.Models;

namespace DPL.Services;

/// <summary>
/// 全局下载任务管理器（单例）。所有游戏本体、模组、资源包与整合包下载都通过这里登记任务，
/// 页面只观察同一个 <see cref="ActiveTasks"/> 集合。
/// </summary>
public sealed class DownloadManagerService
{
    private static readonly Lazy<DownloadManagerService> LazyInstance =
        new(() => new DownloadManagerService(), LazyThreadSafetyMode.ExecutionAndPublication);

    private const int CompletedTaskLifetimeSeconds = 5;

    /// <summary>应用内共享的唯一实例。</summary>
    public static DownloadManagerService Instance => LazyInstance.Value;

    /// <summary>所有仍在列表中的下载任务。</summary>
    public ObservableCollection<DownloadTask> ActiveTasks { get; } = new();

    /// <summary>有新任务登记时触发（用于自动跳转到下载管理页）。</summary>
    public event Action<DownloadTask>? TaskStarted;

    /// <summary>
    /// 登记一条新下载任务。
    /// </summary>
    /// <param name="fileName">文件名或任务标题。</param>
    /// <param name="totalSize">已知总字节数，0 表示未知。</param>
    public DownloadTask CreateTask(string fileName, long totalSize = 0)
    {
        var task = new DownloadTask(fileName, totalSize);
        ActiveTasks.Add(task);
        TaskStarted?.Invoke(task);
        return task;
    }

    /// <summary>
    /// 上报下载进度。速度优先使用调用方给出的值，否则按两次进度之间的增量估算。
    /// </summary>
    public void ReportProgress(
        DownloadTask task,
        double progress,
        long downloadedBytes,
        long totalBytes,
        double speedBytesPerSecond = 0)
    {
        if (!ActiveTasks.Contains(task) || task.Status is DownloadTaskStatus.Paused or DownloadTaskStatus.Completed or DownloadTaskStatus.Failed)
            return;

        var now = DateTime.UtcNow;
        var elapsed = (now - task.LastProgressAt).TotalSeconds;
        var measuredSpeed = speedBytesPerSecond;

        if (measuredSpeed <= 0 &&
            downloadedBytes > task.LastProgressBytes &&
            elapsed >= 0.25)
        {
            measuredSpeed = (downloadedBytes - task.LastProgressBytes) / elapsed;
        }

        if (measuredSpeed <= 0)
            measuredSpeed = task.Speed;

        task.LastProgressAt = now;
        task.LastProgressBytes = Math.Max(task.LastProgressBytes, downloadedBytes);
        task.SetProgress(progress, downloadedBytes, totalBytes, measuredSpeed);
    }

    /// <summary>暂停任务。</summary>
    public void PauseTask(Guid taskId)
    {
        var task = Find(taskId);
        if (task is null || task.Status != DownloadTaskStatus.Downloading)
            return;

        task.Pause();
        task.MarkPaused();
    }

    /// <summary>继续任务。</summary>
    public void ResumeTask(Guid taskId)
    {
        var task = Find(taskId);
        if (task is null || task.Status != DownloadTaskStatus.Paused)
            return;

        task.Resume();
        task.MarkDownloading();
    }

    /// <summary>在暂停与继续之间切换。</summary>
    public void TogglePause(Guid taskId)
    {
        var task = Find(taskId);
        if (task is null)
            return;

        if (task.Status == DownloadTaskStatus.Paused)
            ResumeTask(taskId);
        else if (task.Status == DownloadTaskStatus.Downloading)
            PauseTask(taskId);
    }

    /// <summary>取消任务：通知下载模块停止，并把任务标记为已取消。</summary>
    public void CancelTask(Guid taskId)
    {
        var task = Find(taskId);
        if (task is null || task.IsFinished)
            return;

        task.MarkFailed("已取消");
        task.Cancel();
        _ = ScheduleRemoval(task, CompletedTaskLifetimeSeconds);
    }

    /// <summary>标记任务完成，并在 5 秒后自动从列表移除。</summary>
    public void CompleteTask(Guid taskId)
    {
        var task = Find(taskId);
        if (task is null || task.IsFinished)
            return;

        task.MarkCompleted();
        _ = ScheduleRemoval(task, CompletedTaskLifetimeSeconds);
    }

    /// <summary>标记任务失败；失败任务保留到用户手动清除或再次开始下载。</summary>
    public void FailTask(Guid taskId, string message)
    {
        var task = Find(taskId);
        if (task is null || task.IsFinished)
            return;

        task.MarkFailed(string.IsNullOrWhiteSpace(message) ? "下载失败" : message);
    }

    /// <summary>手动移除任务。</summary>
    public void RemoveTask(Guid taskId)
    {
        var task = Find(taskId);
        if (task is not null)
            ActiveTasks.Remove(task);
    }

    private DownloadTask? Find(Guid taskId)
        => ActiveTasks.FirstOrDefault(task => task.TaskId == taskId);

    private async Task ScheduleRemoval(DownloadTask task, int seconds)
    {
        await Task.Delay(TimeSpan.FromSeconds(seconds)).ConfigureAwait(false);
        Dispatcher.UIThread.Post(() =>
        {
            if ((task.Status is DownloadTaskStatus.Completed or DownloadTaskStatus.Failed) &&
                ActiveTasks.Contains(task))
            {
                ActiveTasks.Remove(task);
            }
        });
    }
}
