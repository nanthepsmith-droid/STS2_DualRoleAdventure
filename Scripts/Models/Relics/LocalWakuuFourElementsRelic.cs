#nullable enable

using System;
using System.Threading.Tasks;
using Godot;
using LocalMultiControl.Scripts.Runtime;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Relics;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Saves.Runs;

namespace LocalMultiControl.Scripts.Models.Relics;

/// <summary>
/// 「四权之神」核心遗物（2026-12-04 用户拍板：**只实装 1.2 死亡触发**）。
///
/// 效果：持有者**被打死**时消耗 1 个计数（`ShouldDieLate` 拦下死亡 ⇒ `AfterPreventingDeath` 回血）：
/// <list type="number">
/// <item>回到 **20% 生命**（2026-12-04 第二次改口径：50% ≈ 一次免费的蜥蜴尾巴，太强）
///   并上 1 层 **【无实体】**（2026-12-05 用户口径：否则多段攻击会紧接着把刚回血的本体再打死）——</item>
/// <item>**照原版知识恶魔三选一付代价**：心灵腐化 / 懒惰 / 衰朽（同一场战斗再次复活不能重复选）；</item>
/// <item>**本场第一次复活**才爆出分身（临时席位、瓦库托管、各带**一种**四色 buff）；
///   分身总数不超过玩家人数上限 12（只补剩余空位，满了不召唤）；
///   触发时**分身也同样获得【无实体】**；
///   **同一场战斗里再次复活时，把已经死掉的分身一并满血复活**（2026-12-04 第二轮口径）。</item>
/// </list>
/// 计数：初始 1，火堆自定义选项 +1，上限 3（`[SavedProperty]` 随存档往返，遗物格子上显示）。
///
/// 拦截方式**照抄原版【蜥蜴尾巴】**（`sts2src/src/Core/Models/Relics/LizardTail.cs`）：
/// <list type="number">
/// <item><c>ShouldDieLate(creature)</c> 返回 false = 阻止这次死亡（只对自己的主人生效）；</item>
/// <item><c>AfterPreventingDeath(creature)</c> 里消耗计数 + `CreatureCmd.Heal` 回 20% 血 + 上一层【无实体】+ 代价三选一；</item>
/// <item>**分身生成必须延后一帧**（`CallDeferred`）—— 这里还在这条击杀动作的栈里，
///   当场 `AddPlayer` / `AddCreature` 等于在别人的动作中途改玩家表，风险远高于收益。</item>
/// </list>
///
/// ⚠ 与【战灵召唤】的临时席位共用同一套地基（不进 `runState.Players`、必须进临时席位名单、
/// 战后 `CleanupBeforeRewards` 摘除）—— 见 `FourElementsCloneFactory`。
/// </summary>
internal sealed class LocalWakuuFourElementsRelic : RelicModel
{
    private int _charges = FourElementsPolicy.InitialCharges;

    private int _attributeShares;

    public override RelicRarity Rarity => RelicRarity.Event;

    /// <summary>借原版【低语耳环】图标（本项目没有 PCK，正式美术待定；与其它自制遗物同一张图）。</summary>
    protected override string IconBaseName => "whispering_earring";

    /// <summary>遗物格子上显示剩余次数。</summary>
    public override bool ShowCounter => true;

    public override int DisplayAmount => Charges;

    /// <summary>
    /// 死亡触发次数（`[SavedProperty]` ⇒ 存档往返；setter 里必须刷显示数字，否则格子上的数字不更新）。
    /// </summary>
    [SavedProperty]
    public int Charges
    {
        get => _charges;
        set
        {
            AssertMutable();
            _charges = Math.Max(0, value);
            InvokeDisplayAmountChanged();
        }
    }

    /// <summary>
    /// 分身**共享属性池**的份数（0~4，`[SavedProperty]` ⇒ 存档往返）。
    ///
    /// 2026-12-09 用户拍板：火堆【听元首演讲】+1 份、上限 4 份；**本体共享一个池**（不是每个分身各自一份），
    /// 满 4 份时分身生命上限 = 本体原本的血上限（见 `FourElementsPolicy.ResolveCloneHp`）。
    /// 遗物格子只显示计数（`ShowCounter` 只有一个数字），份数在休息处选项描述与日志里看。
    /// </summary>
    [SavedProperty]
    public int AttributeShares
    {
        get => _attributeShares;
        set
        {
            AssertMutable();
            _attributeShares = Math.Clamp(value, 0, FourElementsPolicy.MaxAttributeShares);
        }
    }

    /// <summary>
    /// 只拦**自己主人**的死亡，且必须"功能开着 + 在战斗里 + 还有计数"。
    /// 返回 true = 交给原版继续死亡流程（不拦）。
    /// </summary>
    public override bool ShouldDieLate(Creature creature)
    {
        if (creature == null || creature != Owner?.Creature)
        {
            return true;
        }

        bool inCombat = creature.CombatState != null && (CombatManager.Instance?.IsInProgress ?? false);
        bool prevent = FourElementsPolicy.CanPreventDeath(
            LocalWakuuAutopilotConfig.FourElements, inCombat, isOwner: true, Charges);
        if (prevent)
        {
            LocalMultiControlLogger.Info(
                $"[四权之神] 死亡触发：拦下本体的致命伤（消耗计数）: player={Owner.NetId}, "
                + $"charges={Charges}, hp={creature.CurrentHp}/{creature.MaxHp}");
        }

        return !prevent;
    }

    /// <summary>
    /// 死亡已被拦下：扣 1 次计数 → 回 20% 血 → **上 1 层【无实体】**（2026-12-05 用户口径：否则敌人多段攻击
    /// 会紧接着把刚回血的本体再打死）
    /// → **当场三选一付代价**（心灵腐化 / 懒惰 / 衰朽，同场不能重复）
    /// → **延后一帧**请工厂处理分身（第一次是召唤；之后的复活是把已死的分身满血复活；栏位不够就不召唤）。
    /// 回血必须**当场**做（原版随后会判 `creature.IsDead`，血还是 0 的话会继续走死亡）；
    /// 无实体也要**当场**上（`IntangiblePower` 的减伤在 `ModifyHpLostAfterOsty` 里立刻生效，与回合时机无关）。
    /// </summary>
    public override async Task AfterPreventingDeath(Creature creature)
    {
        if (creature == null || creature != Owner?.Creature || Charges <= 0)
        {
            return;
        }

        Charges -= 1;
        int heal = FourElementsPolicy.ResolveRescueHeal(creature.MaxHp);
        await CreatureCmd.Heal(creature, heal);
        LocalMultiControlLogger.Info(
            $"[四权之神] 本体保命成功（回 {FourElementsPolicy.RescueHealPercent}% 生命）: player={Owner.NetId}, "
            + $"回血={heal}, hp={creature.CurrentHp}/{creature.MaxHp}, 剩余计数={Charges}");

        // 2026-12-05：保命后立刻上 1 层【无实体】（受击 HP 损失被压到 1）。
        // ⚠ 只在**触发那一刻**给 1 层，不按阵营加层：`IntangiblePower` 在每个敌方回合结束扣 1 层，
        // 触发在敌方回合时这层就只覆盖"本回合剩下的攻击"——**这是原版刻意设计，用户 2026-12-05 明确不要补偿**。
        // 这里大概率在**敌人回合**的击杀栈里 ⇒ 用原版点名给"敌人回合"准备的 BlockingPlayerChoiceContext。
        try
        {
            await PowerCmd.Apply<IntangiblePower>(
                new BlockingPlayerChoiceContext(), creature, FourElementsPolicy.RescueIntangibleLayers, creature, null);
            LocalMultiControlLogger.Info(
                $"[四权之神] 本体获得【无实体】{FourElementsPolicy.RescueIntangibleLayers} 层"
                + $"（防止被多段攻击连击打死）: player={Owner.NetId}, "
                + $"层数={creature.GetPowerAmount<IntangiblePower>()}, "
                + $"敌方回合={creature.CombatState is CombatState state && state.CurrentSide == CombatSide.Enemy}");
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn(
                $"[四权之神] 给本体上【无实体】失败（已忽略，不影响保命回血）: player={Owner.NetId}, "
                + $"error={exception.Message}");
        }

        Player? owner = creature.Player;
        if (owner == null)
        {
            return;
        }

        // 代价三选一：照原版知识恶魔（心灵腐化 / 懒惰 / 衰朽），同一场不能选已经选过的。
        // 这是**敌人回合的玩家选择**，原版允许用 BlockingPlayerChoiceContext 卡住敌人回合直到选完。
        await FourElementsCostChoice.ChooseAndApplyAsync(owner, "[四权之神]");

        // 延后一帧：此刻还在击杀动作的执行栈里（见类注释）。工厂自己判断"本场是否已召唤 / 栏位够不够"。
        try
        {
            Callable.From(() => FourElementsCloneFactory.SpawnFromDeferred(owner, "death-burst")).CallDeferred();
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn(
                $"[四权之神] 分身生成排队失败（已忽略）: player={owner.NetId}, error={exception.Message}");
        }
    }
}
