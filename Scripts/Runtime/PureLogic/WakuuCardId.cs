using System;

namespace LocalMultiControl.Scripts.Runtime;

/// <summary>
/// 卡牌 id 判定纯函数（从 LocalWakuuRestAutoChoice.IsBasicStrikeOrDefend 原样搬移）。
///
/// ⚠ **"名字里带打击/防御" ≠ "基础打击/防御"**（2026-11-28 实机 r412 的教训）：原版就有
/// `POMMEL_STRIKE`（剑柄打击，Common）/ `ULTIMATE_STRIKE`（Uncommon）/ `ULTIMATE_DEFEND`（Uncommon）
/// 这类正常牌，第三方 mod 更是随便命名。判"基础卡"一律用**带 rarity 的重载**（稀有度 = `Basic`），
/// 只有 id 的重载仅供"就是想知道名字里有没有这个词"的场合（没有稀有度上下文时）。
/// </summary>
internal static class WakuuCardId
{
    /// <summary>`CardRarity.Basic` 的枚举值（纯逻辑不依赖游戏枚举）。</summary>
    public const int RarityBasic = 1;

    /// <summary>
    /// 基础打击/防御识别（**带稀有度**）：id 含 STRIKE/DEFEND **且** 稀有度 = Basic。
    /// 这是判"基础卡"的**唯一正确入口**（各角色的 Strike/Defend 都是 Basic，而 PommelStrike 是 Common）。
    /// </summary>
    public static bool IsBasicStrikeOrDefendId(string id, int rarity)
    {
        if (id == null)
        {
            throw new ArgumentNullException(nameof(id));
        }

        return rarity == RarityBasic && (IsStrikeId(id) || IsDefendId(id));
    }

    /// <summary>基础打击：id 含 STRIKE 且稀有度 = Basic（排除 PommelStrike / UltimateStrike 这类正常牌）。</summary>
    public static bool IsBasicStrikeId(string? id, int rarity)
    {
        return rarity == RarityBasic && IsStrikeId(id);
    }

    /// <summary>基础防御：id 含 DEFEND 且稀有度 = Basic（排除 UltimateDefend 这类正常牌）。</summary>
    public static bool IsBasicDefendId(string? id, int rarity)
    {
        return rarity == RarityBasic && IsDefendId(id);
    }

    /// <summary>
    /// "名字里带 STRIKE/DEFEND"识别：卡 id 含 STRIKE/DEFEND（覆盖各角色变体与酒狐等 mod 命名）。
    ///
    /// ⚠ 它只是**子串匹配**，**不代表基础卡**（`PERFECTED_STRIKE` / `ULTIMATE_DEFEND` 都会命中）。
    /// 要判"基础打击/防御"请用 <see cref="IsBasicStrikeOrDefendId(string, int)"/>（它会校验稀有度 = Basic），
    /// 别在别处直接拿本方法当"是基础卡"用（2026-11-28 实机：瓦库把过渡牌当基础打击删了）。
    /// </summary>
    public static bool IsBasicStrikeOrDefendId(string id)
    {
        if (id == null)
        {
            throw new ArgumentNullException(nameof(id));
        }

        return IsStrikeId(id) || IsDefendId(id);
    }

    /// <summary>
    /// 「名字里带 STRIKE」的卡识别：id 含 STRIKE（各角色变体、多级打击）。null 返回 false。
    ///
    /// ⚠ 它只是**子串匹配**：`POMMEL_STRIKE`（剑柄打击）/ `SETUP_STRIKE` 这类正常攻击牌也会命中。
    /// 要判"基础打击"必须走 <see cref="WakuuPriorityPicking.ClassifyCard"/>（它还会校验稀有度 = Basic），
    /// 别在别处直接拿本方法当"是基础打击"用（2026-11-28 实机：瓦库把过渡牌当基础打击删了）。
    /// </summary>
    public static bool IsStrikeId(string? id)
    {
        return id != null && id.ToUpperInvariant().Contains("STRIKE", StringComparison.Ordinal);
    }

    /// <summary>
    /// 「名字里带 DEFEND」的卡识别：id 含 DEFEND（各角色变体、多级防御）。null 返回 false。
    /// ⚠ 同 <see cref="IsStrikeId"/>：判"基础防御"要走 `ClassifyCard`（稀有度 = Basic）。
    /// </summary>
    public static bool IsDefendId(string? id)
    {
        return id != null && id.ToUpperInvariant().Contains("DEFEND", StringComparison.Ordinal);
    }

    /// <summary>
    /// **会自己消失的诅咒**识别（r400，用户 2026-11-24 口径）：目前只有【愧疚】（`Guilty`，id `GUILTY`）
    /// —— 在牌组里待满 5 场战斗后由它自己 `RemoveFromDeck`。
    /// ⇒ 删牌时不该像普通诅咒那样优先烧掉这次删除机会（等价于白删），排到打击/防御之后。
    /// null 返回 false。
    /// </summary>
    public static bool IsSelfRemovingCurseId(string? id)
    {
        return id != null && id.ToUpperInvariant().Contains("GUILTY", StringComparison.Ordinal);
    }
}
