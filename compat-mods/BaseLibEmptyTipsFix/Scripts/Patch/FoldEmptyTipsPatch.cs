using System;
using System.Collections.Generic;
using System.Threading;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;

namespace BaseLibEmptyTipsFix.Scripts.Patch;

/// <summary>
/// <c>BaseLib.Patches.UI.ModSourceTooltip.Fold</c> 的**前缀**：`tips` 为空时直接放行空结果。
///
/// <para>BaseLib 原实现（1.x，反编译）：
/// <code>
/// string text = WhatMod.FindModName(model.GetType());
/// if (text == null) return tips;              // 原版内容 ⇒ 不参与
/// List&lt;IHoverTip&gt; list = tips.ToList();
/// int num = foldLast ? list.Count - 1 : 0;
/// if (DescriptionField != null &amp;&amp; num &gt;= 0 &amp;&amp; list[num] is HoverTip val) { … 改第一条 … }
/// else { list.Add(new HoverTip(TitleLoc(), text, null)); }
/// </code>
/// `foldLast = false` 时 <c>num</c> 恒为 <b>0</b>，所以 <c>list[0]</c> 在**空列表**上越界
/// （<c>ArgumentOutOfRangeException</c>，栈：<c>List.get_Item → Fold → PowerModel.get_HoverTips_Patch5</c>）。
/// 原版 <c>PowerModel.HoverTips</c> 对 <c>IsVisible == false</c> 的状态直接返回空列表 ⇒
/// **隐形 mod 状态**（本项目的【战灵守卫】、【我挡】承伤）一被悬停就炸。</para>
///
/// <para>本前缀不改变 BaseLib 的展示逻辑：非空时原样放行（来源标注照旧），只在**空列表**时跳过原实现，
/// 结果是"这个状态不给提示"——本来隐形状态也没有提示可言，只是不再抛异常、不再整块吞掉该角色的提示。</para>
/// </summary>
public static class FoldEmptyTipsPatch
{
    private static int _intercepted;
    private static int _logged;

    /// <summary>
    /// <paramref name="tips"/> 用 <c>__0</c> 按位置绑定（BaseLib 若改参数名也不影响）；
    /// <paramref name="model"/> 只用于日志点名。
    /// </summary>
    /// <returns><c>false</c> = 跳过 BaseLib 原实现并给出 <paramref name="__result"/>；<c>true</c> = 原样放行。</returns>
    public static bool Prefix(
        IEnumerable<IHoverTip> __0,
        AbstractModel __1,
        ref IEnumerable<IHoverTip> __result)
    {
        IEnumerable<IHoverTip> tips = __0;

        if (tips == null)
        {
            __result = Array.Empty<IHoverTip>();
            return false;
        }

        // 常规来源都是 List/数组（原版 PowerModel.HoverTips 直接 new List 返回）⇒ 走 Count 快路径，
        // 不重复枚举；只有罕见的惰性序列才需要 ToList（此时非空分支会再被原实现枚举一次，无副作用）。
        if (tips is ICollection<IHoverTip> collection)
        {
            if (collection.Count != 0)
            {
                return true;
            }

            Intercept(__1, tips);
            __result = tips;
            return false;
        }

        List<IHoverTip> materialized = new(tips);
        if (materialized.Count != 0)
        {
            return true;
        }

        Intercept(__1, materialized);
        __result = materialized;
        return false;
    }

    /// <summary>只记首次命中（之后只累计，不刷屏）：空列表本不该走到这里，出现即为 BaseLib 那条缺判空。</summary>
    private static void Intercept(AbstractModel? model, IEnumerable<IHoverTip> tips)
    {
        Interlocked.Increment(ref _intercepted);

        if (Interlocked.Exchange(ref _logged, 1) != 0)
        {
            return;
        }

        string modelName = model == null ? "<null>" : model.GetType().FullName ?? model.GetType().Name;
        Log.Info($"[BaseLibEmptyTipsFix] 已拦截空提示列表（BaseLib.ModSourceTooltip.Fold 会 list[0] 越界）: model={modelName}，"
            + "之后同类命中只累计不再刷屏。");
    }
}
