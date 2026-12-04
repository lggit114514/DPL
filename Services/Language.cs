using Avalonia;
using Avalonia.Controls;

namespace DPL.Services;

/// <summary>
/// UI 文案读取入口。文案集中存放在 Assets/Lang/zh-CN.axaml，
/// XAML 使用 DynamicResource，C# 使用 Get / Format。
/// </summary>
public static class Language
{
    /// <summary>读取一条文案；资源尚未加载时返回 key，避免空字符串。</summary>
    public static string Get(string key)
    {
        if (Application.Current is { } app &&
            app.TryFindResource(key, out var value) &&
            value is string text)
        {
            return text;
        }

        return key;
    }

    /// <summary>读取格式文案并填充参数。</summary>
    public static string Format(string key, params object?[] args)
        => string.Format(Get(key), args);
}
