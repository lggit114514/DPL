using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using DPL.Models;
using DPL.Services;

namespace DPL.Views;

/// <summary>离线皮肤设置弹窗返回的选择。</summary>
public sealed record OfflineSkinSelection(OfflineSkinType Mode, string MojangId, string CustomPath);

/// <summary>
/// 离线皮肤设置卡片（应用内覆盖层）：5 个来源选项、正版 ID 拉取预览、自定义 PNG 选择与缓存。
/// </summary>
public sealed class OfflineSkinDialog : OverlayDialog
{
    /// <inheritdoc />
    public override double DialogWidth => 620;

    private readonly CancellationTokenSource _previewCts = new();

    private readonly Image _preview;

    /// <summary>创建离线皮肤设置卡片。</summary>
    public OfflineSkinDialog(
        OfflineSkinType currentMode,
        string? currentMojangId,
        string? currentCustomPath)
    {
        var content = new StackPanel { Spacing = 16, Margin = new Thickness(26, 22, 26, 20) };

        content.Children.Add(BuildWarning());

        var radios = new StackPanel { Spacing = 4 };
        var randomRadio = Radio("随机：在 Steve 与 Alex 之间随机选择", "OfflineSkin");
        var steveRadio = Radio("Steve：默认宽臂", "OfflineSkin");
        var alexRadio = Radio("Alex：默认细臂", "OfflineSkin");
        var mojangRadio = Radio("正版皮肤：输入正版 ID 后拉取预览", "OfflineSkin");
        var customRadio = Radio("自定义：选择本地 64×64 PNG", "OfflineSkin");
        radios.Children.Add(randomRadio);
        radios.Children.Add(steveRadio);
        radios.Children.Add(alexRadio);
        radios.Children.Add(mojangRadio);
        radios.Children.Add(customRadio);
        content.Children.Add(radios);

        _preview = new Image
        {
            Width = 96,
            Height = 96,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        // 皮肤是像素画，预览同样关闭平滑插值，避免小图放大后发虚。
        RenderOptions.SetBitmapInterpolationMode(_preview, BitmapInterpolationMode.None);

        content.Children.Add(new Border
        {
            Width = 112,
            Height = 112,
            Background = Brush("CodeBackgroundBrush", Brushes.Black),
            BorderBrush = Brush("BorderBrush", Brushes.Gray),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(8),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = _preview,
        });

        var mojangPanel = new StackPanel { Spacing = 8, IsVisible = false };
        var mojangRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var mojangBox = new TextBox
        {
            Watermark = "输入正版 ID",
            Text = currentMojangId ?? string.Empty,
            Margin = new Thickness(0, 0, 8, 0),
        };
        var fetchButton = new Button { Content = "拉取预览", MinWidth = 96 };
        fetchButton.Theme = FindTheme("GhostButtonTheme");
        mojangRow.Children.Add(mojangBox);
        Grid.SetColumn(fetchButton, 1);
        mojangRow.Children.Add(fetchButton);
        var mojangStatus = new TextBlock
        {
            FontSize = 10.5,
            Foreground = Brush("TextMutedBrush", Brushes.Gray),
            TextWrapping = TextWrapping.Wrap,
        };
        mojangPanel.Children.Add(mojangRow);
        mojangPanel.Children.Add(mojangStatus);
        content.Children.Add(mojangPanel);

        var customPanel = new StackPanel { Spacing = 8, IsVisible = false };
        var customButton = new Button
        {
            Content = "选择本地图片",
            MinWidth = 120,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        customButton.Theme = FindTheme("GhostButtonTheme");
        var customStatus = new TextBlock
        {
            FontSize = 10.5,
            Foreground = Brush("TextMutedBrush", Brushes.Gray),
            TextWrapping = TextWrapping.Wrap,
            Text = string.IsNullOrWhiteSpace(currentCustomPath) ? "尚未选择图片" : "已缓存：" + currentCustomPath,
        };
        customPanel.Children.Add(customButton);
        customPanel.Children.Add(customStatus);
        content.Children.Add(customPanel);

        var selectedMode = currentMode;
        var selectedCustomPath = currentCustomPath ?? string.Empty;
        var selectedMojangId = currentMojangId ?? string.Empty;

        async Task RefreshPreviewAsync()
        {
            _previewCts.Cancel();
            var cts = CancellationTokenSource.CreateLinkedTokenSource(_previewCts.Token);
            var token = cts.Token;

            var bitmap = await OfflineSkinService.GetPreviewAsync(
                selectedMode,
                selectedMojangId,
                selectedCustomPath,
                token).ConfigureAwait(true);

            if (!token.IsCancellationRequested)
                _preview.Source = bitmap;
        }

        void OnModeChanged(OfflineSkinType mode)
        {
            selectedMode = mode;
            mojangPanel.IsVisible = mode == OfflineSkinType.Mojang;
            customPanel.IsVisible = mode == OfflineSkinType.Custom;
            _ = RefreshPreviewAsync();
        }

        randomRadio.IsChecked = currentMode == OfflineSkinType.Random;
        steveRadio.IsChecked = currentMode == OfflineSkinType.Steve;
        alexRadio.IsChecked = currentMode == OfflineSkinType.Alex;
        mojangRadio.IsChecked = currentMode == OfflineSkinType.Mojang;
        customRadio.IsChecked = currentMode == OfflineSkinType.Custom;
        mojangPanel.IsVisible = currentMode == OfflineSkinType.Mojang;
        customPanel.IsVisible = currentMode == OfflineSkinType.Custom;

        randomRadio.IsCheckedChanged += (_, _) => { if (randomRadio.IsChecked == true) OnModeChanged(OfflineSkinType.Random); };
        steveRadio.IsCheckedChanged += (_, _) => { if (steveRadio.IsChecked == true) OnModeChanged(OfflineSkinType.Steve); };
        alexRadio.IsCheckedChanged += (_, _) => { if (alexRadio.IsChecked == true) OnModeChanged(OfflineSkinType.Alex); };
        mojangRadio.IsCheckedChanged += (_, _) => { if (mojangRadio.IsChecked == true) OnModeChanged(OfflineSkinType.Mojang); };
        customRadio.IsCheckedChanged += (_, _) => { if (customRadio.IsChecked == true) OnModeChanged(OfflineSkinType.Custom); };

        fetchButton.Click += async (_, _) =>
        {
            var id = mojangBox.Text?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(id))
            {
                mojangStatus.Text = "请先输入正版 ID。";
                return;
            }

            selectedMojangId = id;
            mojangStatus.Text = "正在拉取…";
            var ok = await OfflineSkinService
                .TryFetchMojangSkinAsync(id, CancellationToken.None)
                .ConfigureAwait(true);

            if (!ok)
            {
                mojangStatus.Text = "拉取失败，请检查 ID 或网络后重试。";
                _preview.Source = null;
                return;
            }

            mojangStatus.Text = "拉取成功，已缓存。";
            await RefreshPreviewAsync().ConfigureAwait(true);
        };

        customButton.Click += async (_, _) =>
        {
            var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
            if (storage is null)
            {
                customStatus.Text = "当前环境不支持文件选择。";
                return;
            }

            var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "选择 64×64 皮肤 PNG",
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("PNG 图片") { Patterns = ["*.png"] }],
            });

            var source = files.Count > 0 ? files[0].TryGetLocalPath() : null;
            if (string.IsNullOrWhiteSpace(source))
                return;

            var (path, error) = await OfflineSkinService
                .CopyCustomSkinAsync(source, CancellationToken.None)
                .ConfigureAwait(true);

            if (path is null)
            {
                customStatus.Text = error ?? "选择失败。";
                return;
            }

            selectedCustomPath = path;
            customStatus.Text = "已复制到启动器缓存：" + path;
            await RefreshPreviewAsync().ConfigureAwait(true);
        };

        var saveButton = new Button { Content = "保存", MinWidth = 88 };
        saveButton.Theme = FindTheme("PrimaryButtonTheme");
        var cancelButton = new Button { Content = "取消", MinWidth = 88 };
        cancelButton.Theme = FindTheme("GhostButtonTheme");
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 18, 0, 2),
        };
        buttons.Children.Add(cancelButton);
        buttons.Children.Add(saveButton);
        content.Children.Add(buttons);

        saveButton.Click += async (_, _) =>
        {
            if (selectedMode == OfflineSkinType.Mojang)
            {
                var id = mojangBox.Text?.Trim() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(id))
                {
                    mojangStatus.Text = "请先输入正版 ID。";
                    return;
                }

                selectedMojangId = id;
                var cache = OfflineSkinService.GetMojangCachePath(id);
                if (cache is null || !File.Exists(cache))
                {
                    var ok = await OfflineSkinService
                        .TryFetchMojangSkinAsync(id, CancellationToken.None)
                        .ConfigureAwait(true);
                    if (!ok)
                    {
                        mojangStatus.Text = "拉取失败，无法保存，请检查 ID 或网络。";
                        return;
                    }
                }
            }

            if (selectedMode == OfflineSkinType.Custom &&
                (string.IsNullOrWhiteSpace(selectedCustomPath) || !File.Exists(selectedCustomPath)))
            {
                customStatus.Text = "请先选择一个 64×64 的皮肤 PNG。";
                return;
            }

            CloseDialog(new OfflineSkinSelection(selectedMode, selectedMojangId, selectedCustomPath));
        };

        cancelButton.Click += (_, _) => CloseDialog(null);

        Content = content;

        _ = RefreshPreviewAsync();
    }

    /// <summary>打开离线皮肤设置卡片并等待结果。</summary>
    public static Task<OfflineSkinSelection?> ShowAsync(
        OfflineSkinType currentMode,
        string? currentMojangId,
        string? currentCustomPath)
        => DialogService.ShowAsync<OfflineSkinSelection>(
            new OfflineSkinDialog(currentMode, currentMojangId, currentCustomPath));

    /// <inheritdoc />
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);

        _previewCts.Cancel();
        _previewCts.Dispose();
    }

    private static Border BuildWarning()
    {
        var warning = new Border
        {
            Background = Brush("DangerBrush", Brushes.IndianRed) is ISolidColorBrush danger
                ? new SolidColorBrush(danger.Color, 0.16)
                : new SolidColorBrush(Color.FromArgb(40, 255, 107, 107)),
            BorderBrush = Brush("DangerBrush", Brushes.IndianRed),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 9),
        };

        warning.Child = new TextBlock
        {
            Text = "由于技术问题，此功能只保证对 1.19.2 以前的版本有效！",
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            Foreground = Brush("DangerBrush", Brushes.IndianRed),
            TextWrapping = TextWrapping.Wrap,
        };

        return warning;
    }

    private static RadioButton Radio(string content, string group) => new()
    {
        Content = content,
        GroupName = group,
        FontSize = 12.5,
    };

    private static ControlTheme? FindTheme(string key)
        => Application.Current?.TryFindResource(key, out var value) == true && value is ControlTheme theme
            ? theme
            : null;

    private static IBrush Brush(string key, IBrush fallback)
    {
        if (Application.Current?.TryFindResource(key, out var value) == true && value is IBrush brush)
            return brush;

        return fallback;
    }
}
