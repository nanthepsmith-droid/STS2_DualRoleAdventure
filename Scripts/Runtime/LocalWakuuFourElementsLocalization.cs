#nullable enable

using System;
using System.Collections.Generic;
using LocalMultiControl.Scripts.Models.Powers;
using LocalMultiControl.Scripts.Models.Relics;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;

namespace LocalMultiControl.Scripts.Runtime;

/// <summary>
/// 「四权之神」的本地化注入（与战灵召唤 / 瓦库的爹同款运行期 <c>MergeWith</c>；mod 不打包 loc 文件）。
///
/// 注入三张表：
/// <list type="bullet">
/// <item><c>relics</c>：遗物【四权之神】的 title / description / eventDescription / flavor；</item>
/// <item><c>powers</c>：三个不可见 buff（喜 / 怒 / 哀）的 title / description ——
///   BaseLib 启动时会扫全部 Power 取 title，缺键会 WARN 并返回垃圾串；</item>
/// <item><c>rest_site_ui</c>：休息处选项 <c>OPTION_LMC_FOUR_ELEMENTS.name/.description</c>
///   （<c>RestSiteOption.Title/Description</c> 是硬拼 key，表里没有就取不到值）。</item>
/// </list>
/// ⚠ 缺键会让 <c>LocString</c> 抛 <c>LocException</c> 冒穿渲染；注入时机 = mod 初始化 + `LocManager.Initialize` 后置
/// + 每次进局（见 <see cref="Patch.FourElementsContentPatch"/>）。
/// </summary>
internal static class LocalWakuuFourElementsLocalization
{
    internal const string RelicsTable = "relics";
    internal const string PowersTable = "powers";
    internal const string RestSiteTable = "rest_site_ui";

    /// <summary>
    /// 【哀】遗分体专属台词「…」在 <c>relics</c> 表里的键（2026-12-15 用户追加：哀分身单独失语）。
    /// ⚠ 必须注入：<c>LocString</c> 缺键会抛 <c>LocException</c>（取用处用 <c>LocString.Exists</c> 兜底）。
    /// </summary>
    internal const string SorrowLineKey = "LMC_FOUR_ELEMENTS_SORROW.line";

    private static bool _localeCallbackSubscribed;

    public static void Initialize()
    {
        LocManager? locManager = LocManager.Instance;
        if (locManager == null)
        {
            return;
        }

        InjectLocalization(locManager);
        if (_localeCallbackSubscribed)
        {
            return;
        }

        locManager.SubscribeToLocaleChange(InjectLocalization);
        _localeCallbackSubscribed = true;
    }

    private static void InjectLocalization()
    {
        LocManager? locManager = LocManager.Instance;
        if (locManager == null)
        {
            return;
        }

        InjectLocalization(locManager);
    }

    private static void InjectLocalization(LocManager locManager)
    {
        try
        {
            string relicEntry = ModelDb.GetId<LocalWakuuFourElementsRelic>().Entry;
            string decreeEntry = ModelDb.GetId<LocalWakuuPresidentialDecree>().Entry;
            locManager.GetTable(RelicsTable).MergeWith(new Dictionary<string, string>
            {
                [$"{relicEntry}.title"] = LocalModText.FourElementsRelicTitle,
                [$"{relicEntry}.description"] = LocalModText.FourElementsRelicDescription,
                [$"{relicEntry}.eventDescription"] = LocalModText.FourElementsRelicDescription,
                [$"{relicEntry}.flavor"] = LocalModText.FourElementsRelicFlavor,
                // 2026-12-15：带【哀】buff 的分身失语台词「…」（其余临时席位仍用战神的「唔」）。
                [SorrowLineKey] = LocalModText.FourElementsSorrowLine,
                // 2026-12-17：属性升满时发放的纯说明遗物【总统令】。
                [$"{decreeEntry}.title"] = LocalModText.FourElementsDecreeRelicTitle,
                [$"{decreeEntry}.description"] = LocalModText.FourElementsDecreeRelicDescription,
                [$"{decreeEntry}.eventDescription"] = LocalModText.FourElementsDecreeRelicDescription,
                [$"{decreeEntry}.flavor"] = LocalModText.FourElementsDecreeRelicFlavor,
            });

            locManager.GetTable(PowersTable).MergeWith(new Dictionary<string, string>
            {
                [$"{ModelDb.GetId<FourElementsJoyPower>().Entry}.title"] = LocalModText.FourElementsJoyPowerTitle,
                [$"{ModelDb.GetId<FourElementsJoyPower>().Entry}.description"] = LocalModText.FourElementsJoyPowerDescription,
                [$"{ModelDb.GetId<FourElementsWrathPower>().Entry}.title"] = LocalModText.FourElementsWrathPowerTitle,
                [$"{ModelDb.GetId<FourElementsWrathPower>().Entry}.description"] = LocalModText.FourElementsWrathPowerDescription,
                [$"{ModelDb.GetId<FourElementsSorrowPower>().Entry}.title"] = LocalModText.FourElementsSorrowPowerTitle,
                [$"{ModelDb.GetId<FourElementsSorrowPower>().Entry}.description"] = LocalModText.FourElementsSorrowPowerDescription,
                [$"{ModelDb.GetId<FourElementsCloneGuardPower>().Entry}.title"] = LocalModText.FourElementsCloneGuardPowerTitle,
                [$"{ModelDb.GetId<FourElementsCloneGuardPower>().Entry}.description"] = LocalModText.FourElementsCloneGuardPowerDescription,
                [$"{ModelDb.GetId<FourElementsMusicPower>().Entry}.title"] = LocalModText.FourElementsMusicPowerTitle,
                [$"{ModelDb.GetId<FourElementsMusicPower>().Entry}.description"] = LocalModText.FourElementsMusicPowerDescription,
                [$"{ModelDb.GetId<FourElementsBonusClonePower>().Entry}.title"] = LocalModText.FourElementsBonusClonePowerTitle,
                [$"{ModelDb.GetId<FourElementsBonusClonePower>().Entry}.description"] = LocalModText.FourElementsBonusClonePowerDescription,
            });

            string optionKeyPrefix = "OPTION_" + FourElementsRestOption.RestOptionId;
            string attributeKeyPrefix = "OPTION_" + FourElementsAttributeRestOption.RestOptionId;
            locManager.GetTable(RestSiteTable).MergeWith(new Dictionary<string, string>
            {
                [$"{optionKeyPrefix}.name"] = LocalModText.FourElementsRestOptionName,
                [$"{optionKeyPrefix}.description"] = LocalModText.FourElementsRestOptionDescription,
                [$"{attributeKeyPrefix}.name"] = LocalModText.FourElementsAttributeRestOptionName,
                [$"{attributeKeyPrefix}.description"] = LocalModText.FourElementsAttributeRestOptionDescription,
            });
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"[四权之神] 注入本地化失败: {exception.Message}");
        }
    }
}
