using Avalonia.Controls;

namespace DPL.Views;

/// <summary>
/// 应用内覆盖层弹窗的基类：代替原生 Window，统一由 <see cref="OverlayDialogHost"/> 承载。
/// 子类通过 <see cref="Close"/> 返回结果，调用方用 DialogService 等待这个结果。
/// </summary>
public abstract class OverlayDialog : UserControl
{
    internal Action<object?>? CloseRequested { get; set; }

    /// <summary>弹窗卡片的宽度；子类按内容覆写。</summary>
    public virtual double DialogWidth => 520;

    /// <summary>关闭弹窗并把结果交还给等待方。</summary>
    public void CloseDialog(object? result = null) => CloseRequested?.Invoke(result);

    /// <summary>关闭弹窗（供代码后置使用）。</summary>
    protected void Close(object? result = null) => CloseDialog(result);
}
