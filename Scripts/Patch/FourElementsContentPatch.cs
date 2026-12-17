#nullable enable

using System;
using HarmonyLib;
using LocalMultiControl.Scripts.Models.Relics;
using LocalMultiControl.Scripts.Runtime;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;

namespace LocalMultiControl.Scripts.Patch;

/// <summary>
/// 「四权之神」的内容层早期挂点（与 <see cref="HellwarContentPatch"/> / <see cref="WakuuDaddyContentPatch"/> 完全同款）。
///
/// <list type="number">
/// <item><c>LocManager.Initialize()</c> 之后注入遗物 / 三个 buff / 休息处选项的本地化
///   （主菜单的遗物库/卡牌库在主菜单就能打开，缺键会让 <c>LocString</c> 抛 <c>LocException</c>）；</item>
/// <item><c>ModelDb.Preload()</c> 之后补一次注入 + 打一条"遗物已就绪"锚点（不必进局就能判读）。</item>
/// </list>
///
/// ⚠ 新补丁类：已登记 <c>PatchDomainMap</c>（Wakuu 域）与 targets 基线（两个目标方法都是既有挂点，不新增目标）。
/// </summary>
[HarmonyPatch]
internal static class FourElementsContentPatch
{
    [HarmonyPostfix]
    [HarmonyPatch(typeof(LocManager), nameof(LocManager.Initialize))]
    private static void PostfixLocManagerInitialize()
    {
        LocalWakuuFourElementsLocalization.Initialize();
    }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(ModelDb), nameof(ModelDb.Preload))]
    private static void PostfixModelDbPreload()
    {
        LocalWakuuFourElementsLocalization.Initialize();

        try
        {
            RelicModel relic = ModelDb.Relic<LocalWakuuFourElementsRelic>();
            RelicModel decree = ModelDb.Relic<LocalWakuuPresidentialDecree>();
            bool decreeInPool = ModelDb.RelicPool<MegaCrit.Sts2.Core.Models.RelicPools.EventRelicPool>()
                .AllRelicIds.Contains(decree.Id);
            LocalMultiControlLogger.Info(
                $"[四权之神] 遗物已就绪: entry={relic.Id.Entry}, 计数显示={relic.ShowCounter}, "
                + $"初始计数={FourElementsPolicy.InitialCharges}, 上限={FourElementsPolicy.MaxCharges}, "
                + $"分身数={FourElementsPolicy.CloneCount}, "
                + $"满档额外白板={FourElementsPolicy.FullSharesBonusCloneCount}, "
                + $"总统令={decree.Id.Entry}（满档说明遗物，入池={decreeInPool}）");
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"[四权之神] 遗物就绪自检失败（描述页可能异常）: {exception.Message}");
        }
    }
}
