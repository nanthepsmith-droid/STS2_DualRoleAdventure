using System;
using System.Reflection;
using DualRoleArtPack.Scripts.Patch;
using DualRoleArtPack.Scripts.Runtime;
using HarmonyLib;
using MegaCrit.Sts2.Core.Assets;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Nodes.Relics;

namespace DualRoleArtPack.Scripts;

/// <summary>
/// DualRoleArtPack —— 主 mod <c>DualRoleAdventure</c> 的**素材补丁 mod**（独立 dll，需与主 mod 同时启用）。
///
/// 主 mod 是 dll-only、没有 pck，自定义卡 / 遗物 / 休息处选项的图只能借原版贴图。
/// 本 mod 把作者准备的 png **嵌进 dll**（csproj 的 <c>EmbeddedResource</c>），运行期解成
/// <see cref="Godot.ImageTexture"/>，再按 <c>manifest.json</c> 的登记把对应模型的贴图换掉：
/// <list type="bullet">
/// <item><see cref="ModelArtPatch"/> —— 卡面 / 检视大图按模型 id 覆写 getter；遗物走
///   <c>PackedIconPath</c>（virtual，不会被 JIT 内联）指到虚拟资源路径
///   <c>res://dualrole_artpack/relic/&lt;id&gt;.lmcart</c>（由 <see cref="ArtPackResourceFormatLoader"/> 返回内存贴图），
///   再用 <c>NRelic.Reload</c> 兜住顶栏 / 图鉴这类显示节点。</item>
/// <item><see cref="AssetCacheTexturePatch"/> —— 按完整 <c>res://</c> 路径短路
///   <c>AssetCache.GetAsset</c>（只用于主 mod 自己硬拼的休息处选项图标路径）。</item>
/// <item><see cref="RestSiteIconPatch"/> —— 主 mod 注册休息处图标之后，把缓存值换成自备素材。</item>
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

            // ── 遗物：路径（治本） / 小图标 / 投影 / 大图标 ──
            // PackedIconPath / PackedIconOutlinePath 是 virtual，callvirt 内联不了 ⇒ 改路径最稳；
            // Icon / IconOutline 是单行 getter，可能被内联掉，保留作「没被内联的调用点」兜底。
            PatchOne(
                AccessTools.PropertyGetter(typeof(RelicModel), nameof(RelicModel.PackedIconPath)),
                "RelicModel.PackedIconPath",
                postfix: AccessTools.Method(typeof(ModelArtPatch), nameof(ModelArtPatch.PostfixRelicPackedIconPath)));

            PatchOne(
                AccessTools.PropertyGetter(typeof(RelicModel), "PackedIconOutlinePath"),
                "RelicModel.PackedIconOutlinePath",
                postfix: AccessTools.Method(typeof(ModelArtPatch), nameof(ModelArtPatch.PostfixRelicPackedOutlinePath)));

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

            // ── 遗物显示节点（顶栏 / 图鉴 / 收藏）：兜底重设贴图 ──
            PatchOne(
                AccessTools.Method(typeof(NRelic), "Reload"),
                "NRelic.Reload",
                postfix: AccessTools.Method(typeof(ModelArtPatch), nameof(ModelArtPatch.PostfixNRelicReload)));

            // ── 按路径（休息处选项图标等主 mod 自造路径） ──
            // 打 GetAsset 而不是 GetTexture2D：后者是单行方法，会被 JIT 内联掉（见 AssetCacheTexturePatch 注释）。
            // ⚠ 不能用 AccessTools.Method(type, name, new[]{ typeof(string) })：AssetCache 同时有
            // `private Resource GetAsset(string)` 与 `public TS GetAsset<TS>(string)`，反射会判「重载歧义」
            // （2026-12-07 实机 AmbiguousMatchException，把后面所有补丁一起带走）。
            PatchOne(
                FindMethod(typeof(AssetCache), "GetAsset", typeof(string)),
                "AssetCache.GetAsset",
                prefix: AccessTools.Method(typeof(AssetCacheTexturePatch), nameof(AssetCacheTexturePatch.PrefixGetAsset)));

            // ── 休息处选项图标：在主 mod 注册点之后把缓存值换成自备素材（不受内联影响） ──
            PatchRestSiteIconRegistration();

            // ── 能力（buff / 状态）图标：接住 power_atlas.sprites/<entry>.tres 的加载 + 按素材放行可见性 ──
            PatchPowerArt();

            if (!ArtPackRegistry.HasAnyArt)
            {
                Log.Warn($"{ArtPackRegistry.LogPrefix} 素材为空：本 mod 已挂补丁但不会替换任何贴图"
                    + "（把 png 放到 compat-mods/DualRoleArtPack/assets/ 并重新 build 后生效）");
            }

            Log.Info($"{ArtPackRegistry.LogPrefix} INIT_OK: patched={_patched}, failed={_failed}, "
                + $"textures={ArtPackRegistry.LoadedTextureCount}, cards={ArtPackRegistry.CardCount}, "
                + $"relics={ArtPackRegistry.RelicCount}, powers={ArtPackRegistry.PowerCount}, "
                + $"paths={ArtPackRegistry.PathCount}, "
                + $"mode={(ArtPackRegistry.HasAnyArt ? "replace" : "vanilla-fallback")}");
        }
        catch (Exception ex)
        {
            // 纯装饰 mod：失败绝不能连累游戏启动 / 主 mod 加载。
            Log.Error($"{ArtPackRegistry.LogPrefix} INIT_ERROR: {ex}");
        }
    }

    /// <summary>
    /// 主 mod 的休息处图标注册点（<c>LocalRestSiteOptionIcon.EnsureRegistered</c>）后缀。
    /// 主 mod 是独立程序集、类型是 internal ⇒ 反射按类型名找；找不到只 WARN
    /// （此时仍由 <c>AssetCache.GetAsset</c> 前缀兜底）。
    /// </summary>
    private static void PatchRestSiteIconRegistration()
    {
        Type? restIconType = AccessTools.TypeByName("LocalMultiControl.Scripts.Runtime.LocalRestSiteOptionIcon");
        if (restIconType == null)
        {
            Log.Warn($"{ArtPackRegistry.LogPrefix} 没找到主 mod 的 LocalRestSiteOptionIcon（主 mod 未启用？）："
                + "休息处图标只靠 AssetCache.GetAsset 前缀替换");
            return;
        }

        PatchOne(
            AccessTools.Method(restIconType, "EnsureRegistered"),
            "LocalRestSiteOptionIcon.EnsureRegistered",
            postfix: AccessTools.Method(typeof(RestSiteIconPatch), nameof(RestSiteIconPatch.PostfixEnsureRegistered)));
    }

    /// <summary>主 mod 里所有自定义 Power 类型的全名（用于挂钩 <c>IsVisibleInternal</c>）。</summary>
    private static readonly string[] MainModPowerTypeNames =
    {
        "LocalMultiControl.Scripts.Models.Powers.FourElementsJoyPower",
        "LocalMultiControl.Scripts.Models.Powers.FourElementsWrathPower",
        "LocalMultiControl.Scripts.Models.Powers.FourElementsSorrowPower",
        "LocalMultiControl.Scripts.Models.Powers.FourElementsMusicPower",
        "LocalMultiControl.Scripts.Models.Powers.FourElementsBonusClonePower",
        "LocalMultiControl.Scripts.Models.Powers.FourElementsCloneGuardPower",
        "LocalMultiControl.Scripts.Models.Powers.LocalWakuuDaddyShieldPower",
        "LocalMultiControl.Scripts.Models.Powers.HellwarWarGodGuardPower",
    };

    /// <summary>
    /// 能力图标：① 在 <c>AtlasResourceLoader</c> 上按路径短路（替代不存在的 power_atlas sprite）；
    /// ② 给主 mod 每个自定义 Power 的 <c>IsVisibleInternal</c> 挂后缀（有素材才放行可见）。
    /// 主 mod 不在时只 WARN 一次，不影响其它素材。
    /// </summary>
    private static void PatchPowerArt()
    {
        // ① 图标加载：AtlasResourceLoader 是原版注册在 ResourceLoader 最前的加载器（0.115 实测可用）。
        //    _Load/_Exists 是引擎回调的托管 override，金丝雀就是补齐 power_atlas 里本就不存在的 sprite 路径。
        PatchOne(
            FindMethod(typeof(AtlasResourceLoader), "_Load", typeof(string), typeof(string), typeof(bool), typeof(int)),
            "AtlasResourceLoader._Load",
            prefix: AccessTools.Method(typeof(PowerArtPatch), nameof(PowerArtPatch.PrefixAtlasLoaderLoad)));

        PatchOne(
            FindMethod(typeof(AtlasResourceLoader), "_Exists", typeof(string)),
            "AtlasResourceLoader._Exists",
            prefix: AccessTools.Method(typeof(PowerArtPatch), nameof(PowerArtPatch.PrefixAtlasLoaderExists)));

        // ② 可见性：只在登记了素材时把原实现（false）改 true。
        MethodInfo? postfix = AccessTools.Method(
            typeof(PowerArtPatch), nameof(PowerArtPatch.PostfixIsVisibleInternal));
        int found = 0;
        foreach (string typeName in MainModPowerTypeNames)
        {
            Type? powerType = AccessTools.TypeByName(typeName);
            if (powerType == null)
            {
                continue;
            }

            found++;
            PropertyInfo? property = powerType.GetProperty(
                "IsVisibleInternal",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
            PatchOne(
                property?.GetGetMethod(nonPublic: true),
                powerType.Name + ".IsVisibleInternal",
                postfix: postfix);
        }

        if (found == 0)
        {
            Log.Warn($"{ArtPackRegistry.LogPrefix} 没找到主 mod 的自定义 Power 类型（主 mod 未启用？）："
                + "能力图标只做加载替换，不会让状态显示");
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
            Log.Info($"{ArtPackRegistry.LogPrefix} 补丁已挂: {label}");
        }
        catch (Exception ex)
        {
            _failed++;
            Log.Warn($"{ArtPackRegistry.LogPrefix} 挂补丁失败: {label}: {ex.Message}");
        }
    }

    /// <summary>
    /// 按「名字 + 参数类型」找**非泛型**方法。
    ///
    /// 不能用 <c>AccessTools.Method(type, name, parameters)</c> / <c>Type.GetMethod(name, types)</c>：
    /// 它们不区分泛型元数，遇到 <c>GetAsset(string)</c> 与 <c>GetAsset&lt;TS&gt;(string)</c> 会抛
    /// <c>AmbiguousMatchException</c>（2026-12-07 实机：这一抛让后半段补丁全没挂上，火堆图标始终是原版）。
    /// </summary>
    private static MethodInfo? FindMethod(Type type, string name, params Type[] parameters)
    {
        foreach (MethodInfo method in type.GetMethods(
            BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
        {
            if (method.Name != name || method.IsGenericMethodDefinition)
            {
                continue;
            }

            ParameterInfo[] actual = method.GetParameters();
            if (actual.Length != parameters.Length)
            {
                continue;
            }

            bool matched = true;
            for (int i = 0; i < actual.Length; i++)
            {
                if (actual[i].ParameterType != parameters[i])
                {
                    matched = false;
                    break;
                }
            }

            if (matched)
            {
                return method;
            }
        }

        return null;
    }
}
