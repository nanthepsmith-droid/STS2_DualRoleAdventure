using System;
using System.Collections.Generic;
using System.Diagnostics;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Commands.Builders;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.ValueProps;

namespace LocalMultiControl.Scripts.Runtime;

/// <summary>一次伤害估值的来源与明细（供取值层 / 日志 / 斩杀判据共用）。</summary>
internal readonly struct WakuuDamageEstimate
{
    public WakuuDamageEstimate(
        int totalDamage,
        int perHitDamage,
        int hits,
        bool usedVanilla,
        bool usedDryRun,
        bool usedFallback,
        bool targetKilled = false,
        int blockedDamage = 0,
        int unblockedDamage = 0,
        int overkillDamage = 0)
    {
        TotalDamage = totalDamage;
        PerHitDamage = perHitDamage;
        Hits = hits;
        UsedVanilla = usedVanilla;
        UsedDryRun = usedDryRun;
        UsedFallback = usedFallback;
        TargetKilled = targetKilled;
        BlockedDamage = blockedDamage;
        UnblockedDamage = unblockedDamage;
        OverkillDamage = overkillDamage;
    }

    /// <summary>总伤害估值（Hook 修正后每段截断 × 段数；与卡面预览同口径）。</summary>
    public int TotalDamage { get; }

    public int PerHitDamage { get; }

    public int Hits { get; }

    /// <summary>走了原版 Hook 管线（`Hook.ModifyDamage` / `Hook.ModifyAttackHitCount`）。</summary>
    public bool UsedVanilla { get; }

    /// <summary>走了原版试算（`CreatureCmd.GetDamageResultsPreview`）。</summary>
    public bool UsedDryRun { get; }

    /// <summary>走了旧的纯公式兜底（`WakuuCardVarReader` + `WakuuCombatModifiers`）。</summary>
    public bool UsedFallback { get; }

    /// <summary>对指定目标是否会击杀（试算 `WasTargetKilled`；没走试算时按「总伤害 ≥ 当前血 + 格挡」）。</summary>
    public bool TargetKilled { get; }

    public int BlockedDamage { get; }

    public int UnblockedDamage { get; }

    public int OverkillDamage { get; }
}

/// <summary>一次格挡估值的来源与数值。</summary>
internal readonly struct WakuuBlockEstimate
{
    public WakuuBlockEstimate(int block, bool usedVanilla, bool usedFallback)
    {
        Block = block;
        UsedVanilla = usedVanilla;
        UsedFallback = usedFallback;
    }

    public int Block { get; }

    public bool UsedVanilla { get; }

    public bool UsedFallback { get; }
}

/// <summary>
/// 瓦库伤害/格挡估值的**原版管线适配层**（2026-12-19，可行方案 §4.2 推荐路线落地）：
/// B 主干（`Hook.ModifyDamage` / `Hook.ModifyBlock` / `Hook.ModifyAttackHitCount`）
/// + 卡牌专用变量补取（`CalculatedDamage` / `OstyDamage` / `CalculatedBlock` / `HitCount` / `CalculatedHits`）
/// + 按需 C 试算（`CreatureCmd.GetDamageResultsPreview`，用于斩杀/格挡吸收）
/// + 现有粗估兜底（无战斗上下文 / 无标准变量 / 任何异常 ⇒ 回退旧公式）。
///
/// <para>⚠ 为什么不再手搓公式：原版全部修正（力量、活力、虚弱、易伤、钢笔尖、纸蛙、纸鹤、
/// 包围/背刺、无实体 Cap、格挡翻倍、第三方遗物/Power/附魔 Hook）都在 Hook 监听者里；
/// 手搓只抄了 5 项迟早漂移。路线 B 的入参与原版预览/实际结算同一套：
/// 传 `BaseValue`（Hook 自己叠附魔，**不要**先乘附魔）、按 `owner`/`dealer`/`target` 算，
/// `CardPreviewMode.None`（与 `CreatureCmd.Damage` / `AttackIntent` 一致）。</para>
///
/// <para>⚠ 任何一步都不许把异常抛给调用方（BUG-30 / r204 教训：异常冒穿 `TryDecideNext`
/// 会让选择器作用域以异常退出 ⇒ 看门狗重启失败 ⇒ 遗物反复闪 + 当回合不出牌）；
/// 每个字段粒度 catch 后走 <see cref="EstimateDamageLegacy"/> / <see cref="EstimateBlockLegacy"/>。</para>
/// </summary>
internal static class WakuuCardEstimate
{
    private const string KeyDamage = "Damage";
    private const string KeyCalculatedDamage = "CalculatedDamage";
    private const string KeyOstyDamage = "OstyDamage";
    private const string KeyBlock = "Block";
    private const string KeyCalculatedBlock = "CalculatedBlock";
    private const string KeyRepeat = "Repeat";
    private const string KeyHitCount = "HitCount";
    private const string KeyCalculatedHits = "CalculatedHits";

    /// <summary>统计/自证日志的每 N 次估值打一条耗时汇总（实测 Hook 遍历成本，§4.2 #7）。</summary>
    private const int StatsLogInterval = 256;

    private static readonly HashSet<string> _loggedVanillaCombats = new(StringComparer.Ordinal);
    private static readonly HashSet<string> _loggedDryRunCombats = new(StringComparer.Ordinal);
    private static readonly HashSet<string> _loggedFallbacks = new(StringComparer.Ordinal);
    private static readonly HashSet<string> _loggedDryRunErrors = new(StringComparer.Ordinal);

    private static long _calls;
    private static long _vanillaCalls;
    private static long _dryRunCalls;
    private static long _fallbackCalls;
    private static long _totalTicks;
    private static long _maxTicks;

    private enum DamageSpecStatus
    {
        Ok,
        NoDamageVar,
        Unsupported,
    }

    private readonly struct DamageSpec
    {
        public DamageSpec(decimal baseDamage, ValueProp props, Creature? dealer)
        {
            BaseDamage = baseDamage;
            Props = props;
            Dealer = dealer;
        }

        public decimal BaseDamage { get; }

        public ValueProp Props { get; }

        public Creature? Dealer { get; }
    }

    // ------------------------------------------------------------------
    // 对外入口（伤害）
    // ------------------------------------------------------------------

    /// <summary>
    /// 伤害估值（主干 Hook + 卡牌专用变量；不跑 dry-run）。
    /// <paramref name="enemiesIntangible"/> = 旧口径"打上去白打（无实体/免伤）"短路：每段固定 1 点（与旧行为一致）。
    /// </summary>
    internal static WakuuDamageEstimate EstimateDamage(
        CardModel card,
        Player owner,
        bool enemiesIntangible,
        Creature? target = null)
    {
        return EstimateDamageInternal(card, owner, target, enemiesIntangible, useDryRun: false);
    }

    /// <summary>
    /// 会不会斩杀指定敌人（斩杀 / 有效伤害判据的**精算入口**）：
    /// 目标非无实体时走 `CreatureCmd.GetDamageResultsPreview` 试算（`WasTargetKilled` / 格挡吸收 / 重定向）；
    /// 试算不可用时退回「Hook 修正后总伤害 ≥ 当前血 + 格挡」。
    /// </summary>
    internal static bool WouldKill(CardModel card, Player owner, Creature? enemy, out WakuuDamageEstimate estimate)
    {
        estimate = default;
        try
        {
            if (card == null || owner == null || enemy == null || !enemy.IsAlive)
            {
                return false;
            }

            if (WakuuEnemyTargeting.IsDamageImmune(enemy))
            {
                return false;
            }

            bool intangible = WakuuEnemyTargeting.IsIntangible(enemy);
            estimate = EstimateDamageInternal(card, owner, enemy, enemiesIntangible: false, useDryRun: !intangible);
            if (!intangible && estimate.UsedDryRun)
            {
                return estimate.TargetKilled;
            }

            return WakuuDamageMath.CanKillWithDamage(estimate.TotalDamage, enemy.CurrentHp, enemy.Block);
        }
        catch
        {
            estimate = default;
            return false;
        }
    }

    // ------------------------------------------------------------------
    // 对外入口（格挡）
    // ------------------------------------------------------------------

    /// <summary>
    /// 格挡估值（主干 `Hook.ModifyBlock`：卡面/计算格挡 + 敏捷/脆弱 + 格挡翻倍遗物/Power + 第三方 Hook）。
    /// 回退旧公式时 `UsedVanilla=false` —— 调用方补格挡翻倍时只看回退结果，避免与 Hook 双算。
    /// </summary>
    internal static WakuuBlockEstimate EstimateBlock(CardModel card, Player owner)
    {
        long startTicks = Stopwatch.GetTimestamp();
        ICombatState? combatState = SafeCombatState(card, owner);
        int combatKey = CombatKeyOf(combatState);
        bool logged = false;

        if (card != null && owner?.Creature != null && combatState != null)
        {
            try
            {
                IReadOnlyDictionary<string, DynamicVar>? vars = WakuuCardVarReader.VarsOrNull(card);
                if (vars != null)
                {
                    if (vars.TryGetValue(KeyBlock, out DynamicVar? blockVar) && blockVar != null)
                    {
                        if (blockVar is BlockVar blockVarTyped)
                        {
                            decimal modified = Hook.ModifyBlock(
                                combatState,
                                owner.Creature,
                                blockVarTyped.BaseValue,
                                blockVarTyped.Props,
                                card,
                                null,
                                out _);
                            int block = WakuuDamageMath.PerHitFromDecimal(modified);
                            Record(usedVanilla: true, usedDryRun: false, usedFallback: false, startTicks, card, combatKey);
                            return new WakuuBlockEstimate(block, usedVanilla: true, usedFallback: false);
                        }

                        // 同名异型（第三方卡）：不硬转型（BUG-30），回退旧口径。
                        LogFallbackOnce(card, combatKey, "Block 变量不是 BlockVar");
                        logged = true;
                    }
                    else if (vars.TryGetValue(KeyCalculatedBlock, out DynamicVar? calculatedBlockVar)
                        && calculatedBlockVar is CalculatedBlockVar calculatedBlock)
                    {
                        decimal baseBlock = calculatedBlock.Calculate(null);
                        decimal modified = Hook.ModifyBlock(
                            combatState,
                            owner.Creature,
                            baseBlock,
                            calculatedBlock.Props,
                            card,
                            null,
                            out _);
                        int block = WakuuDamageMath.PerHitFromDecimal(modified);
                        Record(usedVanilla: true, usedDryRun: false, usedFallback: false, startTicks, card, combatKey);
                        return new WakuuBlockEstimate(block, usedVanilla: true, usedFallback: false);
                    }
                    else
                    {
                        // 没有格挡变量（攻击牌 / 能力牌等）：旧口径同样返回 0，不走兜底、不记日志。
                        return new WakuuBlockEstimate(0, usedVanilla: false, usedFallback: false);
                    }
                }
            }
            catch (Exception exception)
            {
                LogFallbackOnce(card, combatKey, $"格挡Hook异常: {Truncate(exception.Message)}");
                logged = true;
            }
        }

        int legacyBlock = EstimateBlockLegacy(card, owner);
        if (!logged && combatState != null && owner?.Creature != null)
        {
            // 没有值得记日志的异常（例如无战斗上下文）时静默回退；只要有实体卡就留一次锚点。
            LogFallbackOnceIfHasBlockVar(card, combatKey, "缺少战斗上下文或标准格挡变量");
        }

        Record(usedVanilla: false, usedDryRun: false, usedFallback: true, startTicks, card, combatKey);
        return new WakuuBlockEstimate(legacyBlock, usedVanilla: false, usedFallback: true);
    }

    // ------------------------------------------------------------------
    // 伤害主干
    // ------------------------------------------------------------------

    private static WakuuDamageEstimate EstimateDamageInternal(
        CardModel card,
        Player owner,
        Creature? target,
        bool enemiesIntangible,
        bool useDryRun)
    {
        long startTicks = Stopwatch.GetTimestamp();
        ICombatState? combatState = SafeCombatState(card, owner);
        int combatKey = CombatKeyOf(combatState);

        if (card != null && owner?.Creature != null && combatState != null)
        {
            DamageSpecStatus status;
            DamageSpec spec = default;
            try
            {
                status = TryReadDamageSpec(card, owner, target, out spec);
            }
            catch (Exception exception)
            {
                LogFallbackOnce(card, combatKey, $"伤害变量读取异常: {Truncate(exception.Message)}");
                WakuuDamageEstimate legacyOnReadError = EstimateDamageLegacy(card, owner, enemiesIntangible, target);
                Record(usedVanilla: false, usedDryRun: false, usedFallback: true, startTicks, card, combatKey);
                return legacyOnReadError;
            }

            if (status == DamageSpecStatus.NoDamageVar)
            {
                // 没有标准伤害变量（纯技能/能力等）：旧口径同样 0，不记日志、不计统计。
                return default;
            }

            if (status == DamageSpecStatus.Unsupported)
            {
                LogFallbackOnce(card, combatKey, "同名伤害变量不是标准 DamageVar（不硬转型）");
                WakuuDamageEstimate legacyUnsupported = EstimateDamageLegacy(card, owner, enemiesIntangible, target);
                Record(usedVanilla: false, usedDryRun: false, usedFallback: true, startTicks, card, combatKey);
                return legacyUnsupported;
            }

            try
            {
                if (!TryReadHits(card, combatState, target, out int hits))
                {
                    LogFallbackOnce(card, combatKey, "段数变量读取失败");
                    WakuuDamageEstimate legacyHits = EstimateDamageLegacy(card, owner, enemiesIntangible, target);
                    Record(usedVanilla: false, usedDryRun: false, usedFallback: true, startTicks, card, combatKey);
                    return legacyHits;
                }

                if (enemiesIntangible)
                {
                    // 与旧口径一致：整场打上去白打时每段固定 1 点（目标未指定时走这里，Hook 不会替我们 Cap）。
                    int perHitIntangible = hits > 0 ? 1 : 0;
                    int totalIntangible = hits > 0 ? hits : 0;
                    Record(usedVanilla: true, usedDryRun: false, usedFallback: false, startTicks, card, combatKey);
                    return new WakuuDamageEstimate(
                        totalIntangible,
                        perHitIntangible,
                        Math.Max(0, hits),
                        usedVanilla: true,
                        usedDryRun: false,
                        usedFallback: false,
                        targetKilled: target != null
                            && totalIntangible > 0
                            && totalIntangible >= WakuuDamageMath.RequiredDamage(target.CurrentHp, target.Block));
                }

                if (hits <= 0)
                {
                    Record(usedVanilla: true, usedDryRun: false, usedFallback: false, startTicks, card, combatKey);
                    return new WakuuDamageEstimate(0, 0, 0, usedVanilla: true, usedDryRun: false, usedFallback: false);
                }

                decimal modified = Hook.ModifyDamage(
                    owner.RunState,
                    combatState,
                    target,
                    spec.Dealer,
                    spec.BaseDamage,
                    spec.Props,
                    card,
                    null,
                    ModifyDamageHookType.All,
                    CardPreviewMode.None,
                    out _);

                int perHitDamage = WakuuDamageMath.PerHitFromDecimal(modified);
                int totalDamage = WakuuDamageMath.TotalDamage(perHitDamage, hits);
                bool targetKilled = false;
                bool usedDryRun = false;
                int blockedDamage = 0;
                int unblockedDamage = 0;
                int overkillDamage = 0;

                if (useDryRun
                    && target != null
                    && totalDamage > 0
                    && !WakuuEnemyTargeting.IsIntangible(target))
                {
                    try
                    {
                        // 试算：传「每段已截断后的总伤害」⇒ 格挡吸收 / 重定向（Osty / Wuppy）/ HP 损失修正
                        // 都按原版 `GetDamageResults` 的 dry-run 走一遍；不写状态、不播 VFX、不调异步 Hook。
                        List<DamageResult> results = CreatureCmd.GetDamageResultsPreview(
                            owner.RunState,
                            combatState,
                            target,
                            totalDamage,
                            spec.Props,
                            spec.Dealer,
                            card,
                            DamagePreviewTiming.Immediate);
                        if (results != null)
                        {
                            usedDryRun = true;
                            foreach (DamageResult result in results)
                            {
                                if (result == null || !ReferenceEquals(result.Receiver, target))
                                {
                                    continue;
                                }

                                blockedDamage += result.BlockedDamage;
                                unblockedDamage += result.UnblockedDamage;
                                overkillDamage += result.OverkillDamage;
                                if (result.WasTargetKilled)
                                {
                                    targetKilled = true;
                                }
                            }
                        }
                    }
                    catch (Exception exception)
                    {
                        LogDryRunErrorOnce(card, combatKey, exception);
                    }
                }

                if (!usedDryRun && target != null)
                {
                    targetKilled = WakuuDamageMath.CanKillWithDamage(totalDamage, target.CurrentHp, target.Block);
                }

                Record(usedVanilla: true, usedDryRun: usedDryRun, usedFallback: false, startTicks, card, combatKey);
                return new WakuuDamageEstimate(
                    totalDamage,
                    perHitDamage,
                    hits,
                    usedVanilla: true,
                    usedDryRun: usedDryRun,
                    usedFallback: false,
                    targetKilled,
                    blockedDamage,
                    unblockedDamage,
                    overkillDamage);
            }
            catch (Exception exception)
            {
                LogFallbackOnce(card, combatKey, $"伤害Hook异常: {Truncate(exception.Message)}");
            }
        }

        WakuuDamageEstimate legacy = EstimateDamageLegacy(card, owner, enemiesIntangible, target);
        Record(usedVanilla: false, usedDryRun: false, usedFallback: true, startTicks, card, combatKey);
        return legacy;
    }

    private static DamageSpecStatus TryReadDamageSpec(
        CardModel card,
        Player owner,
        Creature? target,
        out DamageSpec spec)
    {
        spec = default;
        IReadOnlyDictionary<string, DynamicVar>? vars = WakuuCardVarReader.VarsOrNull(card);
        if (vars == null)
        {
            return DamageSpecStatus.NoDamageVar;
        }

        if (vars.TryGetValue(KeyDamage, out DynamicVar? damageVar) && damageVar != null)
        {
            if (damageVar is DamageVar typedDamage)
            {
                spec = new DamageSpec(typedDamage.BaseValue, typedDamage.Props, owner.Creature);
                return DamageSpecStatus.Ok;
            }

            return DamageSpecStatus.Unsupported;
        }

        if (vars.TryGetValue(KeyCalculatedDamage, out DynamicVar? calculatedVar) && calculatedVar != null)
        {
            if (calculatedVar is CalculatedDamageVar calculatedDamage)
            {
                decimal baseDamage = calculatedDamage.Calculate(target);
                Creature? dealer = calculatedDamage.IsFromOsty ? owner.Osty : owner.Creature;
                spec = new DamageSpec(baseDamage, calculatedDamage.Props, dealer);
                return DamageSpecStatus.Ok;
            }

            return DamageSpecStatus.Unsupported;
        }

        if (vars.TryGetValue(KeyOstyDamage, out DynamicVar? ostyVar) && ostyVar != null)
        {
            if (ostyVar is OstyDamageVar ostyDamage)
            {
                spec = new DamageSpec(ostyDamage.BaseValue, ostyDamage.Props, owner.Osty);
                return DamageSpecStatus.Ok;
            }

            return DamageSpecStatus.Unsupported;
        }

        return DamageSpecStatus.NoDamageVar;
    }

    /// <summary>
    /// 段数（与 `ScoredWakuuBrain.Describe` 的 `hitCount` 同一口径）：
    /// `HitCountVar`（含自定义名，如 MadScience 的 `ViolenceHits`）/ `"HitCount"` → `CalculatedHits`（`CalculatedVar.Calculate` + Hook）
    /// → `Repeat`（旧口径，至少 1）。
    /// ⚠ 顺序不能反：原版 `Refract` / `TearAsunder` 同时带 `RepeatVar`（那是其它效果用的），
    /// 实际命中数由 `HitCountVar` / `CalculatedHitCountVar` 决定（TearAsunder 的 Repeat=1、CalculatedHits 才是真段数）。
    /// </summary>
    private static bool TryReadHits(CardModel card, ICombatState combatState, Creature? target, out int hits)
    {
        hits = 1;
        try
        {
            IReadOnlyDictionary<string, DynamicVar>? vars = WakuuCardVarReader.VarsOrNull(card);
            if (vars != null)
            {
                DynamicVar? hitCountVar = null;
                if (vars.TryGetValue(KeyHitCount, out DynamicVar? byName) && byName != null)
                {
                    hitCountVar = byName;
                }
                else
                {
                    foreach (KeyValuePair<string, DynamicVar> pair in vars)
                    {
                        if (pair.Value is HitCountVar)
                        {
                            hitCountVar = pair.Value;
                            break;
                        }
                    }
                }

                if (hitCountVar != null)
                {
                    int baseHits = Math.Max(0, ReadVarInt(hitCountVar));
                    decimal modified = baseHits;
                    if (TryBuildHitCountStub(card, out AttackCommand? stub))
                    {
                        modified = Hook.ModifyAttackHitCount(combatState, stub!, baseHits);
                    }

                    hits = WakuuDamageMath.HitsFromDecimal(modified);
                    return true;
                }

                CalculatedVar? calculatedHits = null;
                if (vars.TryGetValue(KeyCalculatedHits, out DynamicVar? byCalcKey) && byCalcKey is CalculatedVar explicitCalc)
                {
                    calculatedHits = explicitCalc;
                }
                else
                {
                    foreach (KeyValuePair<string, DynamicVar> pair in vars)
                    {
                        if (pair.Value is CalculatedVar calcVar
                            && pair.Key.Contains("Hits", StringComparison.OrdinalIgnoreCase))
                        {
                            calculatedHits = calcVar;
                            break;
                        }
                    }
                }

                if (calculatedHits != null)
                {
                    // 原版（Barrage / FiendFire 等）OnPlay 与 CalculatedHitCountVar 预览都是先 `(int)Calculate` 截断，
                    // 再交给 `AttackCommand.WithHitCount` ⇒ `Hook.ModifyAttackHitCount`，实际循环按小数上取整。
                    decimal rawHits = calculatedHits.Calculate(target);
                    int baseHits = rawHits <= 0m ? 0 : rawHits >= int.MaxValue ? int.MaxValue : (int)rawHits;
                    decimal modified = baseHits;
                    if (TryBuildHitCountStub(card, out AttackCommand? stub))
                    {
                        modified = Hook.ModifyAttackHitCount(combatState, stub!, baseHits);
                    }

                    hits = WakuuDamageMath.HitsFromDecimal(modified);
                    return true;
                }
            }
        }
        catch (Exception)
        {
            return false;
        }

        if (WakuuCardVarReader.TryReadInt(card, KeyRepeat, out int repeat))
        {
            hits = WakuuVarMath.RepeatOrDefault(hasVar: true, repeat);
            return true;
        }

        hits = 1;
        return true;
    }

    private static int ReadVarInt(DynamicVar dynamicVar)
    {
        try
        {
            return dynamicVar.IntValue;
        }
        catch
        {
            return 0;
        }
    }

    private static bool TryBuildHitCountStub(CardModel card, out AttackCommand? stub)
    {
        stub = null;
        try
        {
            stub = DamageCmd.Attack(0m).FromCard(card, null);
            return true;
        }
        catch
        {
            return false;
        }
    }

    // ------------------------------------------------------------------
    // 旧公式兜底（WakuuCardVarReader 类型无关读取 + WakuuCombatModifiers 手搓修正）
    // ------------------------------------------------------------------

    private static WakuuDamageEstimate EstimateDamageLegacy(
        CardModel? card,
        Player? owner,
        bool enemiesIntangible,
        Creature? target)
    {
        try
        {
            if (card == null || owner == null)
            {
                return new WakuuDamageEstimate(0, 0, 0, false, false, true);
            }

            int perHit = 0;
            bool fromOsty = false;
            if (!WakuuCardVarReader.TryReadEnchantedInt(card, KeyDamage, out perHit))
            {
                perHit = 0;
                IReadOnlyDictionary<string, DynamicVar>? vars = WakuuCardVarReader.VarsOrNull(card);
                if (vars != null
                    && vars.TryGetValue(KeyCalculatedDamage, out DynamicVar? calculatedVar)
                    && calculatedVar is CalculatedDamageVar calculatedDamage)
                {
                    perHit = Math.Max(0, (int)calculatedDamage.Calculate(target));
                    fromOsty = calculatedDamage.IsFromOsty;
                }
                else if (vars != null
                    && vars.TryGetValue(KeyOstyDamage, out DynamicVar? ostyVar)
                    && ostyVar is OstyDamageVar
                    && WakuuCardVarReader.TryReadEnchantedInt(card, KeyOstyDamage, out int ostyValue))
                {
                    perHit = Math.Max(0, ostyValue);
                    fromOsty = true;
                }
            }

            if (perHit <= 0)
            {
                return new WakuuDamageEstimate(0, 0, 0, false, false, true);
            }

            int hits = 1;
            IReadOnlyDictionary<string, DynamicVar>? hitVars = WakuuCardVarReader.VarsOrNull(card);
            if (hitVars != null
                && hitVars.TryGetValue(KeyCalculatedHits, out DynamicVar? hitVar)
                && hitVar is CalculatedVar calculatedHits)
            {
                hits = WakuuDamageMath.HitsFromDecimal(calculatedHits.Calculate(target));
            }
            else if (WakuuCardVarReader.TryReadInt(card, KeyHitCount, out int hitCount))
            {
                hits = Math.Max(0, hitCount);
            }
            else if (WakuuCardVarReader.TryReadInt(card, KeyRepeat, out int repeat))
            {
                hits = WakuuVarMath.RepeatOrDefault(hasVar: true, repeat);
            }

            if (hits <= 0)
            {
                return new WakuuDamageEstimate(0, 0, 0, false, false, true);
            }

            if (enemiesIntangible)
            {
                return new WakuuDamageEstimate(
                    hits,
                    perHitDamage: 1,
                    hits,
                    usedVanilla: false,
                    usedDryRun: false,
                    usedFallback: true,
                    targetKilled: target != null
                        && hits >= WakuuDamageMath.RequiredDamage(target.CurrentHp, target.Block));
            }

            int strength = 0;
            if (!fromOsty)
            {
                try
                {
                    strength = owner.Creature.GetPowerAmount<StrengthPower>();
                }
                catch
                {
                    strength = 0;
                }
            }

            bool penNib = !fromOsty && card.Type == CardType.Attack && WakuuCardValue.IsPenNibPrimed(owner);
            int deliveredPerHit = WakuuCombatModifiers.AttackPerHit(
                perHit,
                strength,
                attackerWeak: !fromOsty && WakuuCardValue.IsAttackerWeak(owner),
                targetVulnerable: WakuuCardValue.IsVulnerable(target),
                vigor: fromOsty ? 0 : WakuuCardValue.GetVigorAmount(owner),
                damageDoubled: penNib);
            int total = WakuuDamageMath.TotalDamage(deliveredPerHit, hits);
            return new WakuuDamageEstimate(
                total,
                deliveredPerHit,
                hits,
                usedVanilla: false,
                usedDryRun: false,
                usedFallback: true,
                targetKilled: target != null && WakuuDamageMath.CanKillWithDamage(total, target.CurrentHp, target.Block));
        }
        catch
        {
            return new WakuuDamageEstimate(0, 0, 0, false, false, true);
        }
    }

    private static int EstimateBlockLegacy(CardModel? card, Player? owner)
    {
        try
        {
            if (card == null || owner == null)
            {
                return 0;
            }

            if (!WakuuCardVarReader.TryReadEnchantedInt(card, KeyBlock, out int baseBlock))
            {
                return 0;
            }

            int dexterity = owner.Creature.GetPowerAmount<DexterityPower>();
            return WakuuCombatModifiers.BlockGain(baseBlock, dexterity, ownerFrail: WakuuCardValue.IsFrail(owner));
        }
        catch
        {
            return 0;
        }
    }

    // ------------------------------------------------------------------
    // 上下文 / 日志（实测耗时锚点 + WAKUU_ESTIMATE_SOURCE 来源自证）
    // ------------------------------------------------------------------

    private static ICombatState? SafeCombatState(CardModel? card, Player? owner)
    {
        try
        {
            return card?.CombatState ?? owner?.Creature?.CombatState;
        }
        catch
        {
            return null;
        }
    }

    private static int CombatKeyOf(ICombatState? combatState)
    {
        try
        {
            return combatState?.GetHashCode() ?? 0;
        }
        catch
        {
            return 0;
        }
    }

    private static void Record(
        bool usedVanilla,
        bool usedDryRun,
        bool usedFallback,
        long startTicks,
        CardModel? card,
        int combatKey)
    {
        long elapsed = Stopwatch.GetTimestamp() - startTicks;
        _calls++;
        if (usedVanilla)
        {
            _vanillaCalls++;
        }

        if (usedDryRun)
        {
            _dryRunCalls++;
        }

        if (usedFallback)
        {
            _fallbackCalls++;
        }

        _totalTicks += elapsed;
        if (elapsed > _maxTicks)
        {
            _maxTicks = elapsed;
        }

        if (usedVanilla && AddBounded(_loggedVanillaCombats, combatKey.ToString()))
        {
            LocalMultiControlLogger.Info(
                $"瓦库估值: WAKUU_ESTIMATE_SOURCE=vanilla, combat={combatKey}, 首次卡={SafeEntry(card)}（复用原版 Hook 管线）");
        }

        if (usedDryRun && AddBounded(_loggedDryRunCombats, combatKey.ToString()))
        {
            LocalMultiControlLogger.Info(
                $"瓦库估值: WAKUU_ESTIMATE_SOURCE=dryrun, combat={combatKey}, 首次卡={SafeEntry(card)}（GetDamageResultsPreview 试算）");
        }

        if (_calls % StatsLogInterval == 0)
        {
            double frequency = Stopwatch.Frequency;
            double averageMs = _totalTicks * 1000.0 / frequency / _calls;
            double maxMs = _maxTicks * 1000.0 / frequency;
            LocalMultiControlLogger.Info(
                $"瓦库估值统计: calls={_calls}, vanilla={_vanillaCalls}, dryrun={_dryRunCalls}, fallback={_fallbackCalls}, "
                + $"平均={averageMs:F2}ms, 最大={maxMs:F2}ms");
        }
    }

    private static bool AddBounded(HashSet<string> set, string key)
    {
        if (set.Count > 64)
        {
            set.Clear();
        }

        return set.Add(key);
    }

    private static void LogFallbackOnce(CardModel? card, int combatKey, string reason)
    {
        string key = $"{combatKey}|{SafeEntry(card)}|{reason}";
        if (_loggedFallbacks.Count > 256)
        {
            _loggedFallbacks.Clear();
        }

        if (_loggedFallbacks.Add(key))
        {
            LocalMultiControlLogger.Warn(
                $"瓦库估值: WAKUU_ESTIMATE_SOURCE=fallback, combat={combatKey}, card={SafeEntry(card)}, reason={reason}");
        }
    }

    private static void LogFallbackOnceIfHasBlockVar(CardModel? card, int combatKey, string reason)
    {
        try
        {
            IReadOnlyDictionary<string, DynamicVar>? vars = WakuuCardVarReader.VarsOrNull(card);
            if (vars != null && (vars.ContainsKey(KeyBlock) || vars.ContainsKey(KeyCalculatedBlock)))
            {
                LogFallbackOnce(card, combatKey, reason);
            }
        }
        catch
        {
            // 读不到变量时不为了日志再抛一次。
        }
    }

    private static void LogDryRunErrorOnce(CardModel? card, int combatKey, Exception exception)
    {
        string key = $"{combatKey}|{SafeEntry(card)}";
        if (_loggedDryRunErrors.Count > 128)
        {
            _loggedDryRunErrors.Clear();
        }

        if (_loggedDryRunErrors.Add(key))
        {
            LocalMultiControlLogger.Warn(
                $"瓦库估值试算失败，改用 Hook 伤害算术判斩杀: card={SafeEntry(card)}, error={Truncate(exception.Message)}");
        }
    }

    private static string SafeEntry(CardModel? card)
    {
        try
        {
            return card?.Id.Entry ?? "unknown";
        }
        catch
        {
            return "unknown";
        }
    }

    private static string Truncate(string? message)
    {
        if (string.IsNullOrEmpty(message))
        {
            return string.Empty;
        }

        return message!.Length <= 160 ? message : message.Substring(0, 160);
    }
}
