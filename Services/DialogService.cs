using DPL.Views;

namespace DPL.Services;

/// <summary>
/// 应用内弹窗服务：把原来的 Window.ShowDialog 调用统一转到主窗口的 OverlayDialogHost。
/// 主窗口创建时通过 <see cref="Initialize"/> 注册承载层。
/// </summary>
public static class DialogService
{
    private static OverlayDialogHost? _host;

    /// <summary>覆盖层是否已经就绪（主窗口已创建）。</summary>
    public static bool IsReady => _host is not null;

    /// <summary>注册主窗口的覆盖层承载控件。</summary>
    public static void Initialize(OverlayDialogHost host) => _host = host;

    /// <summary>在主窗口内显示弹窗并等待结果；返回 null 表示取消。</summary>
    public static Task<T?> ShowAsync<T>(OverlayDialog dialog, CancellationToken cancellationToken = default)
        => _host is null
            ? Task.FromResult<T?>(default)
            : _host.ShowAsync<T>(dialog, cancellationToken);

    /// <summary>强制关闭当前弹窗（按取消处理）。</summary>
    public static void CloseCurrent() => _host?.ForceClose();
}
