using DualRoleArtPack.Scripts.Runtime;
using Godot;

namespace DualRoleArtPack.Scripts.Patch;

/// <summary>
/// 按路径替换贴图 —— 打 <c>AssetCache.GetAsset(string)</c> 前缀。
///
/// ⚠ **为什么不是 <c>GetTexture2D</c>**（2026-12-07 实机踩到）：它是
/// <c>public Texture2D GetTexture2D(string path) =&gt; (Texture2D)GetAsset(path);</c> 这种单行方法，
/// 会被 RyuJIT 内联进调用方（<c>RestSiteOption.Icon</c> → <c>NRestSiteButton.Reload</c>），
/// 内联后的调用点没有方法入口，Harmony 补丁体永远不执行 —— 实机症状就是「火堆选项还是原版图标」。
/// <c>GetAsset</c> 有缓存查表 + 失效重载 + 分支（IL 远超内联预算），补丁能稳定生效。
///
/// 只对主 mod **自己硬拼的路径**有用（休息处选项 <c>res://images/ui/rest_site/option_lmc_*.png</c>：
/// 原版 pck 里没有这些文件，主 mod 靠 <c>SetAsset</c> 把借来的原版图标挂在这些路径上）。
/// 命中就返回我们的贴图并跳过原实现 —— 不经过缓存与 <c>_failedAssets</c> 判定，
/// 这样既不会被预加载链路把缺文件的路径标成失败，也不会被 <c>UnloadMissedCacheAssets</c> Dispose。
///
/// 刻意**不**碰 <c>GetCompressedTexture2D</c>：我们的贴图是 <see cref="ImageTexture"/>，
/// 强转 <c>CompressedTexture2D</c> 会抛 <c>InvalidCastException</c>。
/// </summary>
internal static class AssetCacheTexturePatch
{
    /// <summary>
    /// <c>AssetCache.GetAsset(string)</c> 前缀：登记过该路径就短路返回。
    /// 返回 true = 交回原实现（没登记，完全不影响原版行为）。
    /// </summary>
    internal static bool PrefixGetAsset(string path, ref Resource __result)
    {
        if (!ArtPackRegistry.HasPathTexture(path))
        {
            return true;
        }

        // ⚠ 必须现造：这个返回值会进 AssetCache，换房间时会被 Dispose；
        // 把登记表里的共享实例交出去会被一起回收（2026-12-07 实机 ObjectDisposedException 的来源之一）。
        Texture2D? texture = ArtPackRegistry.CreateFreshPathTexture(path);
        if (texture == null)
        {
            return true;
        }

        __result = texture;
        return false;
    }
}
