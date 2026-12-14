using System;
using System.Collections.Generic;

namespace LocalMultiControl.Scripts.Runtime;

/// <summary>「从战斗牌堆里挑一张牌」的牌堆（与原版 `PileType` 一一对应，纯逻辑不依赖游戏枚举）。</summary>
internal enum WakuuPileSelectionPile
{
    Draw,
    Discard,
}

/// <summary>挑牌前的过滤条件（原版各卡 `CardSelectorPrefs` / `filter` 参数）。</summary>
internal enum WakuuPileSelectionFilter
{
    /// <summary>不筛类型，牌堆里任何一张都能选。</summary>
    Any = 0,

    /// <summary>只能选技能牌（秘密技法 / 秘密武器那类）。</summary>
    Skill,

    /// <summary>只能选攻击牌。</summary>
    Attack,

    /// <summary>只能选带 `CardTag.Shoot` 的牌（锁定）。</summary>
    ShootTag,
}

/// <summary>一张"从战斗牌堆选牌"的牌的描述（纯数据，可单测）。</summary>
internal readonly struct WakuuPileSelectionSpec
{
    public WakuuPileSelectionSpec(
        WakuuPileSelectionPile pile,
        WakuuPileSelectionFilter filter = WakuuPileSelectionFilter.Any,
        bool targetsAllyPile = false)
    {
        Pile = pile;
        Filter = filter;
        TargetsAllyPile = targetsAllyPile;
    }

    public WakuuPileSelectionPile Pile { get; }

    public WakuuPileSelectionFilter Filter { get; }

    /// <summary>选的是**队友**的牌堆（【指导】`Tutor.OnPlay` 用的是 `cardPlay.Target.Player` 的抽牌堆）。</summary>
    public bool TargetsAllyPile { get; }
}

/// <summary>
/// 「从指定牌堆选牌」的牌在牌堆为空时的口径（2026-12-13 r471 局登记，TODO §P2「托管少打"选空堆"的牌」）。
///
/// 背景：这类牌（【降灵】Seance / 【秘密技法】/【秘密武器】/【指导】/【许愿】/【冲锋！！】/【锁定】/【清淤】）
/// 的 `OnPlay` **只有**一次 <c>CardSelectCmd.FromCombatPile</c> + 对选中的牌做点事：
/// 牌堆空时选牌返回空集合 ⇒ 牌照扣、能量照花，**什么都不结算**（r471 局实证：
/// 【降灵】在抽牌堆已空时仍按 `score=60` 打出，之后 `Player 4097 chose cards []`）。
///
/// ⚠ 清单是**逐张核对 0.115 反编译源码**列出来的（`Core/Models/Cards/*.cs` 里 `FromCombatPile` 且
/// 除此之外没有任何结算的那批）。带伤害 / 格挡的牌（探寻打击 / 头槌 / 全息影像 / 宇宙冷漠 …）
/// **不能**进来 —— 牌堆空时它们的前半段照样生效；带"抽牌堆空就洗弃牌堆"兜底的（`KI_CHANT`）也不进来。
/// ⚠ 与 <c>HasHostedPlayableCards</c> 共用同一份判据（r422/r429 教训：任何"可出牌"过滤必须所有消费点同源）。
/// 认不出的第三方卡**一律照常打**，不猜机制。
/// </summary>
internal static class WakuuPileSelectionPolicy
{
    /// <summary>
    /// 已知的"只会从指定牌堆选牌"的牌（键 = `card.Id.Entry`，与本地化 / 日志同一套 id）。
    /// 第三方 mod 的同机制卡认出卡面机制前不加进来（宁可白打一张，也不要把有用的牌扣死）。
    /// </summary>
    private static readonly Dictionary<string, WakuuPileSelectionSpec> KnownCards = new(StringComparer.Ordinal)
    {
        // 【降灵】抽牌堆一张变成【灵魂】。
        ["SEANCE"] = new WakuuPileSelectionSpec(WakuuPileSelectionPile.Draw),

        // 【冲锋！！】抽牌堆两张变成随从。
        ["CHARGE"] = new WakuuPileSelectionSpec(WakuuPileSelectionPile.Draw),

        // 【秘密技法】从抽牌堆拿一张技能牌。
        ["SECRET_TECHNIQUE"] = new WakuuPileSelectionSpec(WakuuPileSelectionPile.Draw, WakuuPileSelectionFilter.Skill),

        // 【秘密武器】从抽牌堆拿一张攻击牌。
        ["SECRET_WEAPON"] = new WakuuPileSelectionSpec(WakuuPileSelectionPile.Draw, WakuuPileSelectionFilter.Attack),

        // 【许愿】从抽牌堆拿一张牌（0 费 + 消耗，牌堆空时打掉等于白烧一张）。
        ["WISH"] = new WakuuPileSelectionSpec(WakuuPileSelectionPile.Draw),

        // 【锁定】只拿抽牌堆里带 Shoot 标签的牌（没有射击牌时打出去什么都不结算）。
        ["LOCKED_IN"] = new WakuuPileSelectionSpec(WakuuPileSelectionPile.Draw, WakuuPileSelectionFilter.ShootTag),

        // 【指导】拿的是**队友**抽牌堆里的一张牌（多人限定）。
        ["TUTOR"] = new WakuuPileSelectionSpec(
            WakuuPileSelectionPile.Draw,
            WakuuPileSelectionFilter.Any,
            targetsAllyPile: true),

        // 【清淤】从弃牌堆拿牌回手。
        ["DREDGE"] = new WakuuPileSelectionSpec(WakuuPileSelectionPile.Discard),
    };

    /// <summary>这张牌是不是"从指定牌堆选牌"的那类（认不出 = false）。</summary>
    public static bool TryDescribe(string? entry, out WakuuPileSelectionSpec spec)
    {
        if (entry == null)
        {
            spec = default;
            return false;
        }

        return KnownCards.TryGetValue(entry, out spec);
    }

    /// <summary>牌堆里可选的牌为 0 ⇒ 打出去只会白花费用与这张牌。</summary>
    public static bool ShouldSkip(in WakuuPileSelectionSpec spec, int selectableCount)
    {
        return selectableCount <= 0;
    }

    /// <summary>日志用的被挡原因（空堆是"哪一种空"直接写在锚点里，判读时不用再猜）。</summary>
    public static string DescribeEmptyReason(in WakuuPileSelectionSpec spec)
    {
        string pile = spec.TargetsAllyPile
            ? "队友抽牌堆"
            : spec.Pile == WakuuPileSelectionPile.Draw ? "抽牌堆" : "弃牌堆";

        return spec.Filter switch
        {
            WakuuPileSelectionFilter.Skill => $"{pile}无技能牌",
            WakuuPileSelectionFilter.Attack => $"{pile}无攻击牌",
            WakuuPileSelectionFilter.ShootTag => $"{pile}无射击牌",
            _ => $"{pile}=0",
        };
    }
}
