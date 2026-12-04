using Avalonia.Controls;

namespace DPL.Views;

/// <summary>版本设置卡片：游戏设置与 Mod 管理（应用内覆盖层，不再使用独立窗口）。</summary>
public partial class VersionSettingsDialog : OverlayDialog
{
    /// <inheritdoc />
    public override double DialogWidth => 860;

    /// <summary>初始化版本设置卡片。</summary>
    public VersionSettingsDialog() => InitializeComponent();
}
