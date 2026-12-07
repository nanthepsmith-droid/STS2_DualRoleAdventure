using System;
using Godot;
using MegaCrit.Sts2.Core.Logging;

namespace DualRoleArtPack.Scripts.Runtime;

/// <summary>
/// 虚拟资源加载器 —— 把 <c>res://dualrole_artpack/**.lmcart</c> 这种**磁盘上不存在**的路径
/// 解析成登记表里已经解码好的 <see cref="Texture2D"/>。
///
/// 为什么需要它（2026-12-07 实机踩到）：<c>RelicModel.Icon</c> 是
/// <c>ResourceLoader.Load&lt;Texture2D&gt;(PackedIconPath, …)</c> 的单行 getter，会被 JIT 内联，
/// Harmony 打不进去；唯一稳的接缝是把 <c>PackedIconPath</c>（<c>virtual</c>）改成一条
/// <c>ResourceLoader</c> 能解析的路径。先试过把 png 导出到 <c>user://</c>，但**导出模板没带图片格式加载器**
/// （实机日志 <c>No loader found for resource: user://…png</c>），所以改成自己接管加载：
/// 路径是假的，内容来自 dll 里嵌的 png。
///
/// 安全性：
/// <list type="bullet">
/// <item>只认 <see cref="ArtPackRegistry.VirtualPathPrefix"/> 开头的路径 + <c>.lmcart</c> 扩展名，
///   原版资源（<c>res://images/…</c>、<c>res://atlases/…</c>）一律不碰。</item>
/// <item>查不到就返回 nil（调用方拿到 null，等同原版「资源不存在」），绝不返回假贴图。</item>
/// <item>注册失败只 WARN，不影响主 mod 与游戏启动。</item>
/// </list>
/// </summary>
internal sealed partial class ArtPackResourceFormatLoader : ResourceFormatLoader
{
    /// <summary>已注册的实例（Godot 侧也持有引用，这里只是防止托管侧被回收 + 幂等判据）。</summary>
    private static ArtPackResourceFormatLoader? _registered;

    /// <summary>注册到 <see cref="ResourceLoader"/>；重复调用幂等。</summary>
    internal static bool TryRegister()
    {
        if (_registered != null)
        {
            return true;
        }

        try
        {
            ArtPackResourceFormatLoader loader = new();
            ResourceLoader.AddResourceFormatLoader(loader);
            _registered = loader;
            Log.Info($"{ArtPackRegistry.LogPrefix} 已注册虚拟资源加载器: {ArtPackRegistry.VirtualPathPrefix}*.{ArtPackRegistry.VirtualExtension}");
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn($"{ArtPackRegistry.LogPrefix} 注册虚拟资源加载器失败: {ex.Message}");
            return false;
        }
    }

    /// <summary>只有 <c>.lmcart</c> 会被引擎交给我们。</summary>
    public override string[] _GetRecognizedExtensions()
    {
        return new[] { ArtPackRegistry.VirtualExtension };
    }

    /// <summary>
    /// 引擎按类型筛加载器。空串 = 调用方没给 type hint（<c>ResourceLoader.Load&lt;Texture2D&gt;(path, null, …)</c>
    /// 走的就是这条），必须认，否则会被判「No loader found」。
    /// </summary>
    public override bool _HandlesType(StringName type)
    {
        string name = type.ToString();
        return string.IsNullOrEmpty(name)
            || name == "Resource"
            || name == "Texture"
            || name == "Texture2D"
            || name == "ImageTexture";
    }

    /// <summary>路径是否归我们管（比扩展名匹配更严：必须落在我们自己的前缀下）。</summary>
    public override bool _RecognizePath(string path, StringName type)
    {
        return IsOurPath(path);
    }

    /// <summary>
    /// <c>ResourceLoader.Exists</c> 会问这里。虚拟路径在磁盘上不存在，必须靠它回答「有」，
    /// 否则某些预加载 / 依赖扫描会提前判缺失。
    /// </summary>
    public override bool _Exists(string path)
    {
        return ArtPackRegistry.VirtualTexture(path) != null;
    }

    /// <summary>资源类型（引擎在缓存 / 类型校验时会问）。</summary>
    public override string _GetResourceType(string path)
    {
        return IsOurPath(path) ? "ImageTexture" : string.Empty;
    }

    /// <summary>依赖列表：内存贴图没有外部依赖。</summary>
    public override string[] _GetDependencies(string path, bool addTypes)
    {
        return Array.Empty<string>();
    }

    /// <summary>真正取资源：命中登记表就返回贴图，否则 nil（不抛，避免把调用方带崩）。</summary>
    public override Variant _Load(string path, string originalPath, bool useSubThreads, int cacheMode)
    {
        Texture2D? texture = ArtPackRegistry.VirtualTexture(path);
        if (texture == null || !GodotObject.IsInstanceValid(texture))
        {
            Log.Warn($"{ArtPackRegistry.LogPrefix} 虚拟路径没有登记贴图: {path}");
            return default;
        }

        return Variant.From(texture);
    }

    private static bool IsOurPath(string? path)
    {
        return !string.IsNullOrEmpty(path)
            && path.StartsWith(ArtPackRegistry.VirtualPathPrefix, StringComparison.Ordinal);
    }
}
