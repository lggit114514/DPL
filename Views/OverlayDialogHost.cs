using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;

namespace DPL.Views;

/// <summary>
/// 主窗口内的弹窗覆盖层：整屏半透明遮罩拦截底层交互，
/// 圆角毛玻璃卡片从底部滑入 / 向下滑出，并带一点点回弹的“Q 弹”缓动。
/// 支持叠加：版本设置里再弹确认框时，新卡片会盖在旧卡片之上。
/// </summary>
public sealed class OverlayDialogHost : UserControl
{
    private const double AnimationStepMilliseconds = 15;

    private readonly Grid _root;
    private readonly List<TaskCompletionSource<object?>> _openDialogs = new();

    /// <summary>初始化覆盖层（默认隐藏，由 <see cref="ShowAsync{T}"/> 打开）。</summary>
    public OverlayDialogHost()
    {
        IsVisible = false;

        _root = new Grid();
        Content = _root;
    }

    /// <summary>
    /// 显示一个覆盖层弹窗并等待它关闭；后弹出的弹窗会叠在前一个之上。
    /// </summary>
    public async Task<T?> ShowAsync<T>(OverlayDialog dialog, CancellationToken cancellationToken = default)
    {
        var completion = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _openDialogs.Add(completion);
        dialog.CloseRequested = result => completion.TrySetResult(result);

        var slide = new TranslateTransform { Y = 420 };

        var dim = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(150, 0, 0, 0)),
            Opacity = 0,
        };

        var card = new Border
        {
            Background = GlassBackground(),
            BorderBrush = FindBrush("BorderBrush", new SolidColorBrush(Color.FromArgb(60, 255, 255, 255))),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(20),
            BoxShadow = new BoxShadows(
                new BoxShadow
                {
                    OffsetX = 0,
                    OffsetY = 22,
                    Blur = 56,
                    Spread = 2,
                    Color = Color.FromArgb(150, 0, 0, 0),
                }),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(24),
            RenderTransform = slide,
            Opacity = 0,
            ClipToBounds = false,
            Width = dialog.DialogWidth,
        };

        var windowHeight = TopLevel.GetTopLevel(this)?.ClientSize.Height ?? Bounds.Height;

        var maxHeight = windowHeight > 0
            ? Math.Max(320, Math.Min(760, windowHeight - 96))
            : 640;
        card.MaxHeight = maxHeight;
        card.Child = new ScrollViewer
        {
            MaxHeight = maxHeight,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = dialog,
        };

        var from = Math.Max(320, Math.Min(420, windowHeight > 0 ? windowHeight * 0.45 : 420));
        slide.Y = from;

        var layer = new Grid();
        layer.Children.Add(dim);
        layer.Children.Add(card);
        _root.Children.Add(layer);
        IsVisible = true;

        await AnimateInAsync(slide, card, dim, from, cancellationToken).ConfigureAwait(true);

        object? result;
        using (cancellationToken.Register(() => completion.TrySetResult(null)))
        {
            result = await completion.Task.ConfigureAwait(true);
        }

        await AnimateOutAsync(slide, card, dim, from).ConfigureAwait(true);

        _root.Children.Remove(layer);
        ((ScrollViewer)card.Child!).Content = null;
        _openDialogs.Remove(completion);

        if (_root.Children.Count == 0)
            IsVisible = false;

        return result is T value ? value : default;
    }

    /// <summary>强制关闭最上层的弹窗（结果按取消处理）。</summary>
    public void ForceClose()
    {
        if (_openDialogs.Count > 0)
            _openDialogs[^1].TrySetResult(null);
    }

    /// <summary>卡片滑入：底部向上，easeOutBack 产生轻微回弹。</summary>
    private static async Task AnimateInAsync(
        TranslateTransform slide,
        Border card,
        Border dim,
        double from,
        CancellationToken cancellationToken)
    {
        const double duration = 340;
        var watch = Stopwatch.StartNew();

        try
        {
            while (true)
            {
                var t = Math.Min(1, watch.Elapsed.TotalMilliseconds / duration);

                slide.Y = from * (1 - EaseOutBack(t));
                card.Opacity = Math.Min(1, t / 0.45);
                dim.Opacity = Math.Min(1, t / 0.55);

                if (t >= 1)
                    break;

                await Task.Delay(TimeSpan.FromMilliseconds(AnimationStepMilliseconds), cancellationToken)
                    .ConfigureAwait(true);
            }
        }
        catch (OperationCanceledException)
        {
            // 动画被取消时直接落到终点，避免卡片停在半空。
        }

        slide.Y = 0;
        card.Opacity = 1;
        dim.Opacity = 1;
    }

    /// <summary>卡片滑出：快速向下 + 遮罩同步淡出。</summary>
    private static async Task AnimateOutAsync(
        TranslateTransform slide,
        Border card,
        Border dim,
        double from)
    {
        const double duration = 210;
        var watch = Stopwatch.StartNew();

        while (true)
        {
            var t = Math.Min(1, watch.Elapsed.TotalMilliseconds / duration);
            var eased = t * t * t;

            slide.Y = from * eased;
            card.Opacity = 1 - t;
            dim.Opacity = 1 - t;

            if (t >= 1)
                break;

            await Task.Delay(TimeSpan.FromMilliseconds(AnimationStepMilliseconds)).ConfigureAwait(true);
        }

        slide.Y = from;
    }

    /// <summary>标准 easeOutBack：先冲过终点再回弹一点，形成“Q 弹”手感。</summary>
    private static double EaseOutBack(double t)
    {
        const double c1 = 1.70158;
        const double c3 = c1 + 1;
        var p = t - 1;
        return 1 + c3 * p * p * p + c1 * p * p;
    }

    private static IBrush GlassBackground()
    {
        // 主题里的 CardBackgroundBrush 在毛玻璃主题下本身带透明度，
        // 直接铺上去会让底层文字透出来。这里把它和 AppBackgroundBrush 预先混合成不透明色，
        // 既保留主题色调，又保证弹窗内部文字有绝对对比度。
        var card = FindBrush("CardBackgroundBrush", new SolidColorBrush(Color.Parse("#161B23")));
        var app = FindBrush("AppBackgroundBrush", new SolidColorBrush(Color.Parse("#0C0F14")));

        var baseColor = app is ISolidColorBrush appColor ? appColor.Color : Color.Parse("#0C0F14");

        if (card is not ISolidColorBrush cardColor)
            return new SolidColorBrush(baseColor);

        const double cardWeight = 0.92;

        return new SolidColorBrush(Color.FromRgb(
            (byte)(cardColor.Color.R * cardWeight + baseColor.R * (1 - cardWeight)),
            (byte)(cardColor.Color.G * cardWeight + baseColor.G * (1 - cardWeight)),
            (byte)(cardColor.Color.B * cardWeight + baseColor.B * (1 - cardWeight))));
    }

    private static IBrush FindBrush(string key, IBrush fallback)
        => Application.Current?.TryFindResource(key, out var value) == true && value is IBrush brush
            ? brush
            : fallback;
}
