using DualRoleArtPack.Scripts.Runtime;
using Godot;
using MegaCrit.Sts2.Core.Models;

namespace DualRoleArtPack.Scripts.Patch;

/// <summary>
/// 模型贴图补丁 —— 只把「模型 id → 素材」这一层翻译成贴图返回值，判定全在 <see cref="ArtPackRegistry"/>。
///
/// 为什么打在**属性 getter** 上而不是原版资源路径上：
/// 主 mod 的自定义卡 / 遗物都是**借**原版贴图（<c>PortraitPath</c> 指到 <c>defend_ironclad.tres</c>、
/// <c>IconBaseName</c> 指到 <c>whispering_earring</c>），改原版资源会把原版同名卡 / 遗物一起改掉。
/// 打在这几个 getter 上，只按 <c>ModelId.Entry</c> 命中我们自己的模型，原版模型拿到的还是原版贴图。
///
/// 覆盖的五个出口（游戏里 UI 全部经由它们取图）：
/// <list type="bullet">
/// <item><see cref="CardModel.Portrait"/> —— 卡面（手牌 / 牌堆 / 奖励 / 卡组一览）</item>
/// <item><see cref="CardModel.BigPortrait"/> —— 检视大图（没配大图时退回卡面）</item>
/// <item><see cref="RelicModel.Icon"/> —— 遗物小图标（顶栏 / 掉落 / 商店 / 图鉴）</item>
/// <item><see cref="RelicModel.IconOutline"/> —— 遗物图标后的黑色投影</item>
/// <item><see cref="RelicModel.BigIcon"/> —— 遗物大图标（详情弹窗 / 检视）</item>
/// </list>
///
/// 未登记 = 返回 null 时不改 <c>__result</c>，让原版分支照常跑（缺素材即回退原版，不会白图）。
/// </summary>
internal static class ModelArtPatch
{
    /// <summary><c>CardModel.Portrait</c> 后缀：命中登记的卡面就替换。</summary>
    internal static void PostfixCardPortrait(CardModel __instance, ref Texture2D __result)
    {
        if (__instance == null)
        {
            return;
        }

        Texture2D? texture = ArtPackRegistry.CardPortrait(__instance.Id.Entry);
        if (texture != null)
        {
            __result = texture;
        }
    }

    /// <summary><c>CardModel.BigPortrait</c> 后缀：命中登记的检视大图就替换。</summary>
    internal static void PostfixCardBigPortrait(CardModel __instance, ref Texture2D __result)
    {
        if (__instance == null)
        {
            return;
        }

        Texture2D? texture = ArtPackRegistry.CardBigPortrait(__instance.Id.Entry);
        if (texture != null)
        {
            __result = texture;
        }
    }

    /// <summary><c>RelicModel.Icon</c> 后缀：遗物小图标。</summary>
    internal static void PostfixRelicIcon(RelicModel __instance, ref Texture2D __result)
    {
        if (__instance == null)
        {
            return;
        }

        Texture2D? texture = ArtPackRegistry.RelicIcon(__instance.Id.Entry);
        if (texture != null)
        {
            __result = texture;
        }
    }

    /// <summary><c>RelicModel.IconOutline</c> 后缀：遗物图标后的投影（缺轮廓素材时是图标本身）。</summary>
    internal static void PostfixRelicOutline(RelicModel __instance, ref Texture2D __result)
    {
        if (__instance == null)
        {
            return;
        }

        Texture2D? texture = ArtPackRegistry.RelicOutline(__instance.Id.Entry);
        if (texture != null)
        {
            __result = texture;
        }
    }

    /// <summary><c>RelicModel.BigIcon</c> 后缀：遗物大图标（与 <see cref="RelicModel.Icon"/> 共用一张图）。</summary>
    internal static void PostfixRelicBigIcon(RelicModel __instance, ref Texture2D __result)
    {
        if (__instance == null)
        {
            return;
        }

        Texture2D? texture = ArtPackRegistry.RelicIcon(__instance.Id.Entry);
        if (texture != null)
        {
            __result = texture;
        }
    }
}
