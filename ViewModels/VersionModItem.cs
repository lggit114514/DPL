using System.IO;

namespace DPL.ViewModels;

/// <summary>
/// 版本 mods 文件夹中的一个 Mod 文件。
/// </summary>
public sealed class VersionModItem : ViewModelBase
{
    private readonly Func<VersionModItem, bool, bool> _toggle;
    private bool _isEnabled;
    private string _fileName;
    private string _statusText = string.Empty;

    /// <summary>创建一个 Mod 条目。</summary>
    public VersionModItem(
        string filePath,
        bool isEnabled,
        Func<VersionModItem, bool, bool> toggle)
    {
        _fileName = Path.GetFileName(filePath);
        _isEnabled = isEnabled;
        _toggle = toggle;
    }

    /// <summary>带扩展名的文件名。</summary>
    public string FileName
    {
        get => _fileName;
        private set
        {
            if (!SetProperty(ref _fileName, value))
                return;

            OnPropertyChanged(nameof(DisplayName));
            OnPropertyChanged(nameof(FileSizeText));
        }
    }

    /// <summary>显示名称（去掉 .jar / .disabled）。</summary>
    public string DisplayName
    {
        get
        {
            var name = FileName;
            if (name.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase))
                name = name[..^".disabled".Length];
            if (name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
                name = name[..^".jar".Length];
            return name;
        }
    }

    /// <summary>文件大小文本。</summary>
    public string FileSizeText
    {
        get
        {
            try
            {
                var path = FullPath;
                return File.Exists(path) ? FormatSize(new FileInfo(path).Length) : string.Empty;
            }
            catch (IOException)
            {
                return string.Empty;
            }
        }
    }

    /// <summary>当前完整路径（由所属 ViewModel 的 mods 目录推导）。</summary>
    public string FullPath { get; internal set; } = string.Empty;

    /// <summary>是否启用；修改时通过重命名 .jar / .jar.disabled 生效。</summary>
    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (!SetProperty(ref _isEnabled, value))
                return;

            if (!_toggle(this, value))
            {
                _isEnabled = !value;
                OnPropertyChanged(nameof(IsEnabled));
            }
        }
    }

    /// <summary>供 ViewModel 在重命名后更新文件名。</summary>
    internal void UpdateFile(string path, bool enabled)
    {
        FullPath = path;
        FileName = Path.GetFileName(path);
        _isEnabled = enabled;
        OnPropertyChanged(nameof(IsEnabled));
        OnPropertyChanged(nameof(FileSizeText));
    }

    /// <summary>错误 / 操作提示。</summary>
    public string StatusText
    {
        get => _statusText;
        set
        {
            if (SetProperty(ref _statusText, value))
                OnPropertyChanged(nameof(HasStatusText));
        }
    }

    /// <summary>是否有状态文字。</summary>
    public bool HasStatusText => !string.IsNullOrWhiteSpace(StatusText);

    private static string FormatSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB"];
        double size = bytes;
        var index = 0;
        while (size >= 1024 && index < units.Length - 1)
        {
            size /= 1024;
            index++;
        }

        return $"{size:0.#} {units[index]}";
    }
}
