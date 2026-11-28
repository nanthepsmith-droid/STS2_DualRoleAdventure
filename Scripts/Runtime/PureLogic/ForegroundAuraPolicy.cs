using System;

namespace LocalMultiControl.Scripts.Runtime;

/// <summary>
/// 前台角色脚下光环的布局/门禁判据（r410，2026-11-28）。纯逻辑：可单测，不碰节点。
///
/// <para>上游 v1.34 的 <c>showActiveCharacterMarker</c> 同款做法 —— 原版那条白色悬停描边画在 Spine 场景的
/// shader 里，C# 改不到，所以只能自绘。这里只决定「显不显」与「环画在哪个矩形里」，
/// 节点操作在 <c>LocalForegroundAuraUi</c>。</para>
/// </summary>
internal static class ForegroundAuraPolicy
{
    /// <summary>环的最小/最大宽度（像素）：太小看不出、太大盖住邻座。</summary>
    internal const float MinRingWidth = 36f;

    internal const float MaxRingWidth = 190f;

    /// <summary>环高 / 环宽 —— 脚下椭圆（俯视角度）。</summary>
    internal const float HeightRatio = 0.32f;

    /// <summary>相对生物包围盒宽度的占比（留一点边，避免和相邻席位粘连）。</summary>
    internal const float WidthRatio = 0.92f;

    /// <summary>环中心相对包围盒底边的位置（0.5 = 底边附近；略往上收一点，看起来在脚下）。</summary>
    internal const float BottomRatio = 0.97f;

    /// <summary>门禁：开关 + 本地多控 + 有前台席位 + 该席位还活着。</summary>
    internal static bool ShouldShow(bool enabled, bool localMulti, bool hasForeground, bool alive)
    {
        return enabled && localMulti && hasForeground && alive;
    }

    /// <summary>
    /// 把「生物包围盒」（全局坐标）换算成环的矩形（全局坐标）。
    /// 包围盒来源 = <c>NCreature.Hitbox</c>（原版就是按它摆选择框与血条的）。
    /// </summary>
    internal static AuraRingRect ResolveRingRect(float boundsX, float boundsY, float boundsWidth, float boundsHeight)
    {
        float width = Math.Clamp(boundsWidth * WidthRatio, MinRingWidth, MaxRingWidth);
        float height = width * HeightRatio;

        float centerX = boundsX + boundsWidth * 0.5f;
        float centerY = boundsY + boundsHeight * BottomRatio;

        return new AuraRingRect(centerX - width * 0.5f, centerY - height * 0.5f, width, height);
    }

    /// <summary>环的矩形（全局坐标，左上角 + 尺寸）。</summary>
    internal readonly struct AuraRingRect
    {
        internal AuraRingRect(float x, float y, float width, float height)
        {
            X = x;
            Y = y;
            Width = width;
            Height = height;
        }

        internal float X { get; }

        internal float Y { get; }

        internal float Width { get; }

        internal float Height { get; }
    }
}
