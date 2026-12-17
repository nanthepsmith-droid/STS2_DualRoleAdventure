#nullable enable

using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.Models;

namespace LocalMultiControl.Scripts.Models.Powers;

/// <summary>
/// 四色 buff · **乐** 的**标记状态**（2026-12-16 用户追加）：
/// 乐的效果仍是召唤时挂原版【再生 RegenPower 4】，但原版再生图标看不出这是【乐】⇒ 额外挂这一份
/// **没有效果**的独立状态，状态栏显示「四权·乐」并说明"被召唤时获得 4 再生"。
///
/// ⚠ 本身不挂任何 hook（纯标记）；不可见（无 PCK 拿不到图标）—— ArtPack 配了图后会放行显示。
/// </summary>
internal sealed class FourElementsMusicPower : PowerModel
{
    public override PowerType Type => PowerType.Buff;

    /// <summary>每个分身只带一份、纯开关，不叠层。</summary>
    public override PowerStackType StackType => PowerStackType.Single;

    protected override bool IsVisibleInternal => false;

    public override bool ShouldPlayVfx => false;
}
