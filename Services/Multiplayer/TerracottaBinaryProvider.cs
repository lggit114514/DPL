using System.Reflection;

namespace DPL.Services.Multiplayer;

/// <summary>
/// Terracotta 联机核心的部署器。
/// 优先使用启动器内置（EmbeddedResource）的二进制；首次运行时解压到
/// <c>%AppData%\DPL\terracotta\</c>，之后直接复用，避免每次启动都写文件。
/// </summary>
public static class TerracottaBinaryProvider
{
    /// <summary>Terracotta 官方发布页；核心缺失时引导用户到这里下载。</summary>
    public const string DownloadUrl = "https://github.com/burningtnt/Terracotta/releases";

    /// <summary>Npcap 官方下载页；Windows 上缺少抓包驱动时使用。</summary>
    public const string NpcapDownloadUrl = "https://npcap.com/#download";

    private const string WindowsResourceName = "DPL.Resources.Terracotta.terracotta.exe";
    private const string UnixResourceName = "DPL.Resources.Terracotta.terracotta";
    private const string WindowsRuntimeResourceName = "DPL.Resources.Terracotta.VCRUNTIME140.DLL";
    private const string WindowsRuntimeFileName = "VCRUNTIME140.DLL";

    private static readonly SemaphoreSlim DeployGate = new(1, 1);

    /// <summary>联机核心的安装目录：<c>%AppData%\DPL\terracotta</c>。</summary>
    public static string InstallDirectory => Path.Combine(AppPaths.RoamingDirectory, "terracotta");

    /// <summary>当前平台的可执行文件名。</summary>
    public static string BinaryFileName => OperatingSystem.IsWindows() ? "terracotta.exe" : "terracotta";

    /// <summary>解压后的完整路径。</summary>
    public static string BinaryPath => Path.Combine(InstallDirectory, BinaryFileName);

    /// <summary>最近一次部署失败的原因（用于 UI 提示）。</summary>
    public static string? LastError { get; private set; }

    /// <summary>联机核心是否已经可用。</summary>
    public static bool IsAvailable
    {
        get
        {
            try
            {
                return File.Exists(BinaryPath) && new FileInfo(BinaryPath).Length > 0;
            }
            catch (IOException)
            {
                return false;
            }
        }
    }

    /// <summary>
    /// 确保联机核心已部署到数据目录。内置资源不存在时会尝试复制随包附带的文件；
    /// 全部失败时返回 <c>false</c>，由调用方提示用户下载。
    /// </summary>
    public static async Task<bool> EnsureInstalledAsync(CancellationToken cancellationToken = default)
    {
        await DeployGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await EnsureInstalledCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            DeployGate.Release();
        }
    }

    private static async Task<bool> EnsureInstalledCoreAsync(CancellationToken cancellationToken)
    {
        LastError = null;

        try
        {
            AppPaths.EnsureDirectory(InstallDirectory);
            Directory.CreateDirectory(Path.GetDirectoryName(BinaryPath) ?? InstallDirectory);

            if (!IsAvailable)
            {
                var resourceName = OperatingSystem.IsWindows() ? WindowsResourceName : UnixResourceName;
                await using var resource = Assembly.GetExecutingAssembly()
                    .GetManifestResourceStream(resourceName);

                if (resource is not null)
                {
                    await ExtractAsync(resource, BinaryPath, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    // 兼容“把二进制放在启动器目录旁边”的绿色版用法。
                    var copied = false;
                    foreach (var candidate in GetBundledCandidates())
                    {
                        if (!File.Exists(candidate))
                            continue;

                        await CopyFileAsync(candidate, BinaryPath, cancellationToken).ConfigureAwait(false);
                        copied = true;
                        break;
                    }

                    if (!copied)
                    {
                        LastError = $"未在程序资源中找到 {BinaryFileName}";
                        return false;
                    }
                }

                if (!IsAvailable)
                    return false;
            }

            // Terracotta 的 Windows 发行包把 VCRUNTIME140.DLL 作为同目录依赖一起分发。
            // 解压失败也不阻断核心本身：系统可能已安装同版本运行库。
            if (OperatingSystem.IsWindows())
            {
                try
                {
                    await EnsureWindowsRuntimeAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    LastError = "Windows 运行库解压失败：" + ex.Message;
                }
            }

            return IsAvailable;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            return false;
        }
    }

    private static async Task EnsureWindowsRuntimeAsync(CancellationToken cancellationToken)
    {
        var destination = Path.Combine(InstallDirectory, WindowsRuntimeFileName);
        if (File.Exists(destination) && new FileInfo(destination).Length > 0)
            return;

        await using var resource = Assembly.GetExecutingAssembly()
            .GetManifestResourceStream(WindowsRuntimeResourceName);

        if (resource is not null)
        {
            await ExtractAsync(resource, destination, cancellationToken).ConfigureAwait(false);
            return;
        }

        foreach (var candidate in GetBundledCandidates().Select(path => Path.Combine(
                     Path.GetDirectoryName(path) ?? InstallDirectory, WindowsRuntimeFileName)))
        {
            if (!File.Exists(candidate))
                continue;

            await CopyFileAsync(candidate, destination, cancellationToken).ConfigureAwait(false);
            return;
        }
    }

    private static IEnumerable<string> GetBundledCandidates()
    {
        yield return Path.Combine(AppContext.BaseDirectory, "terracotta", BinaryFileName);
        yield return Path.Combine(AppContext.BaseDirectory, "Resources", "Terracotta", BinaryFileName);
        yield return Path.Combine(AppContext.BaseDirectory, "Assets", "terracotta", BinaryFileName);
    }

    private static async Task ExtractAsync(
        Stream resource,
        string destination,
        CancellationToken cancellationToken)
    {
        var temporary = destination + ".tmp";

        try
        {
            await using (var output = new FileStream(
                             temporary,
                             FileMode.Create,
                             FileAccess.Write,
                             FileShare.None,
                             81920,
                             useAsync: true))
            {
                await resource.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
                await output.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            File.Move(temporary, destination, overwrite: true);
            EnsureExecutable(destination);
        }
        finally
        {
            TryDelete(temporary);
        }
    }

    private static async Task CopyFileAsync(
        string source,
        string destination,
        CancellationToken cancellationToken)
    {
        var temporary = destination + ".tmp";

        try
        {
            await using (var input = new FileStream(
                             source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 81920, useAsync: true))
            {
                await using var output = new FileStream(
                    temporary, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

                await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
                await output.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            File.Move(temporary, destination, overwrite: true);
            EnsureExecutable(destination);
        }
        finally
        {
            TryDelete(temporary);
        }
    }

    private static void EnsureExecutable(string path)
    {
        if (OperatingSystem.IsWindows())
            return;

        try
        {
            File.SetUnixFileMode(
                path,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }
        catch (IOException)
        {
            // 文件系统不支持 Unix 权限时忽略；由进程启动结果给出最终错误。
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException)
        {
            // 临时文件清理失败不影响主流程。
        }
        catch (UnauthorizedAccessException)
        {
            // 同上。
        }
    }
}
