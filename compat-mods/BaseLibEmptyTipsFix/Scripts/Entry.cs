using System;
using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Modding;
using BaseLibEmptyTipsFix.Scripts.Patch;

namespace BaseLibEmptyTipsFix.Scripts;

/// <summary>
/// 独立补丁 mod：修 BaseLib 的「Mod 来源悬浮提示」在**空提示列表**上越界。
///
/// <para><b>病灶</b>：BaseLib 的 <c>BaseLib.Patches.UI.ModSourceTooltip.Fold(tips, model, foldLast = false)</c>
/// 在确认「这个模型属于某个 mod」（<c>WhatMod.FindModName</c> 非空）之后，写的是
/// <code>List&lt;IHoverTip&gt; list = tips.ToList();
/// int num = foldLast ? list.Count - 1 : 0;
/// if (DescriptionField != null &amp;&amp; num &gt;= 0 &amp;&amp; list[num] is HoverTip ...</code>
/// —— <c>foldLast = false</c>（遗物 / 药水 / 状态 / 附魔 / 苦痛 这几条走它）时 <c>num</c> 恒为 <b>0</b>，
/// 于是**空列表**在 <c>list[0]</c> 抛 <c>ArgumentOutOfRangeException</c>。
/// 而原版 <c>PowerModel.HoverTips</c> 对 <c>IsVisible == false</c> 的状态**直接返回空列表**
/// （<c>Core/Models/PowerModel.cs:349-357</c>）。两者一撞：**任何"隐形的 mod 状态"都会让悬停该角色时抛异常**
/// —— 异常的属性取值器是整个悬浮提示的入口 ⇒ 那个角色的提示**整块不显示**，日志里每次悬停刷一条 ERROR。</para>
///
/// <para><b>本补丁只做一件事</b>：<c>Fold</c> 的**前缀**，`tips` 为空时直接返回空结果、不执行原实现。
/// 非空时完全放行（BaseLib 的"来源标注"功能照旧）。<b>不改</b>任何 mod 状态的可视性、不改展示文案。</para>
///
/// <para><b>为什么是独立 mod 而不是主 mod 兜底</b>：这是 BaseLib 自身的健壮性缺陷（空集合没判空），
/// 只是被我们自己的隐形状态（【战灵守卫】/【我挡】承伤）踩到；按项目口径"第三方自身缺陷另开补丁 mod"，
/// 主 mod 保持不动。它同时也放过其它任何 mod 的隐形状态。</para>
///
/// <para><b>失败姿态</b>：BaseLib 未安装 / 尚未加载 / 版本改了方法形状 ⇒ 什么都不做，只留一条 INFO/WARN，
/// 绝不让本 mod 影响游戏启动。</para>
/// </summary>
[ModInitializer(nameof(Init))]
public static class Entry
{
    private const string TooltipTypeName = "BaseLib.Patches.UI.ModSourceTooltip";
    private const string FoldMethodName = "Fold";

    private static Harmony? _harmony;
    private static bool _patched;
    private static bool _warnedMissing;

    public static void Init()
    {
        try
        {
            _harmony = new Harmony("sts2.baselib.emptytips.fix");

            if (!TryPatch())
            {
                // BaseLib 可能晚于本补丁加载（mod 加载顺序不保证）⇒ 等它的程序集加载后再补。
                AppDomain.CurrentDomain.AssemblyLoad += OnAssemblyLoad;
            }

            Log.Info("[BaseLibEmptyTipsFix] initialized");
        }
        catch (Exception exception)
        {
            // 初始化异常绝不能冒穿游戏的 mod 初始化流程。
            Log.Warn($"[BaseLibEmptyTipsFix] 初始化失败（已忽略，游戏继续）: {exception.Message}");
        }
    }

    private static void OnAssemblyLoad(object? sender, AssemblyLoadEventArgs args)
    {
        if (_patched || _harmony == null)
        {
            return;
        }

        try
        {
            if (TryPatch())
            {
                AppDomain.CurrentDomain.AssemblyLoad -= OnAssemblyLoad;
            }
        }
        catch
        {
            // 监听回调里的异常不能影响游戏加载流程
        }
    }

    private static bool TryPatch()
    {
        if (_patched || _harmony == null)
        {
            return _patched;
        }

        Type? tooltipType = FindType(TooltipTypeName);
        if (tooltipType == null)
        {
            if (!_warnedMissing)
            {
                _warnedMissing = true;
                Log.Info("[BaseLibEmptyTipsFix] 未找到 BaseLib.Patches.UI.ModSourceTooltip（未安装或尚未加载），跳过补丁。");
            }

            return false;
        }

        MethodInfo? fold = tooltipType.GetMethod(
            FoldMethodName,
            BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public,
            binder: null,
            types: new[]
            {
                typeof(System.Collections.Generic.IEnumerable<MegaCrit.Sts2.Core.HoverTips.IHoverTip>),
                typeof(MegaCrit.Sts2.Core.Models.AbstractModel),
                typeof(bool),
            },
            modifiers: null);

        if (fold == null)
        {
            // BaseLib 改了方法形状 ⇒ 本补丁失效但游戏照常；把实际签名打出来便于下次适配。
            string actual = string.Join(", ", Array.ConvertAll(
                tooltipType.GetMethods(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public),
                m => m.Name + "(" + string.Join(", ", Array.ConvertAll(m.GetParameters(), p => p.ParameterType.Name)) + ")"));
            Log.Warn("[BaseLibEmptyTipsFix] BaseLib 版本可能已变（找不到 Fold(IEnumerable<IHoverTip>, AbstractModel, bool)），"
                + "跳过补丁。现有静态方法: " + actual);
            return false;
        }

        MethodInfo? prefix = typeof(FoldEmptyTipsPatch).GetMethod(
            nameof(FoldEmptyTipsPatch.Prefix), BindingFlags.Static | BindingFlags.Public);
        if (prefix == null)
        {
            Log.Warn("[BaseLibEmptyTipsFix] 找不到补丁方法本身，跳过补丁。");
            return false;
        }

        try
        {
            _harmony.Patch(fold, prefix: new HarmonyMethod(prefix));
        }
        catch (Exception exception)
        {
            // 打补丁失败（例如 BaseLib 换了实现）绝不能反过来让本 mod / 游戏启动失败。
            Log.Warn($"[BaseLibEmptyTipsFix] 打补丁失败，跳过（游戏继续）: {exception.Message}");
            return false;
        }

        _patched = true;
        Log.Info("[BaseLibEmptyTipsFix] 已补丁 BaseLib ModSourceTooltip.Fold（空提示列表直接放行，不再 list[0] 越界）。");
        return true;
    }

    private static Type? FindType(string fullName)
    {
        foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            try
            {
                Type? type = asm.GetType(fullName, throwOnError: false);
                if (type != null)
                {
                    return type;
                }
            }
            catch
            {
                // 某些程序集（动态/反射生成）不支持 GetType，跳过
            }
        }

        return null;
    }
}
