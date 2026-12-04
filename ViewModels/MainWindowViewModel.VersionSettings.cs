using Avalonia.Controls.ApplicationLifetimes;
using DPL.Models;
using DPL.Views;
using DPL.Services;

namespace DPL.ViewModels;

/// <summary>
/// 主 ViewModel 的“版本设置”入口：负责组装版本设置窗口与文件系统回调。
/// </summary>
public sealed partial class MainWindowViewModel
{
    private bool _versionSettingsOpen;

    /// <summary>取得版本实际使用的最大内存（优先版本覆盖，回退全局设置）。</summary>
    public int GetVersionMemoryMb(string versionName)
    {
        if (_settings.VersionMemoryMb is { } overrides &&
            overrides.TryGetValue(versionName, out var value) &&
            value >= 1024)
        {
            return Math.Clamp(value, 1024, 16384);
        }

        return Math.Clamp(MaxMemoryMb, 1024, 16384);
    }

    private void SetVersionMemoryMb(string versionName, int memoryMb)
    {
        _settings.VersionMemoryMb ??= new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        _settings.VersionMemoryMb[versionName] = Math.Clamp(memoryMb, 1024, 16384);
        SaveSettings();
    }

    private async Task OpenVersionSettingsAsync(VersionItemViewModel? item)
    {
        if (item is null || !item.IsInstalled || _versionSettingsOpen)
            return;

        var versionDirectory = _minecraftService.GetVersionDirectory(item.Name);
        if (!Directory.Exists(versionDirectory))
        {
            StatusMessage = Language.Format("Lang_MainWindowViewModel.VersionSettings_003", versionDirectory);
            return;
        }

        _versionSettingsOpen = true;
        try
        {
            SelectedLocalVersion = item;
            var instanceDirectory = ResolveInstanceDirectory(item.Name) ?? GameDirectory;

            VersionSettingsDialog? dialog = null;
            var viewModel = new VersionSettingsViewModel(
                item.Name,
                versionDirectory,
                instanceDirectory,
                GetVersionMemoryMb(item.Name),
                memory =>
                {
                    SetVersionMemoryMb(item.Name, memory);
                    return Task.CompletedTask;
                },
                async () => await ConfirmDialog.ShowAsync(
                        Language.Get("Lang_VersionSettingsWindow_012"),
                        Language.Format("Lang_MainWindowViewModel.VersionSettings_004", item.Name),
                        Language.Get("Lang_MainWindowViewModel.VersionSettings_001"),
                        Language.Get("Lang_MicrosoftLoginDialog_011"))
                    .ConfigureAwait(true),
                () => DeleteVersionAsync(item),
                () => BuildLaunchScriptAsync(item),
                FilePicker,
                () =>
                {
                    SelectedLocalVersion = item;
                    _ = OpenDownloadSubPageAsync(DownloadSubPageKind.Mod);
                },
                () => dialog?.CloseDialog());

            dialog = new VersionSettingsDialog { DataContext = viewModel };
            await DialogService.ShowAsync<object?>(dialog).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            StatusMessage = Language.Format("Lang_MainWindowViewModel.VersionSettings_005", ex.Message);
        }
        finally
        {
            _versionSettingsOpen = false;
        }
    }

    private async Task DeleteVersionAsync(VersionItemViewModel item)
    {
        if (IsGameRunning)
            throw new InvalidOperationException(Language.Get("Lang_MainWindowViewModel.VersionSettings_002"));

        var directory = _minecraftService.GetVersionDirectory(item.Name);
        if (Directory.Exists(directory))
            Directory.Delete(directory, recursive: true);

        if (string.Equals(SelectedLocalVersion?.Name, item.Name, StringComparison.OrdinalIgnoreCase))
            SelectedLocalVersion = null;

        await RefreshLocalVersionsAsync().ConfigureAwait(true);
        StatusMessage = Language.Format("Lang_MainWindowViewModel.VersionSettings_006", item.Name);
    }

    private Task<LaunchCommandInfo> BuildLaunchScriptAsync(VersionItemViewModel item)
    {
        var request = new LaunchRequest
        {
            PlayerName = NormalizePlayerName(PlayerName),
            JavaPath = JavaPathForLaunch,
            MaxMemoryMb = GetVersionMemoryMb(item.Name),
            WindowWidth = 1280,
            WindowHeight = 720,
            CheckFilesBeforeLaunch = false,
            InstanceDirectory = ResolveInstanceDirectory(item.Name),
        };

        return _minecraftService.BuildLaunchCommandAsync(item.Name, request);
    }
}
