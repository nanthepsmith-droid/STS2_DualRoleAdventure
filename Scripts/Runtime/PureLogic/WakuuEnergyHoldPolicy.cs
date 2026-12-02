using System;

namespace LocalMultiControl.Scripts.Runtime;

/// <summary>
/// 能量保留口径（2026-12-01 用户口径）—— **纯逻辑**，可在单测里直接跑。
///
/// 背景：瓦库出牌循环现在的收手条件是「手牌里还有能打出去的牌就不停」，所以只要能量够就会把
/// 手牌一路打完。对两种"AT 结束时按剩余能量给收益"的遗物来说，这是纯亏：
/// <list type="bullet">
///   <item><b>冰淇淋</b>（`ICE_CREAM`：多余的能量可以留到下一回合）——
///         为"零价值的一张牌"花掉的能量，本来能留到下回合打一张更有用的牌；</item>
///   <item><b>佩尔之泪</b>（`PAELS_TEARS`：带着未花费能量结束回合 ⇒ 下回合 +2 能量）——
///         把能量花到 0 会直接损失这 2 点。</item>
/// </list>
///
/// 判据只描述"这张牌值不值得为它破坏能量节奏"，<b>不评价卡面强度</b>（强度仍归评分大脑）。
/// ⚠ 本判据必须**同时**喂给大脑（选牌）与 <c>HasHostedPlayableCards</c>（收口判据）——
/// r422 的 85 次空转就是"只改大脑、不收口"造成的。
/// </summary>
[Flags]
internal enum WakuuEnergyRetention
{
    /// <summary>没有能量保留类效果：能量照常每回合重置，随便花。</summary>
    None = 0,

    /// <summary>冰淇淋：多余能量留到下一回合（花掉就是不折不扣的消耗）。</summary>
    CarriesOver = 1,

    /// <summary>佩尔之泪：带着未花费能量结束回合 ⇒ 下回合额外 +2 能量（至少留 1）。</summary>
    LeftoverBonus = 2,
}

/// <summary>判断"这张牌要不要为它破坏能量节奏"所需的现场标量（全部由运行时现算）。</summary>
internal readonly struct WakuuHoldSituation
{
    public WakuuHoldSituation(
        WakuuEnergyRetention retention,
        int energy,
        int incomingDamage,
        int playerHp,
        int playerBlock,
        int weakestEnemyEffectiveHp)
    {
        Retention = retention;
        Energy = energy;
        IncomingDamage = incomingDamage;
        PlayerHp = playerHp;
        PlayerBlock = playerBlock;
        WeakestEnemyEffectiveHp = weakestEnemyEffectiveHp;
    }

    public WakuuEnergyRetention Retention { get; }

    /// <summary>当前可用能量。</summary>
    public int Energy { get; }

    /// <summary>本回合粗估来袭伤害（0 = 敌人这回合不打人，格挡白给）。</summary>
    public int IncomingDamage { get; }

    public int PlayerHp { get; }

    public int PlayerBlock { get; }

    /// <summary>最薄血的"能打得上伤害"的敌人有效血量（= 当前血 - 格挡）；没有则 -1。</summary>
    public int WeakestEnemyEffectiveHp { get; }
}

/// <summary>单张牌在这次判定里需要的标量（与 <c>WakuuScoreInput</c> 同源，避免两套估值）。</summary>
internal readonly struct WakuuHoldCard
{
    public WakuuHoldCard(
        int cost,
        bool isXCost,
        bool isAttack,
        int estimatedDamage,
        bool gainsBlock,
        int estimatedBlock,
        bool isPureBlockOnly = false)
    {
        Cost = cost;
        IsXCost = isXCost;
        IsAttack = isAttack;
        EstimatedDamage = estimatedDamage;
        GainsBlock = gainsBlock;
        EstimatedBlock = estimatedBlock;
        IsPureBlockOnly = isPureBlockOnly;
    }

    /// <summary>本次要花掉的能量（X 费 = 当前能量，与游戏 `GetAmountToSpend()` 同口径）。</summary>
    public int Cost { get; }

    public bool IsXCost { get; }

    public bool IsAttack { get; }

    public int EstimatedDamage { get; }

    public bool GainsBlock { get; }

    public int EstimatedBlock { get; }

    /// <summary>
    /// 这张牌"只会给格挡"（没有伤害/抽牌/上状态等附带效果）。
    /// 只有这种牌在"敌人这回合不打人"时才算纯浪费 —— 带抽牌或上状态的格挡牌照常打。
    /// </summary>
    public bool IsPureBlockOnly { get; }
}

internal static class WakuuEnergyHoldPolicy
{
    /// <summary>
    /// 这张牌是否应该**留着不打**（把能量留给下回合）。
    /// <paramref name="reason"/> 用于日志锚点（`瓦库保留能量: reason=…`），也是实机验收的判据。
    /// </summary>
    public static bool ShouldHold(in WakuuHoldSituation situation, in WakuuHoldCard card, out string reason)
    {
        reason = string.Empty;
        if (situation.Retention == WakuuEnergyRetention.None)
        {
            return false;
        }

        // 0 费牌不消耗能量 ⇒ 与能量节奏无关（X 费不算：它会吃掉当前全部能量）。
        if (!card.IsXCost && card.Cost <= 0)
        {
            return false;
        }

        // ---- 佩尔之泪：至少留 1 点能量 --------------------------------------------------
        // 花完这 1 点就损失下回合的 +2 ⇒ 只有"能斩杀"或"不吃这口伤害会很疼"才值得。
        if ((situation.Retention & WakuuEnergyRetention.LeftoverBonus) != 0)
        {
            int remaining = card.IsXCost ? 0 : situation.Energy - card.Cost;
            if (remaining < 1 && !IsWorthBreakingEnergyReserve(situation, card))
            {
                reason = $"佩尔之泪:留1能量(花后={remaining})";
                return true;
            }
        }

        // ---- 冰淇淋：能量会留到下一回合 ⇒ 不为零价值效果花钱 ----------------------------
        if ((situation.Retention & WakuuEnergyRetention.CarriesOver) != 0)
        {
            if (card.IsAttack && card.EstimatedDamage <= 0)
            {
                reason = "冰淇淋:零伤害攻击";
                return true;
            }

            // 格挡每回合清零：敌人这回合不打人时，**纯格挡**牌打出去等于什么都没换到。
            // 带抽牌/上状态/伤害的格挡牌不在此列（那些效果本身有价值）。
            if (card.IsPureBlockOnly && card.EstimatedBlock > 0 && situation.IncomingDamage <= 0)
            {
                reason = "冰淇淋:无来袭伤害的格挡";
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 值得为它放弃"留 1 能量"的例外（用户口径：除非能打死剩下的怪，或者不用能量会受很多伤害）。
    /// </summary>
    private static bool IsWorthBreakingEnergyReserve(in WakuuHoldSituation situation, in WakuuHoldCard card)
    {
        // ① 能斩杀：这一下直接少一个威胁源，比下回合 +2 能量值。
        if (card.IsAttack
            && situation.WeakestEnemyEffectiveHp >= 0
            && card.EstimatedDamage >= situation.WeakestEnemyEffectiveHp)
        {
            return true;
        }

        // ② 不花这口能量会挨很多伤害：来袭伤害达到当前血的一半以上（或致死）。
        if (situation.IncomingDamage > 0)
        {
            bool lethal = situation.IncomingDamage >= situation.PlayerHp + situation.PlayerBlock;
            bool heavy = situation.IncomingDamage * 2 >= Math.Max(1, situation.PlayerHp);
            if (lethal || heavy)
            {
                return true;
            }
        }

        return false;
    }
}
