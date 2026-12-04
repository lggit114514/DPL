using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace DPL.Controls;

/// <summary>
/// 页面可见性触发器：页面隐藏时移除 <c>play</c> 类，让所有区块回到
/// 关键帧动画的初始状态；页面重新可见后，先让基础状态渲染一帧，再加回
/// <c>play</c> 强制从头播放关键帧动画，避免先显示上次的最终态。
/// </summary>
public sealed class EntranceTrigger : AvaloniaObject
{
    public static readonly AttachedProperty<bool> EnabledProperty =
        AvaloniaProperty.RegisterAttached<EntranceTrigger, Control, bool>("Enabled");

    private static readonly ConditionalWeakTable<Control, State> States = new();

    static EntranceTrigger()
    {
        EnabledProperty.Changed.AddClassHandler<Control>(OnEnabledChanged);
    }

    public static bool GetEnabled(AvaloniaObject control) => control.GetValue(EnabledProperty);

    public static void SetEnabled(AvaloniaObject control, bool value) => control.SetValue(EnabledProperty, value);

    private static void OnEnabledChanged(Control control, AvaloniaPropertyChangedEventArgs args)
    {
        if (args.NewValue is not true)
            return;

        var state = States.GetValue(control, _ => new State());
        if (state.Attached)
            return;

        state.Attached = true;
        state.PropertyChanged = (_, e) =>
        {
            if (e.Property != Visual.IsVisibleProperty)
                return;

            if (control.IsVisible)
                _ = PlayAsync(control, state);
            else
            {
                state.PlayVersion?.Cancel();
                control.Classes.Remove("play");
            }
        };
        control.PropertyChanged += state.PropertyChanged;

        if (control.IsVisible)
            _ = PlayAsync(control, state);
    }

    private static async Task PlayAsync(Control control, State state)
    {
        state.PlayVersion?.Cancel();
        state.PlayVersion?.Dispose();
        state.PlayVersion = new CancellationTokenSource();
        var token = state.PlayVersion.Token;

        // 先移除触发类：此时元素只应用基础样式（Opacity=0, Y=-30）。
        control.Classes.Remove("play");

        try
        {
            // 让基础样式先完成一次布局/渲染，再添加 play 类启动关键帧动画。
            await Task.Delay(16, token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (!token.IsCancellationRequested && control.IsVisible)
            control.Classes.Add("play");
    }

    private sealed class State
    {
        public bool Attached { get; set; }

        public CancellationTokenSource? PlayVersion { get; set; }

        public EventHandler<AvaloniaPropertyChangedEventArgs>? PropertyChanged { get; set; }
    }
}
