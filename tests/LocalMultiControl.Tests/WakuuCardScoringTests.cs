using System.Collections.Generic;
using LocalMultiControl.Scripts.Runtime;
using NUnit.Framework;

namespace LocalMultiControl.Tests;

/// <summary>
/// 卡牌评分与排序纯函数测试（§18.2.4「阶段 B：卡牌评分函数」，2026-09-20）。
///
/// 要钉死的语义：
/// ① 类型基础分 Skill &gt; Attack、0 费加分；
/// ② **致死线是硬门槛**（§21.4.2 #4）：不格挡会被打死且手上有格挡牌时，只从格挡牌里选，
///    哪怕攻击牌的总分更高（这是"线性总分"缺陷的兜底手段）；
/// ③ **X 费牌收尾**（§18.2.7）：只要还有非 X 费可打牌，就不选 X 费；
/// ④ 同分保留最左（与既有"最左兜底"一致）；
/// ⑤ 分数下限 0（惩罚项不产生负分）。
/// </summary>
[TestFixture]
public class WakuuCardScoringTests
{
    private static WakuuScoreInput Card(
        WakuuScoreCardKind kind = WakuuScoreCardKind.Attack,
        int cost = 1,
        bool isXCost = false,
        bool gainsBlock = false,
        WakuuScoreKeywords keywords = WakuuScoreKeywords.None,
        WakuuScoreTargetKind targetKind = WakuuScoreTargetKind.None,
        int damage = 0,
        int block = 0,
        WakuuScoreRarity rarity = WakuuScoreRarity.Unknown,
        bool hasNonDamageEffect = false)
    {
        return new WakuuScoreInput(kind, cost, isXCost, gainsBlock, keywords, targetKind, damage, block, rarity, hasNonDamageEffect);
    }

    /// <summary>平静局面：满血、2 回合、单敌、无击杀窗口、无致死线。</summary>
    private static WakuuScoreSituation Calm(
        int energy = 3,
        int enemyCount = 1,
        int weakestEffectiveHp = -1,
        bool intangible = false)
    {
        return new WakuuScoreSituation(
            playerHp: 80,
            playerMaxHp: 80,
            energy: energy,
            turnNumber: 2,
            enemyCount: enemyCount,
            weakestEnemyEffectiveHp: weakestEffectiveHp,
            lethalDanger: false,
            allEnemiesIntangible: intangible);
    }

    [Test]
    public void 类型基础分_技能高于攻击_攻击高于其它()
    {
        WakuuScoreSituation situation = Calm();
        int skill = WakuuCardScoring.Score(Card(kind: WakuuScoreCardKind.Skill, cost: 2), situation);
        int attack = WakuuCardScoring.Score(Card(kind: WakuuScoreCardKind.Attack, cost: 2), situation);
        int other = WakuuCardScoring.Score(Card(kind: WakuuScoreCardKind.Other, cost: 2), situation);

        Assert.Multiple(() =>
        {
            Assert.That(skill, Is.EqualTo(35));
            Assert.That(attack, Is.EqualTo(30));
            Assert.That(other, Is.EqualTo(10));
            Assert.That(skill, Is.GreaterThan(attack));
            Assert.That(attack, Is.GreaterThan(other));
        });
    }

    [Test]
    public void 费用修正_零费加十五_一费加五_二费不加()
    {
        WakuuScoreSituation situation = Calm();
        int zero = WakuuCardScoring.Score(Card(cost: 0), situation);
        int one = WakuuCardScoring.Score(Card(cost: 1), situation);
        int two = WakuuCardScoring.Score(Card(cost: 2), situation);

        Assert.Multiple(() =>
        {
            Assert.That(zero, Is.EqualTo(45)); // 30 + 15
            Assert.That(one, Is.EqualTo(35));  // 30 + 5
            Assert.That(two, Is.EqualTo(30));  // 30
        });
    }

    [Test]
    public void 关键词修正_虚无加分_消耗与保留减分()
    {
        WakuuScoreSituation situation = Calm();
        int plain = WakuuCardScoring.Score(Card(cost: 2), situation);

        Assert.Multiple(() =>
        {
            Assert.That(WakuuCardScoring.Score(Card(cost: 2, keywords: WakuuScoreKeywords.Ethereal), situation),
                Is.EqualTo(plain + 10));
            Assert.That(WakuuCardScoring.Score(Card(cost: 2, keywords: WakuuScoreKeywords.Exhaust), situation),
                Is.EqualTo(plain - 5));
            Assert.That(WakuuCardScoring.Score(Card(cost: 2, keywords: WakuuScoreKeywords.Retain), situation),
                Is.EqualTo(plain - 8));
        });
    }

    [Test]
    public void 分数下限_惩罚项再重也不为负()
    {
        WakuuScoreSituation situation = Calm();
        int score = WakuuCardScoring.Score(
            Card(kind: WakuuScoreCardKind.Other, cost: 3, keywords: WakuuScoreKeywords.Exhaust | WakuuScoreKeywords.Retain),
            situation);

        Assert.That(score, Is.EqualTo(0));
    }

    [Test]
    public void 击杀窗口_攻击牌加分且能击杀时额外加分()
    {
        WakuuScoreSituation killable = Calm(weakestEffectiveHp: 15);
        WakuuScoreSituation noWindow = Calm();

        int withWindow = WakuuCardScoring.Score(Card(damage: 20), killable);
        int without = WakuuCardScoring.Score(Card(damage: 20), noWindow);

        // +20（有击杀窗口的攻击）+40（这一张就能击杀）
        Assert.That(withWindow - without, Is.EqualTo(60));
    }

    [Test]
    public void 击杀窗口_打不死同窗口的敌人时只加二十()
    {
        WakuuScoreSituation killable = Calm(weakestEffectiveHp: 30);

        int shaky = WakuuCardScoring.Score(Card(damage: 5), killable);
        int without = WakuuCardScoring.Score(Card(damage: 5), Calm());

        Assert.That(shaky - without, Is.EqualTo(20));
    }

    [Test]
    public void 致死线_有格挡牌时硬门槛压过更高的攻击分()
    {
        WakuuScoreSituation lethal = new(
            playerHp: 5, playerMaxHp: 80, energy: 3, turnNumber: 2,
            enemyCount: 1, weakestEnemyEffectiveHp: 10, lethalDanger: true);

        // 攻击：0 费 + 有击杀窗口且能击杀 + 伤害 20（封顶 15） ⇒ 30+15+15+20+40 = 120
        WakuuScoreInput attack = Card(cost: 0, damage: 20);
        // 格挡：技能 35 + 致死线防御 30 + 格挡量 5 = 70
        WakuuScoreInput block = Card(kind: WakuuScoreCardKind.Skill, cost: 2, gainsBlock: true, block: 5);

        Assert.Multiple(() =>
        {
            Assert.That(WakuuCardScoring.Score(attack, lethal), Is.EqualTo(120), "先确认攻击牌分更高（否则这条测试没意义）");
            Assert.That(WakuuCardScoring.Score(block, lethal), Is.EqualTo(70));
            Assert.That(WakuuCardScoring.PickBestIndex(new List<WakuuScoreInput> { attack, block }, lethal),
                Is.EqualTo(1), "致死线优先保命：必须选格挡牌，而不是分数更高的攻击牌");
        });
    }

    [Test]
    public void 致死线_手上没有格挡牌时按分数正常选()
    {
        WakuuScoreSituation lethal = new(
            playerHp: 5, playerMaxHp: 80, energy: 3, turnNumber: 2,
            enemyCount: 1, weakestEnemyEffectiveHp: 10, lethalDanger: true);

        WakuuScoreInput big = Card(cost: 0, damage: 20);   // 120
        WakuuScoreInput small = Card(cost: 3, damage: 1);  // 30+1（无击杀窗口加分：1 < 10 ⇒ 仍有 +20）

        Assert.That(WakuuCardScoring.PickBestIndex(new List<WakuuScoreInput> { small, big }, lethal),
            Is.EqualTo(1));
    }

    [Test]
    public void 非致死线_不强制格挡_按分数选()
    {
        WakuuScoreSituation calm = Calm(weakestEffectiveHp: 10);
        WakuuScoreInput attack = Card(cost: 0, damage: 20);  // 30+15+15+20+40 = 120
        WakuuScoreInput block = Card(kind: WakuuScoreCardKind.Skill, cost: 2, gainsBlock: true, block: 5);

        Assert.That(WakuuCardScoring.PickBestIndex(new List<WakuuScoreInput> { attack, block }, calm),
            Is.EqualTo(0));
    }

    [Test]
    public void 血量危险_未到致死线也给格挡牌加分()
    {
        // 10/80 ⇒ 低于一半 ⇒ needsDefense
        WakuuScoreSituation dangerous = new(
            playerHp: 10, playerMaxHp: 80, energy: 3, turnNumber: 2,
            enemyCount: 1, weakestEnemyEffectiveHp: -1, lethalDanger: false);

        WakuuScoreInput attack = Card(cost: 1);                                            // 35
        WakuuScoreInput block = Card(kind: WakuuScoreCardKind.Skill, cost: 1, gainsBlock: true, block: 6); // 35+5+30+6=76

        Assert.That(WakuuCardScoring.PickBestIndex(new List<WakuuScoreInput> { attack, block }, dangerous),
            Is.EqualTo(1));
    }

    [Test]
    public void 血量正好一半_不算危险()
    {
        WakuuScoreSituation half = new(
            playerHp: 40, playerMaxHp: 80, energy: 3, turnNumber: 2,
            enemyCount: 1, weakestEnemyEffectiveHp: -1, lethalDanger: false);

        WakuuScoreInput attack = Card(cost: 1);                                                             // 35
        WakuuScoreInput block = Card(kind: WakuuScoreCardKind.Skill, cost: 1, gainsBlock: true, block: 6);   // 35+5+6=46

        Assert.Multiple(() =>
        {
            Assert.That(WakuuCardScoring.Score(attack, half), Is.EqualTo(35));
            Assert.That(WakuuCardScoring.Score(block, half), Is.EqualTo(40), "刚好一半不加 30 分的防御权重（技能 35 + 1 费 5）");
        });
    }

    [Test]
    public void X费牌_有非X费可打时不选X费_哪怕X分更高()
    {
        WakuuScoreSituation situation = Calm(energy: 5);

        // X 费能力牌在能量充足时分数很高：50（能力）+ 20（X 值）+ 10（能量富余打贵牌）= 80
        WakuuScoreInput xCard = Card(kind: WakuuScoreCardKind.Power, cost: 5, isXCost: true);
        WakuuScoreInput normal = Card(cost: 1); // 35

        Assert.Multiple(() =>
        {
            Assert.That(WakuuCardScoring.Score(xCard, situation), Is.EqualTo(80));
            Assert.That(WakuuCardScoring.Score(normal, situation), Is.EqualTo(35));
            Assert.That(WakuuCardScoring.PickBestIndex(new List<WakuuScoreInput> { xCard, normal }, situation),
                Is.EqualTo(1), "X 值应当攒到最后：先打普通牌");
        });
    }

    [Test]
    public void X费牌_只剩X费时可选()
    {
        WakuuScoreSituation situation = Calm(energy: 5);
        WakuuScoreInput xCard = Card(kind: WakuuScoreCardKind.Power, cost: 5, isXCost: true);

        Assert.That(WakuuCardScoring.PickBestIndex(new List<WakuuScoreInput> { xCard }, situation), Is.EqualTo(0));
    }

    [Test]
    public void X费牌_能量为零时分数最低但不为负()
    {
        WakuuScoreSituation noEnergy = Calm(energy: 0);
        int score = WakuuCardScoring.Score(Card(kind: WakuuScoreCardKind.Other, cost: 0, isXCost: true), noEnergy);

        Assert.That(score, Is.EqualTo(10));
    }

    [Test]
    public void 同分保留最左()
    {
        WakuuScoreSituation situation = Calm();
        List<WakuuScoreInput> cards = new() { Card(cost: 1), Card(cost: 1), Card(cost: 1) };

        Assert.That(WakuuCardScoring.PickBestIndex(cards, situation), Is.EqualTo(0));
    }

    [Test]
    public void 空手牌返回负一()
    {
        Assert.That(WakuuCardScoring.PickBestIndex(new List<WakuuScoreInput>(), Calm()), Is.EqualTo(-1));
        Assert.That(WakuuCardScoring.PickBestIndex(null!, Calm()), Is.EqualTo(-1));
    }

    [Test]
    public void 第一回合_能力牌额外加分()
    {
        WakuuScoreInput power = Card(kind: WakuuScoreCardKind.Power, cost: 2);
        int round1 = WakuuCardScoring.Score(power, new WakuuScoreSituation(80, 80, 3, 1, 1, -1, false));
        int round2 = WakuuCardScoring.Score(power, Calm());

        Assert.That(round1 - round2, Is.EqualTo(20));
    }

    [Test]
    public void 群体伤害_敌人越多加分越高()
    {
        WakuuScoreInput aoe = Card(cost: 2, targetKind: WakuuScoreTargetKind.AllEnemies);
        int two = WakuuCardScoring.Score(aoe, Calm(enemyCount: 2));
        int four = WakuuCardScoring.Score(aoe, Calm(enemyCount: 4));

        Assert.Multiple(() =>
        {
            Assert.That(two - WakuuCardScoring.Score(aoe, Calm(enemyCount: 1)), Is.EqualTo(15));
            Assert.That(four - two, Is.EqualTo(10), "每多一个敌人 +5");
        });
    }

    [Test]
    public void 能量富余_贵牌加分()
    {
        WakuuScoreInput expensive = Card(cost: 3);
        int rich = WakuuCardScoring.Score(expensive, Calm(energy: 4));
        int poor = WakuuCardScoring.Score(expensive, Calm(energy: 3));

        Assert.That(rich - poor, Is.EqualTo(10));
    }

    [Test]
    public void 格挡量加分_封顶二十()
    {
        WakuuScoreSituation dangerous = new(
            playerHp: 10, playerMaxHp: 80, energy: 3, turnNumber: 2,
            enemyCount: 1, weakestEnemyEffectiveHp: -1, lethalDanger: false);

        int small = WakuuCardScoring.Score(
            Card(kind: WakuuScoreCardKind.Skill, cost: 2, gainsBlock: true, block: 5), dangerous);
        int huge = WakuuCardScoring.Score(
            Card(kind: WakuuScoreCardKind.Skill, cost: 2, gainsBlock: true, block: 500), dangerous);

        Assert.Multiple(() =>
        {
            Assert.That(small, Is.EqualTo(35 + 30 + 5));
            Assert.That(huge, Is.EqualTo(35 + 30 + 20), "格挡量加分封顶 20");
        });
    }

    // ------------------------------------------------------------------
    // 无实体（Intangible）：敌方受到的伤害被压成 1/段（2026-11-10 用户口径）
    // ------------------------------------------------------------------

    [Test]
    public void 无实体时_攻击牌让位给技能牌()
    {
        WakuuScoreInput attack = Card(kind: WakuuScoreCardKind.Attack, cost: 1, damage: 20);
        WakuuScoreInput skill = Card(kind: WakuuScoreCardKind.Skill, cost: 1);

        int attackNormal = WakuuCardScoring.Score(attack, Calm());
        int attackIntangible = WakuuCardScoring.Score(attack, Calm(intangible: true));
        int skillIntangible = WakuuCardScoring.Score(skill, Calm(intangible: true));

        Assert.Multiple(() =>
        {
            Assert.That(attackIntangible, Is.LessThan(attackNormal), "无实体时攻击牌应当掉分");
            Assert.That(attackIntangible, Is.LessThan(skillIntangible), "掉到不如技能牌（优先格挡/抽牌）");
        });
    }

    [Test]
    public void 无实体时_不再因击杀窗口给攻击牌加成()
    {
        // 寻常 10 点：普通局面拿 +20 窗口 + +40 击杀；无实体时按 1 点算，既无窗口也不补刀
        WakuuScoreInput attack = Card(kind: WakuuScoreCardKind.Attack, cost: 1, damage: 10);

        int normal = WakuuCardScoring.Score(attack, Calm(weakestEffectiveHp: 10));
        int intangible = WakuuCardScoring.Score(attack, Calm(weakestEffectiveHp: 10, intangible: true));

        // 普通 = 30+5 +20 窗口 +40 击杀 = 95；无实体 = 30+5 +40 补刀 -25 = 50
        // （纯逻辑只看标量：运行层会把 estDamage 压成 1/段，那时连 +40 也拿不到）
        Assert.That(normal - intangible, Is.EqualTo(45), "无实体时失去 +20 窗口，另吃 -25 惩罚");
    }

    [Test]
    public void 无实体时_补刀仍然保留价值()
    {
        // 敌人只剩 1 点有效血 & 这张牌（无实体下）刚好打 1 点 ⇒ 仍给 +40 补刀
        WakuuScoreInput attack = Card(kind: WakuuScoreCardKind.Attack, cost: 1, damage: 1);
        WakuuScoreInput plain = Card(kind: WakuuScoreCardKind.Attack, cost: 1, damage: 0);

        int lethalBlow = WakuuCardScoring.Score(attack, Calm(weakestEffectiveHp: 1, intangible: true));
        int noBlow = WakuuCardScoring.Score(plain, Calm(weakestEffectiveHp: 1, intangible: true));

        // r421 起攻击牌按伤害加权：差 1 点伤害 = 多 1 分，所以这里 40 + 1。
        Assert.That(lethalBlow - noBlow, Is.EqualTo(41), "能补刀就还是 +40，只是不再有 +20 窗口（另加 1 点伤害权重）");
    }

    [Test]
    public void 无实体时_防御牌依然优先()
    {
        WakuuScoreSituation dangerous = new(
            playerHp: 10, playerMaxHp: 80, energy: 3, turnNumber: 2,
            enemyCount: 1, weakestEnemyEffectiveHp: 30, lethalDanger: true, allEnemiesIntangible: true);

        int block = WakuuCardScoring.Score(
            Card(kind: WakuuScoreCardKind.Skill, cost: 1, gainsBlock: true, block: 12), dangerous);
        int attack = WakuuCardScoring.Score(
            Card(kind: WakuuScoreCardKind.Attack, cost: 1, damage: 30), dangerous);

        Assert.That(block, Is.GreaterThan(attack));
    }

    // ------------------------------------------------------------------
    // r421：基础牌降档 + 攻击伤害加权（2026-11-30 实机：先打打击 / 先打防御）
    // ------------------------------------------------------------------

    [Test]
    public void 基础牌降档_同等效果下让位给非基础牌()
    {
        WakuuScoreSituation calm = Calm();
        // 防御（基础）vs 武装（普通）：同 1 费、同 5 格挡，旧版都是 40 分 ⇒ 并列取最左。
        WakuuScoreInput basic = Card(kind: WakuuScoreCardKind.Skill, cost: 1, gainsBlock: true, block: 5, rarity: WakuuScoreRarity.Basic);
        WakuuScoreInput common = Card(kind: WakuuScoreCardKind.Skill, cost: 1, gainsBlock: true, block: 5, rarity: WakuuScoreRarity.Common);

        Assert.Multiple(() =>
        {
            Assert.That(WakuuCardScoring.Score(basic, calm), Is.EqualTo(WakuuCardScoring.Score(common, calm) - 20));
            Assert.That(WakuuCardScoring.PickBestIndex(new List<WakuuScoreInput> { basic, common }, calm), Is.EqualTo(1),
                "手牌先放基础防御、后放武装：必须选武装");
        });
    }

    [Test]
    public void 基础攻击打不过两费的更强攻击()
    {
        WakuuScoreSituation calm = Calm(weakestEffectiveHp: 40);

        // 打击：30 + 5（1 费）+ 6（伤害）- 20（基础） + 20（窗口） + 10（单体集火）= 51
        WakuuScoreInput strike = Card(cost: 1, damage: 6, rarity: WakuuScoreRarity.Basic);
        // 2 费特效攻击：30 + 12（伤害） + 20（窗口） + 10（单体集火）= 72
        WakuuScoreInput heavy = Card(cost: 2, damage: 12, rarity: WakuuScoreRarity.Common);

        Assert.That(WakuuCardScoring.PickBestIndex(new List<WakuuScoreInput> { strike, heavy }, calm), Is.EqualTo(1),
            "旧版打击 65 vs 2 费攻击 60，会先打打击");
    }

    [Test]
    public void 攻击伤害加权_伤害越高分越高且封顶十五()
    {
        WakuuScoreSituation calm = Calm();
        int six = WakuuCardScoring.Score(Card(cost: 2, damage: 6), calm);
        int twelve = WakuuCardScoring.Score(Card(cost: 2, damage: 12), calm);
        int huge = WakuuCardScoring.Score(Card(cost: 2, damage: 99), calm);

        Assert.Multiple(() =>
        {
            Assert.That(twelve - six, Is.EqualTo(6));
            Assert.That(huge - twelve, Is.EqualTo(3), "伤害加成封顶 15");
        });
    }

    [Test]
    public void 未知稀有度不加不减_保持旧行为()
    {
        WakuuScoreSituation calm = Calm();
        WakuuScoreInput unknown = Card(kind: WakuuScoreCardKind.Attack, cost: 2, rarity: WakuuScoreRarity.Unknown);
        WakuuScoreInput common = Card(kind: WakuuScoreCardKind.Attack, cost: 2, rarity: WakuuScoreRarity.Common);

        Assert.That(WakuuCardScoring.Score(unknown, calm), Is.EqualTo(WakuuCardScoring.Score(common, calm)));
    }

    [Test]
    public void 需要防御的判据_致死线或半血以下()
    {
        Assert.Multiple(() =>
        {
            Assert.That(WakuuCardScoring.NeedsDefense(new WakuuScoreSituation(5, 80, 3, 2, 1, 10, true)), Is.True, "致死线");
            Assert.That(WakuuCardScoring.NeedsDefense(new WakuuScoreSituation(39, 80, 3, 2, 1, -1, false)), Is.True, "半血以下");
            Assert.That(WakuuCardScoring.NeedsDefense(new WakuuScoreSituation(40, 80, 3, 2, 1, -1, false)), Is.False, "正好一半不算危险");
            Assert.That(WakuuCardScoring.NeedsDefense(new WakuuScoreSituation(80, 0, 3, 2, 1, -1, false)), Is.False, "最大血为 0 不判危险");
        });
    }

    [Test]
    public void 免疫伤害时_纯伤害攻击压到零分()
    {
        WakuuScoreSituation immune = new(80, 80, 3, 2, 1, -1, false, allEnemiesDamageImmune: true);
        WakuuScoreInput pure = Card(kind: WakuuScoreCardKind.Attack, cost: 2, damage: 12);

        Assert.That(WakuuCardScoring.Score(pure, immune), Is.EqualTo(0),
            "纯伤害攻击打上去 0 伤害 0 效果，只要还有别的牌就不该选它");
    }

    [Test]
    public void 免疫伤害时_带特效的攻击只降一部分()
    {
        WakuuScoreSituation normal = Calm();
        WakuuScoreSituation immune = new(80, 80, 3, 2, 1, -1, false, allEnemiesDamageImmune: true);
        WakuuScoreInput effectAttack = Card(
            kind: WakuuScoreCardKind.Attack, cost: 1, damage: 6, hasNonDamageEffect: true);

        int immuneScore = WakuuCardScoring.Score(effectAttack, immune);
        int normalScore = WakuuCardScoring.Score(effectAttack, normal);

        Assert.Multiple(() =>
        {
            Assert.That(immuneScore, Is.EqualTo(30 + 5 - 10), "基础 30 + 1 费 5 − 特效攻击惩罚 10（伤害不加分）");
            Assert.That(immuneScore, Is.GreaterThan(0), "抽牌/上状态仍然有效，不能被清零");
            Assert.That(immuneScore, Is.LessThan(normalScore), "伤害部分没了，应当比正常局面低");
        });
    }

    [Test]
    public void 免疫伤害时_攻击伤害加成不再计入()
    {
        WakuuScoreSituation immune = new(80, 80, 3, 2, 1, -1, false, allEnemiesDamageImmune: true);
        WakuuScoreInput small = Card(kind: WakuuScoreCardKind.Attack, cost: 2, damage: 6, hasNonDamageEffect: true);
        WakuuScoreInput big = Card(kind: WakuuScoreCardKind.Attack, cost: 2, damage: 20, hasNonDamageEffect: true);

        Assert.That(WakuuCardScoring.Score(small, immune), Is.EqualTo(WakuuCardScoring.Score(big, immune)));
    }

    // ------------------------------------------------------------------
    // 2026-12-02 用户点名 B：有被自己箭扎穿的敌人时，吃扎穿的牌优先；
    // 但用户建议的先后是「能斩杀 > 扎穿」。
    // ------------------------------------------------------------------

    [Test]
    public void 有自己扎穿的敌人时_吃扎穿的牌加分()
    {
        WakuuScoreSituation calm = Calm(weakestEffectiveHp: 30);
        WakuuScoreSituation impaled = new(80, 80, 3, 2, 1, 30, false, impaledByOwnerEnemyCount: 1);
        WakuuScoreInput card = new(
            WakuuScoreCardKind.Attack, 1, false, false, WakuuScoreKeywords.None,
            WakuuScoreTargetKind.AnyEnemy, 8, 0, hasImpaleBonus: true);

        Assert.That(
            WakuuCardScoring.Score(card, impaled),
            Is.EqualTo(WakuuCardScoring.Score(card, calm) + 25));
    }

    [Test]
    public void 场上没有自己扎穿的敌人时_吃扎穿的牌不加分()
    {
        WakuuScoreSituation calm = Calm(weakestEffectiveHp: 30);
        WakuuScoreInput card = new(
            WakuuScoreCardKind.Attack, 1, false, false, WakuuScoreKeywords.None,
            WakuuScoreTargetKind.AnyEnemy, 8, 0, hasImpaleBonus: true);

        Assert.That(
            WakuuCardScoring.Score(card, calm),
            Is.EqualTo(WakuuCardScoring.Score(card, Calm(weakestEffectiveHp: 30))));
    }

    [Test]
    public void 能斩杀优先于扎穿()
    {
        // 目标有效血 6：普通攻击打 10 ⇒ 能斩杀（+20 攻击窗口 + 40 补刀 + 10 集火）；
        // 吃扎穿的牌只打 4 ⇒ 拿不到击杀那两档，+25 也翻不过去。
        WakuuScoreSituation impaled = new(80, 80, 3, 2, 1, 6, false, impaledByOwnerEnemyCount: 2);
        WakuuScoreInput impaleCard = new(
            WakuuScoreCardKind.Attack, 1, false, false, WakuuScoreKeywords.None,
            WakuuScoreTargetKind.AnyEnemy, 4, 0, hasImpaleBonus: true);
        WakuuScoreInput killer = new(
            WakuuScoreCardKind.Attack, 1, false, false, WakuuScoreKeywords.None,
            WakuuScoreTargetKind.AnyEnemy, 10, 0);

        Assert.That(
            WakuuCardScoring.PickBestIndex(new[] { impaleCard, killer }, impaled),
            Is.EqualTo(1));
    }

    // ------------------------------------------------------------------
    // 2026-12-06 用户口径：群怪时**群攻牌的分数应当高于单体牌**（按"额外目标吃到的伤害"计价）
    // ------------------------------------------------------------------

    [Test]
    public void 群攻_多敌人且打不死时_分数高于同伤单体()
    {
        WakuuScoreSituation situation = Calm(enemyCount: 3, weakestEffectiveHp: 20);
        int aoe = WakuuCardScoring.Score(
            Card(kind: WakuuScoreCardKind.Attack, cost: 1, targetKind: WakuuScoreTargetKind.AllEnemies, damage: 6),
            situation);
        int single = WakuuCardScoring.Score(
            Card(kind: WakuuScoreCardKind.Attack, cost: 1, targetKind: WakuuScoreTargetKind.AnyEnemy, damage: 6),
            situation);

        Assert.That(aoe, Is.GreaterThan(single));
    }

    [Test]
    public void 群攻_敌人数越多加分越高()
    {
        WakuuScoreInput aoe = Card(
            kind: WakuuScoreCardKind.Attack, cost: 1, targetKind: WakuuScoreTargetKind.AllEnemies, damage: 6);

        int two = WakuuCardScoring.Score(aoe, Calm(enemyCount: 2, weakestEffectiveHp: 30));
        int four = WakuuCardScoring.Score(aoe, Calm(enemyCount: 4, weakestEffectiveHp: 30));

        Assert.That(four, Is.GreaterThan(two));
    }

    [Test]
    public void 群攻_只有单体牌能斩杀时_单体牌仍应更高()
    {
        // 用户口径的例外：这一下能收掉一个敌人（+20 攻击窗口 +40 补刀 +10 集火）时，
        // 单体牌仍然压过群攻（"斩杀 > 铺伤害"）。
        // ⚠ 如果群攻**也**能打死最薄血的敌人，它应当更高（既收人头又打其余敌人）—— 见下一个用例。
        WakuuScoreSituation situation = Calm(enemyCount: 3, weakestEffectiveHp: 5);
        int aoe = WakuuCardScoring.Score(
            Card(kind: WakuuScoreCardKind.Attack, cost: 1, targetKind: WakuuScoreTargetKind.AllEnemies, damage: 3),
            situation);
        int single = WakuuCardScoring.Score(
            Card(kind: WakuuScoreCardKind.Attack, cost: 1, targetKind: WakuuScoreTargetKind.AnyEnemy, damage: 10),
            situation);

        Assert.That(single, Is.GreaterThan(aoe));
    }

    [Test]
    public void 群攻_自己也能斩杀时_分数高于单体()
    {
        // 群攻同样打得到最薄血的敌人 ⇒ 击杀那几档它也能拿，再叠加额外目标伤害。
        WakuuScoreSituation situation = Calm(enemyCount: 3, weakestEffectiveHp: 5);
        int aoe = WakuuCardScoring.Score(
            Card(kind: WakuuScoreCardKind.Attack, cost: 1, targetKind: WakuuScoreTargetKind.AllEnemies, damage: 6),
            situation);
        int single = WakuuCardScoring.Score(
            Card(kind: WakuuScoreCardKind.Attack, cost: 1, targetKind: WakuuScoreTargetKind.AnyEnemy, damage: 6),
            situation);

        Assert.That(aoe, Is.GreaterThan(single));
    }

    // ------------------------------------------------------------------
    // 2026-12-06 用户口径：钢笔尖蓄满时优先"伤害最高"的攻击牌；有活力时优先多段攻击
    // ------------------------------------------------------------------

    [Test]
    public void 钢笔尖蓄满时_高伤攻击牌分数更高()
    {
        WakuuScoreSituation primed = new(80, 80, 3, 2, 1, 30, false, penNibPrimed: true);
        int small = WakuuCardScoring.Score(
            Card(kind: WakuuScoreCardKind.Attack, cost: 1, targetKind: WakuuScoreTargetKind.AnyEnemy, damage: 10),
            primed);
        int big = WakuuCardScoring.Score(
            Card(kind: WakuuScoreCardKind.Attack, cost: 1, targetKind: WakuuScoreTargetKind.AnyEnemy, damage: 24),
            primed);

        Assert.That(big, Is.GreaterThan(small));
    }

    [Test]
    public void 没有钢笔尖时_伤害加成封顶会把差距抹平()
    {
        // 对照：没有蓄满时"伤害加成"封顶 15，20 与 24 的分数相同（说明上面那条确实是钢笔尖那一档带来的）。
        WakuuScoreSituation calm = Calm(weakestEffectiveHp: 30);
        int small = WakuuCardScoring.Score(
            Card(kind: WakuuScoreCardKind.Attack, cost: 1, targetKind: WakuuScoreTargetKind.AnyEnemy, damage: 20),
            calm);
        int big = WakuuCardScoring.Score(
            Card(kind: WakuuScoreCardKind.Attack, cost: 1, targetKind: WakuuScoreTargetKind.AnyEnemy, damage: 24),
            calm);

        Assert.That(big, Is.EqualTo(small));
    }

    [Test]
    public void 有活力时_多段攻击牌分数更高()
    {
        WakuuScoreSituation vigor = new(80, 80, 3, 2, 1, 30, false, vigorAmount: 6);
        WakuuScoreInput multi = new(
            WakuuScoreCardKind.Attack, 1, false, false, WakuuScoreKeywords.None,
            WakuuScoreTargetKind.AnyEnemy, 12, 0, hitCount: 3);
        WakuuScoreInput single = new(
            WakuuScoreCardKind.Attack, 1, false, false, WakuuScoreKeywords.None,
            WakuuScoreTargetKind.AnyEnemy, 12, 0, hitCount: 1);

        Assert.That(WakuuCardScoring.Score(multi, vigor), Is.GreaterThan(WakuuCardScoring.Score(single, vigor)));
    }

    [Test]
    public void 没有活力时_段数不额外加分()
    {
        WakuuScoreSituation calm = Calm(weakestEffectiveHp: 30);
        WakuuScoreInput multi = new(
            WakuuScoreCardKind.Attack, 1, false, false, WakuuScoreKeywords.None,
            WakuuScoreTargetKind.AnyEnemy, 12, 0, hitCount: 3);
        WakuuScoreInput single = new(
            WakuuScoreCardKind.Attack, 1, false, false, WakuuScoreKeywords.None,
            WakuuScoreTargetKind.AnyEnemy, 12, 0, hitCount: 1);

        Assert.That(WakuuCardScoring.Score(multi, calm), Is.EqualTo(WakuuCardScoring.Score(single, calm)));
    }

    // ------------------------------------------------------------------
    // 2026-12-06 实机（`瓦库群攻未选: 群攻=[WHIRLWIND:107], 选中=[INFERNO:75]`）：
    // X 费群攻分数更高却被"X 费最后打"整条挡掉 ⇒ 群怪时永远轮不到它。
    // 口径：X 费仍最后打，但**群怪（敌人数 ≥ 2）时的群攻 X 费牌**参与比选。
    // ------------------------------------------------------------------

    [Test]
    public void 群怪时_X费群攻牌不再被延后_分数高就会被选中()
    {
        WakuuScoreSituation two = Calm(enemyCount: 2, weakestEffectiveHp: 30);
        WakuuScoreInput xAoe = Card(
            kind: WakuuScoreCardKind.Attack, cost: 3, isXCost: true,
            targetKind: WakuuScoreTargetKind.AllEnemies, damage: 8);
        WakuuScoreInput single = Card(
            kind: WakuuScoreCardKind.Attack, cost: 1,
            targetKind: WakuuScoreTargetKind.AnyEnemy, damage: 8);

        Assert.Multiple(() =>
        {
            Assert.That(WakuuCardScoring.Score(xAoe, two), Is.GreaterThan(WakuuCardScoring.Score(single, two)));
            Assert.That(WakuuCardScoring.PickBestIndex(new[] { single, xAoe }, two), Is.EqualTo(1));
        });
    }

    [Test]
    public void 单个敌人时_X费群攻牌仍然最后打()
    {
        WakuuScoreSituation one = Calm(enemyCount: 1, weakestEffectiveHp: 30);
        WakuuScoreInput xAoe = Card(
            kind: WakuuScoreCardKind.Attack, cost: 3, isXCost: true,
            targetKind: WakuuScoreTargetKind.AllEnemies, damage: 8);
        WakuuScoreInput single = Card(
            kind: WakuuScoreCardKind.Attack, cost: 1,
            targetKind: WakuuScoreTargetKind.AnyEnemy, damage: 8);

        Assert.That(WakuuCardScoring.PickBestIndex(new[] { xAoe, single }, one), Is.EqualTo(1));
    }

    [Test]
    public void 群怪时_X费单体牌仍然最后打()
    {
        WakuuScoreSituation two = Calm(enemyCount: 2, weakestEffectiveHp: 30);
        WakuuScoreInput xSingle = Card(
            kind: WakuuScoreCardKind.Attack, cost: 3, isXCost: true,
            targetKind: WakuuScoreTargetKind.AnyEnemy, damage: 8);
        WakuuScoreInput normal = Card(
            kind: WakuuScoreCardKind.Attack, cost: 1,
            targetKind: WakuuScoreTargetKind.AnyEnemy, damage: 6);

        Assert.That(WakuuCardScoring.PickBestIndex(new[] { xSingle, normal }, two), Is.EqualTo(1));
    }
}
