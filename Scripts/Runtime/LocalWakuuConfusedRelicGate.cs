using System;
using System.Collections.Generic;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.Models;

namespace LocalMultiControl.Scripts.Runtime;

/// <summary>
/// 「混乱类遗物」取舍判据的运行层入口（纯逻辑见 <see cref="WakuuConfusedRelicPolicy"/>）。
///
/// <para><b>覆盖面</b>（用户口径 2026-12-01：凡是瓦库"考虑"这两件遗物的入口都要过这道闸）：</para>
/// <item>① 事件选项 —— 先古之民（Darv）等把遗物做成选项的事件，按 <c>EventOption.Relic</c> 判定；</item>
/// <item>② 商店遗物 —— 瓦库自动买遗物时的候选（含第三方往商店里塞的异蛇之眼？？？）；</item>
/// <item>③ 遗物奖励 —— 战后合并奖励屏 / 事件自定义奖励的自动领取。</item>
///
/// <para><b>刻意不管的地方</b>：真人自己点选（遗物三选一 UI、真人买店、真人领奖励）不拦 ——
/// 本判据只约束"瓦库托管"，真人的决定权优先。也不拦第三方直接 <c>RelicCmd.Obtain</c> 硬塞的遗物
/// （那是别人的显式授予，不是我们的取舍）。</para>
///
/// <para>每次判定都打一条 INFO（含均值、计费张数、结论），便于实机核对"到底按什么算的"。</para>
/// </summary>
internal static class LocalWakuuConfusedRelicGate
{
    /// <summary>
    /// 这件遗物对这位瓦库要不要进入候选。<paramref name="relicEntry"/> 非混乱类时恒 true（零成本放行，
    /// 不打日志）。<paramref name="site"/> 只用于日志定位入口。
    /// </summary>
    internal static bool ShouldConsiderRelic(Player? player, string? relicEntry, string site)
    {
        if (!WakuuConfusedRelicPolicy.IsConfusingRelic(relicEntry))
        {
            return true;
        }

        WakuuRelicCostCurve curve = WakuuConfusedRelicPolicy.EvaluateCostCurve(ReadDeckCostSamples(player));
        bool consider = WakuuConfusedRelicPolicy.ShouldConsider(relicEntry, curve);
        LocalMultiControlLogger.Info(
            $"瓦库蛇眼判据: site={site}, player={player?.NetId.ToString() ?? "?"}, relic={relicEntry}, "
            + $"卡组平均费用={curve.Average:F2}, 门槛={WakuuConfusedRelicPolicy.MinAverageEnergyCost:F2}, "
            + $"计费张数={curve.Counted}, X费={curve.XCostCards}, 不可打={curve.UnplayableCards}, "
            + $"结论={(consider ? "可拿" : "不拿(卡组太便宜)")}");
        return consider;
    }

    /// <summary>
    /// 事件选项是否进入候选：选项带 <c>Relic</c> 时按该遗物判定，否则一律放行。
    /// 事件里"随机给一件遗物"这类选项拿不到具体 id，保持放行（判不了就不拦）。
    /// </summary>
    internal static bool ShouldConsiderEventOption(Player? player, EventOption option)
    {
        return ShouldConsiderRelic(player, ReadOptionRelicEntry(option), "事件选项");
    }

    private static string? ReadOptionRelicEntry(EventOption option)
    {
        try
        {
            return option?.Relic?.Id?.Entry;
        }
        catch (Exception)
        {
            // 第三方选项的 Relic 属性异常 ⇒ 当作"判不了"，放行。
            return null;
        }
    }

    /// <summary>把瓦库的卡组翻译成纯逻辑需要的费用样本（任何一步异常都跳过该牌，绝不抛）。</summary>
    private static List<WakuuRelicCostSample> ReadDeckCostSamples(Player? player)
    {
        List<WakuuRelicCostSample> samples = new();
        if (player == null)
        {
            return samples;
        }

        try
        {
            foreach (CardModel card in player.Deck.Cards)
            {
                if (card == null)
                {
                    continue;
                }

                try
                {
                    bool isXCost = card.EnergyCost.CostsX;
                    // CostModifiers.None = 印在牌面上的当前费用（含升级带来的永久减费），
                    // 不动战斗内的临时改费 —— 这条判据在战斗外/战斗内都要给出同一个答案。
                    int cost = isXCost ? 0 : card.EnergyCost.GetWithModifiers(CostModifiers.None);
                    samples.Add(new WakuuRelicCostSample(cost, isXCost));
                }
                catch (Exception)
                {
                    // 第三方卡的 EnergyCost 读不出来（懒创建失败等）⇒ 跳过这张，不影响整体均值口径。
                }
            }
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"瓦库蛇眼判据读取卡组失败（按空卡组处理，结论=不拿）: {exception.Message}");
        }

        return samples;
    }
}
