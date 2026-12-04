using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using DPL.Services;

namespace DPL.Models;

/// <summary>
/// 下载任务状态。
/// </summary>
public enum DownloadTaskStatus
{
    /// <summary>正在下载。</summary>
    Downloading,

    /// <summary>已暂停。</summary>
    Paused,

    /// <summary>已完成。</summary>
    Completed,

    /// <summary>失败 / 已取消。</summary>
    Failed,
}

/// <summary>
/// 一条全局下载任务。由 <see cref="DownloadManagerService"/> 创建和维护，
/// 下载模块只负责在进度回调中调用管理器的上报方法。
/// </summary>
public sealed class DownloadTask : INotifyPropertyChanged
{
    private readonly ManualResetEventSlim _pauseGate = new(true);
    private readonly CancellationTokenSource _cancellation = new();

    private string _fileName;
    private DownloadTaskStatus _status;
    private double _progress;
    private double _speed;
    private long _totalSize;
    private long _downloadedSize;
    private string _errorMessage = string.Empty;

    /// <summary>创建下载任务。</summary>
    /// <param name="fileName">文件名或任务标题。</param>
    /// <param name="totalSize">已知总字节数，0 表示未知。</param>
    internal DownloadTask(string fileName, long totalSize)
    {
        TaskId = Guid.NewGuid();
        _fileName = string.IsNullOrWhiteSpace(fileName) ? Language.Get("Lang_DownloadTask_001") : fileName.Trim();
        _totalSize = Math.Max(0, totalSize);
    }

    /// <inheritdoc />
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>任务唯一标识。</summary>
    public Guid TaskId { get; }

    /// <summary>文件名或任务标题。</summary>
    public string FileName
    {
        get => _fileName;
        private set => SetField(ref _fileName, value);
    }

    /// <summary>当前状态。</summary>
    public DownloadTaskStatus Status => _status;

    /// <summary>进度（0 ~ 100）。</summary>
    public double Progress
    {
        get => _progress;
        private set
        {
            if (!SetField(ref _progress, Math.Clamp(value, 0, 100)))
                return;

            OnPropertyChanged(nameof(ProgressText));
        }
    }

    /// <summary>实时速度（字节/秒）。</summary>
    public double Speed
    {
        get => _speed;
        private set
        {
            if (!SetField(ref _speed, Math.Max(0, value)))
                return;

            OnPropertyChanged(nameof(SpeedText));
        }
    }

    /// <summary>总大小（字节）。</summary>
    public long TotalSize
    {
        get => _totalSize;
        private set
        {
            if (!SetField(ref _totalSize, Math.Max(0, value)))
                return;

            OnPropertyChanged(nameof(SizeText));
        }
    }

    /// <summary>已下载大小（字节）。</summary>
    public long DownloadedSize
    {
        get => _downloadedSize;
        private set
        {
            if (!SetField(ref _downloadedSize, Math.Max(0, value)))
                return;

            OnPropertyChanged(nameof(SizeText));
        }
    }

    /// <summary>失败原因或取消说明。</summary>
    public string ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            if (SetField(ref _errorMessage, value ?? string.Empty))
                OnPropertyChanged(nameof(StatusText));
        }
    }

    /// <summary>状态显示文字。</summary>
    public string StatusText => _status switch
    {
        DownloadTaskStatus.Downloading => Language.Get("Lang_DownloadTask_002"),
        DownloadTaskStatus.Paused => Language.Get("Lang_DownloadTask_003"),
        DownloadTaskStatus.Completed => Language.Get("Lang_DownloadTask_004"),
        _ => string.Equals(_errorMessage, "已取消", StringComparison.Ordinal) ? "已取消" : "失败",
    };

    /// <summary>进度显示文字。</summary>
    public string ProgressText => _progress.ToString("0.#", CultureInfo.InvariantCulture) + "%";

    /// <summary>速度显示文字。</summary>
    public string SpeedText => _status == DownloadTaskStatus.Downloading && _speed > 0
        ? DownloadSpeedFormatter.Format(_speed)
        : string.Empty;

    /// <summary>已下载 / 总大小显示文字。</summary>
    public string SizeText => _totalSize > 0
        ? $"{FormatSize(_downloadedSize)} / {FormatSize(_totalSize)}"
        : _downloadedSize > 0 ? FormatSize(_downloadedSize) : string.Empty;

    /// <summary>暂停/继续按钮的图标。</summary>
    public string PauseResumeGlyph => _status == DownloadTaskStatus.Paused ? "▶" : "Ⅱ";

    /// <summary>暂停/继续按钮的提示文字。</summary>
    public string PauseResumeToolTip => _status == DownloadTaskStatus.Paused ? "继续" : "暂停";

    /// <summary>是否正在下载（显示暂停按钮）。</summary>
    public bool IsDownloading => _status == DownloadTaskStatus.Downloading;

    /// <summary>是否已暂停（显示继续按钮）。</summary>
    public bool IsPaused => _status == DownloadTaskStatus.Paused;

    /// <summary>是否允许暂停 / 继续。</summary>
    public bool CanPauseResume => _status is DownloadTaskStatus.Downloading or DownloadTaskStatus.Paused;

    /// <summary>是否允许取消。</summary>
    public bool CanCancel => _status is DownloadTaskStatus.Downloading or DownloadTaskStatus.Paused;

    /// <summary>是否允许手动移除。</summary>
    public bool CanRemove => _status is DownloadTaskStatus.Completed or DownloadTaskStatus.Failed;

    /// <summary>是否已结束。</summary>
    public bool IsFinished => _status is DownloadTaskStatus.Completed or DownloadTaskStatus.Failed;

    /// <summary>取消令牌：取消任务时通知下载模块停止。</summary>
    public CancellationToken CancellationToken => _cancellation.Token;

    internal DateTime LastProgressAt { get; set; } = DateTime.UtcNow;

    internal long LastProgressBytes { get; set; }

    /// <summary>等待暂停解除；恢复后返回。</summary>
    public void WaitIfPaused(CancellationToken cancellationToken = default)
        => _pauseGate.Wait(cancellationToken);

    internal void Pause() => _pauseGate.Reset();

    internal void Resume() => _pauseGate.Set();

    internal void Cancel() => _cancellation.Cancel();

    internal void SetProgress(double progress, long downloaded, long total, double speed)
    {
        if (_status is DownloadTaskStatus.Completed or DownloadTaskStatus.Failed)
            return;

        Progress = Math.Max(_progress, progress);
        DownloadedSize = Math.Max(0, downloaded);

        if (total > 0)
            TotalSize = total;

        Speed = speed;

        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(SpeedText));
    }

    internal void MarkDownloading()
    {
        SetStatus(DownloadTaskStatus.Downloading);
        ErrorMessage = string.Empty;
    }

    internal void MarkPaused()
    {
        SetStatus(DownloadTaskStatus.Paused);
        Speed = 0;
    }

    internal void MarkCompleted()
    {
        SetStatus(DownloadTaskStatus.Completed);
        Progress = 100;
        if (_totalSize > 0)
            DownloadedSize = _totalSize;
        Speed = 0;
        ErrorMessage = string.Empty;
    }

    internal void MarkFailed(string message)
    {
        ErrorMessage = message;
        SetStatus(DownloadTaskStatus.Failed);
        Speed = 0;
    }

    private void SetStatus(DownloadTaskStatus status)
    {
        if (_status == status)
            return;

        _status = status;
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(SpeedText));
        OnPropertyChanged(nameof(IsDownloading));
        OnPropertyChanged(nameof(IsPaused));
        OnPropertyChanged(nameof(CanPauseResume));
        OnPropertyChanged(nameof(CanCancel));
        OnPropertyChanged(nameof(CanRemove));
        OnPropertyChanged(nameof(IsFinished));
        OnPropertyChanged(nameof(PauseResumeGlyph));
        OnPropertyChanged(nameof(PauseResumeToolTip));
    }

    private static string FormatSize(long bytes)
    {
        if (bytes < 1024)
            return bytes + " B";

        var kb = bytes / 1024d;
        if (kb < 1024)
            return kb.ToString("0.0", CultureInfo.InvariantCulture) + " KB";

        var mb = kb / 1024d;
        return mb < 1024
            ? mb.ToString("0.0", CultureInfo.InvariantCulture) + " MB"
            : (mb / 1024d).ToString("0.00", CultureInfo.InvariantCulture) + " GB";
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return false;

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
