#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace LocalMultiControl.Scripts.Runtime;

/// <summary>四色 buff 的四种类型（2026-12-04 用户改口径：**每个分身只带一种**，四个 buff 对应四个分身）。</summary>
internal enum FourElementsBuffKind
{
    /// <summary>喜：每回合往自己手牌里塞一张【喜悦】。</summary>
    Joy = 0,

    /// <summary>怒：造成与承受的伤害都翻倍。</summary>
    Wrath = 1,

    /// <summary>哀：回合末把手牌里的一张变成【悲伤】。</summary>
    Sorrow = 2,

    /// <summary>乐：出现时获得【再生 4】。</summary>
    Music = 3,
}

/// <summary>
/// 复活代价（照原版**知识恶魔**的「求知之咒」三选一）：心灵腐化 / 懒惰 / 衰朽。
/// 三者都是原版现成的 Status 卡 + Power，直接复用（见 `FourElementsCostChoice`）。
/// </summary>
internal enum FourElementsCostKind
{
    /// <summary>心灵腐化（`MindRotPower`）：每回合少抽 1 张。</summary>
    MindRot = 0,

    /// <summary>懒惰（`SlothPower`）：每回合最多打出 3 张牌。</summary>
    Sloth = 1,

    /// <summary>衰朽（`WasteAwayPower`）：每回合能量 -1。</summary>
    WasteAway = 2,
}

/// <summary>
/// 「四权之神」**纯逻辑口径**（可单测，不依赖游戏类型）。
///
/// 需求来源：`TODO.md` §待可行性分析「四权之神」（2026-12-03 登记）+ 2026-12-04 两次拍板：
/// <list type="bullet">
/// <item><b>模式</b> = 只实装 <b>1.2 死亡触发</b>：本体被打死时**消耗一次计数**、原地回到 20% 生命
///   （2026-12-04 第二次改口径：50% ≈ 一次免费的蜥蜴尾巴，太强）并**在这场的第一次复活时**爆出分身；</item>
/// <item><b>复活代价</b> = 照原版知识恶魔，从**心灵腐化 / 懒惰 / 衰朽**里三选一（弹窗由真人选）；
///   **同一场战斗里再次复活不能再选已经选过的代价**（3 个代价 ⇒ 一场最多 3 次复活）；</item>
/// <item><b>分身</b> = 每场战斗**只召唤一次**；**之后的复活把已死的分身一并满血复活**；
///   分身总数**不超过玩家人数上限 12**（已满 / 只剩 N 个空位 ⇒ 不召唤 / 只补 N 个）；</item>
/// <item><b>继承</b> = **血量（未强化 1/6，火堆每份 +1 档，满 3 份 2/3 —— 2026-12-10 改口径）+ 第一个遗物**
///   （不再继承力量/敏捷/能量/卡组 —— 卡组用角色初始卡组）；</item>
/// <item><b>四色 buff 固定一一对应</b>：第 1~4 个分身分别带 喜 / 怒 / 哀 / 乐（不再每个分身都带四种）；</item>
/// <item><b>每次触发保命</b> = 本体与分身各上 1 层【无实体】（2026-12-05 用户口径：防止被多段攻击连击打死；
///   层数在敌方回合结束递减是原版设计，不补偿）。</item>
/// </list>
///
/// ⚠ 手牌上限写死 <see cref="HandLimit"/>（= 原版 <c>CardPile.MaxCardsInHand</c>，纯逻辑里不引用游戏类型；
/// 由 `FourElementsPolicyTests` 钉住 10）。
/// </summary>
internal static class FourElementsPolicy
{
    /// <summary>一次爆出的分身数量（用户口径固定 4 个）。</summary>
    internal const int CloneCount = 4;

    /// <summary>
    /// 属性份数满档（<see cref="MaxAttributeShares"/> 份 = 3/3）时额外多爆的**无 buff 白板**数量
    /// （2026-12-15 用户追加：满档多一只没有 buff 的遗分体）。
    /// </summary>
    internal const int FullSharesBonusCloneCount = 1;

    /// <summary>
    /// **分身总数上限** = 本 mod 的本地多控人数上限 **12**（原版联机写死 4，已被
    /// `LocalPlayerLimitNetworkPatch` 扩到 12；数值唯一来源 = <see cref="SelfCoopSessionState.MaxLocalPlayerCount"/>）。
    /// 2026-12-04 用户口径：之前没考虑栏位不足 —— 到达人数上限就不召唤（有空位就只补空位）。
    /// </summary>
    internal const int MaxCombatClones = SelfCoopSessionState.MaxLocalPlayerCount;

    /// <summary>遗物【四权之神】的初始计数（= 一次死亡触发）。</summary>
    internal const int InitialCharges = 1;

    /// <summary>计数上限（火堆增加）。</summary>
    internal const int MaxCharges = 3;

    /// <summary>火堆自定义选项一次增加的计数。</summary>
    internal const int RestChargeGain = 1;

    /// <summary>
    /// 火堆【听元首演讲】一次增加的**属性份数**（2026-12-09 拍板：本体共享一个池，每份 +1）。
    /// 份数是对**本体所有分身**共享的成长池，不是每个分身各自一份。
    /// </summary>
    internal const int RestShareGain = 1;

    /// <summary>
    /// 属性份数上限（2026-12-10 用户改口径：**3 份**）—— 未强化 1/6 血，三次火堆强化后回到 2/3 血
    /// （见 <see cref="CloneHpRatioSteps"/>）。原来"满 4 份 = 本体 100% 血上限"的补差距口径已废弃。
    /// </summary>
    internal const int MaxAttributeShares = 3;

    /// <summary>
    /// 战后回馈比例（%）：按**存活分身剩余生命之和**折算回血。
    ///
    /// 2026-12-09 用户拍板：按剩余血算，不按伤害占比 —— 瓦库托管打得不好，按伤害算等于惩罚玩家。
    /// 2026-12-10 实机改数值：50% 太强（`剩余血之和=264 ⇒ 回馈 132`，复活后直接满血），**降到 25%**。
    /// `CreatureCmd.Heal` 自带"不超过缺失生命"的截断，所以不会溢出。
    /// </summary>
    internal const int CloneRemainingHpRewardPercent = 25;

    /// <summary>
    /// 方案 3「血量召唤」消耗当前生命的百分比（2026-12-12 用户拍板：**50%**）。
    ///
    /// 口径：扣的是**当前血量**（血越少扣得越少，残血时也能用），向下取整，且**至少留 1 点**——
    /// 这是"主动入口"，不能让它变成一次自杀。与死亡触发的关系见 <see cref="CanActiveSummon"/>：
    /// **不消耗遗物计数**，但和死亡触发共用"本场已召唤"标记（每场只能召唤一次分身）。
    /// </summary>
    internal const int ActiveSummonHpCostPercent = 50;

    /// <summary>【乐】的再生层数（用户 2026-12-04 口径：召唤时获得【再生 4】，不再每回合回 1 血）。</summary>
    internal const int RegenAmount = 4;

    /// <summary>【喜】每回合塞进手牌的【喜悦】张数。</summary>
    internal const int JoyPerTurn = 1;

    /// <summary>
    /// 【怒】的伤害倍率 —— ⚠ **`ModifyDamageMultiplicative` 返回的是"倍率"不是"伤害"**
    /// （原版 Hook 里是 `num *= 返回值`，默认 `1m` 表示不改变）。
    /// 2026-12-04 首次实机就是把它写成了"翻倍后的伤害" ⇒ 伤害被平方并逐监听器连乘 ⇒
    /// 敌人意图刷新时 `(int)decimal` 溢出 ⇒ `turn loop died` 卡死（r436 修）。
    /// </summary>
    internal const decimal WrathDamageMultiplier = 2m;

    /// <summary>【怒】的倍率判据：造成或承受伤害的一方是自己 ⇒ 2 倍，否则 1 倍（= 不改变）。</summary>
    internal static decimal ResolveDamageMultiplier(bool ownerDealing, bool ownerTaking)
        => ownerDealing || ownerTaking ? WrathDamageMultiplier : 1m;

    /// <summary>原版手牌上限（`CardPile.MaxCardsInHand`）；满了就不再塞【喜悦】。</summary>
    internal const int HandLimit = 10;

    /// <summary>
    /// 死亡被拦下后本体回复的血量比例（%）—— 2026-12-04 用户改口径：50% 相当于"一个火堆换一次蜥蜴尾巴"，
    /// 太强，改成 **20%**（配合三代价 + 分身挡伤再平衡）。
    /// </summary>
    internal const int RescueHealPercent = 20;

    /// <summary>
    /// 每次**死亡触发**时，给本体与它的分身各上几层【无实体】（原版 <c>IntangiblePower</c>）。
    ///
    /// 2026-12-05 用户口径：只回 20% 血的话，敌人一个多段攻击就能把人再打死（分身血量更低时更是两下就没），
    /// 所以触发时**本体和分身都上 1 层无实体**（受击的 HP 损失被压到 1）。
    ///
    /// ⚠ **"敌方回合中途拿到、本回合结束就被扣光"是原版刻意设计**（`IntangiblePower.AfterSideTurnEnd`
    /// 在每个敌方回合结束扣 1 层，用户 2026-12-05 明确要求不要补偿成 2 层）—— 触发在敌方回合时这层
    /// 只覆盖"本回合剩下的攻击"，玩家回合触发才覆盖接下来的那个敌方回合。别再按实机死亡去加层数。
    /// </summary>
    internal const int RescueIntangibleLayers = 1;

    /// <summary>
    /// 三代价的固定顺序（弹窗从左到右 = 心灵腐化 / 懒惰 / 衰朽，与原版知识恶魔的三组一致）。
    /// </summary>
    internal static readonly IReadOnlyList<FourElementsCostKind> CostOrder = new[]
    {
        FourElementsCostKind.MindRot,
        FourElementsCostKind.Sloth,
        FourElementsCostKind.WasteAway,
    };

    /// <summary>
    /// 分身血量档位（2026-12-10 用户口径）：未强化 **1/6** → 1 份 **1/3** → 2 份 **1/2** → 3 份 **2/3**。
    ///
    /// 历史：r457 直接把基础定成 2/3（当时觉得 1/4 太脆）；实机后发现"死亡触发白送 4 个 2/3 血分身"
    /// 本身就太强，于是改回**成长曲线**：基础只有 1/6，靠火堆【听元首演讲】每份 +1 档，满 3 份才回到 2/3。
    /// 用 (分子, 分母) 保持整数运算；改数值只改这张表（档数 = <see cref="MaxAttributeShares"/> + 1）。
    /// </summary>
    internal static readonly (int Numerator, int Denominator)[] CloneHpRatioSteps =
    {
        (1, 6),
        (1, 3),
        (1, 2),
        (2, 3),
    };

    internal static int ResolveCloneHp(int ownerMaxHp, int attributeShares = 0)
    {
        int index = Math.Clamp(attributeShares, 0, MaxAttributeShares);
        (int numerator, int denominator) = CloneHpRatioSteps[index];
        return Math.Max(1, (int)(((long)ownerMaxHp * numerator) / denominator));
    }

    /// <summary>
    /// 死亡被拦下后本体回复的血量（= 血上限的 20%，最少 1）。
    /// 用整数除法（向下取整）：80 血上限 ⇒ 16。
    /// </summary>
    internal static int ResolveRescueHeal(int ownerMaxHp)
        => Math.Max(1, ownerMaxHp * RescueHealPercent / 100);

    /// <summary>属性份数是否已满档（3/3；越界按满档算，与 <see cref="ResolveCloneHp"/> 的截断一致）。</summary>
    internal static bool IsFullAttributeShares(int attributeShares)
        => attributeShares >= MaxAttributeShares;

    /// <summary>
    /// 满档时这一次**期望**爆出的总数：普通 4 只（四色 buff 各一只）+ 满档额外 1 只无 buff 白板。
    /// </summary>
    internal static int ResolveDesiredSpawnCount(int attributeShares)
        => CloneCount + (IsFullAttributeShares(attributeShares) ? FullSharesBonusCloneCount : 0);

    /// <summary>
    /// 这一场战斗还能召唤几个分身：总上限 <see cref="MaxCombatClones"/>，**只补剩余空位**。
    /// 已有 4 个 ⇒ 0（不召唤）；已有 2 个 ⇒ 2（不足 4 也照召）；已有 0 个 ⇒ 4。
    /// 满档（<see cref="MaxAttributeShares"/> 份）期望总数 +1（白板排在第 5），但空位不足时**先保 4 只带 buff**
    /// （2026-12-15 用户拍板：血量照满档曲线、栏位推荐档位优先）。
    /// </summary>
    internal static int ResolveSpawnCount(int existingClones, int attributeShares)
        => Math.Clamp(
            MaxCombatClones - Math.Max(0, existingClones),
            0,
            ResolveDesiredSpawnCount(attributeShares));

    /// <summary>
    /// 第 <paramref name="ordinal"/> 个分身（从 1 起）固定带哪种 buff。
    /// 用户 2026-12-04 口径：四个 buff 对应四个分身，各带一种（喜 / 怒 / 哀 / 乐）。
    /// 只补 N 个空位时取前 N 种（不会出现"同一个分身既喜又怒"）。
    /// </summary>
    internal static FourElementsBuffKind ResolveBuffForClone(int ordinal)
    {
        return ordinal switch
        {
            <= 1 => FourElementsBuffKind.Joy,
            2 => FourElementsBuffKind.Wrath,
            3 => FourElementsBuffKind.Sorrow,
            _ => FourElementsBuffKind.Music,
        };
    }

    /// <summary>
    /// 实际生成第 <paramref name="ordinal"/> 个分身时挂的 buff：
    /// 1~4 照 <see cref="ResolveBuffForClone"/>；满档第 5 只（<see cref="CloneCount"/> + 1）为
    /// **无 buff 白板**（返回 <c>null</c>，2026-12-15 用户追加）。
    /// </summary>
    internal static FourElementsBuffKind? ResolveCloneBuff(int ordinal, int attributeShares)
    {
        if (ordinal > CloneCount && IsFullAttributeShares(attributeShares))
        {
            return null;
        }

        return ResolveBuffForClone(ordinal);
    }

    /// <summary>本场战斗还没选过的代价（保留 <see cref="CostOrder"/> 的顺序；全部选过 ⇒ 空表）。</summary>
    internal static List<FourElementsCostKind> RemainingCosts(IReadOnlyCollection<FourElementsCostKind>? chosen)
    {
        List<FourElementsCostKind> remaining = new();
        foreach (FourElementsCostKind kind in CostOrder)
        {
            if (chosen == null || !chosen.Contains(kind))
            {
                remaining.Add(kind);
            }
        }

        return remaining;
    }

    /// <summary>
    /// 方案 3「血量召唤」：**主动**召唤一次要扣多少当前血。
    ///
    /// 规则（2026-12-12 用户拍板）：当前血 × 50%（向下取整），**最多扣到只剩 1 点**。
    /// <list type="bullet">
    /// <item>80/80 ⇒ 40（剩 40）；</item>
    /// <item>3 ⇒ 1（剩 2）；</item>
    /// <item>1 或更低 ⇒ 0（扣不出东西 ⇒ 由 <see cref="CanActiveSummon"/> 直接拦掉）。</item>
    /// </list>
    /// </summary>
    internal static int ResolveActiveSummonCost(int currentHp)
    {
        if (currentHp <= 1)
        {
            return 0;
        }

        int cost = currentHp * ActiveSummonHpCostPercent / 100;
        return Math.Clamp(cost, 0, currentHp - 1);
    }

    /// <summary>
    /// 方案 3「血量召唤」是否可发动（按钮显隐 / 点击校验同一口径）：
    /// 功能开着 + 在战斗里 + **本场还没召唤过分身** + 血量足够扣出 ≥1 点成本（至少留 1 血）。
    ///
    /// ⚠ "本场已召唤"与死亡触发**共用**同一个标记（用户 2026-12-12 口径）：
    /// 先主动召唤 ⇒ 这场再被打死时只复活已死分身、不再爆新的；反之亦然。
    /// 主动召唤**不消耗**遗物计数（计数只给死亡触发用）。
    /// </summary>
    internal static bool CanActiveSummon(
        bool featureEnabled,
        bool inCombat,
        bool alreadySummonedThisCombat,
        int currentHp)
        => featureEnabled
           && inCombat
           && !alreadySummonedThisCombat
           && ResolveActiveSummonCost(currentHp) > 0;

    /// <summary>火堆加计数（越过上限按上限收）。</summary>
    internal static int ResolveChargeAfterRest(int currentCharges)
        => Math.Clamp(currentCharges + RestChargeGain, 0, MaxCharges);

    /// <summary>火堆加属性份数（越过上限按上限收）。</summary>
    internal static int ResolveShareAfterRest(int currentShares)
        => Math.Clamp(currentShares + RestShareGain, 0, MaxAttributeShares);

    /// <summary>
    /// 战后回馈：存活分身剩余生命之和 × 50%（向下取整）。
    /// 只算**活着**的分身（死亡的分身剩余 0，本来就不会进这个和）。
    /// </summary>
    internal static int ResolveCombatReward(int aliveClonesRemainingHpSum)
        => Math.Max(0, aliveClonesRemainingHpSum) * CloneRemainingHpRewardPercent / 100;

    /// <summary>
    /// 死亡拦截的完整判据：功能开着 + 在战斗里 + 死的是遗物主人 + 还有计数。
    /// 任一不满足 => 交还原版死亡流程（<c>ShouldDieLate</c> 返回 true）。
    /// </summary>
    internal static bool CanPreventDeath(bool featureEnabled, bool inCombat, bool isOwner, int charges)
        => featureEnabled && inCombat && isOwner && charges > 0;

    /// <summary>火堆选项是否可用（功能开着且没到上限）。</summary>
    internal static bool CanGainRestCharge(bool featureEnabled, int charges)
        => featureEnabled && charges < MaxCharges;

    /// <summary>火堆【听元首演讲】是否可用（功能开着且属性份数没到上限）。</summary>
    internal static bool CanGainRestShare(bool featureEnabled, int shares)
        => featureEnabled && shares < MaxAttributeShares;

    /// <summary>【喜】是否还能塞牌（手牌已满就不塞，避免挤掉/丢弃别的手牌）。</summary>
    internal static bool ShouldAddJoy(int handCount) => handCount + JoyPerTurn <= HandLimit;
}
