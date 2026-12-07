using System.Globalization;

namespace LocalMultiControl.Scripts.Runtime;

/// <summary>
/// 角色头顶「号位」标签的判据（2026-12-07，TODO §候选加法 D）：12 席时立绘相近、顶部玩家条又要来回看，
/// 给每个本地席位的立绘头顶挂一个小徽标，写 <c>P3</c>（真人）/ <c>B3</c>（瓦库），当前前台那席用金色。
///
/// <para>纯逻辑：这里只决定「这一席要不要挂」「文字是什么」；节点操作、颜色与摆位在
/// <c>LocalCombatVisualCompanionNode</c>。与放大镜/血条常显同批的纯视觉项，不碰任何战斗数据。</para>
///
/// <para>**为什么不挂临时席位**（战神 / 四权分身）：它们<b>不在会话席位表里</b>（<c>TryGetSlotIndex</c> 必 miss），
/// 而且是"同一角色多份"，头顶再叠一层 <c>?</c> 反而更乱；它们自己已有立绘压暗 / 顶部徽标区分。</para>
/// </summary>
internal static class SeatIndexLabelPolicy
{
    /// <summary>字号（像素）：12 席挤屏时太小看不见，太大盖住立绘与意图。</summary>
    internal const int FontSize = 20;

    /// <summary>描边宽度（像素）：压住立绘底色，亮/暗背景都读得出来。</summary>
    internal const int OutlineSize = 5;

    /// <summary>标签矩形宽（像素）：只放 <c>P12</c> / <c>B12</c> 这种短文本，居中排版。</summary>
    internal const float LabelWidth = 72f;

    /// <summary>标签矩形高（像素）。</summary>
    internal const float LabelHeight = 26f;

    /// <summary>标签底边距离 Hitbox 顶边的间隙（像素）：别和头顶的意图/图标贴在一起。</summary>
    internal const float GapAboveHitbox = 4f;

    /// <summary>
    /// 门禁：开关 + 本地多控 + 是本机会话席位 + 不是临时席位 + 这一场还活着。
    /// </summary>
    internal static bool ShouldShow(bool enabled, bool localMulti, bool isLocalSeat, bool isTemporarySeat, bool alive)
    {
        return enabled && localMulti && isLocalSeat && !isTemporarySeat && alive;
    }

    /// <summary>
    /// 标签文本：<c>P&lt;席位号&gt;</c>（真人）/ <c>B&lt;席位号&gt;</c>（瓦库），与顶部玩家条上的
    /// <c>Player N</c> / <c>Bot N</c> 同一套编号（1 起）；下标无效时返回空串（调用方据此隐藏）。
    /// </summary>
    internal static string ResolveText(int slotIndex, bool wakuuDriven)
    {
        if (slotIndex < 0)
        {
            return string.Empty;
        }

        return (wakuuDriven ? "B" : "P") + (slotIndex + 1).ToString(CultureInfo.InvariantCulture);
    }
}
