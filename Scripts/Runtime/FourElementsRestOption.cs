#nullable enable

using System;
using System.Threading.Tasks;
using LocalMultiControl.Scripts.Models.Relics;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.RestSite;
using MegaCrit.Sts2.Core.Localization;

namespace LocalMultiControl.Scripts.Runtime;

/// <summary>
/// 「四权之神」休息处自定义选项：给持有者的【四权之神】遗物 **+1 次死亡触发**（上限 3）。
///
/// 与战灵召唤的【分裂精神】同源（同一个注入点 `RestSitePatch`、同一套图标注册纪律），
/// 但**不扣血、也不做"免费额外选项"** —— 它是"用掉这次休息"换一次保命机会，
/// 与回血 / 锻造形成取舍（否则每次休息白拿一次，死亡触发就没有代价了）。
///
/// 图标：借原版休息区图标（本项目没有 PCK，别覆写 `AssetPaths`，见 <see cref="LocalRestSiteOptionIcon"/>）。
/// </summary>
internal sealed class FourElementsRestOption : RestSiteOption
{
    /// <summary>选项 id：转成 rest_site_ui 的键 <c>OPTION_LMC_FOUR_ELEMENTS.name/.description</c>。</summary>
    internal const string RestOptionId = "LMC_FOUR_ELEMENTS";

    internal static string IconPath => LocalRestSiteOptionIcon.IconPathFor(RestOptionId);

    /// <summary>借用的原版图标（"分裂/自我"语义优先；退而求其次举重、休息）。</summary>
    private static readonly string[] BorrowedIconInnerPaths =
    {
        "ui/rest_site/option_clone.png",
        "ui/rest_site/option_lift.png",
        "ui/rest_site/option_heal.png",
    };

    public FourElementsRestOption(Player owner)
        : base(owner)
    {
    }

    public override string OptionId => RestOptionId;

    public override LocString Description
    {
        get
        {
            LocString description = new("rest_site_ui", $"OPTION_{RestOptionId}.description");
            description.Add("Charges", ResolveRelic()?.Charges.ToString() ?? "0");
            description.Add("Max", FourElementsPolicy.MaxCharges.ToString());
            return description;
        }
    }

    public override bool IsEnabled
    {
        get
        {
            EnsureIconRegistered();
            LocalWakuuFourElementsRelic? relic = ResolveRelic();
            return FourElementsPolicy.CanGainRestCharge(
                LocalWakuuAutopilotConfig.FourElements, relic?.Charges ?? 0);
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

            int before = relic.Charges;
            if (!FourElementsPolicy.CanGainRestCharge(true, before))
            {
                LocalMultiControlLogger.Info(
                    $"[四权之神] 休息处加次数已到上限: owner={Owner.NetId}, charges={before}/{FourElementsPolicy.MaxCharges}");
                return false;
            }

            relic.Charges = FourElementsPolicy.ResolveChargeAfterRest(before);
            LocalMultiControlLogger.Info(
                $"[四权之神] 休息处已增加死亡触发次数: owner={Owner.NetId}, "
                + $"charges={before}→{relic.Charges}/{FourElementsPolicy.MaxCharges}");

            await Task.CompletedTask;
            return true;
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn(
                $"[四权之神] 休息处加次数异常（选项未消费）: owner={Owner?.NetId}, error={exception}");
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
