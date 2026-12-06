using System.Collections.Generic;
using LocalMultiControl.Scripts.Runtime;
using NUnit.Framework;

namespace LocalMultiControl.Tests;

/// <summary>
/// 目标选择纯函数测试（§18.2.6「目标选择升级」，2026-09-20）。
///
/// 要钉死的语义：**可击杀优先 → 否则有效血量最低（集火）→ 并列取最左**。
/// 旧行为是"第一个可打敌人"，会让伤害平摊、谁也打不死（§21.4.2 #6）。
/// </summary>
[TestFixture]
public class WakuuTargetPickingTests
{
    [Test]
    public void 空敌人列表_返回负一()
    {
        Assert.Multiple(() =>
        {
            Assert.That(WakuuTargetPicking.PickEnemyIndex(new List<int>(), 10), Is.EqualTo(-1));
            Assert.That(WakuuTargetPicking.PickEnemyIndex(null!, 10), Is.EqualTo(-1));
        });
    }

    [Test]
    public void 能击杀时优先可击杀的敌人_按战斗顺序取最左()
    {
        // 有效血量：30 / 5 / 40；伤害 10 ⇒ 只有第 2 个（下标 1）能一次打死
        List<int> effective = new() { 30, 5, 40 };

        Assert.That(WakuuTargetPicking.PickEnemyIndex(effective, 10), Is.EqualTo(1));
    }

    [Test]
    public void 多个都能击杀时_取战斗顺序最靠前的那个()
    {
        List<int> effective = new() { 40, 8, 3 };

        Assert.That(WakuuTargetPicking.PickEnemyIndex(effective, 10), Is.EqualTo(1));
    }

    [Test]
    public void 都打不死时_集火有效血量最低的敌人()
    {
        List<int> effective = new() { 30, 12, 40 };

        Assert.That(WakuuTargetPicking.PickEnemyIndex(effective, 5), Is.EqualTo(1));
    }

    [Test]
    public void 有效血量并列时_取最左()
    {
        List<int> effective = new() { 20, 20, 35 };

        Assert.That(WakuuTargetPicking.PickEnemyIndex(effective, 0), Is.EqualTo(0));
    }

    [Test]
    public void 单个敌人_恒返回零()
    {
        Assert.Multiple(() =>
        {
            Assert.That(WakuuTargetPicking.PickEnemyIndex(new List<int> { 99 }, 1), Is.EqualTo(0));
            Assert.That(WakuuTargetPicking.PickEnemyIndex(new List<int> { 0 }, 0), Is.EqualTo(0));
        });
    }

    [Test]
    public void 有效血量为零的敌人_视同可击杀()
    {
        // 有效血量 0（血量已被格挡吃光）⇒ 任何伤害都能收掉，优先于点它
        List<int> effective = new() { 25, 0 };

        Assert.That(WakuuTargetPicking.PickEnemyIndex(effective, 0), Is.EqualTo(1));
    }

    [Test]
    public void 伤害为零且全满血_仍返回最左而非负一()
    {
        List<int> effective = new() { 10, 20 };

        Assert.That(WakuuTargetPicking.PickEnemyIndex(effective, 0), Is.EqualTo(0));
    }

    // ------------------------------------------------------------------
    // 2026-12-02 用户点名 C：【主宰】按目标**当前**易伤层数挑收益最大的那个
    // （原版 `Dominate.OnPlay`：先给目标 1 层易伤，再按目标当前易伤层数给自己加力量）
    // 同层沿用既有集火原则：有效血量最低 → 战斗顺序更靠前。
    // ------------------------------------------------------------------

    [Test]
    public void 主宰_易伤层数最多的优先()
    {
        int index = WakuuTargetPicking.PickMaxStacksIndex(
            stackAmounts: new List<int> { 0, 3, 1 },
            enemyEffectiveHp: new List<int> { 5, 40, 10 });

        Assert.That(index, Is.EqualTo(1));
    }

    [Test]
    public void 主宰_同层时取有效血量最低的()
    {
        int index = WakuuTargetPicking.PickMaxStacksIndex(
            stackAmounts: new List<int> { 2, 2, 1 },
            enemyEffectiveHp: new List<int> { 30, 8, 1 });

        Assert.That(index, Is.EqualTo(1));
    }

    [Test]
    public void 主宰_同层同血时取战斗顺序靠前的()
    {
        int index = WakuuTargetPicking.PickMaxStacksIndex(
            stackAmounts: new List<int> { 1, 1 },
            enemyEffectiveHp: new List<int> { 12, 12 });

        Assert.That(index, Is.EqualTo(0));
    }

    [Test]
    public void 主宰_空表返回负一()
    {
        Assert.That(
            WakuuTargetPicking.PickMaxStacksIndex(new List<int>(), new List<int>()),
            Is.EqualTo(-1));
    }

    // ------------------------------------------------------------------
    // 2026-12-02 用户点名 B：吃扎穿的牌优先指向"被自己的箭扎穿"的敌人
    // （权重越大越好：普通牌 = 身上自己的箭数；【史诗取回】= 离拔箭越近越大；-1 = 没被扎穿）
    // ------------------------------------------------------------------

    [Test]
    public void 扎穿目标_自己的箭最多的优先()
    {
        int index = WakuuTargetPicking.PickImpaledTargetIndex(
            impaleWeights: new List<int> { -1, 2, 1 },
            enemyEffectiveHp: new List<int> { 3, 40, 5 });

        Assert.That(index, Is.EqualTo(1));
    }

    [Test]
    public void 扎穿目标_没被自己扎穿的敌人不参与()
    {
        int index = WakuuTargetPicking.PickImpaledTargetIndex(
            impaleWeights: new List<int> { -1, -1, 1 },
            enemyEffectiveHp: new List<int> { 2, 3, 50 });

        Assert.That(index, Is.EqualTo(2));
    }

    [Test]
    public void 扎穿目标_同权重时取有效血量最低的()
    {
        int index = WakuuTargetPicking.PickImpaledTargetIndex(
            impaleWeights: new List<int> { 1, 1 },
            enemyEffectiveHp: new List<int> { 30, 8 });

        Assert.That(index, Is.EqualTo(1));
    }

    [Test]
    public void 扎穿目标_一个都没有时返回负一()
    {
        Assert.That(
            WakuuTargetPicking.PickImpaledTargetIndex(
                new List<int> { -1, -1 },
                new List<int> { 5, 6 }),
            Is.EqualTo(-1));
    }

    // ------------------------------------------------------------------
    // r453 方案 A1：每个敌人各自一份伤害估值（目标带易伤 ⇒ 同一张牌打出更高伤害）
    // ------------------------------------------------------------------

    [Test]
    public void 逐敌伤害_易伤目标现在能斩杀_优先进攻它()
    {
        // 有效血量 30 / 12；基础伤害 10。只有第 2 个带易伤 ⇒ 对它 15 能杀。
        int index = WakuuTargetPicking.PickEnemyIndex(
            enemyEffectiveHp: new List<int> { 30, 12 },
            estimatedDamages: new List<int> { 10, 15 });

        Assert.That(index, Is.EqualTo(1));
    }

    [Test]
    public void 逐敌伤害_都打不死时仍集火有效血量最低的()
    {
        int index = WakuuTargetPicking.PickEnemyIndex(
            enemyEffectiveHp: new List<int> { 30, 12, 40 },
            estimatedDamages: new List<int> { 5, 5, 5 });

        Assert.That(index, Is.EqualTo(1));
    }

    [Test]
    public void 逐敌伤害_伤害表短于血量表时按零伤害处理不抛()
    {
        // 只有第 1 个敌人有伤害估值（10，打不死 30）；第 2 个缺估值 ⇒ 按 0 处理，也打不死 5
        // ⇒ 回落到集火：有效血量最低的仍是第 2 个。
        int index = WakuuTargetPicking.PickEnemyIndex(
            enemyEffectiveHp: new List<int> { 30, 5 },
            estimatedDamages: new List<int> { 10 });

        Assert.That(index, Is.EqualTo(1));
    }

    [Test]
    public void 逐敌伤害_空表返回负一()
    {
        Assert.Multiple(() =>
        {
            Assert.That(
                WakuuTargetPicking.PickEnemyIndex(new List<int>(), new List<int>()),
                Is.EqualTo(-1));
            Assert.That(
                WakuuTargetPicking.PickEnemyIndex(null!, new List<int> { 1 }),
                Is.EqualTo(-1));
        });
    }
}
