using LocalMultiControl.Scripts.Models.Powers;
using LocalMultiControl.Scripts.Runtime;
using NUnit.Framework;

namespace LocalMultiControl.Tests;

/// <summary>
/// 「四权之神」（2026-12-04 用户拍板：只实装"死亡爆 4 个分身"）纯逻辑用例：
/// 分身血量（2026-12-10 起 = 1/6 → 1/3 → 1/2 → 2/3 成长）/ 战后回馈（1/4）/ 保命回血 / 计数上限 /
/// 死亡拦截判据 / 【喜】手牌上限 / 【哀】选牌（Transform 档取最平庸的一张）。
/// </summary>
[TestFixture]
public class FourElementsPolicyTests
{
    [Test]
    public void 保命回血是两成且最少一点()
    {
        Assert.Multiple(() =>
        {
            Assert.That(FourElementsPolicy.RescueHealPercent, Is.EqualTo(20), "2026-12-04 改口径：50% 太强");
            Assert.That(FourElementsPolicy.ResolveRescueHeal(80), Is.EqualTo(16));
            Assert.That(FourElementsPolicy.ResolveRescueHeal(81), Is.EqualTo(16), "向下取整");
            Assert.That(FourElementsPolicy.ResolveRescueHeal(3), Is.EqualTo(1), "最少 1 点");
            Assert.That(FourElementsPolicy.ResolveRescueHeal(1), Is.EqualTo(1));
            Assert.That(FourElementsPolicy.ResolveRescueHeal(0), Is.EqualTo(1));
        });
    }

    [Test]
    public void 触发时本体和分身各一层无实体()
    {
        Assert.That(
            FourElementsPolicy.RescueIntangibleLayers,
            Is.EqualTo(1),
            "2026-12-05 用户口径：触发时就 1 层；敌方回合中途拿到、本回合结束被扣光是原版设计，不补偿");
    }

    [Test]
    public void 分身只补剩余空位且总数不超过玩家人数上限()
    {
        Assert.Multiple(() =>
        {
            Assert.That(FourElementsPolicy.MaxCombatClones, Is.EqualTo(12), "= 本 mod 的本地多控人数上限（原版 4 已扩到 12）");
            Assert.That(FourElementsPolicy.ResolveSpawnCount(0, 0), Is.EqualTo(4), "一次最多爆 4 个（四色 buff 各一个）");
            Assert.That(FourElementsPolicy.ResolveSpawnCount(1, 0), Is.EqualTo(4), "空位 ≥4 时仍按满编 4 个");
            Assert.That(FourElementsPolicy.ResolveSpawnCount(8, 0), Is.EqualTo(4), "12-8=4");
            Assert.That(FourElementsPolicy.ResolveSpawnCount(9, 0), Is.EqualTo(3), "只补剩余空位");
            Assert.That(FourElementsPolicy.ResolveSpawnCount(10, 0), Is.EqualTo(2));
            Assert.That(FourElementsPolicy.ResolveSpawnCount(11, 0), Is.EqualTo(1));
            Assert.That(FourElementsPolicy.ResolveSpawnCount(12, 0), Is.EqualTo(0), "满了不召唤");
            Assert.That(FourElementsPolicy.ResolveSpawnCount(13, 0), Is.EqualTo(0), "异常输入也不越上限");
            Assert.That(FourElementsPolicy.ResolveSpawnCount(-3, 0), Is.EqualTo(4), "异常输入收在满编");
        });
    }

    [Test]
    public void 属性满档时额外多一只无buff白板()
    {
        // 2026-12-15 用户追加：属性份数打满 3/3 时，在 4 只四色分身之外再多 1 只白板。
        Assert.Multiple(() =>
        {
            Assert.That(FourElementsPolicy.FullSharesBonusCloneCount, Is.EqualTo(1));
            Assert.That(FourElementsPolicy.IsFullAttributeShares(0), Is.False);
            Assert.That(FourElementsPolicy.IsFullAttributeShares(2), Is.False);
            Assert.That(FourElementsPolicy.IsFullAttributeShares(3), Is.True, "3/3 = 满档");
            Assert.That(FourElementsPolicy.IsFullAttributeShares(9), Is.True, "越界按满档算");

            Assert.That(FourElementsPolicy.ResolveDesiredSpawnCount(0), Is.EqualTo(4));
            Assert.That(FourElementsPolicy.ResolveDesiredSpawnCount(2), Is.EqualTo(4));
            Assert.That(FourElementsPolicy.ResolveDesiredSpawnCount(3), Is.EqualTo(5), "满档期望总数 4+1");

            Assert.That(FourElementsPolicy.ResolveSpawnCount(0, 3), Is.EqualTo(5), "空位够 ⇒ 4 带 buff + 1 白板");
            Assert.That(FourElementsPolicy.ResolveSpawnCount(7, 3), Is.EqualTo(5), "12-7=5 刚好 5 只");
            Assert.That(FourElementsPolicy.ResolveSpawnCount(8, 3), Is.EqualTo(4), "只剩 4 个空位 ⇒ 先保 4 只带 buff、白板不占位");
            Assert.That(FourElementsPolicy.ResolveSpawnCount(9, 3), Is.EqualTo(3), "空位不足 ⇒ 只补带 buff 的前 N 只");
            Assert.That(FourElementsPolicy.ResolveSpawnCount(12, 3), Is.EqualTo(0), "满员不召唤");
            Assert.That(FourElementsPolicy.ResolveSpawnCount(0, 2), Is.EqualTo(4), "未满档不多给");

            Assert.That(FourElementsPolicy.ResolveCloneBuff(1, 3), Is.EqualTo(FourElementsBuffKind.Joy));
            Assert.That(FourElementsPolicy.ResolveCloneBuff(3, 3), Is.EqualTo(FourElementsBuffKind.Sorrow));
            Assert.That(FourElementsPolicy.ResolveCloneBuff(4, 3), Is.EqualTo(FourElementsBuffKind.Music));
            Assert.That(FourElementsPolicy.ResolveCloneBuff(5, 3), Is.Null, "满档第 5 只 = 无 buff 白板");
            Assert.That(FourElementsPolicy.ResolveCloneBuff(5, 2), Is.EqualTo(FourElementsBuffKind.Music),
                "未满档不会生成第 5 只（防御性仍给第 4 种，不为 null）");
        });
    }

    [Test]
    public void 日志里的白板buff描述为无()
    {
        Assert.Multiple(() =>
        {
            Assert.That(FourElementsCloneFactory.DescribeBuff(null), Is.EqualTo("无"));
            Assert.That(FourElementsCloneFactory.DescribeBuff(FourElementsBuffKind.Sorrow), Does.Contain("哀"));
        });
    }

    [Test]
    public void 属性升满时才发放总统令()
    {
        // 2026-12-17 用户追加：升满级（属性份数 3/3）时给玩家发纯说明遗物【总统令】。
        Assert.Multiple(() =>
        {
            Assert.That(FourElementsDecree.ShouldHold(0), Is.False);
            Assert.That(FourElementsDecree.ShouldHold(2), Is.False);
            Assert.That(FourElementsDecree.ShouldHold(3), Is.True, "3/3 = 升满");
            Assert.That(FourElementsDecree.ShouldHold(9), Is.True, "越界按满档算");
        });
    }

    [Test]
    public void 四个buff对应四个分身各带一种()
    {
        Assert.Multiple(() =>
        {
            Assert.That(FourElementsPolicy.ResolveBuffForClone(1), Is.EqualTo(FourElementsBuffKind.Joy));
            Assert.That(FourElementsPolicy.ResolveBuffForClone(2), Is.EqualTo(FourElementsBuffKind.Wrath));
            Assert.That(FourElementsPolicy.ResolveBuffForClone(3), Is.EqualTo(FourElementsBuffKind.Sorrow));
            Assert.That(FourElementsPolicy.ResolveBuffForClone(4), Is.EqualTo(FourElementsBuffKind.Music));
            Assert.That(FourElementsPolicy.ResolveBuffForClone(0), Is.EqualTo(FourElementsBuffKind.Joy), "异常序号收在第 1 种");
            Assert.That(FourElementsPolicy.ResolveBuffForClone(9), Is.EqualTo(FourElementsBuffKind.Music), "超出按第 4 种");
        });
    }

    [Test]
    public void 代价三选一只剔除本场已选过的()
    {
        Assert.Multiple(() =>
        {
            var all = FourElementsPolicy.RemainingCosts(null);
            Assert.That(all, Is.EqualTo(new[]
            {
                FourElementsCostKind.MindRot,
                FourElementsCostKind.Sloth,
                FourElementsCostKind.WasteAway,
            }), "顺序 = 心灵腐化 / 懒惰 / 衰朽");

            var afterSloth = FourElementsPolicy.RemainingCosts(new[] { FourElementsCostKind.Sloth });
            Assert.That(afterSloth, Is.EqualTo(new[]
            {
                FourElementsCostKind.MindRot,
                FourElementsCostKind.WasteAway,
            }), "同场再复活不能重复选懒惰");

            var none = FourElementsPolicy.RemainingCosts(new[]
            {
                FourElementsCostKind.MindRot,
                FourElementsCostKind.Sloth,
                FourElementsCostKind.WasteAway,
            });
            Assert.That(none, Is.Empty, "三种都选过 ⇒ 本次复活不再付代价");
        });
    }

    [Test]
    public void 死亡触发判据四条同时满足()
    {
        Assert.Multiple(() =>
        {
            Assert.That(FourElementsPolicy.CanPreventDeath(true, true, true, 1), Is.True);
            Assert.That(FourElementsPolicy.CanPreventDeath(false, true, true, 1), Is.False, "开关关着不拦");
            Assert.That(FourElementsPolicy.CanPreventDeath(true, false, true, 1), Is.False, "非战斗不拦");
            Assert.That(FourElementsPolicy.CanPreventDeath(true, true, false, 1), Is.False, "不是自己主人不拦");
            Assert.That(FourElementsPolicy.CanPreventDeath(true, true, true, 0), Is.False, "没计数不拦");
        });
    }

    [Test]
    public void 休息处加次数按上限三收住()
    {
        Assert.Multiple(() =>
        {
            Assert.That(FourElementsPolicy.ResolveChargeAfterRest(1), Is.EqualTo(2));
            Assert.That(FourElementsPolicy.ResolveChargeAfterRest(2), Is.EqualTo(3));
            Assert.That(FourElementsPolicy.ResolveChargeAfterRest(3), Is.EqualTo(3), "上限 3");
            Assert.That(FourElementsPolicy.CanGainRestCharge(true, 3), Is.False);
            Assert.That(FourElementsPolicy.CanGainRestCharge(false, 0), Is.False, "开关关着不注入");
            Assert.That(FourElementsPolicy.CanGainRestCharge(true, 2), Is.True);
        });
    }

    [Test]
    public void 分身血量未强化六分之一满三份三分之二()
    {
        Assert.Multiple(() =>
        {
            Assert.That(FourElementsPolicy.MaxAttributeShares, Is.EqualTo(3), "2026-12-10 改口径：上限 4 → 3");
            Assert.That(
                FourElementsPolicy.CloneHpRatioSteps.Length,
                Is.EqualTo(FourElementsPolicy.MaxAttributeShares + 1),
                "档数必须等于份数上限 + 1（每份提一档）");
            Assert.That(FourElementsPolicy.ResolveCloneHp(80, 0), Is.EqualTo(13), "80*1/6=13.3 向下取整");
            Assert.That(FourElementsPolicy.ResolveCloneHp(80, 1), Is.EqualTo(26), "80*1/3=26.6");
            Assert.That(FourElementsPolicy.ResolveCloneHp(80, 2), Is.EqualTo(40));
            Assert.That(FourElementsPolicy.ResolveCloneHp(80, 3), Is.EqualTo(53), "满 3 份 = 2/3");
            Assert.That(FourElementsPolicy.ResolveCloneHp(80, 9), Is.EqualTo(53), "越界按上限，不再冲到本体 100%");
            Assert.That(FourElementsPolicy.ResolveCloneHp(80, -2), Is.EqualTo(13), "负数按 0 份算");
            Assert.That(FourElementsPolicy.ResolveCloneHp(6, 0), Is.EqualTo(1), "6*1/6=1");
            Assert.That(FourElementsPolicy.ResolveCloneHp(1, 0), Is.EqualTo(1), "最少 1 点");
            Assert.That(FourElementsPolicy.ResolveCloneHp(0, 0), Is.EqualTo(1), "异常输入也收在 1");
        });
    }

    [Test]
    public void 休息处加属性份数按上限三收住()
    {
        Assert.Multiple(() =>
        {
            Assert.That(FourElementsPolicy.ResolveShareAfterRest(0), Is.EqualTo(1));
            Assert.That(FourElementsPolicy.ResolveShareAfterRest(2), Is.EqualTo(3));
            Assert.That(FourElementsPolicy.ResolveShareAfterRest(3), Is.EqualTo(3), "上限 3 份");
            Assert.That(FourElementsPolicy.CanGainRestShare(true, 3), Is.False);
            Assert.That(FourElementsPolicy.CanGainRestShare(false, 0), Is.False, "开关关着不注入");
            Assert.That(FourElementsPolicy.CanGainRestShare(true, 2), Is.True);
        });
    }

    [Test]
    public void 战后回馈按存活分身剩余血的四分之一()
    {
        // 2026-12-10 实机改数值：50% → 25%（264 剩余血 ⇒ 132 回馈 = 复活后直接满血，太强）。
        Assert.Multiple(() =>
        {
            Assert.That(FourElementsPolicy.CloneRemainingHpRewardPercent, Is.EqualTo(25));
            Assert.That(FourElementsPolicy.ResolveCombatReward(0), Is.EqualTo(0), "全灭 / 没有分身");
            Assert.That(FourElementsPolicy.ResolveCombatReward(3), Is.EqualTo(0), "向下取整");
            Assert.That(FourElementsPolicy.ResolveCombatReward(264), Is.EqualTo(66), "实机那局的输入");
            Assert.That(FourElementsPolicy.ResolveCombatReward(200), Is.EqualTo(50));
            Assert.That(FourElementsPolicy.ResolveCombatReward(-5), Is.EqualTo(0), "异常输入不收成负数");
        });
    }

    [Test]
    public void 血量召唤按当前血一半扣且至少留一点()
    {
        // 2026-12-12 用户拍板（方案 3）：成本 = 当前血 × 50%，向下取整，至少留 1 点，绝不自杀。
        Assert.Multiple(() =>
        {
            Assert.That(FourElementsPolicy.ActiveSummonHpCostPercent, Is.EqualTo(50));
            Assert.That(FourElementsPolicy.ResolveActiveSummonCost(80), Is.EqualTo(40), "满血 80 ⇒ 扣 40");
            Assert.That(FourElementsPolicy.ResolveActiveSummonCost(81), Is.EqualTo(40), "向下取整");
            Assert.That(FourElementsPolicy.ResolveActiveSummonCost(3), Is.EqualTo(1), "3 ⇒ 扣 1 剩 2");
            Assert.That(FourElementsPolicy.ResolveActiveSummonCost(2), Is.EqualTo(1), "2 ⇒ 扣 1 剩 1");
            Assert.That(FourElementsPolicy.ResolveActiveSummonCost(1), Is.EqualTo(0), "1 点血扣不出东西");
            Assert.That(FourElementsPolicy.ResolveActiveSummonCost(0), Is.EqualTo(0), "异常输入不扣");
            Assert.That(FourElementsPolicy.ResolveActiveSummonCost(-5), Is.EqualTo(0));
        });
    }

    [Test]
    public void 血量召唤每场一次且不消耗计数只判血量与开关()
    {
        Assert.Multiple(() =>
        {
            Assert.That(FourElementsPolicy.CanActiveSummon(true, true, false, 80), Is.True);
            Assert.That(FourElementsPolicy.CanActiveSummon(false, true, false, 80), Is.False, "开关关着不显示");
            Assert.That(FourElementsPolicy.CanActiveSummon(true, false, false, 80), Is.False, "战斗外不显示");
            Assert.That(FourElementsPolicy.CanActiveSummon(true, true, true, 80), Is.False, "本场已召唤过");
            Assert.That(FourElementsPolicy.CanActiveSummon(true, true, false, 1), Is.False, "1 点血扣不出成本");
            Assert.That(FourElementsPolicy.CanActiveSummon(true, true, false, 2), Is.True, "2 点血还能扣 1 点");
        });
    }

    [Test]
    public void 喜悦只在手牌有空位时塞()
    {
        Assert.Multiple(() =>
        {
            Assert.That(FourElementsPolicy.HandLimit, Is.EqualTo(10), "原版手牌上限 = 10");
            Assert.That(FourElementsPolicy.ShouldAddJoy(0), Is.True);
            Assert.That(FourElementsPolicy.ShouldAddJoy(9), Is.True, "9 张塞 1 张正好 10");
            Assert.That(FourElementsPolicy.ShouldAddJoy(10), Is.False, "满手不塞");
        });
    }

    [Test]
    public void 怒返回倍率而不是伤害()
    {
        // ⚠ 回归锁：原版 `Hook.ModifyDamage` 是 `num *= 返回值`（默认 1m）。
        // 2026-12-04 r435 首次实机返回了"翻倍后的伤害" ⇒ 伤害平方 + 逐监听器连乘 ⇒ 意图刷新溢出
        // ⇒ `turn loop died`（r436 修）。
        Assert.Multiple(() =>
        {
            Assert.That(FourElementsPolicy.ResolveDamageMultiplier(false, false), Is.EqualTo(1m), "与怒无关 ⇒ 1 倍");
            Assert.That(FourElementsPolicy.ResolveDamageMultiplier(true, false), Is.EqualTo(2m), "造成 ⇒ 2 倍");
            Assert.That(FourElementsPolicy.ResolveDamageMultiplier(false, true), Is.EqualTo(2m), "承受 ⇒ 2 倍");
            Assert.That(FourElementsPolicy.ResolveDamageMultiplier(true, true), Is.EqualTo(2m),
                "自己打自己仍只 2 倍（乘一次），不能叠加成 4 倍");
        });
    }

    [Test]
    public void 哀优先变掉最平庸的牌()
    {
        // Transform 档：打击 → 防御 → 其余；诅咒/状态垫底（但不会被剔除）。
        WakuuCardKind[] kinds =
        {
            WakuuCardKind.Curse,
            WakuuCardKind.BasicDefend,
            WakuuCardKind.BasicStrike,
            WakuuCardKind.Other,
        };

        Assert.That(FourElementsSorrowPicking.PickWorstIndex(kinds), Is.EqualTo(2), "打击最该变掉");

        WakuuCardKind[] onlyStatus = { WakuuCardKind.Status, WakuuCardKind.Curse };
        int index = FourElementsSorrowPicking.PickWorstIndex(onlyStatus);
        Assert.That(index, Is.InRange(0, 1), "只剩状态/诅咒时仍能选出一张（【悲伤】可再变【悲伤】）");

        Assert.That(FourElementsSorrowPicking.PickWorstIndex(System.Array.Empty<WakuuCardKind>()), Is.EqualTo(-1));
    }
}
