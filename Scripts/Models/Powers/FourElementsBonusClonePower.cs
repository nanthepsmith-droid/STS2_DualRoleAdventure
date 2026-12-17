#nullable enable

using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.Models;

namespace LocalMultiControl.Scripts.Models.Powers;

/// <summary>
/// 四权之神 · 满档额外赠送的**白板遗分体**标记状态（2026-12-16 用户追加，状态名「昔想」）：
/// 属性份数打满 3/3 时多召出的第 5 只没有四色 buff，额外挂这一份**没有效果**的标记，
/// 免得玩家以为自己多出来一只没有 buff 的分身是 bug。
///
/// ⚠ 本身不挂任何 hook（纯标记）；不可见（无 PCK 拿不到图标）—— ArtPack 配了图后会放行显示。
/// </summary>
internal sealed class FourElementsBonusClonePower : PowerModel
{
    public override PowerType Type => PowerType.Buff;

    /// <summary>每只白板分身只带一份、纯开关。</summary>
    public override PowerStackType StackType => PowerStackType.Single;

    protected override bool IsVisibleInternal => false;

    public override bool ShouldPlayVfx => false;
}
