using DualRoleArtPack.Scripts.Runtime;
using Godot;
using MegaCrit.Sts2.Core.Models;

namespace DualRoleArtPack.Scripts.Patch;

/// <summary>
/// 能力（Power / buff）图标补丁 —— 主 mod 的自定义状态原本因缺图标故意不可见，这里按素材登记做三件事：
/// <list type="number">
/// <item><b>放行可见性</b>：只在某条能力登记了素材时，把该模型类 <c>IsVisibleInternal</c> 的后缀改成 true；
///   没配素材就保持 false（不建节点、不读图标，绝不制造缺失资源的引擎 ERROR）。</item>
/// <item><b>接住图标加载</b>：<c>PowerModel.PackedIconPath</c> 固定拼
///   <c>res://images/atlases/power_atlas.sprites/&lt;entry&gt;.tres</c>（非 virtual、会被 JIT 内联），
///   原版走 <c>AtlasResourceLoader</c> 按图集取；我们在 <c>AtlasResourceLoader._Load/_Exists</c> 上按路径短路，
///   命中登记就返回内存里的 <see cref="ImageTexture"/> —— 这样 <c>NPower.Reload</c> / hover 提示等所有调用点
///   都自动拿到自备图，且不动原版任何能力。</item>
/// <item><b>不影响原版</b>：路径只认我们登记过的能力 entry，原版能力的 <c>*.tres</c> 照旧走原实现。</item>
/// </list>
/// </summary>
internal static class PowerArtPatch
{
    /// <summary><c>AtlasResourceLoader._Load</c> 前缀：命中已登记能力的 sprite 路径就短路返回我们的贴图。</summary>
    internal static bool PrefixAtlasLoaderLoad(string path, ref Variant __result)
    {
        if (!ArtPackRegistry.TryCreatePowerSpriteTexture(path, out Texture2D? texture) || texture == null)
        {
            return true;
        }

        __result = Variant.From(texture);
        return false;
    }

    /// <summary><c>AtlasResourceLoader._Exists</c> 前缀：同上，让 <c>ResourceLoader.Exists</c> 认这些虚拟能力图标。</summary>
    internal static bool PrefixAtlasLoaderExists(string path, ref bool __result)
    {
        if (!ArtPackRegistry.HasPowerSpritePath(path))
        {
            return true;
        }

        __result = true;
        return false;
    }

    /// <summary>
    /// 主 mod 能力类的 <c>IsVisibleInternal</c> 后缀：原实现返回 false（主 mod 故意不可见），
    /// 有自备图时才放行成 true。按模型 id 查登记表 ⇒ 没配素材的能力继续保持不可见。
    /// </summary>
    internal static void PostfixIsVisibleInternal(PowerModel __instance, ref bool __result)
    {
        if (__instance == null)
        {
            return;
        }

        if (ArtPackRegistry.HasPowerIcon(__instance.Id.Entry))
        {
            __result = true;
        }
    }
}
