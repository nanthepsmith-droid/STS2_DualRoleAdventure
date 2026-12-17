#nullable enable

using MegaCrit.Sts2.Core.Entities.Relics;
using MegaCrit.Sts2.Core.Models;

namespace LocalMultiControl.Scripts.Models.Relics;

/// <summary>
/// 【总统令】—— 2026-12-17 用户追加：遗物【至今犹存的四权之神】**属性份数升满（3/3）**时发给本体的
/// **纯说明型遗物**（没有任何主动效果，也不进任何遗物池）：
/// 描述告诉玩家「属性已升满，现在可以额外召唤一个遗分体（满档额外赠送的那只无 buff 白板，标记【昔想】）」。
///
/// 发放点：休息处【听元首演讲】把属性份数加到满档时（<see cref="Runtime.FourElementsDecree.EnsureGrantedAsync"/>）；
/// 进局/读档时若存档里已经满档但缺这件遗物，也会补发（旧存档兼容）。
/// 图标：借原版遗物【皇家印章 RoyalStamp】（本项目没有 PCK；ArtPack 未配图时同样回退它）。
/// </summary>
internal sealed class LocalWakuuPresidentialDecree : RelicModel
{
    public override RelicRarity Rarity => RelicRarity.Event;

    /// <summary>借原版【皇家印章】图标（`royal_stamp`）。</summary>
    protected override string IconBaseName => "royal_stamp";

    /// <summary>纯说明遗物，不显示计数。</summary>
    public override bool ShowCounter => false;
}
