using System;

namespace LocalMultiControl.Scripts.Runtime;

/// <summary>
/// 卡牌 id 判定纯函数（从 LocalWakuuRestAutoChoice.IsBasicStrikeOrDefend 原样搬移）。
/// </summary>
internal static class WakuuCardId
{
    /// <summary>
    /// 基础打击/防御识别：卡 id 含 STRIKE/DEFEND（覆盖各角色变体与酒狐等 mod 命名）。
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
