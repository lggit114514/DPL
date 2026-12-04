using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using DPL.Services;

namespace DPL.Views;

/// <summary>
/// 游戏异常退出后的崩溃诊断卡片（应用内覆盖层）。
/// 直接展示原因、建议、关键堆栈，并提供打开日志 / 复制报错信息的入口。
/// </summary>
public sealed class CrashDiagnosticsDialog : OverlayDialog
{
    /// <inheritdoc />
    public override double DialogWidth => 660;

    private CrashDiagnosticsDialog(GameCrashDiagnosis diagnosis)
    {
        Content = BuildContent(diagnosis);
    }

    /// <summary>显示诊断弹窗并等待用户关闭。</summary>
    public static Task ShowAsync(GameCrashDiagnosis diagnosis)
        => DialogService.ShowAsync<bool>(new CrashDiagnosticsDialog(diagnosis));

    private Control BuildContent(GameCrashDiagnosis diagnosis)
    {
        var content = new StackPanel { Spacing = 18, Margin = new Thickness(26, 22, 26, 20) };

        content.Children.Add(new TextBlock
        {
            Text = diagnosis.Matched ? "检测到游戏异常退出" : "游戏异常退出",
            FontSize = 21,
            FontWeight = FontWeight.Bold,
            Foreground = Brush("TextPrimaryBrush", Brushes.White),
        });

        if (diagnosis.Matched)
        {
            content.Children.Add(new TextBlock
            {
                Text = "已根据 latest.log / crash-reports 自动分析，下面是可能的原因和建议。",
                FontSize = 11.5,
                Foreground = Brush("TextSecondaryBrush", Brushes.LightGray),
                TextWrapping = TextWrapping.Wrap,
            });
        }

        var causeCard = new Border
        {
            Background = Brush("CardBackgroundBrush", Brushes.Transparent),
            BorderBrush = Brush("BorderBrush", Brushes.Gray),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(18, 16, 18, 16),
        };

        var causePanel = new StackPanel { Spacing = 10 };
        causePanel.Children.Add(Label("可能的原因"));
        causePanel.Children.Add(new TextBlock
        {
            Text = diagnosis.Cause,
            FontSize = 15,
            FontWeight = FontWeight.SemiBold,
            Foreground = diagnosis.Matched ? Brush("DangerBrush", Brushes.OrangeRed) : Brush("WarningBrush", Brushes.Orange),
            TextWrapping = TextWrapping.Wrap,
        });
        causePanel.Children.Add(Label("建议操作"));
        causePanel.Children.Add(new TextBlock
        {
            Text = diagnosis.Suggestion,
            FontSize = 12.5,
            LineHeight = 20,
            Foreground = Brush("TextPrimaryBrush", Brushes.White),
            TextWrapping = TextWrapping.Wrap,
        });
        causeCard.Child = causePanel;
        content.Children.Add(causeCard);

        if (!string.IsNullOrWhiteSpace(diagnosis.KeyLine))
        {
            content.Children.Add(Label("关键日志"));
            var logBox = new Border
            {
                Background = Brush("CodeBackgroundBrush", Brushes.Black),
                BorderBrush = Brush("BorderBrush", Brushes.Gray),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 9, 12, 9),
            };

            logBox.Child = new TextBox
            {
                Text = diagnosis.KeyLine,
                IsReadOnly = true,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                MaxHeight = 150,
                FontSize = 11,
                FontFamily = new FontFamily("Consolas"),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(0),
                Foreground = Brush("TextSecondaryBrush", Brushes.LightGray),
            };
            content.Children.Add(logBox);
        }

        if (!string.IsNullOrWhiteSpace(diagnosis.LogPath))
        {
            content.Children.Add(new TextBlock
            {
                Text = "日志文件：" + diagnosis.LogPath,
                FontSize = 10.5,
                Foreground = Brush("TextMutedBrush", Brushes.Gray),
                TextWrapping = TextWrapping.Wrap,
            });
        }

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 10, 0, 2),
        };

        var openLogButton = new Button
        {
            Content = "打开日志文件",
            MinWidth = 112,
            IsEnabled = !string.IsNullOrWhiteSpace(diagnosis.LogPath) && File.Exists(diagnosis.LogPath),
        };
        openLogButton.Click += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(diagnosis.LogPath))
                SystemIntegration.OpenFile(diagnosis.LogPath);
        };

        var copyButton = new Button
        {
            Content = "复制报错信息",
            MinWidth = 112,
        };
        copyButton.Click += async (_, _) =>
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is null)
                return;

            await clipboard.SetTextAsync(BuildCopyText(diagnosis));
            copyButton.Content = "已复制";
            await Task.Delay(1200);
            copyButton.Content = "复制报错信息";
        };

        var closeButton = new Button
        {
            Content = "关闭",
            MinWidth = 88,
        };
        closeButton.Theme = FindTheme("PrimaryButtonTheme");
        closeButton.Click += (_, _) => CloseDialog();

        buttons.Children.Add(openLogButton);
        buttons.Children.Add(copyButton);
        buttons.Children.Add(closeButton);
        content.Children.Add(buttons);

        return content;
    }

    private static ControlTheme? FindTheme(string key)
        => Application.Current?.TryFindResource(key, out var value) == true && value is ControlTheme theme
            ? theme
            : null;

    private static TextBlock Label(string text) => new()
    {
        Text = text,
        FontSize = 11,
        FontWeight = FontWeight.SemiBold,
        Foreground = Brush("TextMutedBrush", Brushes.Gray),
    };

    private static string BuildCopyText(GameCrashDiagnosis diagnosis)
    {
        var text = new System.Text.StringBuilder();
        text.AppendLine("DPL 游戏崩溃诊断");
        text.AppendLine("原因：" + diagnosis.Cause);
        text.AppendLine("建议：" + diagnosis.Suggestion);

        if (!string.IsNullOrWhiteSpace(diagnosis.KeyLine))
            text.AppendLine("关键日志：" + diagnosis.KeyLine);

        if (!string.IsNullOrWhiteSpace(diagnosis.LogPath))
            text.AppendLine("日志文件：" + diagnosis.LogPath);

        return text.ToString();
    }

    private static IBrush Brush(string key, IBrush fallback)
    {
        if (Application.Current?.TryFindResource(key, out var value) == true && value is IBrush brush)
            return brush;

        return fallback;
    }
}
