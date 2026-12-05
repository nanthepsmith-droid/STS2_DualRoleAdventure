#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using LocalMultiControl.Scripts.Models.Relics;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.RestSite;

namespace LocalMultiControl.Scripts.Runtime;

/// <summary>
/// 休息处选项【逆光】的注入入口（原名【四权裂生】，2026-12-05 用户改名；照抄
/// <c>HellwarSummonRuntime.TryInjectSplitSpiritOption</c> 的四条纪律）：
/// <list type="number">
/// <item>只在本地多控单副本会话里注入；</item>
/// <item>只给**真人席位**（瓦库 / 第三方席位不注入，否则会被 `LocalWakuuRestAutoChoice` 当第三方选项随机点掉）；</item>
/// <item>只有持有【四权之神】且没到计数上限时才注入；</item>
/// <item>图标必须在房间预加载**之前**注册（`LocalRestSiteOptionIcon.EnsureRegistered`）。</item>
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

        if (options.Any((option) => option is FourElementsRestOption))
        {
            return;
        }

        LocalWakuuFourElementsRelic? relic = player.Relics.OfType<LocalWakuuFourElementsRelic>().FirstOrDefault();
        if (relic == null)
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
}
