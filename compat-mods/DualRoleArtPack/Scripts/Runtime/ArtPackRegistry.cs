using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.Json;
using Godot;
using MegaCrit.Sts2.Core.Logging;

namespace DualRoleArtPack.Scripts.Runtime;

/// <summary>
/// 素材登记表 —— 启动时把 <c>manifest.json</c> 与**嵌进 dll 的 png** 解成 <see cref="Texture2D"/>，
/// 之后由补丁按「模型 id」或「完整 <c>res://</c> 路径」查表替换。
///
/// 两条替换口径（为什么不直接改原版资源路径）：
/// <list type="bullet">
/// <item><b>按模型 id</b>（卡 / 遗物）：主 mod 的自定义模型是**借**原版贴图
///   （<c>PortraitPath</c> 指到 <c>defend_ironclad</c>、<c>IconBaseName</c> 指到 <c>whispering_earring</c>）。
///   若按原版路径替换，会把原版【防御】卡面和原版【呢喃耳环】遗物一起改掉 —— 所以只认模型 id。</item>
/// <item><b>按完整路径</b>（休息处选项）：那里的路径是主 mod 自己硬拼的
///   <c>res://images/ui/rest_site/option_lmc_*.png</c>，原版根本不存在，按路径替换不会伤到别人。</item>
/// </list>
///
/// 所有 png 在 <see cref="Entry"/> 初始化时（主线程）一次性解码：Godot 的纹理创建必须留在主线程，
/// 而 <c>CardModel.Portrait</c> / <c>RelicModel.Icon</c> 可能被资源加载线程读到 —— 先建好再共享最稳。
/// 缺哪个文件就跳哪个槽位并打 WARN，运行期回退原版贴图（**不会白图**）。
/// </summary>
internal static class ArtPackRegistry
{
    internal const string LogPrefix = "[DualRoleArtPack]";

    /// <summary>嵌进 dll 的清单资源名（csproj 里的 <c>LogicalName</c>）。</summary>
    private const string ManifestResourceName = "artpack/manifest.json";

    /// <summary>嵌进 dll 的素材资源名前缀（csproj 里的 <c>LogicalName</c> 前缀）。</summary>
    private const string AssetResourcePrefix = "artpack/";

    /// <summary>模型 id → 卡面（250×190 那一张）。</summary>
    private static readonly Dictionary<string, Texture2D> _cardPortraits = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>模型 id → 检视大图（1000×760）；没配就回退到卡面。</summary>
    private static readonly Dictionary<string, Texture2D> _cardBigPortraits = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>模型 id → 遗物图标（256×256）；大图标也用同一张。</summary>
    private static readonly Dictionary<string, Texture2D> _relicIcons = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>模型 id → 遗物轮廓/投影；没配就用图标本身（见 <c>relic.tscn</c> 的 Outline 是 50% 黑的自调制）。</summary>
    private static readonly Dictionary<string, Texture2D> _relicOutlines = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>完整 <c>res://</c> 路径 → 贴图（区分大小写，路径是代码里拼出来的固定串）。</summary>
    private static readonly Dictionary<string, Texture2D> _pathTextures = new(StringComparer.Ordinal);

    /// <summary>解出来的贴图总数（统计口径：一张 png 算一张）。</summary>
    internal static int LoadedTextureCount { get; private set; }

    /// <summary>成功登记的卡条目数。</summary>
    internal static int CardCount => _cardPortraits.Count;

    /// <summary>成功登记的遗物条目数。</summary>
    internal static int RelicCount => _relicIcons.Count;

    /// <summary>成功登记的按路径条目数。</summary>
    internal static int PathCount => _pathTextures.Count;

    /// <summary>是否至少有一条素材生效（用于启动日志区分「没装素材」与「素材全生效」）。</summary>
    internal static bool HasAnyArt => LoadedTextureCount > 0;

    /// <summary>
    /// 读清单 + 解码全部 png。**只应在主线程调用一次**；失败只记日志，不抛（素材 mod 绝不能连累启动）。
    /// </summary>
    internal static void Load()
    {
        Assembly assembly = typeof(ArtPackRegistry).Assembly;
        Dictionary<string, string> resources = IndexResources(assembly);

        ArtPackManifest? manifest = ReadManifest(assembly, resources);
        if (manifest == null)
        {
            Log.Warn($"{LogPrefix} 没有可读的 manifest.json，本次不替换任何贴图");
            return;
        }

        if (manifest.Schema != 1)
        {
            Log.Warn($"{LogPrefix} 清单 schema={manifest.Schema}（本 mod 只认 1），仍按 1 的字段尽力加载");
        }

        LoadCards(assembly, resources, manifest.Cards);
        LoadRelics(assembly, resources, manifest.Relics);
        LoadPaths(assembly, resources, manifest.Paths);

        Log.Info($"{LogPrefix} 素材清单加载完成: 卡面={CardCount}, 检视大图={_cardBigPortraits.Count}, "
            + $"遗物={RelicCount}, 按路径={PathCount}, 贴图总数={LoadedTextureCount}");
    }

    /// <summary>取某张卡的卡面替换贴图；没配返回 null（补丁据此回退原版）。</summary>
    internal static Texture2D? CardPortrait(string modelEntry)
    {
        // 没装素材时零成本：一条都不查表
        if (_cardPortraits.Count == 0)
        {
            return null;
        }

        return _cardPortraits.TryGetValue(modelEntry, out Texture2D? texture) ? texture : null;
    }

    /// <summary>取某张卡的检视大图替换贴图；没配返回 null（检视页会退回卡面）。</summary>
    internal static Texture2D? CardBigPortrait(string modelEntry)
    {
        if (_cardBigPortraits.Count == 0)
        {
            return null;
        }

        return _cardBigPortraits.TryGetValue(modelEntry, out Texture2D? texture) ? texture : null;
    }

    /// <summary>取某个遗物的图标替换贴图（小图标与大图标共用）。</summary>
    internal static Texture2D? RelicIcon(string modelEntry)
    {
        if (_relicIcons.Count == 0)
        {
            return null;
        }

        return _relicIcons.TryGetValue(modelEntry, out Texture2D? texture) ? texture : null;
    }

    /// <summary>取某个遗物的轮廓替换贴图（缺省时登记表里已经塞了图标本身）。</summary>
    internal static Texture2D? RelicOutline(string modelEntry)
    {
        if (_relicOutlines.Count == 0)
        {
            return null;
        }

        return _relicOutlines.TryGetValue(modelEntry, out Texture2D? texture) ? texture : null;
    }

    /// <summary>按完整 <c>res://</c> 路径取替换贴图；没配返回 null。</summary>
    internal static Texture2D? PathTexture(string resPath)
    {
        if (string.IsNullOrEmpty(resPath))
        {
            return null;
        }

        // 没装素材时零成本（GetTexture2D 是启动期热路径）
        if (_pathTextures.Count == 0)
        {
            return null;
        }

        return _pathTextures.TryGetValue(resPath, out Texture2D? texture) ? texture : null;
    }

    // ────────────────────────────────────────────────────────────── 清单元数据

    private static ArtPackManifest? ReadManifest(Assembly assembly, Dictionary<string, string> resources)
    {
        if (!resources.TryGetValue(NormalizeResourceName(ManifestResourceName), out string? actualName))
        {
            Log.Warn($"{LogPrefix} 程序集里找不到 {ManifestResourceName}（csproj 的 EmbeddedResource 被删了？）");
            return null;
        }

        byte[] bytes = ReadBytes(assembly, actualName);
        if (bytes.Length == 0)
        {
            Log.Warn($"{LogPrefix} {ManifestResourceName} 是空文件");
            return null;
        }

        try
        {
            JsonSerializerOptions options = new() { PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
            return JsonSerializer.Deserialize<ArtPackManifest>(bytes, options);
        }
        catch (JsonException ex)
        {
            Log.Error($"{LogPrefix} manifest.json 解析失败: {ex.Message}");
            return null;
        }
    }

    private static void LoadCards(Assembly assembly, Dictionary<string, string> resources, List<ArtPackCardEntry>? entries)
    {
        if (entries == null)
        {
            return;
        }

        foreach (ArtPackCardEntry entry in entries)
        {
            if (string.IsNullOrWhiteSpace(entry.Id))
            {
                Log.Warn($"{LogPrefix} 卡条目缺 id，跳过（file={entry.File}）");
                continue;
            }

            string label = $"卡 {entry.Id}（{entry.Name ?? entry.File ?? "?"}）";
            Texture2D? portrait = LoadTexture(assembly, resources, entry.File, label, entry.Width, entry.Height);
            if (portrait == null)
            {
                continue;
            }

            _cardPortraits[entry.Id] = portrait;

            // 大图可选：没配就由补丁留在原版分支（检视页会退回 Portrait = 我们这张卡面）
            Texture2D? big = LoadTexture(assembly, resources, entry.BigFile, label + " 大图", entry.BigWidth, entry.BigHeight);
            if (big != null)
            {
                _cardBigPortraits[entry.Id] = big;
            }
        }
    }

    private static void LoadRelics(Assembly assembly, Dictionary<string, string> resources, List<ArtPackRelicEntry>? entries)
    {
        if (entries == null)
        {
            return;
        }

        foreach (ArtPackRelicEntry entry in entries)
        {
            if (string.IsNullOrWhiteSpace(entry.Id))
            {
                Log.Warn($"{LogPrefix} 遗物条目缺 id，跳过（file={entry.File}）");
                continue;
            }

            string label = $"遗物 {entry.Id}（{entry.Name ?? entry.File ?? "?"}）";
            Texture2D? icon = LoadTexture(assembly, resources, entry.File, label, entry.Width, entry.Height);
            if (icon == null)
            {
                continue;
            }

            _relicIcons[entry.Id] = icon;

            // 轮廓可选：relic.tscn 的 Outline 是 self_modulate=黑50% 的投影层，
            // 直接把图标本身塞进去 = 正确的黑色剪影，不必强制作者准备第二张图。
            Texture2D? outline = LoadTexture(assembly, resources, entry.OutlineFile, label + " 轮廓", entry.Width, entry.Height);
            _relicOutlines[entry.Id] = outline ?? icon;
        }
    }

    private static void LoadPaths(Assembly assembly, Dictionary<string, string> resources, List<ArtPackPathEntry>? entries)
    {
        if (entries == null)
        {
            return;
        }

        foreach (ArtPackPathEntry entry in entries)
        {
            if (string.IsNullOrWhiteSpace(entry.Path) || !entry.Path.StartsWith("res://", StringComparison.Ordinal))
            {
                Log.Warn($"{LogPrefix} 路径条目必须写完整 res:// 路径，跳过（path={entry.Path}）");
                continue;
            }

            string label = $"路径 {entry.Path}（{entry.Name ?? entry.File ?? "?"}）";
            Texture2D? texture = LoadTexture(assembly, resources, entry.File, label, entry.Width, entry.Height);
            if (texture == null)
            {
                continue;
            }

            _pathTextures[entry.Path] = texture;
        }
    }

    // ────────────────────────────────────────────────────────────── png 解码

    /// <summary>
    /// 把清单里的相对路径解码成贴图。文件缺失 / 解码失败 / 尺寸不符都只打日志并返回 null。
    /// </summary>
    private static Texture2D? LoadTexture(
        Assembly assembly,
        Dictionary<string, string> resources,
        string? relativeFile,
        string label,
        int expectedWidth,
        int expectedHeight)
    {
        if (string.IsNullOrWhiteSpace(relativeFile))
        {
            // 空字段是正常配置（可选槽位），不刷 WARN
            return null;
        }

        string key = NormalizeResourceName(AssetResourcePrefix + relativeFile);
        if (!resources.TryGetValue(key, out string? actualName))
        {
            Log.Warn($"{LogPrefix} 缺少素材文件 {relativeFile}（{label}）→ 该槽位回退原版贴图");
            return null;
        }

        byte[] bytes = ReadBytes(assembly, actualName);
        Image image = new();
        Error error = image.LoadPngFromBuffer(bytes);
        if (error != Error.Ok)
        {
            Log.Warn($"{LogPrefix} {relativeFile} 解码失败: {error}（{label}）→ 回退原版贴图");
            image.Dispose();
            return null;
        }

        int width = image.GetWidth();
        int height = image.GetHeight();
        if (expectedWidth > 0 && expectedHeight > 0 && (width != expectedWidth || height != expectedHeight))
        {
            // 不强制缩放（会糊 / 会变形）：卡框是等比填充，只有长宽比错了才真的难看出问题
            Log.Warn($"{LogPrefix} {relativeFile} 尺寸 {width}×{height} 与清单标注 {expectedWidth}×{expectedHeight} 不一致"
                + $"（{label}）；游戏按等比填充显示，建议用裁剪工具导出标注尺寸");
        }

        ImageTexture texture = ImageTexture.CreateFromImage(image);
        image.Dispose();
        if (!GodotObject.IsInstanceValid(texture))
        {
            Log.Warn($"{LogPrefix} {relativeFile} 创建 ImageTexture 失败（{label}）→ 回退原版贴图");
            return null;
        }

        LoadedTextureCount++;
        return texture;
    }

    // ────────────────────────────────────────────────────────────── 资源索引

    /// <summary>
    /// 程序集里的资源名在原版 .NET 里用 <c>/</c>，但 MSBuild 的 <c>%(RecursiveDir)</c> 在 Windows 上给的是
    /// <c>\</c> —— 这里统一归一化后再建索引，避免部署到不同机器上出现「明明编进去了却找不到」。
    /// </summary>
    private static Dictionary<string, string> IndexResources(Assembly assembly)
    {
        string[] names = assembly.GetManifestResourceNames();
        Dictionary<string, string> index = new(names.Length, StringComparer.OrdinalIgnoreCase);
        foreach (string name in names)
        {
            index[NormalizeResourceName(name)] = name;
        }

        return index;
    }

    private static string NormalizeResourceName(string name)
    {
        return name.Replace('\\', '/').TrimStart('/');
    }

    private static byte[] ReadBytes(Assembly assembly, string resourceName)
    {
        using Stream? stream = assembly.GetManifestResourceStream(resourceName);
        if (stream == null)
        {
            return Array.Empty<byte>();
        }

        using MemoryStream buffer = new();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }
}
