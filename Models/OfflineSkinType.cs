namespace DPL.Models;

/// <summary>
/// 离线账号使用的皮肤来源。
/// </summary>
public enum OfflineSkinType
{
    /// <summary>每次启动随机使用 Steve 或 Alex。</summary>
    Random,

    /// <summary>默认 Steve（宽臂）。</summary>
    Steve,

    /// <summary>默认 Alex（细臂）。</summary>
    Alex,

    /// <summary>按正版 ID 拉取的皮肤。</summary>
    Mojang,

    /// <summary>玩家选择的本地 64x64 PNG。</summary>
    Custom,
}
