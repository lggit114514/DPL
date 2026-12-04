namespace DPL.Services.Multiplayer;

/// <summary>
/// 标准的 Scaffolding 房间码与网络参数。
///
/// Terracotta / HMCL / PCL CE 使用同一套编码：
/// <c>U/XXXX-XXXX-XXXX-XXXX</c>，共 16 个 base34 字符（不含 I/O，输入中的 I/O 会映射为 1/0）。
/// 16 个字符对应同一个 128 位 seed，且 seed 必须是 7 的倍数。
/// 前 8 位字符同时构成 EasyTier 网络名 <c>scaffolding-mc-XXXX-XXXX</c>，
/// 后 8 位构成网络密钥 <c>XXXX-XXXX</c>。
/// </summary>
public sealed record TerracottaRoom(
    string RoomCode,
    string NetworkName,
    string NetworkSecret,
    UInt128 Seed);

/// <summary>
/// 与 Terracotta Scaffolding 协议一致的房间码编解码器。
/// DPL 不自行生成房主房间码（由 Terracotta 生成），只负责对用户输入做标准化与校验。
/// </summary>
public static class TerracottaRoomCode
{
    /// <summary>房间码前缀。</summary>
    public const string Prefix = "U/";

    /// <summary>与 Terracotta <c>room.rs</c> 完全相同的 base34 字符表。</summary>
    private const string Alphabet = "0123456789ABCDEFGHJKLMNPQRSTUVWXYZ";

    private const int PayloadLength = 16;
    private const int FormattedPayloadLength = 19;

    /// <summary>
    /// 解析房间码。支持带 / 不带 <c>U/</c> 前缀、大小写、任意空白以及 I/O 易混字符。
    /// </summary>
    public static bool TryParse(string? input, out TerracottaRoom room)
    {
        room = null!;

        if (string.IsNullOrWhiteSpace(input))
            return false;

        var compact = new string(input.Where(c => !char.IsWhiteSpace(c)).ToArray()).ToUpperInvariant();

        if (compact.StartsWith(Prefix, StringComparison.Ordinal))
            compact = compact[Prefix.Length..];

        // 标准格式只允许一个可选前缀，其余位置出现 U/ 视为无效。
        if (compact.Contains(Prefix, StringComparison.Ordinal))
            return false;

        if (compact.Length != FormattedPayloadLength)
            return false;

        var value = UInt128.Zero;
        var digitIndex = 0;

        // Terracotta 的 parse 从最右字符向左做 Horner 展开：
        // from_value 把 seed 的最低位写在房间码最左侧，因此这里必须反向累计。
        for (var i = compact.Length - 1; i >= 0; i--)
        {
            if (i is 4 or 9 or 14)
            {
                if (compact[i] != '-')
                    return false;

                continue;
            }

            var mapped = compact[i] switch
            {
                'I' => '1',
                'O' => '0',
                var c => c,
            };

            var digit = Alphabet.IndexOf(mapped);
            if (digit < 0)
                return false;

            value = value * 34u + (uint)digit;
            digitIndex++;
        }

        if (digitIndex != PayloadLength)
            return false;

        // Terracotta 以 7 作为校验条件：生成时 seed 会对齐到 7 的倍数，解析时拒绝非倍数。
        if (value % 7u != 0)
            return false;

        var (roomCode, networkName, networkSecret) = Format(value);
        room = new TerracottaRoom(roomCode, networkName, networkSecret, value);
        return true;
    }

    /// <summary>把任意可解析输入标准化成 <c>U/XXXX-XXXX-XXXX-XXXX</c>；无效时返回 null。</summary>
    public static string? Normalize(string? input)
        => TryParse(input, out var room) ? room.RoomCode : null;

    /// <summary>
    /// 展示用标准化房间码。输入是合法房间码时返回规范格式；否则返回去掉首尾空白的原文，
    /// 以便 UI 仍能显示服务端返回的异常值。
    /// </summary>
    public static string? Format(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return null;

        return TryParse(input, out var room)
            ? room.RoomCode
            : input.Trim();
    }

    private static (string RoomCode, string NetworkName, string NetworkSecret) Format(UInt128 value)
    {
        Span<char> digits = stackalloc char[PayloadLength];

        // 与 Terracotta from_value 一致：从低位到高位逐位取模 34。
        for (var i = 0; i < digits.Length; i++)
        {
            digits[i] = Alphabet[(int)(value % 34u)];
            value /= 34u;
        }

        var roomCode = $"{Prefix}{new string(digits[..4])}-{new string(digits[4..8])}-" +
                       $"{new string(digits[8..12])}-{new string(digits[12..16])}";

        var networkName = $"scaffolding-mc-{new string(digits[..4])}-{new string(digits[4..8])}";
        var networkSecret = $"{new string(digits[8..12])}-{new string(digits[12..16])}";

        return (roomCode, networkName, networkSecret);
    }
}
