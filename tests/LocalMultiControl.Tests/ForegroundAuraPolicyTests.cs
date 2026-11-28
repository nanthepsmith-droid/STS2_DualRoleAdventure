using LocalMultiControl.Scripts.Runtime;
using NUnit.Framework;

namespace LocalMultiControl.Tests;

/// <summary>
/// 前台角色脚下光环的门禁与几何（r410，2026-11-28）。纯逻辑：只钉「显不显」与「画在哪」。
/// </summary>
[TestFixture]
public class ForegroundAuraPolicyTests
{
    [Test]
    public void 门禁_开关_本地多控_前台存活同时成立()
    {
        Assert.That(ForegroundAuraPolicy.ShouldShow(true, true, true, true), Is.True);
        Assert.That(ForegroundAuraPolicy.ShouldShow(false, true, true, true), Is.False, "开关关");
        Assert.That(ForegroundAuraPolicy.ShouldShow(true, false, true, true), Is.False, "非本地多控");
        Assert.That(ForegroundAuraPolicy.ShouldShow(true, true, false, true), Is.False, "没有前台席位");
        Assert.That(ForegroundAuraPolicy.ShouldShow(true, true, true, false), Is.False, "前台已死（离场）");
    }

    [Test]
    public void 环矩形_居中在包围盒底部并按包围盒宽度缩放()
    {
        ForegroundAuraPolicy.AuraRingRect rect =
            ForegroundAuraPolicy.ResolveRingRect(boundsX: 100f, boundsY: 200f, boundsWidth: 200f, boundsHeight: 300f);

        float expectedWidth = 200f * ForegroundAuraPolicy.WidthRatio;
        float expectedHeight = expectedWidth * ForegroundAuraPolicy.HeightRatio;
        float expectedCenterX = 100f + 100f;
        float expectedCenterY = 200f + 300f * ForegroundAuraPolicy.BottomRatio;

        Assert.That(rect.Width, Is.EqualTo(expectedWidth).Within(0.001f));
        Assert.That(rect.Height, Is.EqualTo(expectedHeight).Within(0.001f));
        Assert.That(rect.X + rect.Width * 0.5f, Is.EqualTo(expectedCenterX).Within(0.001f));
        Assert.That(rect.Y + rect.Height * 0.5f, Is.EqualTo(expectedCenterY).Within(0.001f));
    }

    [Test]
    public void 环矩形_宽度被上下限夹住()
    {
        ForegroundAuraPolicy.AuraRingRect tiny =
            ForegroundAuraPolicy.ResolveRingRect(0f, 0f, boundsWidth: 10f, boundsHeight: 10f);
        Assert.That(tiny.Width, Is.EqualTo(ForegroundAuraPolicy.MinRingWidth));

        ForegroundAuraPolicy.AuraRingRect huge =
            ForegroundAuraPolicy.ResolveRingRect(0f, 0f, boundsWidth: 5000f, boundsHeight: 5000f);
        Assert.That(huge.Width, Is.EqualTo(ForegroundAuraPolicy.MaxRingWidth));
    }
}
