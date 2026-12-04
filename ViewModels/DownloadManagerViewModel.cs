using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Windows.Input;
using DPL.Models;
using DPL.Services;

namespace DPL.ViewModels;

/// <summary>
/// 下载管理页的 ViewModel：直接观察全局 <see cref="DownloadManagerService.ActiveTasks"/>。
/// </summary>
public sealed class DownloadManagerViewModel : ViewModelBase
{
    private readonly DownloadManagerService _downloadManager;

    /// <summary>创建下载管理页 ViewModel。</summary>
    /// <param name="downloadManager">全局下载任务管理器。</param>
    /// <param name="backToMain">返回主界面的回调。</param>
    public DownloadManagerViewModel(DownloadManagerService downloadManager, Action backToMain)
    {
        _downloadManager = downloadManager;
        BackToMainCommand = new RelayCommand(_ => backToMain());

        ActiveTasks.CollectionChanged += OnActiveTasksChanged;
        foreach (var task in ActiveTasks)
            task.PropertyChanged += OnTaskPropertyChanged;
    }

    /// <summary>全局下载任务集合。</summary>
    public ObservableCollection<DownloadTask> ActiveTasks => _downloadManager.ActiveTasks;

    /// <summary>页面是否有任务。</summary>
    public bool HasTasks => ActiveTasks.Count > 0;

    /// <summary>是否有下载中或已暂停的任务。</summary>
    public bool HasActiveDownloadTasks => ActiveTasks.Any(task =>
        task.Status is DownloadTaskStatus.Downloading or DownloadTaskStatus.Paused);

    /// <summary>
    /// 悬浮球显示条件：下载中 / 暂停，或需要用户处理失败任务。
    /// 已取消的任务不触发显示，避免取消后悬浮球重新出现。
    /// </summary>
    public bool HasVisibleDownloadTasks => ActiveTasks.Any(task =>
        (task.Status is DownloadTaskStatus.Downloading or DownloadTaskStatus.Paused) ||
        (task.Status == DownloadTaskStatus.Failed &&
         !string.Equals(task.ErrorMessage, "已取消", StringComparison.Ordinal)));

    /// <summary>正在下载的任务数量（悬浮球徽标）。</summary>
    public int DownloadingTaskCount => ActiveTasks.Count(task =>
        task.Status == DownloadTaskStatus.Downloading);

    /// <summary>是否有正在下载的任务（徽标显示条件）。</summary>
    public bool HasDownloadingTasks => DownloadingTaskCount > 0;

    /// <summary>悬浮球透明度：有可见任务时 1，全部完成 / 取消后 0。</summary>
    public double BallOpacity => HasVisibleDownloadTasks ? 1d : 0d;

    /// <summary>页面标题下方的任务数量说明。</summary>
    public string TaskSummaryText => ActiveTasks.Count == 0
        ? "没有正在进行的下载"
        : $"共 {ActiveTasks.Count} 个任务 · 完成的下载会在 5 秒后自动移除";

    /// <summary>返回主界面。</summary>
    public ICommand BackToMainCommand { get; }

    /// <summary>切换暂停 / 继续。</summary>
    public void TogglePause(DownloadTask task) => _downloadManager.TogglePause(task.TaskId);

    /// <summary>取消任务。</summary>
    public void Cancel(DownloadTask task) => _downloadManager.CancelTask(task.TaskId);

    /// <summary>手动移除已结束的任务。</summary>
    public void Remove(DownloadTask task) => _downloadManager.RemoveTask(task.TaskId);

    private void OnActiveTasksChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems is not null)
        {
            foreach (DownloadTask task in e.OldItems)
                task.PropertyChanged -= OnTaskPropertyChanged;
        }

        if (e.NewItems is not null)
        {
            foreach (DownloadTask task in e.NewItems)
                task.PropertyChanged += OnTaskPropertyChanged;
        }

        NotifyTaskState();
    }

    private void OnTaskPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DownloadTask.Status))
            NotifyTaskState();
    }

    private void NotifyTaskState()
    {
        OnPropertyChanged(nameof(HasTasks));
        OnPropertyChanged(nameof(HasActiveDownloadTasks));
        OnPropertyChanged(nameof(HasVisibleDownloadTasks));
        OnPropertyChanged(nameof(DownloadingTaskCount));
        OnPropertyChanged(nameof(HasDownloadingTasks));
        OnPropertyChanged(nameof(BallOpacity));
        OnPropertyChanged(nameof(TaskSummaryText));
    }
}
