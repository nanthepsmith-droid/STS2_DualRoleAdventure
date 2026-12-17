using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.Json;
using Godot;
using MegaCrit.Sts2.Core.Logging;

namespace DualRoleArtPack.Scripts.Runtime;

/// <summary>
/// 素材登记表 —— 启动时把 <c>manifest.json</c> 与**嵌进 dll 的 png** 解码，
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
/// 交付口径分两种（2026-12-07 实机教训）：
/// <list type="bullet">
/// <item><b>卡面</b>：启动时（主线程）一次性建好 <see cref="Texture2D"/> 并共享 —— 只在 getter 里返回，
///   游戏不会 Dispose 它，实测稳定。</item>
/// <item><b>遗物 / 按路径</b>：母版只留像素（<see cref="Image"/> / <c>byte[]</c>），**每次交付现造独立实例**。
///   这些贴图会进 <c>ResourceLoader</c> / <c>AssetCache</c>，被游戏回收后共享实例会变悬空
///   （<c>ObjectDisposedException</c>）；现造就不会连累别人。</item>
/// </list>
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

    /// <summary>
    /// 模型 id → 遗物图标母版（<see cref="Image"/>，**绝不交给引擎**）。
    ///
    /// 为什么母版只留像素（2026-12-07 实机）：共享的 <see cref="ImageTexture"/> 一旦经
    /// <c>ResourceLoader</c> / <c>AssetCache</c> 交给游戏，进局后会被 Dispose，之后任何
    /// <c>TextureRect.SetTexture</c> 都抛 <c>ObjectDisposedException</c>（一局 30 次刷屏、顶栏图标不显示）。
    /// 原版遗物图标是 <c>AtlasTexture</c>，<c>AssetCache</c> 对它永不 Dispose（<c>AssetCache.cs:94-103</c>），
    /// 普通 <c>ImageTexture</c> 没有这层豁免。所以交付时现造独立实例，被回收了下次再造。
    /// </summary>
    private static readonly Dictionary<string, Image> _relicIconImages = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>模型 id → 遗物轮廓母版；没配就用图标本身（<c>relic.tscn</c> 的 Outline 是 50% 黑的自调制）。</summary>
    private static readonly Dictionary<string, Image> _relicOutlineImages = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 模型 id → 能力（buff/状态）图标母版。
    /// 主 mod 的自定义 Power 原本因缺图标故意不可见；这里一登记就让补丁能做三件事：
    /// ① 让该状态可见；② 把 <c>power_atlas.sprites/&lt;entry&gt;.tres</c> 的加载换成这张图；③ 覆盖 hover / 检视大图。
    /// 母版同样只留 <see cref="Image"/>、交付时现造独立实例（贴图会进 ResourceLoader 缓存）。
    /// </summary>
    private static readonly Dictionary<string, Image> _powerIconImages = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>原版 <c>PowerModel.PackedIconPath</c> 生成的能力图标路径前缀。</summary>
    internal const string PowerSpritePathPrefix = "res://images/atlases/power_atlas.sprites/";

    /// <summary>原版 <c>PowerModel.PackedIconPath</c> 生成的能力图标路径后缀。</summary>
    internal const string PowerSpritePathSuffix = ".tres";

    /// <summary>完整 <c>res://</c> 路径 → 贴图母版（区分大小写，路径是代码里拼出来的固定串）。</summary>
    private static readonly Dictionary<string, Texture2D> _pathTextures = new(StringComparer.Ordinal);

    /// <summary>
    /// 完整 <c>res://</c> 路径 → 原始 png 字节。
    /// 主 mod 的 <c>AssetCache</c> 在换房间时会 <c>Dispose</c> 它自己那份纹理，所以补缓存时要**现造一份新的**
    /// （不能复用登记表里的实例，也不能指望 <c>Resource.Duplicate()</c> 会复制 ImageTexture 的像素）。
    /// </summary>
    private static readonly Dictionary<string, byte[]> _pathBytes = new(StringComparer.Ordinal);

    /// <summary>
    /// 模型 id → 虚拟资源路径（<c>res://dualrole_artpack/relic/&lt;id&gt;.lmcart</c>）。
    /// 为什么需要它：<c>RelicModel.Icon</c> 是单行 getter
    /// （<c>ResourceLoader.Load&lt;Texture2D&gt;(PackedIconPath, …)</c>），会被 JIT 内联进 <c>NRelic.Reload</c>，
    /// Harmony 补丁打不上；但 <c>PackedIconPath</c> 是 <c>virtual</c>（callvirt 内联不了）⇒ 改这条路径才治本。
    /// 路径本身不存在，由 <see cref="ArtPackResourceFormatLoader"/> 接管加载、返回登记表里的贴图。
    /// </summary>
    private static readonly Dictionary<string, string> _relicVirtualPaths = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>模型 id → 遗物轮廓的虚拟资源路径（没准备轮廓图时，用图标像素克隆出的独立实例）。</summary>
    private static readonly Dictionary<string, string> _relicVirtualOutlinePaths = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>虚拟资源路径 → 贴图母版（给自定义 <c>ResourceFormatLoader</c> 现造实例用）。</summary>
    private static readonly Dictionary<string, Image> _virtualImages = new(StringComparer.Ordinal);

    /// <summary>虚拟资源路径的前缀（自定义加载器只认这个前缀）。</summary>
    internal const string VirtualPathPrefix = "res://dualrole_artpack/";

    /// <summary>虚拟资源路径的扩展名（自定义加载器凭它被引擎选中）。</summary>
    internal const string VirtualExtension = "lmcart";

    /// <summary>虚拟路径替换是否已通过启动自检（自检失败就整条策略关闭，回退 getter / NRelic 补丁）。</summary>
    private static bool _relicVirtualPathsEnabled;

    /// <summary>解出来的贴图总数（统计口径：一张 png 算一张）。</summary>
    internal static int LoadedTextureCount { get; private set; }

    /// <summary>成功登记的卡条目数。</summary>
    internal static int CardCount => _cardPortraits.Count;

    /// <summary>成功登记的遗物条目数。</summary>
    internal static int RelicCount => _relicIconImages.Count;

    /// <summary>成功登记的能力（buff/状态）条目数。</summary>
    internal static int PowerCount => _powerIconImages.Count;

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
        LoadPowers(assembly, resources, manifest.Powers);
        LoadPaths(assembly, resources, manifest.Paths);
        PrepareRelicVirtualPaths(manifest.Relics);

        Log.Info($"{LogPrefix} 素材清单加载完成: 卡面={CardCount}, 检视大图={_cardBigPortraits.Count}, "
            + $"遗物={RelicCount}, 能力={PowerCount}, 按路径={PathCount}, 贴图总数={LoadedTextureCount}");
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

    /// <summary>
    /// 取某个遗物的图标替换贴图（小图标与大图标共用）。
    ///
    /// **每次都现造独立实例**：登记表里的母版是 <see cref="Image"/>，绝不交给引擎
    /// （共享 <see cref="ImageTexture"/> 一旦进 <c>ResourceLoader</c> / <c>AssetCache</c> 就会被 Dispose，
    /// 2026-12-07 实机 <c>ObjectDisposedException</c> 刷屏）。被回收/被丢弃都不影响下一次取用。
    /// </summary>
    internal static Texture2D? RelicIcon(string modelEntry)
    {
        if (_relicIconImages.Count == 0)
        {
            return null;
        }

        return _relicIconImages.TryGetValue(modelEntry, out Image? image) ? CreateTexture(image) : null;
    }

    /// <summary>取某个遗物的轮廓替换贴图（同样现造；缺轮廓素材时与图标共用同一份母版像素）。</summary>
    internal static Texture2D? RelicOutline(string modelEntry)
    {
        if (_relicOutlineImages.Count == 0)
        {
            return null;
        }

        return _relicOutlineImages.TryGetValue(modelEntry, out Image? image) ? CreateTexture(image) : null;
    }

    /// <summary>
    /// 这个能力（Power）模型是否有自备图标（决定是否让主 mod 的不可见状态显示出来）。
    /// 没配图标 = 保持主 mod 原来的「不可见」⇒ 不会触发缺资源的加载。
    /// </summary>
    internal static bool HasPowerIcon(string? modelEntry)
    {
        return !string.IsNullOrEmpty(modelEntry)
            && _powerIconImages.Count > 0
            && _powerIconImages.ContainsKey(modelEntry);
    }

    /// <summary>
    /// 给 <c>AtlasResourceLoader</c> 用的：请求路径是不是某个已登记能力的
    /// <c>res://images/atlases/power_atlas.sprites/&lt;entry&gt;.tres</c>，是则现造一张贴图。
    /// 覆盖 <c>PowerModel.Icon</c>、hover 提示等所有走 <c>ResourceLoader</c> 的取图路径。
    /// </summary>
    internal static bool TryCreatePowerSpriteTexture(string? resPath, out Texture2D? texture)
    {
        texture = null;
        if (string.IsNullOrEmpty(resPath)
            || _powerIconImages.Count == 0
            || !resPath.StartsWith(PowerSpritePathPrefix, StringComparison.Ordinal)
            || !resPath.EndsWith(PowerSpritePathSuffix, StringComparison.Ordinal))
        {
            return false;
        }

        string entry = resPath.Substring(
            PowerSpritePathPrefix.Length,
            resPath.Length - PowerSpritePathPrefix.Length - PowerSpritePathSuffix.Length);
        if (!_powerIconImages.TryGetValue(entry, out Image? image))
        {
            return false;
        }

        texture = CreateTexture(image);
        return texture != null;
    }

    /// <summary>对应 <see cref="TryCreatePowerSpriteTexture"/> 的存在性判断（给 <c>_Exists</c> 用）。</summary>
    internal static bool HasPowerSpritePath(string? resPath)
    {
        if (string.IsNullOrEmpty(resPath)
            || _powerIconImages.Count == 0
            || !resPath.StartsWith(PowerSpritePathPrefix, StringComparison.Ordinal)
            || !resPath.EndsWith(PowerSpritePathSuffix, StringComparison.Ordinal))
        {
            return false;
        }

        string entry = resPath.Substring(
            PowerSpritePathPrefix.Length,
            resPath.Length - PowerSpritePathPrefix.Length - PowerSpritePathSuffix.Length);
        return _powerIconImages.ContainsKey(entry);
    }

    /// <summary>
    /// 该完整 <c>res://</c> 路径是否登记过替换贴图。
    /// <c>AssetCache.GetAsset</c> 是热路径，这里只做一次字典查找，命中后才现造贴图。
    /// </summary>
    internal static bool HasPathTexture(string? resPath)
    {
        return !string.IsNullOrEmpty(resPath) && _pathTextures.Count > 0 && _pathTextures.ContainsKey(resPath);
    }

    /// <summary>虚拟路径替换是否已就绪（自定义加载器注册成功 + 至少一条遗物路径登记）。</summary>
    internal static bool RelicPathOverridesEnabled => _relicVirtualPathsEnabled && _relicVirtualPaths.Count > 0;

    /// <summary>
    /// 按路径**现造**一张新贴图（给主 mod 的 <c>AssetCache</c> 补缓存用）。
    /// 缓存会在换房间时 Dispose 自己那份，所以每次都要独立实例；登记表里的原件只读共享、不进缓存。
    /// </summary>
    internal static Texture2D? CreateFreshPathTexture(string resPath)
    {
        if (string.IsNullOrEmpty(resPath) || !_pathBytes.TryGetValue(resPath, out byte[]? bytes))
        {
            return null;
        }

        Image image = new();
        Error error = image.LoadPngFromBuffer(bytes);
        if (error != Error.Ok)
        {
            Log.Warn($"{LogPrefix} 现造贴图失败 {resPath}: {error}");
            image.Dispose();
            return null;
        }

        Texture2D? texture = CreateTexture(image);
        image.Dispose();
        return texture;
    }

    /// <summary>从母版像素造一张独立 <see cref="ImageTexture"/>；母版保持只读、不 Dispose。</summary>
    private static Texture2D? CreateTexture(Image master)
    {
        ImageTexture texture = ImageTexture.CreateFromImage(master);
        return GodotObject.IsInstanceValid(texture) ? texture : null;
    }

    /// <summary>取某个遗物图标应走的虚拟资源路径；没登记返回 null（补丁据此保留原版路径）。</summary>
    internal static string? RelicVirtualIconPath(string modelEntry)
    {
        if (_relicVirtualPaths.Count == 0)
        {
            return null;
        }

        return _relicVirtualPaths.TryGetValue(modelEntry, out string? path) ? path : null;
    }

    /// <summary>取某个遗物轮廓应走的虚拟资源路径；没登记返回 null。</summary>
    internal static string? RelicVirtualOutlinePath(string modelEntry)
    {
        if (_relicVirtualOutlinePaths.Count == 0)
        {
            return null;
        }

        return _relicVirtualOutlinePaths.TryGetValue(modelEntry, out string? path) ? path : null;
    }

    /// <summary>
    /// 虚拟资源路径 → 贴图（给 <see cref="ArtPackResourceFormatLoader"/> 用）。
    /// **每次调用都现造独立实例**：引擎会把它挂进 <c>ResourceCache</c>，退出场景时 Dispose；
    /// 若把母版交出去，之后所有取用都会撞 <c>ObjectDisposedException</c>。
    /// 只认 <see cref="VirtualPathPrefix"/> 开头的路径，别的路径一律返回 null（绝不接管原版资源）。
    /// </summary>
    internal static Texture2D? VirtualTexture(string? resPath)
    {
        if (string.IsNullOrEmpty(resPath) || _virtualImages.Count == 0)
        {
            return null;
        }

        return _virtualImages.TryGetValue(resPath, out Image? image) ? CreateTexture(image) : null;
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
            // 母版只留像素（Image），交付时现造 Texture2D —— 见 _relicIconImages 的注释。
            Image? icon = LoadImage(
                assembly, resources, entry.File, label, entry.Width, entry.Height, entry.Optional);
            if (icon == null)
            {
                continue;
            }

            _relicIconImages[entry.Id] = icon;

            // 轮廓可选：relic.tscn 的 Outline 是 self_modulate=黑50% 的投影层，
            // 直接把图标本身塞进去 = 正确的黑色剪影，不必强制作者准备第二张图。
            Image? outline = LoadImage(
                assembly, resources, entry.OutlineFile, label + " 轮廓", entry.Width, entry.Height, entry.Optional);
            _relicOutlineImages[entry.Id] = outline ?? icon;
        }
    }

    private static void LoadPowers(Assembly assembly, Dictionary<string, string> resources, List<ArtPackPowerEntry>? entries)
    {
        if (entries == null)
        {
            return;
        }

        foreach (ArtPackPowerEntry entry in entries)
        {
            if (string.IsNullOrWhiteSpace(entry.Id))
            {
                Log.Warn($"{LogPrefix} 能力条目缺 id，跳过（file={entry.File}）");
                continue;
            }

            string label = $"能力 {entry.Id}（{entry.Name ?? entry.File ?? "?"}）";
            Image? icon = LoadImage(
                assembly, resources, entry.File, label, entry.Width, entry.Height, entry.Optional);
            if (icon == null)
            {
                continue;
            }

            _powerIconImages[entry.Id] = icon;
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
            Texture2D? texture = LoadTexture(
                assembly, resources, entry.File, label, entry.Width, entry.Height, entry.Optional);
            if (texture == null)
            {
                continue;
            }

            _pathTextures[entry.Path] = texture;
            if (TryReadAssetBytes(assembly, resources, entry.File, out byte[] bytes))
            {
                _pathBytes[entry.Path] = bytes;
            }
        }
    }

    // ────────────────────────────────────────────────────────────── 虚拟资源路径（绕开 JIT 内联）

    /// <summary>
    /// 给每个遗物登记一条虚拟资源路径（<c>res://dualrole_artpack/relic/&lt;id&gt;.lmcart</c>），
    /// 让 <c>RelicModel.PackedIconPath</c> 能指向一个**能被 ResourceLoader 解析**的路径。
    ///
    /// 为什么必须绕这一圈：<c>RelicModel.Icon</c> 是
    /// <c>ResourceLoader.Load&lt;Texture2D&gt;(PackedIconPath, null, CacheMode.Reuse)</c> 这种**单行 getter**，
    /// 会被 RyuJIT 内联进 <c>NRelic.Reload</c> —— 内联后的调用点没有方法入口，Harmony 补丁永远不会执行。
    /// （实机症状：顶栏遗物图标仍是原版，点开检视页的大图却是我们的 —— 因为 <c>BigIcon</c> 有分支逻辑，没被内联。）
    /// <c>PackedIconPath</c> 是 <c>virtual</c>，调用点是 <c>callvirt</c>，内联不了 ⇒ 改这条路径才治本。
    ///
    /// 为什么不用 <c>user://</c> 落盘 png：**导出模板没带图片格式加载器**（实机日志
    /// <c>No loader found for resource: user://…png</c>），<c>ResourceLoader</c> 根本不认。
    /// 改成注册自己的 <see cref="ArtPackResourceFormatLoader"/>：路径是假的，加载由我们接管、直接返回内存里的贴图。
    /// </summary>
    private static void PrepareRelicVirtualPaths(List<ArtPackRelicEntry>? entries)
    {
        if (entries == null || entries.Count == 0)
        {
            return;
        }

        // 加载器必须先注册：PackedIconPath 一旦指向虚拟路径，随时可能有人来 Load
        if (!ArtPackResourceFormatLoader.TryRegister())
        {
            Log.Warn($"{LogPrefix} 自定义资源加载器注册失败 → 遗物图标只走 getter / NRelic 补丁（顶栏可能仍是原版）");
            return;
        }

        int registered = 0;
        string? probePath = null;
        foreach (ArtPackRelicEntry entry in entries)
        {
            if (string.IsNullOrWhiteSpace(entry.Id) || !_relicIconImages.TryGetValue(entry.Id, out Image? icon))
            {
                continue;
            }

            string safeName = entry.Id.ToLowerInvariant();
            string iconPath = $"{VirtualPathPrefix}relic/{safeName}.{VirtualExtension}";
            _virtualImages[iconPath] = icon;
            _relicVirtualPaths[entry.Id] = iconPath;

            // 轮廓缺省时沿用图标像素。母版是 Image（不是 Texture2D），两份共用同一份像素没问题 ——
            // 每次 _Load 都会各自现造独立的 ImageTexture，不会出现「同一实例挂两条路径」的缓存互踩。
            Image outline = _relicOutlineImages.TryGetValue(entry.Id, out Image? configured) ? configured : icon;
            string outlinePath = $"{VirtualPathPrefix}relic/{safeName}_outline.{VirtualExtension}";
            _virtualImages[outlinePath] = outline;
            _relicVirtualOutlinePaths[entry.Id] = outlinePath;

            probePath ??= iconPath;
            registered++;
        }

        if (registered == 0 || probePath == null)
        {
            return;
        }

        // 自检：真走一次 ResourceLoader（路径在磁盘上不存在，全靠自定义加载器）。
        // 失败就整条策略放弃 —— 否则 PackedIconPath 会指向一条加载不出来的路径，遗物图标直接**消失**。
        // 用 Ignore 而不是 Reuse：别让这次探针把一张「以后可能被游戏 Dispose」的实例塞进引擎缓存。
        Texture2D? probe = ResourceLoader.Load<Texture2D>(probePath, null, ResourceLoader.CacheMode.Ignore);
        if (probe == null || !GodotObject.IsInstanceValid(probe))
        {
            Log.Warn($"{LogPrefix} 虚拟资源加载器自检失败（{probePath} 加载不回来）→ 放弃 PackedIconPath 路径替换，"
                + "遗物图标回退 getter / NRelic 补丁");
            _virtualImages.Clear();
            _relicVirtualPaths.Clear();
            _relicVirtualOutlinePaths.Clear();
            return;
        }

        _relicVirtualPathsEnabled = true;
        Log.Info($"{LogPrefix} 遗物虚拟资源路径已就绪（{registered} 组，自检 {probe.GetWidth()}×{probe.GetHeight()}），"
            + $"PackedIconPath 走 {VirtualPathPrefix}relic/*.{VirtualExtension}");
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
        int expectedHeight,
        bool optional = false)
    {
        if (string.IsNullOrWhiteSpace(relativeFile))
        {
            // 空字段是正常配置（可选槽位），不刷 WARN
            return null;
        }

        Image? image = LoadImage(assembly, resources, relativeFile, label, expectedWidth, expectedHeight, optional);
        if (image == null)
        {
            return null;
        }

        Texture2D? texture = CreateTexture(image);
        image.Dispose();
        if (texture == null)
        {
            Log.Warn($"{LogPrefix} {relativeFile} 创建 ImageTexture 失败（{label}）→ 回退原版贴图");
            return null;
        }

        return texture;
    }

    /// <summary>
    /// 把清单里的相对路径解码成**像素母版**（调用方负责 Dispose，或长期持有但**绝不交给引擎**）。
    /// 文件缺失 / 解码失败 / 尺寸不符都只打日志并返回 null。
    /// </summary>
    private static Image? LoadImage(
        Assembly assembly,
        Dictionary<string, string> resources,
        string? relativeFile,
        string label,
        int expectedWidth,
        int expectedHeight,
        bool optional = false)
    {
        if (string.IsNullOrWhiteSpace(relativeFile))
        {
            // 空字段是正常配置（可选槽位），不刷 WARN
            return null;
        }

        string key = NormalizeResourceName(AssetResourcePrefix + relativeFile);
        if (!resources.TryGetValue(key, out string? actualName))
        {
            if (optional)
            {
                Log.Info($"{LogPrefix} 可选素材尚未提供，跳过该槽位: {relativeFile}（{label}）");
            }
            else
            {
                Log.Warn($"{LogPrefix} 缺少素材文件 {relativeFile}（{label}）→ 该槽位回退原版贴图");
            }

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

        LoadedTextureCount++;
        return image;
    }

    // ────────────────────────────────────────────────────────────── 资源索引

    /// <summary>取一张嵌入 png 的原始字节；缺文件 / 空文件返回 false。</summary>
    private static bool TryReadAssetBytes(
        Assembly assembly,
        Dictionary<string, string> resources,
        string? relativeFile,
        out byte[] bytes)
    {
        bytes = Array.Empty<byte>();
        if (string.IsNullOrWhiteSpace(relativeFile))
        {
            return false;
        }

        string key = NormalizeResourceName(AssetResourcePrefix + relativeFile);
        if (!resources.TryGetValue(key, out string? actualName))
        {
            return false;
        }

        bytes = ReadBytes(assembly, actualName);
        return bytes.Length > 0;
    }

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
