using System;
using System.Collections.Generic;
using HarmonyLib;
using LocalMultiControl.Scripts.Runtime;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.MonsterMoves.Intents;
using MegaCrit.Sts2.Core.ValueProps;

namespace LocalMultiControl.Scripts.Patch;

/// <summary>
/// 敌人**意图伤害数字**按「当前受控席位」重算（2026-12-01 候选-2）。
///
/// 原版 <c>AttackIntent.GetSingleDamage</c>（`sts2src/src/Core/MonsterMoves/Intents/AttackIntent.cs:84`）
/// 用的是 <c>LocalContext.GetMe(owner.CombatState)</c> —— 也就是**回环上下文**那一席，而不是
/// 「现在屏幕上显示的是谁」。本地多控下这两者会分叉（自动化作用域会把上下文对齐到归属者，
/// 受控位仍停在真人）⇒ 显示出来的意图数字可能带着**另一个席位**的力量/虚弱等修正，
/// 与实际挨打对不上。
///
/// 修法：只在"前台席位 ≠ 上下文席位"时，用前台席位重走一遍 `Hook.ModifyDamage` 覆盖返回值。
/// 这个属性**只用于显示**（图标档位 / 描述 / 动画，全仓库其它调用点为零），改它不影响真实结算。
/// </summary>
[HarmonyPatch(typeof(AttackIntent), nameof(AttackIntent.GetSingleDamage))]
internal static class AttackIntentForegroundDamagePatch
{
    /// <summary>锚点去重（同一个敌人 + 同一对数值只记一次，避免每帧刷屏）。</summary>
    private static readonly HashSet<string> _loggedKeys = new(StringComparer.Ordinal);

    /// <summary>
    /// 重算结果短缓存：`Hook.ModifyDamage` 要遍历全部 hook 监听者（第三方 mod 也在里面），
    /// 而意图数字是**每帧 / 每次描述**都会被问一次的。缓存 300ms 把开销压到每秒几次，
    /// 代价只是"玩家这回合刚加的力量最多晚 0.3s 体现在数字上"。
    /// </summary>
    private static readonly Dictionary<string, (int Value, long AtMs)> _cache = new(StringComparer.Ordinal);

    private const long CacheTtlMs = 300L;

    /// <summary>
    /// "补丁确实在跑"的一次性自证（每场战斗首次调用打一条）。
    /// 没有它的话，"锚点 0 条"分不清是"补丁没挂上"还是"这局前台与上下文从没分叉"（2026-12-01 实机就是后者）。
    /// </summary>
    private static readonly HashSet<int> _readyLoggedCombats = new();

    [HarmonyPrefix]
    private static bool Prefix(AttackIntent __instance, Creature owner, ref int __result)
    {
        if (!LocalSelfCoopContext.IsEnabled || owner == null)
        {
            return true;
        }

        try
        {
            ICombatState? combatState = owner.CombatState;
            if (combatState == null || __instance.DamageCalc == null)
            {
                return true;
            }

            LogReadyOnce(combatState);

            ulong foregroundId = LocalSeatSource.ForegroundSeatId();
            if (foregroundId == 0UL)
            {
                return true;
            }

            Player? foreground = combatState.GetPlayer(foregroundId);
            if (foreground?.Creature == null || !foreground.Creature.IsAlive)
            {
                return true;
            }

            // 原版口径本来就是"上下文那一席"：两者相同就什么都不用做（单席 / 后台托管时零开销）。
            Player? context = LocalContext.GetMe(combatState);
            if (context == null || context == foreground)
            {
                return true;
            }

            string cacheKey = $"{owner.CombatId}|{context.NetId}|{foreground.NetId}";
            long nowMs = System.Environment.TickCount64;
            if (_cache.TryGetValue(cacheKey, out (int Value, long AtMs) cached)
                && nowMs - cached.AtMs <= CacheTtlMs)
            {
                __result = cached.Value;
                return false;
            }

            decimal modified = Hook.ModifyDamage(
                foreground.RunState,
                combatState,
                foreground.Creature,
                owner,
                __instance.DamageCalc(),
                ValueProp.Move,
                null,
                null,
                ModifyDamageHookType.All,
                CardPreviewMode.None,
                out IEnumerable<AbstractModel> _);
            int recomputed = Math.Max(0, (int)modified);
            __result = recomputed;

            if (_cache.Count > 256)
            {
                _cache.Clear();
            }

            _cache[cacheKey] = (recomputed, nowMs);

            LogOnce(owner, context, foreground, recomputed);
            return false;
        }
        catch (Exception exception)
        {
            // 探针式修正：算不出来就交回原实现，绝不因为"意图数字"把渲染链打断。
            LocalMultiControlLogger.Warn($"意图伤害按受控席位重算失败，回退原版: {exception.Message}");
            return true;
        }
    }

    private static void LogReadyOnce(ICombatState combatState)
    {
        int combatId = combatState.GetHashCode();
        if (_readyLoggedCombats.Count > 64)
        {
            _readyLoggedCombats.Clear();
        }

        if (!_readyLoggedCombats.Add(combatId))
        {
            return;
        }

        LocalMultiControlLogger.Info(
            $"意图伤害按受控席位重算已就位: combat={combatId}, 前台={LocalSeatSource.ForegroundSeatId()}, "
            + $"上下文={LocalSeatSource.ContextSeatId()?.ToString() ?? "null"}（只有两者不同时才会改写显示值）");
    }

    private static void LogOnce(Creature owner, Player context, Player foreground, int value)
    {
        if (_loggedKeys.Count > 128)
        {
            _loggedKeys.Clear();
        }

        string key = $"{owner.CombatId}|{context.NetId}|{foreground.NetId}|{value}";
        if (!_loggedKeys.Add(key))
        {
            return;
        }

        LocalMultiControlLogger.Info(
            $"意图伤害按受控席位重算: enemy={owner.LogName}, 原上下文={context.NetId}, 前台={foreground.NetId}, 显示={value}");
    }
}
