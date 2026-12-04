namespace DPL.Models;

/// <summary>
/// 供“导出启动脚本”使用的 Java 命令信息。
/// </summary>
public sealed record LaunchCommandInfo(
    string JavaPath,
    string Arguments,
    string WorkingDirectory);
