using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using DPL.Services;

namespace DPL.Views;

/// <summary>
/// 轻量确认弹窗（应用内覆盖层卡片），用于二次确认。
/// </summary>
public sealed class ConfirmDialog : OverlayDialog
{
    /// <inheritdoc />
    public override double DialogWidth => 420;

    private ConfirmDialog(string title, string message, string confirmText, string cancelText)
    {
        Content = BuildContent(title, message, confirmText, cancelText);
    }

    /// <summary>
    /// 显示确认弹窗并等待用户选择。
    /// </summary>
    /// <param name="title">标题。</param>
    /// <param name="message">正文。</param>
    /// <param name="confirmText">确认按钮文字。</param>
    /// <param name="cancelText">取消按钮文字。</param>
    public static Task<bool> ShowAsync(
        string title,
        string message,
        string? confirmText = null,
        string? cancelText = null)
    {
        confirmText ??= Language.Get("Lang_ConfirmDialog_001");
        cancelText ??= Language.Get("Lang_MicrosoftLoginDialog_011");

        return DialogService.ShowAsync<bool>(new ConfirmDialog(title, message, confirmText, cancelText));
    }

    private StackPanel BuildContent(string title, string message, string confirmText, string cancelText)
    {
        var panel = new StackPanel
        {
            Margin = new Thickness(26, 22, 26, 20),
            Spacing = 20,
        };

        panel.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 17,
            FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap,
        });

        panel.Children.Add(new TextBlock
        {
            Text = message,
            FontSize = 12.5,
            LineHeight = 20,
            TextWrapping = TextWrapping.Wrap,
            Foreground = MutedForeground(),
        });

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 4, 0, 2),
        };

        var cancelButton = new Button
        {
            Content = cancelText,
            MinWidth = 88,
            HorizontalContentAlignment = HorizontalAlignment.Center,
        };
        cancelButton.Theme = FindTheme("GhostButtonTheme");
        cancelButton.Click += (_, _) => Close(false);

        var confirmButton = new Button
        {
            Content = confirmText,
            MinWidth = 88,
            HorizontalContentAlignment = HorizontalAlignment.Center,
        };
        confirmButton.Theme = FindTheme("PrimaryButtonTheme");
        confirmButton.Click += (_, _) => Close(true);

        buttons.Children.Add(cancelButton);
        buttons.Children.Add(confirmButton);
        panel.Children.Add(buttons);

        return panel;
    }

    private static IBrush MutedForeground()
        => Application.Current?.TryFindResource("TextSecondaryBrush", out var value) == true && value is IBrush brush
            ? brush
            : Brushes.LightGray;

    private static ControlTheme? FindTheme(string key)
        => Application.Current?.TryFindResource(key, out var value) == true && value is ControlTheme theme
            ? theme
            : null;
}
