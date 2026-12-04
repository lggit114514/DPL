using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using DPL.Models;

namespace DPL.Services;

/// <summary>
/// 账号头像加载：只请求完整皮肤原图，再交给 <see cref="SkinHeadImage"/> 在本地裁出基础脸 (8,8)
/// 与外层帽子/头发 (40,8) 做 2D 透明叠加，保证像素锐利且不丢原版皮肤特征。
/// </summary>
public static class AccountAvatarService
{
    private const string SteveSkinAsset = "avares://DPL/Assets/steve_skin.png";
    private const string MojangProfileUrl = "https://api.mojang.com/users/profiles/minecraft/{0}";

    // 合成方案版本号：从 3D 渲染图切回本地 2D 叠加后递增，避免复用旧的错误缓存。
    private const string CacheKeyPrefix = "skin-head-2d-v5:";

    private static readonly HttpClient Http = CreateClient();
    private static readonly ConcurrentDictionary<string, SkinHeadImage> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Lazy<SkinHeadImage?> Steve = new(LoadSteve);

    /// <summary>内置 Steve 头部（由完整皮肤原图合成）；资源不可用时返回 null。</summary>
    public static IImage? SteveAvatar => Steve.Value;

    /// <summary>清空头像缓存，强制下次重新下载皮肤并合成。</summary>
    public static void ClearCache() => Cache.Clear();

    /// <summary>
    /// 按账号获取头像。离线账号回退内置 Steve；正版账号先解析 UUID，再拉取完整皮肤合成头部。
    /// </summary>
    /// <param name="account">当前账号；离线账号传 null。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <param name="log">可选日志回调，用于输出请求 URL 与失败原因。</param>
    public static async Task<IImage?> GetAvatarAsync(
        AccountProfile? account,
        CancellationToken cancellationToken,
        Action<string>? log = null)
    {
        if (account is null || account.Kind != AccountKind.Microsoft)
        {
            log?.Invoke("[头像] 离线账号，使用内置 Steve");
            return SteveAvatar;
        }

        var uuid = NormalizeUuid(account.Uuid);
        if (string.IsNullOrWhiteSpace(uuid) && !string.IsNullOrWhiteSpace(account.Name))
        {
            log?.Invoke($"[头像] 正版账号缺少 UUID，尝试用用户名解析：{account.Name}");
            uuid = await TryResolveUuidAsync(account.Name, cancellationToken, log).ConfigureAwait(false);
        }

        var key = CacheKeyPrefix + (!string.IsNullOrWhiteSpace(uuid) ? uuid : "name:" + account.Name);
        if (Cache.TryGetValue(key, out var cached))
        {
            log?.Invoke($"[头像] 命中缓存：{key}");
            return cached;
        }

        SkinHeadImage? head = null;

        if (!string.IsNullOrWhiteSpace(uuid))
        {
            // 只取完整皮肤原图（64x64 / 旧版 64x32），本地裁剪叠加，绝不请求 3D 渲染端点。
            head = await TryDownloadHeadAsync(
                $"https://crafatar.com/skins/{uuid}",
                cancellationToken,
                log).ConfigureAwait(false)
                ?? await TryDownloadHeadAsync(
                    $"https://minotar.net/skin/{uuid}.png",
                    cancellationToken,
                    log).ConfigureAwait(false);
        }
        else if (!string.IsNullOrWhiteSpace(account.Name))
        {
            var name = Uri.EscapeDataString(account.Name);
            head = await TryDownloadHeadAsync(
                $"https://crafatar.com/skins/{name}",
                cancellationToken,
                log).ConfigureAwait(false)
                ?? await TryDownloadHeadAsync(
                    $"https://minotar.net/skin/{name}.png",
                    cancellationToken,
                    log).ConfigureAwait(false);
        }

        if (head is null)
        {
            log?.Invoke("[头像] 皮肤原图拉取失败，回退内置 Steve");
            return SteveAvatar;
        }

        Cache[key] = head;
        return head;
    }

    /// <summary>
    /// 用 Mojang 官方接口把用户名解析成 UUID；解析失败返回 null。
    /// </summary>
    private static async Task<string?> TryResolveUuidAsync(
        string name,
        CancellationToken cancellationToken,
        Action<string>? log)
    {
        var url = string.Format(
            CultureInfo.InvariantCulture,
            MojangProfileUrl,
            Uri.EscapeDataString(name));

        log?.Invoke($"[头像] 正在请求: {url}");

        try
        {
            using var response = await Http.GetAsync(url, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                log?.Invoke($"[头像] UUID 解析失败: {url} => HTTP {(int)response.StatusCode} {response.ReasonPhrase}");
                return null;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken)
                .ConfigureAwait(false);

            if (document.RootElement.TryGetProperty("id", out var id))
            {
                var uuid = NormalizeUuid(id.GetString());
                if (!string.IsNullOrWhiteSpace(uuid))
                {
                    log?.Invoke($"[头像] UUID 解析成功: {uuid}");
                    return uuid;
                }
            }

            log?.Invoke($"[头像] UUID 解析结果中没有 id 字段: {url}");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            log?.Invoke($"[头像] UUID 解析超时: {url}");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            log?.Invoke($"[头像] UUID 解析异常: {url} => {ex.GetType().Name}: {ex.Message}");
        }

        return null;
    }

    /// <summary>
    /// 下载完整皮肤原图并交给 <see cref="SkinHeadImage"/> 合成头部；失败时输出 HTTP 状态码或具体异常。
    /// </summary>
    private static async Task<SkinHeadImage?> TryDownloadHeadAsync(
        string url,
        CancellationToken cancellationToken,
        Action<string>? log)
    {
        log?.Invoke($"[头像] 正在请求皮肤原图: {url}");

        try
        {
            using var response = await Http.GetAsync(url, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                log?.Invoke(
                    $"[头像] 皮肤原图请求失败: {url} => HTTP {(int)response.StatusCode} {response.ReasonPhrase}");
                return null;
            }

            var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            if (bytes.Length == 0)
            {
                log?.Invoke($"[头像] 皮肤原图请求失败: {url} => 空响应");
                return null;
            }

            using var stream = new MemoryStream(bytes);
            var skin = new Bitmap(stream);
            var pixel = skin.PixelSize;

            // 1.8+ 为 64x64（含外层帽子/头发），1.7 及更早为 64x32（无外层）。
            if (pixel.Width != 64 || (pixel.Height != 64 && pixel.Height != 32))
            {
                log?.Invoke($"[头像] 不是有效的皮肤原图尺寸：{pixel.Width}×{pixel.Height}");
                skin.Dispose();
                return null;
            }

            log?.Invoke($"[头像] 皮肤原图下载成功: {url}（{bytes.Length} 字节，{pixel.Width}×{pixel.Height}）");

            // 关键：本地提取 (8,8) 基础脸与 (40,8) 外层，做 2D 透明叠加。
            return new SkinHeadImage(skin);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            log?.Invoke($"[头像] 皮肤原图请求超时: {url}");
            return null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            log?.Invoke($"[头像] 皮肤原图请求异常: {url} => {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    private static SkinHeadImage? LoadSteve() => SkinHeadImage.FromAsset(SteveSkinAsset);

    /// <summary>清理 UUID：去掉常见的大括号、连字符与空白。</summary>
    private static string? NormalizeUuid(string? uuid)
    {
        if (string.IsNullOrWhiteSpace(uuid))
            return null;

        var cleaned = uuid.Trim().Trim('{', '}').Replace("-", string.Empty).Trim();
        return cleaned.Length == 0 ? null : cleaned.ToLowerInvariant();
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("DPL-Launcher/1.0");
        client.DefaultRequestHeaders.Accept.ParseAdd("image/png,image/*;q=0.8,*/*;q=0.5");
        return client;
    }
}
