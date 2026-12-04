using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace DPL.Views;

/// <summary>修改离线账号名字的覆盖层卡片。</summary>
public partial class RenameAccountDialog : OverlayDialog
{
    /// <inheritdoc />
    public override double DialogWidth => 420;

    /// <summary>供设计器使用的无参构造函数。</summary>
    public RenameAccountDialog() : this(string.Empty)
    {
    }

    /// <summary>创建改名弹窗。</summary>
    public RenameAccountDialog(string currentName)
    {
        InitializeComponent();
        NameBox.Text = currentName;
    }

    /// <inheritdoc />
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        // 卡片挂到覆盖层之后再聚焦输入框。
        Dispatcher.UIThread.Post(() =>
        {
            NameBox.Focus();
            NameBox.CaretIndex = NameBox.Text?.Length ?? 0;
        });
    }

    private void OnSave(object? sender, RoutedEventArgs e)
    {
        var name = NameBox.Text?.Trim() ?? string.Empty;
        if (name.Length is < 3 or > 16 ||
            name.Any(c => !char.IsLetterOrDigit(c) && c != '_'))
        {
            ErrorText.Text = "名字需要 3~16 个字符，只能包含字母、数字和下划线。";
            ErrorText.IsVisible = true;
            return;
        }

        Close(name);
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);
}
