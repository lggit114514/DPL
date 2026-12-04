using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DPL.Models;

namespace DPL.Services;

/// <summary>
/// 原版离线皮肤注入器：生成临时资源包并安全地把资源包加入 options.txt。
/// 只对 Minecraft 1.19.2 及以下版本执行。
/// </summary>
public static class OfflineSkinInjector
{
    private const string ZipFileName = "DPL_CustomSkin.zip";
    private const string ResourcePackId = "file/" + ZipFileName;
    private static readonly Version MaxSupportedVersion = new(1, 19, 2);
    private static readonly Regex VersionRegex = new(@"(?<!\d)(\d+)\.(\d+)(?:\.(\d+))?", RegexOptions.Compiled);

    /// <summary>在启动游戏前调用；根据皮肤设置生成/清理资源包并更新 options.txt。</summary>
    public static async Task ApplyAsync(
        string versionName,
        string gameDirectory,
        OfflineSkinType mode,
        string? mojangId,
        string? customPath,
        Action<string>? log,
        CancellationToken cancellationToken = default)
    {
        if (!TryParseVersion(versionName, out var version))
        {
            log?.Invoke("[皮肤] 无法识别游戏版本，跳过离线皮肤注入。");
            return;
        }

        if (version > MaxSupportedVersion)
        {
            // 新版本不再注入，但必须清掉旧版本可能留下的资源包，避免启动时弹出“不兼容资源包”。
            log?.Invoke($"[皮肤] {versionName} 高于 1.19.2，只更新启动器头像，不注入资源包。");
            await RemoveInjectionAsync(gameDirectory, log, cancellationToken).ConfigureAwait(false);
            return;
        }

        // Steve / Alex 就是原版默认外观；选择它们视为“关闭自定义”，清理旧注入。
        if (mode is OfflineSkinType.Steve or OfflineSkinType.Alex)
        {
            await RemoveInjectionAsync(gameDirectory, log, cancellationToken).ConfigureAwait(false);
            return;
        }

        var sourcePath = OfflineSkinService.ResolveSkinPath(mode, mojangId, customPath, out var effectiveMode);
        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
        {
            log?.Invoke("[皮肤] 没有可用的皮肤文件，已清理旧的离线皮肤资源包。");
            await RemoveInjectionAsync(gameDirectory, log, cancellationToken).ConfigureAwait(false);
            return;
        }

        var resourcePacksDirectory = Path.Combine(gameDirectory, "resourcepacks");
        var optionsPath = Path.Combine(gameDirectory, "options.txt");
        var zipPath = Path.Combine(resourcePacksDirectory, ZipFileName);
        var slim = effectiveMode == OfflineSkinType.Alex;
        var packFormat = GetPackFormat(version);

        await Task.Run(
            () =>
            {
                Directory.CreateDirectory(resourcePacksDirectory);
                CreateResourcePack(zipPath, sourcePath, slim, packFormat);
                UpdateOptionsFile(optionsPath, include: true);
            },
            cancellationToken).ConfigureAwait(false);

        log?.Invoke($"[皮肤] 已为 {versionName} 注入离线皮肤资源包（pack_format={packFormat}）。");
    }

    /// <summary>移除 DPL 注入的资源包，并恢复 options.txt 中的原版资源列表。</summary>
    public static async Task RemoveInjectionAsync(
        string gameDirectory,
        Action<string>? log,
        CancellationToken cancellationToken = default)
    {
        var zipPath = Path.Combine(gameDirectory, "resourcepacks", ZipFileName);
        var optionsPath = Path.Combine(gameDirectory, "options.txt");

        await Task.Run(
            () =>
            {
                try
                {
                    if (File.Exists(zipPath))
                        File.Delete(zipPath);

                    if (File.Exists(optionsPath))
                        UpdateOptionsFile(optionsPath, include: false);
                }
                catch (Exception ex)
                {
                    log?.Invoke("[皮肤] 清理旧资源包失败：" + ex.Message);
                }
            },
            cancellationToken).ConfigureAwait(false);
    }

    private static void CreateResourcePack(string zipPath, string skinPath, bool slim, int packFormat)
    {
        var tempPath = zipPath + ".tmp";
        if (File.Exists(tempPath))
            File.Delete(tempPath);

        using (var archive = ZipFile.Open(tempPath, ZipArchiveMode.Create))
        {
            var packMeta = "{\"pack\":{\"pack_format\":" + packFormat +
                           ",\"description\":\"DPL Offline Skin\"}}";
            WriteEntry(archive, "pack.mcmeta", packMeta);

            var skinBytes = File.ReadAllBytes(skinPath);
            if (slim)
            {
                // 1.19.2 及以下使用旧 path；现代版本使用 player/slim/alex.png，两者都写入以确保兼容。
                WriteEntry(archive, "assets/minecraft/textures/entity/alex.png", skinBytes);
                WriteEntry(archive, "assets/minecraft/textures/entity/player/slim/alex.png", skinBytes);
            }
            else
            {
                WriteEntry(archive, "assets/minecraft/textures/entity/steve.png", skinBytes);
                WriteEntry(archive, "assets/minecraft/textures/entity/player/wide/steve.png", skinBytes);
            }
        }

        File.Move(tempPath, zipPath, overwrite: true);
    }

    private static void WriteEntry(ZipArchive archive, string name, string text)
        => WriteEntry(archive, name, Encoding.UTF8.GetBytes(text));

    private static void WriteEntry(ZipArchive archive, string name, byte[] bytes)
    {
        var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
        using var stream = entry.Open();
        stream.Write(bytes);
    }

    private static void UpdateOptionsFile(string optionsPath, bool include)
    {
        var lines = File.Exists(optionsPath)
            ? File.ReadAllLines(optionsPath).ToList()
            : new List<string>();

        var resourceLineIndex = lines.FindIndex(line =>
            line.StartsWith("resourcePacks:", StringComparison.OrdinalIgnoreCase));
        var incompatibleIndex = lines.FindIndex(line =>
            line.StartsWith("incompatibleResourcePacks:", StringComparison.OrdinalIgnoreCase));

        var changed = false;
        if (resourceLineIndex >= 0)
        {
            var value = lines[resourceLineIndex]["resourcePacks:".Length..];
            var packs = ParseList(value);
            var cleaned = packs
                .Where(item => !string.Equals(item, ResourcePackId, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (include)
            {
                if (!cleaned.Any(item => string.Equals(item, "vanilla", StringComparison.OrdinalIgnoreCase)))
                    cleaned.Insert(0, "vanilla");
                cleaned.Add(ResourcePackId);
            }

            if (cleaned.Count == 0)
                cleaned.Add("vanilla");

            var newValue = JsonSerializer.Serialize(cleaned);
            var newLine = "resourcePacks:" + newValue;
            if (!string.Equals(lines[resourceLineIndex], newLine, StringComparison.Ordinal))
            {
                lines[resourceLineIndex] = newLine;
                changed = true;
            }
        }
        else if (include)
        {
            lines.Add("resourcePacks:" + JsonSerializer.Serialize(new[] { "vanilla", ResourcePackId }));
            changed = true;
        }

        if (incompatibleIndex >= 0)
        {
            var incompatibleValue = lines[incompatibleIndex]["incompatibleResourcePacks:".Length..];
            var incompatible = ParseList(incompatibleValue)
                .Where(item => !string.Equals(item, ResourcePackId, StringComparison.OrdinalIgnoreCase))
                .ToList();
            var newLine = "incompatibleResourcePacks:" + JsonSerializer.Serialize(incompatible);
            if (!string.Equals(lines[incompatibleIndex], newLine, StringComparison.Ordinal))
            {
                lines[incompatibleIndex] = newLine;
                changed = true;
            }
        }

        if (!changed)
            return;

        Directory.CreateDirectory(Path.GetDirectoryName(optionsPath)!);
        var tempPath = optionsPath + ".tmp";
        File.WriteAllLines(tempPath, lines, new UTF8Encoding(false));
        File.Move(tempPath, optionsPath, overwrite: true);
    }

    private static List<string> ParseList(string value)
    {
        try
        {
            return JsonSerializer.Deserialize<List<string>>(value) ?? new List<string>();
        }
        catch (JsonException)
        {
            // 原文件被手动改坏时不让启动失败：保底恢复 vanilla，再由调用方追加 DPL 包。
            return new List<string> { "vanilla" };
        }
    }

    private static int GetPackFormat(Version version)
    {
        if (version >= new Version(1, 19)) return 9;
        if (version >= new Version(1, 18)) return 8;
        if (version >= new Version(1, 17)) return 7;
        if (version >= new Version(1, 16, 2)) return 6;
        if (version >= new Version(1, 15)) return 5;
        if (version >= new Version(1, 13)) return 4;
        if (version >= new Version(1, 11)) return 3;
        if (version >= new Version(1, 9)) return 2;
        return 1;
    }

    private static bool TryParseVersion(string versionName, out Version version)
    {
        version = new Version(0, 0);
        var match = VersionRegex.Match(versionName ?? string.Empty);
        if (!match.Success ||
            !int.TryParse(match.Groups[1].Value, out var major) ||
            !int.TryParse(match.Groups[2].Value, out var minor))
            return false;

        var patch = match.Groups[3].Success && int.TryParse(match.Groups[3].Value, out var parsedPatch)
            ? parsedPatch
            : 0;
        version = new Version(major, minor, patch);
        return true;
    }
}
