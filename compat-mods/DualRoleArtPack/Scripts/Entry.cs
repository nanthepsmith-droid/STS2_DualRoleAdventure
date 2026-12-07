using System;
using System.Reflection;
using DualRoleArtPack.Scripts.Patch;
using DualRoleArtPack.Scripts.Runtime;
using HarmonyLib;
using MegaCrit.Sts2.Core.Assets;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Modding;

namespace DualRoleArtPack.Scripts;

/// <summary>
/// DualRoleArtPack —— 主 mod <c>DualRoleAdventure</c> 的**素材补丁 mod**（独立 dll，需与主 mod 同时启用）。
///
/// 主 mod 是 dll-only、没有 pck，自定义卡 / 遗物 / 休息处选项的图只能借原版贴图。
/// 本 mod 把作者准备的 png **嵌进 dll**（csproj 的 <c>EmbeddedResource</c>），运行期解成
/// <see cref="Godot.ImageTexture"/>，再按 <c>manifest.json</c> 的登记把对应模型的贴图换掉：
/// <list type="bullet">
/// <item><see cref="ModelArtPatch"/> —— 按模型 id 覆写 <c>CardModel.Portrait/BigPortrait</c>、
///   <c>RelicModel.Icon/IconOutline/BigIcon</c> 的返回值（不影响原版同名素材）。</item>
/// <item><see cref="AssetCacheTexturePatch"/> —— 按完整 <c>res://</c> 路径短路
///   <c>AssetCache.GetTexture2D</c>（只用于主 mod 自己硬拼的休息处选项图标路径）。</item>
/// </list>
///
/// 生命周期与不变量：
/// <list type="bullet">
/// <item>素材在 <see cref="Init"/> 里（主线程）一次性解码 —— Godot 纹理创建不能上后台线程。</item>
/// <item>顺序固定：先 <see cref="ArtPackRegistry.Load"/>，再挂补丁；补丁生效后登记表不再变更。</item>
/// <item>整段 try/catch：这是纯装饰 mod，任何失败都只打日志**不抛**（抛了会在主菜单把 mod 标红）。</item>
/// <item>补丁逐个挂、失败只 WARN：游戏更新改名不能把整包素材一起拖死。</item>
/// </list>
/// </summary>
[ModInitializer(nameof(Init))]
public static class Entry
{
    private static Harmony? _harmony;
    private static int _patched;
    private static int _failed;

    public static void Init()
    {
        try
        {
            ArtPackRegistry.Load();

            _harmony = new Harmony("sts2.dualroleartpack");

            // ── 卡：卡面 + 检视大图 ──
            PatchOne(
                AccessTools.PropertyGetter(typeof(CardModel), nameof(CardModel.Portrait)),
                "CardModel.Portrait",
                postfix: AccessTools.Method(typeof(ModelArtPatch), nameof(ModelArtPatch.PostfixCardPortrait)));

            PatchOne(
                AccessTools.PropertyGetter(typeof(CardModel), nameof(CardModel.BigPortrait)),
                "CardModel.BigPortrait",
                postfix: AccessTools.Method(typeof(ModelArtPatch), nameof(ModelArtPatch.PostfixCardBigPortrait)));

            // ── 遗物：小图标 / 投影 / 大图标 ──
            PatchOne(
                AccessTools.PropertyGetter(typeof(RelicModel), nameof(RelicModel.Icon)),
                "RelicModel.Icon",
                postfix: AccessTools.Method(typeof(ModelArtPatch), nameof(ModelArtPatch.PostfixRelicIcon)));

            PatchOne(
                AccessTools.PropertyGetter(typeof(RelicModel), nameof(RelicModel.IconOutline)),
                "RelicModel.IconOutline",
                postfix: AccessTools.Method(typeof(ModelArtPatch), nameof(ModelArtPatch.PostfixRelicOutline)));

            PatchOne(
                AccessTools.PropertyGetter(typeof(RelicModel), nameof(RelicModel.BigIcon)),
                "RelicModel.BigIcon",
                postfix: AccessTools.Method(typeof(ModelArtPatch), nameof(ModelArtPatch.PostfixRelicBigIcon)));

            // ── 按路径（休息处选项图标等主 mod 自造路径） ──
            PatchOne(
                AccessTools.Method(typeof(AssetCache), nameof(AssetCache.GetTexture2D)),
                "AssetCache.GetTexture2D",
                prefix: AccessTools.Method(typeof(AssetCacheTexturePatch), nameof(AssetCacheTexturePatch.PrefixGetTexture2D)));

            if (!ArtPackRegistry.HasAnyArt)
            {
                Log.Warn($"{ArtPackRegistry.LogPrefix} 素材为空：本 mod 已挂补丁但不会替换任何贴图"
                    + "（把 png 放到 compat-mods/DualRoleArtPack/assets/ 并重新 build 后生效）");
            }

            Log.Info($"{ArtPackRegistry.LogPrefix} INIT_OK: patched={_patched}, failed={_failed}, "
                + $"textures={ArtPackRegistry.LoadedTextureCount}, cards={ArtPackRegistry.CardCount}, "
                + $"relics={ArtPackRegistry.RelicCount}, paths={ArtPackRegistry.PathCount}, "
                + $"mode={(ArtPackRegistry.HasAnyArt ? "replace" : "vanilla-fallback")}");
        }
        catch (Exception ex)
        {
            // 纯装饰 mod：失败绝不能连累游戏启动 / 主 mod 加载。
            Log.Error($"{ArtPackRegistry.LogPrefix} INIT_ERROR: {ex}");
        }
    }

    private static void PatchOne(MethodInfo? target, string label, MethodInfo? prefix = null, MethodInfo? postfix = null)
    {
        if (_harmony == null || target == null || (prefix == null && postfix == null))
        {
            _failed++;
            Log.Warn($"{ArtPackRegistry.LogPrefix} 目标或补丁方法缺失，跳过: {label}");
            return;
        }

        try
        {
            _harmony.Patch(
                target,
                prefix: prefix != null ? new HarmonyMethod(prefix) : null,
                postfix: postfix != null ? new HarmonyMethod(postfix) : null);
            _patched++;
        }
        catch (Exception ex)
        {
            _failed++;
            Log.Warn($"{ArtPackRegistry.LogPrefix} 挂补丁失败: {label}: {ex.Message}");
        }
    }
}
