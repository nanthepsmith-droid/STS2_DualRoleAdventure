#nullable enable

using System;
using System.Linq;
using System.Threading.Tasks;
using LocalMultiControl.Scripts.Runtime;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.ValueProps;

namespace LocalMultiControl.Scripts.Models.Powers;

/// <summary>
/// 「四权之神」**分身守卫**（2026-12-04 用户口径：「虽然限制很大，但相应地给分身加上和战神一样承担本体受到伤害的功能」）。
///
/// 挂在**本体**身上，让它的分身替它吃一半攻击伤害（与战灵召唤 R10 的【战灵守卫】同款两条钩子）：
/// <list type="number">
/// <item><b>减半</b> = <c>ModifyHpLostBeforeOsty</c> 返回 <c>amount / 2</c> —— 在本体自己的格挡结算完**之后**
///   （`CreatureCmd.Damage` 先结算格挡再走 BeforeOsty）⇒ 本体的格挡照常生效；</item>
/// <item><b>转移</b> = <c>ModifyUnblockedDamageTarget</c> 返回**还活着的第一个分身**（减半后的量转过去）⇒
///   本体最终掉 0、分身掉一半（另一半消失，与战神守卫同一语义）。</item>
/// </list>
///
/// ⚠ **与【战灵守卫】互斥**：两条 Power 都会在 `ModifyHpLostBeforeOsty` 里各减半，
/// 同时生效会把本体伤害压到 1/4。所以这里查"有没有**已生效**的战灵守卫"（Power 在 + 有合格战神），
/// 有就让位给战神（战神先挡、分身不重复挡）。
///
/// ⚠ 不保存"是哪个分身"：每个钩子当场按本体 NetId 查 <see cref="FourElementsCloneFactory.FindGuardCreature"/>，
/// 分身死了就自动换下一个，全部死光就原样放行（等价于没有守卫）。
/// **承伤资格从下一回合起**（与战灵守卫 R10 修订同口径，2026-12-17 实机日志修正）：出场回合（含复活回合）
/// 自带【无实体】，不能同时当肉盾；资格过滤在 `FindGuardCreature(ownerNetId, currentRound)` 里做。
///
/// ⚠ 不可见（本项目没有 PCK，可见状态每次施加都会因加载图标资源在 godot.log 留引擎级 ERROR）。
/// </summary>
internal sealed class FourElementsCloneGuardPower : PowerModel
{
    public override PowerType Type => PowerType.Buff;

    /// <summary>每个本体只该有一份（效果与层数无关，纯"开关"）。</summary>
    public override PowerStackType StackType => PowerStackType.Single;

    protected override bool IsVisibleInternal => false;

    public override bool ShouldPlayVfx => false;

    /// <summary>"守卫真的开始挡了"的锚点是否已打过（每场战斗一次，复测时一眼可见）。</summary>
    private bool _effectLogged;

    /// <summary>
    /// 当前该替本体挨打的那个分身；查不到 = <c>null</c> ⇒ 两个钩子都原样放行。
    /// 战神守卫已生效时返回 <c>null</c>（让位，避免 1/4 伤害）。
    /// </summary>
    private Creature? Guard
    {
        get
        {
            Player? owner = Owner.Player;
            if (owner == null || Owner.CombatState == null)
            {
                return null;
            }

            if (WarGodGuardActive(owner))
            {
                return null;
            }

            int round;
            try
            {
                round = Owner.CombatState?.RoundNumber ?? 0;
            }
            catch (Exception)
            {
                // 拿不到 round 时传 0 ⇒ IsGuardEligible 恒假 ⇒ 保守地不挡（与战灵守卫同口径）
                round = 0;
            }

            return FourElementsCloneFactory.FindGuardCreature(owner.NetId, round);
        }
    }

    /// <summary>
    /// 【战灵守卫】是否**已经生效**（Power 在身上 + 有合格战神 —— 出场那一回合不算，见 R10 修订）。
    /// 只看 Power 不够：战神全死了 / 还在出场回合时它会放行，这时应该由分身来挡。
    /// </summary>
    private bool WarGodGuardActive(Player owner)
    {
        try
        {
            int round = Owner.CombatState?.RoundNumber ?? 0;
            bool hasPower = Owner.GetPowerInstances<HellwarWarGodGuardPower>().Any();
            return hasPower && HellwarWarGodFactory.FindGuardCreature(owner.NetId, round) != null;
        }
        catch (Exception)
        {
            // 查询失败按"没有"处理：分身守卫自己会做空值判断，最坏只是多挡一次。
            return false;
        }
    }

    /// <summary>本体本次要掉的 HP **减半**（减半后紧接着被下面那条钩子转给分身）。</summary>
    public override decimal ModifyHpLostBeforeOsty(
        Creature target, decimal amount, ValueProp props, Creature? dealer, CardModel? cardSource,
        DamagePreviewTiming timing)
    {
        if (!HellwarSummonPolicy.ShouldGuardIncomingDamage(
                props.IsPoweredAttack(), object.ReferenceEquals(target, Owner), Guard != null))
        {
            return amount;
        }

        return HellwarSummonPolicy.ResolveGuardedHpLoss(amount);
    }

    /// <summary>把这一笔**转给分身**（返回新目标；`LoseHpInternal` 只在它身上结算）。</summary>
    public override Creature ModifyUnblockedDamageTarget(
        Creature target, decimal amount, ValueProp props, Creature? dealer)
    {
        Creature? guard = Guard;
        if (!HellwarSummonPolicy.ShouldGuardIncomingDamage(
                props.IsPoweredAttack(), object.ReferenceEquals(target, Owner), guard != null))
        {
            return target;
        }

        if (!_effectLogged)
        {
            _effectLogged = true;
            LocalMultiControlLogger.Info(
                $"[四权之神] 分身守卫已生效（自本次受击起分身替本体承伤）: 本体={Owner.Player?.NetId}, "
                + $"守卫=seat{guard!.Player?.NetId}, round={Owner.CombatState?.RoundNumber.ToString() ?? "?"}");
        }

        return guard!;
    }

    /// <summary>战斗结束就自己摘掉（与【战灵守卫】同款：守卫关系不该跨战斗留着）。</summary>
    public override async Task AfterCombatEnd(CombatRoom room)
    {
        try
        {
            await PowerCmd.Remove(this);
        }
        catch (Exception)
        {
            // 战斗收尾阶段摘状态失败无所谓（下一场开始时它已经查不到分身 ⇒ 空转）。
        }
    }
}
