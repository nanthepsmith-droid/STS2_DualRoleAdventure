#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using LocalMultiControl.Scripts.Models.Relics;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.RestSite;

namespace LocalMultiControl.Scripts.Runtime;

/// <summary>
/// 休息处选项的注入入口（照抄 <c>HellwarSummonRuntime.TryInjectSplitSpiritOption</c> 的四条纪律）：
/// <list type="number">
/// <item>只在本地多控单副本会话里注入；</item>
/// <item>只给**真人席位**（瓦库 / 第三方席位不注入，否则会被 `LocalWakuuRestAutoChoice` 当第三方选项随机点掉）；</item>
/// <item>只有持有【四权之神】且对应上限没满时才注入（两个选项各自判各自的）；</item>
/// <item>图标必须在房间预加载**之前**注册（`LocalRestSiteOptionIcon.EnsureRegistered`）。</item>
/// </list>
///
/// 2026-12-09 起有两个选项（各自独立，互不顶替）：
/// <list type="bullet">
/// <item>【逆光】（原名【四权裂生】）：死亡触发次数 +1（上限 3）；</item>
/// <item>【听元首演讲】：分身共享属性池 +1 份（上限 4）。</item>
/// </list>
/// </summary>
internal static class FourElementsRestOptionRuntime
{
    internal static void TryInjectOption(Player player, List<RestSiteOption> options)
    {
        if (player == null || options == null)
        {
            return;
        }

        if (!LocalSelfCoopContext.IsEnabled || !LocalSelfCoopContext.UseSingleAdventureMode)
        {
            return;
        }

        if (!LocalWakuuAutopilotConfig.FourElements)
        {
            return;
        }

        if (!LocalSelfCoopContext.IsLocalSessionSeat(player.NetId)
            || LocalWakuuRelicRuntime.IsVakuuFormMode(player))
        {
            return;
        }

        LocalWakuuFourElementsRelic? relic = player.Relics.OfType<LocalWakuuFourElementsRelic>().FirstOrDefault();
        if (relic == null)
        {
            return;
        }

        TryInjectChargeOption(player, relic, options);
        TryInjectAttributeOption(player, relic, options);
    }

    /// <summary>【逆光】：死亡触发次数 +1（上限 3）。</summary>
    private static void TryInjectChargeOption(
        Player player,
        LocalWakuuFourElementsRelic relic,
        List<RestSiteOption> options)
    {
        if (options.Any((option) => option is FourElementsRestOption))
        {
            return;
        }

        if (!FourElementsPolicy.CanGainRestCharge(true, relic.Charges))
        {
            LocalMultiControlLogger.Info(
                $"[四权之神] 计数已满，休息处不注入【逆光】: owner={player.NetId}, "
                + $"charges={relic.Charges}/{FourElementsPolicy.MaxCharges}");
            return;
        }

        FourElementsRestOption.EnsureIconRegistered();
        options.Add(new FourElementsRestOption(player));
        LocalMultiControlLogger.Info(
            $"[四权之神] 休息处已注入【逆光】选项（原名【四权裂生】）: owner={player.NetId}, "
            + $"charges={relic.Charges}/{FourElementsPolicy.MaxCharges}");
    }

    /// <summary>【听元首演讲】：分身共享属性池 +1 份（上限 4）。</summary>
    private static void TryInjectAttributeOption(
        Player player,
        LocalWakuuFourElementsRelic relic,
        List<RestSiteOption> options)
    {
        if (options.Any((option) => option is FourElementsAttributeRestOption))
        {
            return;
        }

        if (!FourElementsPolicy.CanGainRestShare(true, relic.AttributeShares))
        {
            LocalMultiControlLogger.Info(
                $"[四权之神] 属性份数已满，休息处不注入【听元首演讲】: owner={player.NetId}, "
                + $"shares={relic.AttributeShares}/{FourElementsPolicy.MaxAttributeShares}");
            return;
        }

        FourElementsAttributeRestOption.EnsureIconRegistered();
        options.Add(new FourElementsAttributeRestOption(player));
        LocalMultiControlLogger.Info(
            $"[四权之神] 休息处已注入【听元首演讲】选项: owner={player.NetId}, "
            + $"shares={relic.AttributeShares}/{FourElementsPolicy.MaxAttributeShares}");
    }
}
