#nullable enable

using System;
using System.Threading.Tasks;
using LocalMultiControl.Scripts.Models.Relics;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.RestSite;
using MegaCrit.Sts2.Core.Localization;

namespace LocalMultiControl.Scripts.Runtime;

/// <summary>
/// 「四权之神」休息处自定义选项【听元首演讲】：给持有者遗物的**本体共享属性池 +1 份**（上限 3 份）。
///
/// 2026-12-09 用户拍板：火堆加成是**本体共享一个池**（不是四个分身各自加），每份 +1 档；
/// 2026-12-10 实机改数值：分身血量 = 未强化 **1/6** → 1 份 1/3 → 2 份 1/2 → 3 份 **2/3**
/// （见 `FourElementsPolicy.CloneHpRatioSteps`）。
///
/// 与【逆光】（+1 死亡触发次数）同源：同一个注入点 `RestSitePatch`、同一套图标注册纪律、
/// 同样"用掉这次休息"换成长（不做免费额外选项）。
/// 图标：借原版休息区图标（本项目没有 PCK，别覆写 `AssetPaths`，见 <see cref="LocalRestSiteOptionIcon"/>）。
/// </summary>
internal sealed class FourElementsAttributeRestOption : RestSiteOption
{
    /// <summary>选项 id：转成 rest_site_ui 的键 <c>OPTION_LMC_FOUR_ELEMENTS_ATTR.name/.description</c>。</summary>
    internal const string RestOptionId = "LMC_FOUR_ELEMENTS_ATTR";

    internal static string IconPath => LocalRestSiteOptionIcon.IconPathFor(RestOptionId);

    /// <summary>借用的原版图标（"成长/强化"语义优先；退而求其次举重、克隆）。</summary>
    private static readonly string[] BorrowedIconInnerPaths =
    {
        "ui/rest_site/option_smith.png",
        "ui/rest_site/option_lift.png",
        "ui/rest_site/option_clone.png",
    };

    public FourElementsAttributeRestOption(Player owner)
        : base(owner)
    {
    }

    public override string OptionId => RestOptionId;

    public override LocString Description
    {
        get
        {
            LocString description = new("rest_site_ui", $"OPTION_{RestOptionId}.description");
            description.Add("Shares", ResolveRelic()?.AttributeShares.ToString() ?? "0");
            description.Add("MaxShares", FourElementsPolicy.MaxAttributeShares.ToString());
            return description;
        }
    }

    public override bool IsEnabled
    {
        get
        {
            EnsureIconRegistered();
            LocalWakuuFourElementsRelic? relic = ResolveRelic();
            return FourElementsPolicy.CanGainRestShare(
                LocalWakuuAutopilotConfig.FourElements, relic?.AttributeShares ?? 0);
        }
    }

    internal static void EnsureIconRegistered()
    {
        LocalRestSiteOptionIcon.EnsureRegistered(RestOptionId, BorrowedIconInnerPaths);
    }

    public override async Task<bool> OnSelect()
    {
        try
        {
            if (!LocalSelfCoopContext.IsEnabled || !LocalSelfCoopContext.UseSingleAdventureMode)
            {
                return false;
            }

            if (!LocalWakuuAutopilotConfig.FourElements)
            {
                return false;
            }

            LocalWakuuFourElementsRelic? relic = ResolveRelic();
            if (relic == null)
            {
                return false;
            }

            int before = relic.AttributeShares;
            if (!FourElementsPolicy.CanGainRestShare(true, before))
            {
                LocalMultiControlLogger.Info(
                    $"[四权之神] 休息处加属性份数已到上限: owner={Owner.NetId}, "
                    + $"shares={before}/{FourElementsPolicy.MaxAttributeShares}");
                return false;
            }

            relic.AttributeShares = FourElementsPolicy.ResolveShareAfterRest(before);
            LocalMultiControlLogger.Info(
                $"[四权之神] 休息处已增加分身属性份数: owner={Owner.NetId}, "
                + $"shares={before}→{relic.AttributeShares}/{FourElementsPolicy.MaxAttributeShares}, "
                + $"分身血量={FourElementsPolicy.ResolveCloneHp(Owner.Creature?.MaxHp ?? 0, relic.AttributeShares)}");

            // 2026-12-17 用户追加：属性份数升满（3/3）时给本体发遗物【总统令】（纯说明：可额外召唤一个遗分体）。
            await FourElementsDecree.EnsureGrantedAsync(Owner, relic, "[四权之神]");

            await Task.CompletedTask;
            return true;
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn(
                $"[四权之神] 休息处加属性份数异常（选项未消费）: owner={Owner?.NetId}, error={exception}");
            return false;
        }
    }

    private LocalWakuuFourElementsRelic? ResolveRelic()
    {
        try
        {
            foreach (var relic in Owner?.Relics ?? Array.Empty<MegaCrit.Sts2.Core.Models.RelicModel>())
            {
                if (relic is LocalWakuuFourElementsRelic fourElements)
                {
                    return fourElements;
                }
            }
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"[四权之神] 读取遗物失败: owner={Owner?.NetId}, {exception.Message}");
        }

        return null;
    }
}
