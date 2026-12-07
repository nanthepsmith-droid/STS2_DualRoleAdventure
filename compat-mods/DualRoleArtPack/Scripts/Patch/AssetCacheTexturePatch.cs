using DualRoleArtPack.Scripts.Runtime;
using Godot;

namespace DualRoleArtPack.Scripts.Patch;

/// <summary>
/// 按路径替换贴图 —— 打 <c>AssetCache.GetTexture2D</c> 前缀。
///
/// 只对主 mod **自己硬拼的路径**有用（休息处选项 <c>res://images/ui/rest_site/option_lmc_*.png</c>：
/// 原版 pck 里没有这些文件，主 mod 靠 <c>SetAsset</c> 把借来的原版图标挂在这些路径上）。
/// 命中就返回我们的贴图并跳过原实现，**不经过 <c>AssetCache</c> 的缓存与 <c>_failedAssets</c> 判定** ——
/// 这样既不会被预加载链路把缺文件的路径标成失败，也不会被 <c>UnloadMissedCacheAssets</c> 在回主菜单时 Dispose。
///
/// 刻意**不**打 <c>GetCompressedTexture2D</c>：我们的贴图是 <see cref="ImageTexture"/>，
/// 强转 <c>CompressedTexture2D</c> 会抛 <c>InvalidCastException</c>。
/// </summary>
internal static class AssetCacheTexturePatch
{
    /// <summary>
    /// <c>AssetCache.GetTexture2D(string path)</c> 前缀：登记过该路径就短路返回。
    /// 返回 true = 交回原实现（没登记，完全不影响原版行为）。
    /// </summary>
    internal static bool PrefixGetTexture2D(string path, ref Texture2D __result)
    {
        Texture2D? texture = ArtPackRegistry.PathTexture(path);
        if (texture == null)
        {
            return true;
        }

        __result = texture;
        return false;
    }
}
