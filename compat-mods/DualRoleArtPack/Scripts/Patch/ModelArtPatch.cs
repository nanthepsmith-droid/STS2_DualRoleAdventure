using System;
using DualRoleArtPack.Scripts.Runtime;
using Godot;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Relics;

namespace DualRoleArtPack.Scripts.Patch;

/// <summary>
/// 模型贴图补丁 —— 只把「模型 id → 素材」这一层翻译成贴图返回值，判定全在 <see cref="ArtPackRegistry"/>。
///
/// 为什么打在**属性 getter** 上而不是原版资源路径上：
/// 主 mod 的自定义卡 / 遗物都是**借**原版贴图（<c>PortraitPath</c> 指到 <c>defend_ironclad.tres</c>、
/// <c>IconBaseName</c> 指到 <c>whispering_earring</c>），改原版资源会把原版同名卡 / 遗物一起改掉。
/// 打在这几个 getter 上，只按 <c>ModelId.Entry</c> 命中我们自己的模型，原版模型拿到的还是原版贴图。
///
/// ⚠ **JIT 内联**（2026-12-07 实机踩到）：Harmony 只能拦「方法入口」，拦不住被调用方**内联**掉的单行 getter。
/// <list type="bullet">
/// <item><c>CardModel.Portrait</c> / <c>CardModel.BigPortrait</c> / <c>RelicModel.BigIcon</c> —— 有分支逻辑，
///   没被内联 ⇒ 补丁生效。</item>
/// <item><c>RelicModel.Icon</c> / <c>IconOutline</c> —— 单行 <c>ResourceLoader.Load(...)</c>，被内联进
///   <c>NRelic.Reload</c> ⇒ 补丁**不执行**（实机：顶栏遗物仍是原版，检视大图已是我们的）。
///   治本走 <see cref="PostfixRelicPackedIconPath"/>：<c>PackedIconPath</c> 是 <c>virtual</c>（callvirt 不会内联），
///   把它改指 <c>res://dualrole_artpack/relic/&lt;id&gt;.lmcart</c> 这条**虚拟路径**
///   （磁盘上不存在，由 <see cref="ArtPackResourceFormatLoader"/> 返回内存贴图），内联后的代码照样会调它。</item>
/// </list>
/// 这里保留 <c>Icon</c>/<c>IconOutline</c> 后缀作为「没被内联的调用点」的兜底，
/// 再用 <see cref="PostfixNRelicReload"/> 兜住顶栏 / 图鉴 / 收藏这类 <c>NRelic</c> 显示。
///
/// 未登记 = 返回 null 时不改 <c>__result</c>，让原版分支照常跑（缺素材即回退原版，不会白图）。
/// </summary>
internal static class ModelArtPatch
{
    /// <summary>「贴图已失效」一次性 WARN 的标记（防止每帧刷屏）。</summary>
    private static bool _invalidTextureWarned;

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

    /// <summary>
    /// <c>RelicModel.PackedIconPath</c> 后缀：把图标路径改指到虚拟资源路径
    /// （<c>res://dualrole_artpack/relic/&lt;id&gt;.lmcart</c>，由 <see cref="ArtPackResourceFormatLoader"/> 接管加载）。
    /// 这条 getter 是 <c>virtual</c>（callvirt 内联不了），所以即使 <c>Icon</c> 被内联也照样生效。
    /// </summary>
    internal static void PostfixRelicPackedIconPath(RelicModel __instance, ref string __result)
    {
        if (__instance == null)
        {
            return;
        }

        string? path = ArtPackRegistry.RelicVirtualIconPath(__instance.Id.Entry);
        if (path != null)
        {
            __result = path;
        }
    }

    /// <summary><c>RelicModel.PackedIconOutlinePath</c> 后缀：同上，改指虚拟轮廓路径。</summary>
    internal static void PostfixRelicPackedOutlinePath(RelicModel __instance, ref string __result)
    {
        if (__instance == null)
        {
            return;
        }

        string? path = ArtPackRegistry.RelicVirtualOutlinePath(__instance.Id.Entry);
        if (path != null)
        {
            __result = path;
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

    /// <summary>
    /// <c>NRelic.Reload</c> 后缀：兜底把 <c>%Icon</c> / <c>%Outline</c> 换成我们的贴图。
    ///
    /// 顶栏遗物栏、图鉴、收藏、Run 历史、多人展开态都走这个节点；<c>Reload</c> 有 switch + 判空，不会被内联，
    /// 所以哪怕 <c>RelicModel.Icon</c> 那条路被 JIT 内联掉、或虚拟资源加载器自检失败，这里也能救回来。
    ///
    /// ⚠ 失效守卫（2026-12-07 实机）：共享 <c>ImageTexture</c> 被游戏回收后，这里 <c>SetTexture</c> 会抛
    /// <c>ObjectDisposedException</c>（一局 30 次刷屏）。现在登记表只留像素母版、每次取用现造实例，
    /// 这里再补两道闸：① 交付前 <c>IsInstanceValid</c>；② 整段包 <c>catch</c> 且只 WARN 一次，
    /// 绝不把异常抛给 <c>NRelic</c> 的调用方。
    /// </summary>
    internal static void PostfixNRelicReload(NRelic __instance)
    {
        if (__instance == null || !GodotObject.IsInstanceValid(__instance))
        {
            return;
        }

        try
        {
            TextureRect? iconRect = __instance.Icon;
            TextureRect? outlineRect = __instance.Outline;
            if (iconRect == null || outlineRect == null
                || !GodotObject.IsInstanceValid(iconRect) || !GodotObject.IsInstanceValid(outlineRect))
            {
                // _Ready 还没跑（Reload 可能在 Model 设值前被调用）
                return;
            }

            RelicModel model;
            try
            {
                model = __instance.Model;
            }
            catch (InvalidOperationException)
            {
                // Reload 在 _model 未设时会早退，这里同样跳过
                return;
            }

            Texture2D? icon = ArtPackRegistry.RelicIcon(model.Id.Entry);
            if (icon == null)
            {
                return;
            }

            if (!GodotObject.IsInstanceValid(icon))
            {
                WarnInvalidTextureOnce("图标");
                return;
            }

            iconRect.Texture = icon;

            Texture2D? outline = ArtPackRegistry.RelicOutline(model.Id.Entry);
            if (outline != null && GodotObject.IsInstanceValid(outline))
            {
                outlineRect.Texture = outline;
            }
        }
        catch (ObjectDisposedException)
        {
            // 老实例已被游戏回收：新实例每次现造，下一轮 Reload 会自愈 —— 只记一次，不刷屏。
            WarnInvalidTextureOnce("节点/贴图");
        }
        catch (Exception ex)
        {
            // 纯装饰补丁：任何异常都不能冒给原版 UI
            WarnInvalidTextureOnce($"{ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>「贴图已失效」只报一次，避免像 2026-12-07 那样一局刷 30 条。</summary>
    private static void WarnInvalidTextureOnce(string detail)
    {
        if (_invalidTextureWarned)
        {
            return;
        }

        _invalidTextureWarned = true;
        Log.Warn($"{ArtPackRegistry.LogPrefix} 遗物贴图已失效，已跳过本次替换（{detail}）；"
            + "后续取用会自动重建，不再重复记录");
    }
}
