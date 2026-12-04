using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Windows.Input;
using DPL.Models;
using DPL.Services;

namespace DPL.ViewModels;

/// <summary>
/// 单个版本的设置窗口：快捷打开、内存、启动脚本、删除，以及 Mod 管理。
/// </summary>
public sealed class VersionSettingsViewModel : ViewModelBase
{
    private readonly string _versionDirectory;
    private readonly string _modsDirectory;
    private readonly string _savesDirectory;
    private readonly string _screenshotsDirectory;
    private readonly Func<int, Task> _saveMemoryAsync;
    private readonly Func<Task<bool>> _confirmDeleteAsync;
    private readonly Func<Task> _deleteVersionAsync;
    private readonly Func<Task<LaunchCommandInfo>> _buildLaunchCommandAsync;
    private readonly IFilePickerService? _filePicker;
    private readonly Action? _navigateToModDownloads;
    private readonly Action? _closeRequested;

    private int _memoryMb;
    private string _searchText = string.Empty;
    private string _statusText = string.Empty;
    private bool _isError;
    private bool _isGameTab = true;

    /// <summary>创建版本设置 ViewModel。</summary>
    public VersionSettingsViewModel(
        string versionName,
        string versionDirectory,
        string gameDirectory,
        int memoryMb,
        Func<int, Task> saveMemoryAsync,
        Func<Task<bool>> confirmDeleteAsync,
        Func<Task> deleteVersionAsync,
        Func<Task<LaunchCommandInfo>> buildLaunchCommandAsync,
        IFilePickerService? filePicker,
        Action? navigateToModDownloads,
        Action? closeRequested)
    {
        VersionName = versionName;
        _versionDirectory = versionDirectory;
        _memoryMb = Math.Clamp(memoryMb, 1024, 16384);
        _saveMemoryAsync = saveMemoryAsync;
        _confirmDeleteAsync = confirmDeleteAsync;
        _deleteVersionAsync = deleteVersionAsync;
        _buildLaunchCommandAsync = buildLaunchCommandAsync;
        _filePicker = filePicker;
        _navigateToModDownloads = navigateToModDownloads;
        _closeRequested = closeRequested;

        var instanceDirectory = gameDirectory;
        _modsDirectory = Path.Combine(instanceDirectory, "mods");
        _savesDirectory = Path.Combine(instanceDirectory, "saves");
        _screenshotsDirectory = Path.Combine(instanceDirectory, "screenshots");

        ShowGameTabCommand = new RelayCommand(_ => IsGameTab = true);
        ShowModsTabCommand = new RelayCommand(_ => IsGameTab = false);
        OpenVersionFolderCommand = new RelayCommand(_ => OpenFolder(_versionDirectory, create: false));
        OpenSavesFolderCommand = new RelayCommand(_ => OpenFolder(_savesDirectory, create: true));
        OpenModsFolderCommand = new RelayCommand(_ => OpenFolder(_modsDirectory, create: true));
        OpenScreenshotsFolderCommand = new RelayCommand(_ => OpenFolder(_screenshotsDirectory, create: true));
        ExportLaunchScriptCommand = new AsyncRelayCommand(_ => ExportLaunchScriptAsync());
        DeleteVersionCommand = new AsyncRelayCommand(_ => DeleteVersionAsync());
        RefreshModsCommand = new RelayCommand(_ => RefreshMods());
        InstallModFromFileCommand = new AsyncRelayCommand(_ => InstallModFromFileAsync());
        DownloadNewModCommand = new RelayCommand(_ =>
        {
            _navigateToModDownloads?.Invoke();
            _closeRequested?.Invoke();
        });
        CloseCommand = new RelayCommand(_ => _closeRequested?.Invoke());

        RefreshMods();
    }

    /// <summary>版本名称。</summary>
    public string VersionName { get; }

    /// <summary>版本文件夹。</summary>
    public string VersionDirectory => _versionDirectory;

    /// <summary>当前版本的 mods 文件夹。</summary>
    public string ModsDirectory => _modsDirectory;

    /// <summary>当前是否游戏设置 Tab。</summary>
    public bool IsGameTab
    {
        get => _isGameTab;
        set
        {
            if (SetProperty(ref _isGameTab, value))
            {
                OnPropertyChanged(nameof(IsModsTab));
                OnPropertyChanged(nameof(IsGameTab));
            }
        }
    }

    /// <summary>当前是否 Mod 管理 Tab。</summary>
    public bool IsModsTab => !IsGameTab;

    /// <summary>内存分配（MB）。</summary>
    public double MemoryMbSlider
    {
        get => _memoryMb;
        set
        {
            var mb = (int)Math.Round(value / 512d) * 512;
            mb = Math.Clamp(mb, 1024, 16384);
            if (mb == _memoryMb)
                return;

            _memoryMb = mb;
            OnPropertyChanged();
            OnPropertyChanged(nameof(MemoryText));
            _ = SaveMemoryAsync();
        }
    }

    /// <summary>内存文本。</summary>
    public string MemoryText => $"{_memoryMb} MB";

    /// <summary>Mod 搜索关键字。</summary>
    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value))
                RefreshFilteredMods();
        }
    }

    /// <summary>mods 文件夹中的全部 Mod。</summary>
    public ObservableCollection<VersionModItem> Mods { get; } = new();

    /// <summary>经过搜索过滤后的 Mod。</summary>
    public ObservableCollection<VersionModItem> FilteredMods { get; } = new();

    /// <summary>Mod 数量文本。</summary>
    public string ModsCountText
        => Language.Format("Lang_VersionSettingsViewModel_010", Mods.Count, Mods.Count(mod => mod.IsEnabled));

    /// <summary>没有任何 Mod。</summary>
    public bool HasNoMods => FilteredMods.Count == 0;

    /// <summary>底部状态提示。</summary>
    public string StatusText
    {
        get => _statusText;
        private set
        {
            if (!SetProperty(ref _statusText, value))
                return;
            OnPropertyChanged(nameof(HasStatusText));
        }
    }

    /// <summary>状态提示是否为错误。</summary>
    public bool IsError
    {
        get => _isError;
        private set => SetProperty(ref _isError, value);
    }

    /// <summary>是否有状态提示。</summary>
    public bool HasStatusText => !string.IsNullOrWhiteSpace(StatusText);

    /// <summary>关闭窗口。</summary>
    public ICommand CloseCommand { get; }

    /// <summary>切换到游戏设置。</summary>
    public ICommand ShowGameTabCommand { get; }

    /// <summary>切换到 Mod 管理。</summary>
    public ICommand ShowModsTabCommand { get; }

    /// <summary>打开版本文件夹。</summary>
    public ICommand OpenVersionFolderCommand { get; }

    /// <summary>打开存档文件夹。</summary>
    public ICommand OpenSavesFolderCommand { get; }

    /// <summary>打开 Mod 文件夹。</summary>
    public ICommand OpenModsFolderCommand { get; }

    /// <summary>打开截图文件夹。</summary>
    public ICommand OpenScreenshotsFolderCommand { get; }

    /// <summary>导出启动脚本。</summary>
    public ICommand ExportLaunchScriptCommand { get; }

    /// <summary>删除当前版本。</summary>
    public ICommand DeleteVersionCommand { get; }

    /// <summary>刷新 Mod 列表。</summary>
    public ICommand RefreshModsCommand { get; }

    /// <summary>从文件安装 Mod。</summary>
    public ICommand InstallModFromFileCommand { get; }

    /// <summary>跳转到下载中心的 Mod 页面。</summary>
    public ICommand DownloadNewModCommand { get; }

    private async Task SaveMemoryAsync()
    {
        try
        {
            await _saveMemoryAsync(_memoryMb).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            SetStatus(Language.Get("Lang_VersionSettingsViewModel_001") + ex.Message, isError: true);
        }
    }

    private void OpenFolder(string path, bool create)
    {
        try
        {
            if (create)
                Directory.CreateDirectory(path);

            if (!Directory.Exists(path))
            {
                SetStatus(Language.Format("Lang_VersionSettingsViewModel_011", path), isError: true);
                return;
            }

            if (!SystemIntegration.OpenDirectory(path))
                SetStatus(Language.Format("Lang_VersionSettingsViewModel_012", path), isError: true);
            else
                SetStatus(Language.Format("Lang_VersionSettingsViewModel_013", path));
        }
        catch (Exception ex)
        {
            SetStatus(Language.Get("Lang_VersionSettingsViewModel_002") + ex.Message, isError: true);
        }
    }

    private async Task ExportLaunchScriptAsync()
    {
        try
        {
            var command = await _buildLaunchCommandAsync().ConfigureAwait(true);
            var extension = OperatingSystem.IsWindows() ? ".bat" : ".sh";
            var path = Path.Combine(_versionDirectory, "DPL-launch" + extension);
            var content = BuildScript(command, extension);
            var encoding = OperatingSystem.IsWindows()
                ? new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)
                : new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

            await File.WriteAllTextAsync(path, content, encoding).ConfigureAwait(true);

            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

            SetStatus(Language.Format("Lang_VersionSettingsViewModel_014", path));
            SystemIntegration.OpenDirectory(_versionDirectory);
        }
        catch (Exception ex)
        {
            SetStatus(Language.Get("Lang_VersionSettingsViewModel_003") + ex.Message, isError: true);
        }
    }

    private static string BuildScript(LaunchCommandInfo command, string extension)
    {
        var java = Quote(command.JavaPath);
        if (string.Equals(extension, ".bat", StringComparison.OrdinalIgnoreCase))
        {
            return $"@echo off\r\ncd /d {Quote(command.WorkingDirectory)}\r\n" +
                   $"{java} {command.Arguments}\r\npause\r\n";
        }

        return "#!/bin/sh\n" +
               $"cd {Quote(command.WorkingDirectory)} || exit 1\n" +
               $"exec {java} {command.Arguments}\n";
    }

    private static string Quote(string value) => "\"" + value.Replace("\"", "\\\"") + "\"";

    private async Task DeleteVersionAsync()
    {
        try
        {
            if (!await _confirmDeleteAsync().ConfigureAwait(true))
                return;

            await _deleteVersionAsync().ConfigureAwait(true);
            _closeRequested?.Invoke();
        }
        catch (Exception ex)
        {
            SetStatus(Language.Get("Lang_VersionSettingsViewModel_004") + ex.Message, isError: true);
        }
    }

    /// <summary>重新扫描 mods 文件夹。</summary>
    public void RefreshMods()
    {
        Mods.Clear();

        try
        {
            if (Directory.Exists(_modsDirectory))
            {
                foreach (var path in Directory.EnumerateFiles(_modsDirectory)
                             .Where(IsModFile)
                             .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
                {
                    var enabled = !path.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase);
                    var item = new VersionModItem(path, enabled, ToggleMod)
                    {
                        FullPath = path,
                    };
                    Mods.Add(item);
                }
            }

            RefreshFilteredMods();
            SetStatus(Mods.Count == 0 ? "mods 文件夹为空，可以点击“从文件安装”添加 Mod。" : string.Empty);
        }
        catch (Exception ex)
        {
            SetStatus(Language.Get("Lang_VersionSettingsViewModel_005") + ex.Message, isError: true);
        }
    }

    private static bool IsModFile(string path)
        => path.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) ||
           path.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase);

    private void RefreshFilteredMods()
    {
        FilteredMods.Clear();
        var keyword = SearchText.Trim();
        foreach (var mod in Mods)
        {
            if (keyword.Length == 0 ||
                mod.DisplayName.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            {
                FilteredMods.Add(mod);
            }
        }

        OnPropertyChanged(nameof(HasNoMods));
        OnPropertyChanged(nameof(ModsCountText));
    }

    private bool ToggleMod(VersionModItem mod, bool enabled)
    {
        try
        {
            var current = mod.FullPath;
            if (!File.Exists(current))
            {
                SetStatus(Language.Format("Lang_VersionSettingsViewModel_015", current), isError: true);
                return false;
            }

            var target = enabled
                ? (current.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase)
                    ? current[..^".disabled".Length]
                    : current)
                : (current.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase)
                    ? current
                    : current + ".disabled");

            if (string.Equals(current, target, StringComparison.OrdinalIgnoreCase))
                return true;

            if (File.Exists(target))
            {
                SetStatus(Language.Format("Lang_VersionSettingsViewModel_016", Path.GetFileName(target)), isError: true);
                return false;
            }

            File.Move(current, target);
            mod.UpdateFile(target, enabled);
            OnPropertyChanged(nameof(ModsCountText));
            SetStatus($"{(enabled ? "已启用" : "已禁用")} {mod.DisplayName}");
            return true;
        }
        catch (Exception ex)
        {
            SetStatus(Language.Get("Lang_VersionSettingsViewModel_006") + ex.Message, isError: true);
            return false;
        }
    }

    private async Task InstallModFromFileAsync()
    {
        if (_filePicker is null)
        {
            SetStatus(Language.Get("Lang_VersionSettingsViewModel_007"), isError: true);
            return;
        }

        try
        {
            var source = await _filePicker.PickFileAsync(Language.Get("Lang_VersionSettingsViewModel_008"), "*.jar").ConfigureAwait(true);
            if (string.IsNullOrWhiteSpace(source))
                return;

            Directory.CreateDirectory(_modsDirectory);
            var target = Path.Combine(_modsDirectory, Path.GetFileName(source));
            File.Copy(source, target, overwrite: true);
            RefreshMods();
            SetStatus(Language.Format("Lang_VersionSettingsViewModel_017", Path.GetFileName(source)));
        }
        catch (Exception ex)
        {
            SetStatus(Language.Get("Lang_VersionSettingsViewModel_009") + ex.Message, isError: true);
        }
    }

    private void SetStatus(string message, bool isError = false)
    {
        StatusText = message;
        IsError = isError;
    }
}
