using System.Text;
using System.Text.RegularExpressions;

namespace DPL.Services;

/// <summary>
/// 一次游戏崩溃诊断的结果。
/// </summary>
public sealed record GameCrashDiagnosis(
    string Cause,
    string Suggestion,
    string? KeyLine,
    string? LogPath,
    bool Matched);

/// <summary>
/// 游戏异常退出诊断：读取实例下的 latest.log / crash-reports，
/// 结合启动器捕获的标准输出流匹配常见崩溃原因。
/// </summary>
public static class GameCrashDiagnosisService
{
    private const int MaxReadChars = 1_000_000;
    private const int MaxKeyLineChars = 500;

    private static readonly Regex OutOfMemoryRegex = new(
        @"OutOfMemoryError",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ModConflictRegex = new(
        @"NoClassDefFoundError|NoSuchMethodError|MixinTransformerError|Mixin.*(?:failed|Exception|Error)|org\.spongepowered\.asm",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex JavaVersionRegex = new(
        @"UnsupportedClassVersionError",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex OpenGlRegex = new(
        @"Pixel format not accelerated|org\.lwjgl\.opengl\.GLException|GLFW error",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex TickingRegex = new(
        @"ticking entity|Exception ticking",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// 在游戏进程已经完全退出后调用；此时 latest.log 通常已不再被 Java 锁定。
    /// </summary>
    public static async Task<GameCrashDiagnosis> DiagnoseAsync(
        string gameDirectory,
        IReadOnlyList<string> capturedOutput,
        CancellationToken cancellationToken = default)
    {
        var latestLog = Path.Combine(gameDirectory, "logs", "latest.log");
        var crashReport = FindLatestCrashReport(Path.Combine(gameDirectory, "crash-reports"));

        var text = new StringBuilder();

        if (!string.IsNullOrWhiteSpace(crashReport))
        {
            var crashText = await ReadTextWithRetryAsync(crashReport, cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(crashText))
            {
                text.AppendLine("===== crash report =====");
                text.AppendLine(crashText);
            }
        }

        if (File.Exists(latestLog))
        {
            var logText = await ReadTextWithRetryAsync(latestLog, cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(logText))
            {
                text.AppendLine("===== latest.log =====");
                text.AppendLine(logText);
            }
        }

        if (capturedOutput.Count > 0)
        {
            text.AppendLine("===== game stdout/stderr =====");
            foreach (var line in capturedOutput)
                text.AppendLine(line);
        }

        var content = text.ToString();
        var logPath = !string.IsNullOrWhiteSpace(crashReport) ? crashReport : File.Exists(latestLog) ? latestLog : null;

        var keyLine = FindKeyLine(content, OutOfMemoryRegex)
                      ?? FindKeyLine(content, ModConflictRegex)
                      ?? FindKeyLine(content, JavaVersionRegex)
                      ?? FindKeyLine(content, OpenGlRegex)
                      ?? FindKeyLine(content, TickingRegex);

        if (OutOfMemoryRegex.IsMatch(content))
        {
            return new GameCrashDiagnosis(
                "内存溢出（OutOfMemoryError）",
                "游戏内存不足，请在设置中调大最大内存分配。",
                keyLine,
                logPath,
                true);
        }

        if (ModConflictRegex.IsMatch(content))
        {
            return new GameCrashDiagnosis(
                "模组冲突或缺少前置 Mod",
                "这通常是因为 Mod 版本不兼容或缺少前置 Mod。请检查最近安装的 Mod，或尝试二分法排查。",
                keyLine,
                logPath,
                true);
        }

        if (JavaVersionRegex.IsMatch(content))
        {
            var required = ExtractRequiredJavaVersion(content);
            var requirement = string.IsNullOrWhiteSpace(required) ? "对应版本" : $"Java {required}";
            return new GameCrashDiagnosis(
                "Java 版本不匹配（UnsupportedClassVersionError）",
                $"当前使用的 Java 版本过低（或过高），该游戏版本需要 {requirement}，请在设置中重新选择 Java。",
                keyLine,
                logPath,
                true);
        }

        if (OpenGlRegex.IsMatch(content))
        {
            return new GameCrashDiagnosis(
                "显卡 / OpenGL 异常",
                "显卡驱动异常或不支持 OpenGL，请尝试更新显卡驱动，或检查是否禁用了独立显卡。",
                keyLine,
                logPath,
                true);
        }

        if (TickingRegex.IsMatch(content))
        {
            return new GameCrashDiagnosis(
                "实体 / 区块崩溃",
                "游戏世界中的某个实体（可能是某个 Mod 的生物）导致了崩溃，请尝试移除该 Mod 或回退存档。",
                keyLine,
                logPath,
                true);
        }

        return new GameCrashDiagnosis(
            "游戏异常退出，未识别出具体原因，请查看日志或前往社区求助。",
            "请点击“打开日志文件”查看完整堆栈，或把日志发到社区求助。",
            keyLine,
            logPath,
            false);
    }

    private static string? FindLatestCrashReport(string directory)
    {
        try
        {
            if (!Directory.Exists(directory))
                return null;

            return Directory
                .EnumerateFiles(directory, "*.txt", SearchOption.TopDirectoryOnly)
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static async Task<string?> ReadTextWithRetryAsync(string path, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 8; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                await using var stream = new FileStream(
                    path,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);

                // 崩溃原因通常在文件末尾；限制读取大小，避免超大日志拖慢 UI。
                if (stream.Length > MaxReadChars)
                    stream.Seek(-MaxReadChars, SeekOrigin.End);

                using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                return await reader.ReadToEndAsync().ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (IOException) when (attempt < 7)
            {
                await Task.Delay(120, cancellationToken).ConfigureAwait(false);
            }
            catch (UnauthorizedAccessException) when (attempt < 7)
            {
                await Task.Delay(120, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception)
            {
                return null;
            }
        }

        return null;
    }

    private static string? FindKeyLine(string content, Regex pattern)
    {
        foreach (var rawLine in content.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || !pattern.IsMatch(line))
                continue;

            return line.Length <= MaxKeyLineChars ? line : line[..MaxKeyLineChars] + "…";
        }

        return null;
    }

    private static string? ExtractRequiredJavaVersion(string content)
    {
        var match = Regex.Match(content, @"class file version\s+(\d+)", RegexOptions.IgnoreCase);
        if (!match.Success || !int.TryParse(match.Groups[1].Value, out var classVersion))
            return null;

        // 52 = Java 8，之后每提升一个主版本加 1。
        var javaVersion = classVersion - 44;
        return javaVersion >= 8 ? javaVersion.ToString() : null;
    }
}
