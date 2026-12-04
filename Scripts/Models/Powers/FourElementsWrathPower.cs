#nullable enable

using LocalMultiControl.Scripts.Runtime;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.ValueProps;

namespace LocalMultiControl.Scripts.Models.Powers;

/// <summary>
/// 四色 buff · **怒**：这个分身**造成**与**承受**的伤害都 ×2。
///
/// 挂点 = `ModifyDamageMultiplicative`（`AbstractModel.cs:1663`，由 `Hook.ModifyDamage` 的乘法阶段调用）。
/// 判定：`dealer == Owner`（造成）**或** `target == Owner`（承受）。
///
/// 🔴 **这个钩子返回的是"倍率"，不是"伤害"**（`Hook.cs:2658-2659` 是 `num *= 返回值`，默认 `1m`）。
/// 2026-12-04 首次实机就是写成了 `amount * 2` ⇒ 伤害被平方、再逐监听器连乘 ⇒ 敌人意图刷新
/// `(int)decimal` 溢出 ⇒ `OverflowException` 冒穿 `VulnerablePower.TickDownDuration` ⇒
/// `turn loop died` 卡死（r436 修）。判定收在纯逻辑 `FourElementsPolicy.ResolveDamageMultiplier`（有单测）。
///
/// 口径（2026-12-04 用户"总之开工"，按分析稿建议默认值落地，实机后可调）：
/// <list type="bullet">
/// <item>**只乘伤害，不乘 DoT**：中毒/灼烧走 `Hook.ModifyHpLost`，不在本钩子上；</item>
/// <item>格挡：本钩子在格挡结算**之前** ⇒ 双倍伤害会双倍消耗格挡（自然语义）；</item>
/// <item>替身（Osty / 战灵守卫）接走伤害后 `target` 已变成别的东西 ⇒ 不再双倍（与 R10 守卫的链式坑同款）。</item>
/// </list>
/// </summary>
internal sealed class FourElementsWrathPower : PowerModel
{
    /// <summary>"翻倍真的生效过"的锚点是否已打过（每份 Power 实例一次 —— 验收时要能一眼看到"有没有生效"）。</summary>
    private bool _effectLogged;

    public override PowerType Type => PowerType.Buff;

    public override PowerStackType StackType => PowerStackType.Single;

    protected override bool IsVisibleInternal => false;

    public override bool ShouldPlayVfx => false;

    public override decimal ModifyDamageMultiplicative(
        Creature? target,
        decimal amount,
        ValueProp props,
        Creature? dealer,
        CardModel? cardSource,
        CardPlay? cardPlay)
    {
        bool ownerDealing = dealer != null && ReferenceEquals(dealer, Owner);
        bool ownerTaking = target != null && ReferenceEquals(target, Owner);

        decimal multiplier = FourElementsPolicy.ResolveDamageMultiplier(ownerDealing, ownerTaking);
        if (multiplier == 1m)
        {
            return 1m;
        }

        if (!_effectLogged)
        {
            _effectLogged = true;
            LocalMultiControlLogger.Info(
                $"[四权之神] 怒：伤害翻倍已生效: seat={Owner.Player?.NetId}, "
                + $"倍率=x{multiplier:0.##}（当前伤害 {amount:0.##}）, "
                + $"方向={(ownerDealing ? "造成" : "承受")}, card={cardSource?.Id.Entry ?? "（非卡牌）"}");
        }

        return multiplier;
    }
}
