using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using DPL.Models;

namespace DPL.Services;

/// <summary>
/// 离线皮肤来源解析、正版皮肤拉取、自定义图片缓存与头像预览。
/// </summary>
public static class OfflineSkinService
{
    private const string SteveAsset = "avares://DPL/Assets/steve_skin.png";
    private const string AlexAsset = "avares://DPL/Assets/alex_skin.png";
    private static readonly HttpClient Http = CreateClient();
    private static readonly object RandomSync = new();
    private static OfflineSkinType? _randomPick;

    /// <summary>解析本次实际使用的皮肤来源；不可用时返回 null。</summary>
    public static string? ResolveSkinPath(
        OfflineSkinType mode,
        string? mojangId,
        string? customPath,
        out OfflineSkinType effectiveMode)
    {
        effectiveMode = mode;

        if (mode == OfflineSkinType.Random)
        {
            lock (RandomSync)
                _randomPick ??= Random.Shared.Next(2) == 0 ? OfflineSkinType.Steve : OfflineSkinType.Alex;
            effectiveMode = _randomPick.Value;
            mode = effectiveMode;
        }

        return mode switch
        {
            OfflineSkinType.Steve => EnsureBuiltInSkin("steve_skin.png", SteveAsset),
            OfflineSkinType.Alex => EnsureBuiltInSkin("alex_skin.png", AlexAsset),
            OfflineSkinType.Mojang => GetMojangCachePath(mojangId) is { } path && File.Exists(path) ? path : null,
            OfflineSkinType.Custom => !string.IsNullOrWhiteSpace(customPath) && File.Exists(customPath) ? customPath : null,
            _ => null,
        };
    }

    /// <summary>为侧边栏生成头像；使用皮肤文件的头部区域裁剪。</summary>
    public static Task<IImage?> GetAvatarAsync(
        OfflineSkinType mode,
        string? mojangId,
        string? customPath,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var path = ResolveSkinPath(mode, mojangId, customPath, out _);
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return Task.FromResult<IImage?>(null);

        try
        {
            // 统一走“完整皮肤原图 -> 本地裁剪叠加头部”的流程，头发/帽子外层不会丢。
            return Task.FromResult<IImage?>(SkinHeadImage.FromFile(path));
        }
        catch (Exception)
        {
            return Task.FromResult<IImage?>(null);
        }
    }

    /// <summary>读取完整皮肤预览；调用方负责显示。</summary>
    public static Task<Bitmap?> GetPreviewAsync(
        OfflineSkinType mode,
        string? mojangId,
        string? customPath,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var path = ResolveSkinPath(mode, mojangId, customPath, out _);
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return Task.FromResult<Bitmap?>(null);

        try
        {
            return Task.FromResult<Bitmap?>(new Bitmap(path));
        }
        catch (Exception)
        {
            return Task.FromResult<Bitmap?>(null);
        }
    }

    /// <summary>
    /// 把玩家选择的本地 PNG 复制到启动器缓存目录，避免原文件被移动/删除后失效。
    /// </summary>
    public static async Task<(string? Path, string? Error)> CopyCustomSkinAsync(
        string sourcePath,
        CancellationToken cancellationToken = default)
    {
        try
        {
            if (!File.Exists(sourcePath))
                return (null, "找不到所选图片。");

            using (var image = new Bitmap(sourcePath))
            {
                if (image.PixelSize.Width != 64 || image.PixelSize.Height != 64)
                    return (null, "皮肤必须是 64×64 像素的 PNG 图片。");
            }

            Directory.CreateDirectory(AppPaths.OfflineSkinDirectory);
            var destination = Path.Combine(AppPaths.OfflineSkinDirectory, "custom-skin.png");
            var temp = destination + ".tmp";

            await using (var source = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            await using (var target = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                await source.CopyToAsync(target, cancellationToken).ConfigureAwait(false);
            }

            File.Move(temp, destination, overwrite: true);
            return (destination, null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return (null, "复制自定义皮肤失败：" + ex.Message);
        }
    }

    /// <summary>拉取正版 ID 的皮肤并写入缓存；失败返回 false。</summary>
    public static async Task<bool> TryFetchMojangSkinAsync(
        string? profileId,
        CancellationToken cancellationToken,
        Action<string>? log = null)
    {
        var id = profileId?.Trim();
        if (string.IsNullOrWhiteSpace(id))
        {
            log?.Invoke("[皮肤] 正版 ID 为空。");
            return false;
        }

        var cachePath = GetMojangCachePath(id);
        if (cachePath is null)
            return false;

        try
        {
            var profileUrl = "https://api.mojang.com/users/profiles/minecraft/" + Uri.EscapeDataString(id);
            log?.Invoke("[皮肤] 正在解析正版 ID：" + profileUrl);

            using var profileResponse = await Http.GetAsync(profileUrl, cancellationToken).ConfigureAwait(false);
            if (!profileResponse.IsSuccessStatusCode)
            {
                log?.Invoke($"[皮肤] 正版 ID 解析失败：HTTP {(int)profileResponse.StatusCode}");
                return false;
            }

            await using var profileStream = await profileResponse.Content
                .ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var profile = await JsonDocument.ParseAsync(profileStream, cancellationToken: cancellationToken)
                .ConfigureAwait(false);

            if (!profile.RootElement.TryGetProperty("id", out var uuidElement))
            {
                log?.Invoke("[皮肤] 正版 ID 解析结果缺少 id。");
                return false;
            }

            var uuid = uuidElement.GetString()?.Replace("-", string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(uuid))
                return false;

            var skinUrl = $"https://crafatar.com/skins/{Uri.EscapeDataString(uuid)}";
            log?.Invoke("[皮肤] 正在拉取皮肤：" + skinUrl);

            using var skinResponse = await Http.GetAsync(skinUrl, cancellationToken).ConfigureAwait(false);
            if (!skinResponse.IsSuccessStatusCode)
            {
                log?.Invoke($"[皮肤] 皮肤拉取失败：HTTP {(int)skinResponse.StatusCode}");
                return false;
            }

            var bytes = await skinResponse.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            using var memory = new MemoryStream(bytes);
            using var bitmap = new Bitmap(memory);
            if (bitmap.PixelSize.Width != 64 || bitmap.PixelSize.Height != 64)
            {
                log?.Invoke($"[皮肤] 返回图片不是 64×64：{bitmap.PixelSize.Width}×{bitmap.PixelSize.Height}");
                return false;
            }

            Directory.CreateDirectory(AppPaths.OfflineSkinDirectory);
            var temp = cachePath + ".tmp";
            await File.WriteAllBytesAsync(temp, bytes, cancellationToken).ConfigureAwait(false);
            File.Move(temp, cachePath, overwrite: true);
            log?.Invoke("[皮肤] 正版皮肤已缓存。");
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            log?.Invoke("[皮肤] 拉取异常：" + ex.Message);
            return false;
        }
    }

    /// <summary>当前正版 ID 的缓存路径；ID 为空时返回 null。</summary>
    public static string? GetMojangCachePath(string? profileId)
    {
        if (string.IsNullOrWhiteSpace(profileId))
            return null;

        var normalized = profileId.Trim().ToLowerInvariant();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)))
            .ToLowerInvariant()[..16];
        return Path.Combine(AppPaths.OfflineSkinDirectory, $"mojang-{hash}.png");
    }

    private static string? EnsureBuiltInSkin(string fileName, string assetUri)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.OfflineSkinDirectory);
            var destination = Path.Combine(AppPaths.OfflineSkinDirectory, fileName);
            if (File.Exists(destination))
                return destination;

            using var source = AssetLoader.Open(new Uri(assetUri));
            using var target = File.Create(destination);
            source.CopyTo(target);
            return destination;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("DPL-Launcher/1.0");
        return client;
    }
}
