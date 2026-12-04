using Avalonia.Controls;
using Avalonia.Interactivity;
using DPL.Models;
using DPL.ViewModels;

namespace DPL.Views;

/// <summary>
/// 全屏下载管理页：展示全局下载任务，并把卡片上的操作转交给 ViewModel。
/// </summary>
public partial class DownloadManagerView : UserControl
{
    /// <summary>初始化下载管理页。</summary>
    public DownloadManagerView()
    {
        InitializeComponent();
    }

    private void OnPauseResumeClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is DownloadManagerViewModel viewModel &&
            sender is Button { DataContext: DownloadTask task })
        {
            viewModel.TogglePause(task);
        }
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is DownloadManagerViewModel viewModel &&
            sender is Button { DataContext: DownloadTask task })
        {
            viewModel.Cancel(task);
        }
    }

    private void OnRemoveClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is DownloadManagerViewModel viewModel &&
            sender is Button { DataContext: DownloadTask task })
        {
            viewModel.Remove(task);
        }
    }
}
