using System;
using System.Collections.Generic;
using DualRoleArtPack.Scripts.Runtime;
using Godot;
using MegaCrit.Sts2.Core.Assets;
using MegaCrit.Sts2.Core.Logging;

namespace DualRoleArtPack.Scripts.Patch;

/// <summary>
/// 休息处选项图标 —— 打主 mod <c>LocalRestSiteOptionIcon.EnsureRegistered</c> 的**后缀**。
///
/// 为什么还要这一手（<see cref="AssetCacheTexturePatch"/> 之外）：主 mod 会把「借来的原版图标」
/// 用 <c>PreloadManager.Cache.SetAsset(我们的路径, 副本)</c> 挂进缓存，之后
/// <c>RestSiteOption.Icon</c>（单行 getter，会被内联）读缓存拿到的是那张借来的图。
/// 我们在这里**紧接着**把缓存里的值换成自备素材 —— 只改数据、不改调用点，所以不受 JIT 内联影响。
/// 火堆按钮、思考气泡、确认弹窗三处都走缓存，因此一处替换全生效。
///
/// ⚠ 每次都要 <c>CreateFreshPathTexture</c> 现造一份：<c>AssetCache</c> 换房间时会 Dispose 它持有的实例，
/// 不能把登记表里的共享原件交出去（会被一起 Dispose，之后卡面 / 遗物图全变悬空引用）。
///
/// 目标类型在主 mod 程序集里，用反射按类型名找；找不到（主 mod 没装 / 改了内部实现）就只 WARN 并跳过，
/// 此时仍由 <see cref="AssetCacheTexturePatch"/> 兜底。
/// </summary>
internal static class RestSiteIconPatch
{
    /// <summary>已打过日志的选项 id（避免每次进火堆都刷一行）。</summary>
    private static readonly HashSet<string> _logged = new(StringComparer.Ordinal);

    /// <summary>
    /// <c>EnsureRegistered(string optionId, IReadOnlyList&lt;string&gt; borrowedInnerPaths)</c> 后缀。
    /// 参数用位置名 <c>__0</c> 绑定，主 mod 改参数名也不影响。
    /// </summary>
    internal static void PostfixEnsureRegistered(string __0)
    {
        if (string.IsNullOrEmpty(__0))
        {
            return;
        }

        // 与主 mod 的 RestSiteOption.IconPath 同一条硬拼规则
        string path = "res://images/ui/rest_site/option_" + __0.ToLowerInvariant() + ".png";
        Texture2D? fresh = ArtPackRegistry.CreateFreshPathTexture(path);
        if (fresh == null)
        {
            // 没给这个选项准备素材：保持主 mod 借来的原版图标
            return;
        }

        try
        {
            PreloadManager.Cache.SetAsset(path, fresh);
            if (_logged.Add(__0))
            {
                Log.Info($"{ArtPackRegistry.LogPrefix} 休息处选项图标已换成自备素材: {__0} -> {path}");
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"{ArtPackRegistry.LogPrefix} 替换休息处选项图标失败: {__0}: {ex.Message}");
        }
    }
}
