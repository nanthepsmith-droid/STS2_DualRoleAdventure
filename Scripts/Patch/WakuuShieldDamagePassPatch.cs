using System;
using HarmonyLib;
using LocalMultiControl.Scripts.Runtime;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Runs;

namespace LocalMultiControl.Scripts.Patch;

/// <summary>
/// 标出「这一笔伤害的实结算遍」——供【我挡】在 <c>ModifyHpLostAfterOsty</c> 里判断要不要动格挡
/// （0.115 起 <c>CreatureCmd.Damage</c> 会把 <c>GetDamageResults</c> 算两遍，详见
/// <see cref="WakuuShieldDamagePass"/> 的说明）。
///
/// 只用两个**无参前缀**，不改任何原版行为；`Hook.BeforeDamageReceived` 一进就置位，
/// `CreatureCmd.ApplyDamageResults` 一调就复位（它紧跟在结算那遍之后）。
/// </summary>
// 多目标容器：类级裸 [HarmonyPatch] 让 PatchAll 处理本类，具体目标由各方法级 [HarmonyPatch(...)] 指定。
[HarmonyPatch]
internal static class WakuuShieldDamagePassPatch
{
    [HarmonyPatch(typeof(Hook), nameof(Hook.BeforeDamageReceived))]
    [HarmonyPrefix]
    private static void EnterSettlementPass()
    {
        WakuuShieldDamagePass.EnterSettlementPass();
    }

    // 显式给 Type[]：同名重载必须钉死签名（本仓库坑 4；只写方法名/写空 Type[] 都会整类跳过或解析不到）。
    [HarmonyPatch(typeof(CreatureCmd), "ApplyDamageResults", new[] { typeof(IRunState), typeof(ICombatState), typeof(DamageResults) })]
    [HarmonyPrefix]
    private static void EndSettlementPass()
    {
        WakuuShieldDamagePass.EndSettlementPass();
    }
}
