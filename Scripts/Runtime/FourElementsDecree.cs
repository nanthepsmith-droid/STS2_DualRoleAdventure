#nullable enable

using System;
using System.Linq;
using System.Threading.Tasks;
using LocalMultiControl.Scripts.Models.Relics;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Saves;

namespace LocalMultiControl.Scripts.Runtime;

/// <summary>
/// 遗物【总统令】的发放逻辑（2026-12-17 用户追加）：
/// 【至今犹存的四权之神】属性份数**升满（3/3）**后发给本体一件纯说明遗物，
/// 描述告诉玩家可以额外召唤一个遗分体（即满档额外赠送的那只无 buff 白板，标记【昔想】）。
///
/// 发放点：
/// <list type="number">
/// <item>休息处【听元首演讲】把属性份数加到满档时（<see cref="FourElementsAttributeRestOption.OnSelect"/>）；</item>
/// <item>进局 / 读档时若已满档但缺这件遗物（旧存档兼容，<c>GrantFourElementsRelicAsync</c> 里顺带补齐）。</item>
/// </list>
/// 幂等：已有【总统令】就直接返回；没满档不发放。发放走 `AddRelicInternal`（不用 `RelicCmd.Obtain`，
/// 避免触发选择器 / 奖励界面，与其它自制遗物同一口径），并补调 `AfterObtained()`。
/// </summary>
internal static class FourElementsDecree
{
    /// <summary>是否应该持有【总统令】（= 属性份数满档，口径唯一来源 <see cref="FourElementsPolicy.IsFullAttributeShares"/>）。</summary>
    internal static bool ShouldHold(int attributeShares)
        => FourElementsPolicy.IsFullAttributeShares(attributeShares);

    /// <summary>该玩家是否已经持有【总统令】。</summary>
    internal static bool HasDecree(Player? owner)
    {
        if (owner == null)
        {
            return false;
        }

        try
        {
            return owner.Relics.Any((relic) => relic is LocalWakuuPresidentialDecree);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// 属性份数满档时确保本体持有【总统令】；返回本次是否真的新发放了一件（幂等，失败只 WARN 不抛）。
    /// </summary>
    internal static async Task<bool> EnsureGrantedAsync(
        Player? owner,
        LocalWakuuFourElementsRelic? relic,
        string tag)
    {
        if (!LocalWakuuAutopilotConfig.FourElements || owner == null || relic == null)
        {
            return false;
        }

        int shares = relic.AttributeShares;
        if (!ShouldHold(shares))
        {
            return false;
        }

        if (HasDecree(owner))
        {
            return false;
        }

        try
        {
            RelicModel granted = ModelDb.Relic<LocalWakuuPresidentialDecree>().ToMutable();
            granted.FloorAddedToDeck = Math.Max(1, owner.RunState.TotalFloor);
            owner.AddRelicInternal(granted);
            try
            {
                SaveManager.Instance?.MarkRelicAsSeen(granted);
            }
            catch (Exception)
            {
                // 图鉴登记失败不影响发放
            }

            await granted.AfterObtained();
            LocalMultiControlLogger.Info(
                $"{tag} 属性份数已升满（{shares}/{FourElementsPolicy.MaxAttributeShares}），"
                + $"已发放遗物【总统令】（可额外召唤一个遗分体）: owner={owner.NetId}, relic={granted.Id.Entry}");
            return true;
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn(
                $"{tag} 发放遗物【总统令】失败（已忽略，不影响属性份数）: owner={owner.NetId}, error={exception.Message}");
            return false;
        }
    }
}
