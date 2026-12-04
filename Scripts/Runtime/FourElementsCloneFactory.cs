#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using LocalMultiControl.Scripts.Models.Powers;
using LocalMultiControl.Scripts.Models.Relics;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Nodes.Rooms;

namespace LocalMultiControl.Scripts.Runtime;

/// <summary>
/// 「四权之神」的**分身工厂**：由遗物 <see cref="LocalWakuuFourElementsRelic"/> 的死亡触发调用，
/// 一次爆出 <see cref="FourElementsPolicy.CloneCount"/> 个临时玩家（瓦库托管），
/// 各带 1/4 血 + 本体第一个遗物 + 一种四色 buff（喜 / 怒 / 哀 / 乐）。
///
/// 生成顺序**逐项照抄** <see cref="HellwarWarGodFactory.TrySpawn"/>（那套顺序是四轮实机踩出来的）：
/// <code>
/// Player.CreateForNewRun(角色, unlock, 临时席位号)
///   → 血上限/当前血改成 1/4
///   → AttachToRun（★ 漏了 ⇒ 卡组 Owner 空、受击统计缺条目 ⇒ "分身不会被打"）
///   → 复制本体第一个遗物
///   → state.AddPlayer + ResetCombatState + PopulateCombatState（★ 漏了 ⇒ 真人抽牌 NRE ⇒ turn loop died）
///   → 临时席位登记 + 动作队列
///   → CombatManager.AddCreature + NCombatRoom.AddCreature（立绘/血条）
///   → MarkReadyToEndTurnIfMidPlayerTurn（★ 漏了 ⇒ 真人不能结束回合）
///   → 异步收尾：AfterCreatureAdded / 遗物开战钩子 / 四色 buff
/// </code>
///
/// ⚠ 三件**刻意不做**的事：
/// <list type="bullet">
/// <item>**不进 `runState.Players`**（H1 硬约束；进了就撞"结构外成员"整套补丁）；</item>
/// <item>**不拿战斗奖励**（临时席位，`CleanupBeforeRewards` 会在发奖前摘掉）；</item>
/// <item>**不给【无实体】保命**（战神的召唤保护是战神的档位强度设计；分身是"死了才出现"的补偿手段，
///   先按原样跑，实机觉得太脆再加）。</item>
/// </list>
/// </summary>
internal static class FourElementsCloneFactory
{
    private sealed class Registration
    {
        internal Registration(Player player, ulong ownerNetId)
        {
            Player = player;
            OwnerNetId = ownerNetId;
        }

        internal Player Player { get; }

        internal ulong OwnerNetId { get; }

        internal int SpawnRound { get; init; }
    }

    private static readonly List<Registration> _clones = new();

    /// <summary>正在生成中的本体（防同一帧内重入；生成结束即移除）。</summary>
    private static readonly HashSet<ulong> _spawningOwners = new();

    /// <summary>上一次见过玩家回合的战斗（换战斗时清掉上一场的残留登记）。</summary>
    private static CombatState? _lastCombatState;

    internal static bool HasTrackedClones => _clones.Count > 0;

    /// <summary>当前在册分身（诊断 / 站位用）。</summary>
    internal static IReadOnlyList<Player> SpawnedClones
        => _clones.Select((registration) => registration.Player).ToList();

    /// <summary>
    /// 按 NetId 取在册分身。
    /// 用途同 `HellwarWarGodFactory.FindSpawnedWarGod`：`LocalContext.GetMe(IPlayerCollection)` 的口子只拿到 id，
    /// 分身不进 `runState.Players` ⇒ 必须由我们按 id 反查（否则托管出牌必抛 `Local player not found`）。
    /// </summary>
    internal static Player? FindSpawnedClone(ulong netId)
    {
        foreach (Registration registration in _clones)
        {
            if (registration.Player.NetId == netId)
            {
                return registration.Player;
            }
        }

        return null;
    }

    /// <summary>
    /// 玩家回合开始时的兜底（由既有回合钩子调用，**不新增 Harmony 目标**）：
    /// 换战斗就丢掉上一场没清掉的登记（"没走奖励路径就结束战斗"的兜底）。
    /// 不碰战斗内的分身 —— 它们此刻还在 `state.Players` 里。
    /// </summary>
    internal static void OnPlayerTurnStart(Player? player, string source)
    {
        try
        {
            CombatState? state = CombatManager.Instance?.DebugOnlyGetState();
            if (state == null || ReferenceEquals(state, _lastCombatState))
            {
                return;
            }

            _lastCombatState = state;
            int stale = _clones.RemoveAll((registration) =>
                registration.Player == null
                || !state.Players.Any((existing) => ReferenceEquals(existing, registration.Player)));
            if (stale > 0)
            {
                LocalMultiControlLogger.Info(
                    $"[四权之神] 换战斗清理上一场残留的分身登记: 移除={stale}, source={source}");
            }
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"[四权之神] 换战斗清理分身登记失败（已忽略）: {exception.Message}");
        }
    }

    /// <summary>
    /// 遗物死亡触发后的**延后入口**（`CallDeferred` 调用）：真正的生成是异步的，
    /// 且必须离开击杀动作的执行栈（见遗物类注释）。
    /// </summary>
    internal static void SpawnFromDeferred(Player owner, string tag)
    {
        if (owner == null)
        {
            return;
        }

        TaskHelper.RunSafely(SpawnClonesAsync(owner, tag));
    }

    /// <summary>爆出 4 个分身；返回实际生成的数量（失败只 WARN，不抛）。</summary>
    internal static async Task<int> SpawnClonesAsync(Player owner, string tag)
    {
        if (!LocalWakuuAutopilotConfig.FourElements || owner?.Creature == null)
        {
            return 0;
        }

        CombatState? state = owner.Creature.CombatState as CombatState;
        if (state == null || !(CombatManager.Instance?.IsInProgress ?? false))
        {
            LocalMultiControlLogger.Info(
                $"{tag} 分身生成跳过（不在战斗内）: owner={owner.NetId}");
            return 0;
        }

        if (!_spawningOwners.Add(owner.NetId))
        {
            LocalMultiControlLogger.Info($"{tag} 分身生成已在排队（忽略重复请求）: owner={owner.NetId}");
            return 0;
        }

        int spawned = 0;
        int hp = FourElementsPolicy.ResolveQuarterHp(owner.Creature.MaxHp);
        try
        {
            LocalMultiControlLogger.Info(
                $"{tag} 开始爆分身: owner={owner.NetId}, 份数={FourElementsPolicy.CloneCount}, "
                + $"1/4 血={hp}（本体上限={owner.Creature.MaxHp}）, "
                + $"本体第一个遗物={DescribeFirstRelic(owner)}");

            for (int i = 0; i < FourElementsPolicy.CloneCount; i++)
            {
                if (!(CombatManager.Instance?.IsInProgress ?? false))
                {
                    break;
                }

                if (TrySpawnOne(state, owner, hp, i + 1, tag))
                {
                    spawned++;
                }

                // 逐只之间让一帧（战神召唤同款）：4 份 AddCreature + 节点创建叠在一帧会明显卡。
                await Cmd.CustomScaledWait(0.05f, 0.12f);
            }

            if (spawned > 0)
            {
                // 一批结束再统一收尾站位（r303 的教训：逐只归位会被后一次原版重排冲掉）。
                // 把战神也并进同一次排布：`WarGodFormationUi` 按"绑主"分组排，分身的绑主就是本体。
                List<(Player, ulong)> snapshot = HellwarWarGodFactory.FormationSnapshot().ToList();
                snapshot.AddRange(_clones.Select((registration) => (registration.Player, registration.OwnerNetId)));
                WarGodFormationUi.Settle(state, snapshot, tag, spreadPlayers: true);
            }

            LocalMultiControlLogger.Info(
                $"{tag} 分身生成完成: owner={owner.NetId}, 成功={spawned}/{FourElementsPolicy.CloneCount}, "
                + $"在册分身={_clones.Count}, 战斗内 Players={state.Players.Count}");
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"{tag} 分身生成异常（本次部分失败）: owner={owner.NetId}, error={exception}");
        }
        finally
        {
            _spawningOwners.Remove(owner.NetId);
        }

        return spawned;
    }

    /// <summary>生成单个分身（同步完成到"立绘已出现"；收尾是异步的，见 <see cref="FinishCloneAsync"/>）。</summary>
    private static bool TrySpawnOne(CombatState state, Player owner, int hp, int ordinal, string tag)
    {
        Player? clone = null;
        try
        {
            ulong seatId = HellwarWarGodFactory.NextSeatId(state);
            clone = Player.CreateForNewRun(owner.Character, state.RunState.UnlockState, seatId);

            clone.Creature.SetMaxHpInternal(hp);
            clone.Creature.SetCurrentHpInternal(hp);

            // ★ 必须在 AttachToRun / PopulateCombatState 之前完成卡组改动（本功能不改卡组，只补遗物）。
            HellwarWarGodFactory.AttachToRun(clone, state, tag);

            IReadOnlyList<RelicModel> copiedRelics = CopyOwnerFirstRelic(clone, owner, tag);

            state.AddPlayer(clone);
            clone.ResetCombatState();
            clone.PopulateCombatState(clone.RunState.Rng.Shuffle, state);

            LocalSelfCoopContext.AddTemporarySeat(seatId);
            LocalActionQueueSetBridge.EnsureQueueForTemporarySeat(seatId, tag);

            CombatManager.Instance!.AddCreature(clone.Creature);
            NCombatRoom.Instance?.AddCreature(clone.Creature);
            WarGodOrbSlotBridge.SyncVisualSlots(clone, tag);
            HellwarWarGodFactory.MarkReadyToEndTurnIfMidPlayerTurn(state, clone, tag);

            _clones.Add(new Registration(clone, owner.NetId) { SpawnRound = state.RoundNumber });

            LocalMultiControlLogger.Info(
                $"{tag} 分身 {ordinal}/{FourElementsPolicy.CloneCount} 已生成: seat={seatId}, "
                + $"hp={clone.Creature.CurrentHp}/{clone.Creature.MaxHp}, 遗物={clone.Relics.Count} 件, "
                + $"卡组={clone.Deck.Cards.Count} 张, 临时席位=[{string.Join(",", LocalSelfCoopContext.TemporarySeatIds)}]");

            TaskHelper.RunSafely(FinishCloneAsync(state, clone, copiedRelics, tag));
            return true;
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn(
                $"{tag} 单个分身生成失败（已跳过）: seat={clone?.NetId}, error={exception}");
            RollbackClone(state, clone, tag);
            return false;
        }
    }

    /// <summary>异步收尾：广播"生物已加入"、补跑遗物钩子（获得时 / 开战）、挂四色 buff。</summary>
    private static async Task FinishCloneAsync(
        CombatState state,
        Player clone,
        IReadOnlyList<RelicModel> copiedRelics,
        string tag)
    {
        Creature? creature = clone.Creature;
        try
        {
            await CombatManager.Instance!.AfterCreatureAdded(creature);
            await Hook.AfterCreatureAddedToCombat(state, creature);

            // 复制来的遗物：补"获得时"钩子（AddRelicInternal 不会替你调）。
            if (copiedRelics.Count > 0)
            {
                await HellwarWarGodRelics.RunAfterObtainedAsync(copiedRelics, tag);
            }

            // "开战钩子"补票（分身是战斗中途才出现的；【破损核心】这类起始遗物全靠它）。
            await HellwarWarGodRelics.RunCombatStartHooksAsync(clone, state, tag);

            await ApplyBuffPowersAsync(clone, tag);

            LocalMultiControlLogger.Info(
                $"{tag} 分身收尾完成: seat={clone.NetId}, "
                + $"buff=喜/怒/哀/再生{FourElementsPolicy.RegenAmount}");
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn(
                $"{tag} 分身收尾失败（已忽略，不影响已生成的分身）: seat={clone.NetId}, error={exception}");
        }
    }

    /// <summary>挂四色 buff：喜 / 怒 / 哀 三个自有 Power + 原版【再生 4】（乐）。</summary>
    private static async Task ApplyBuffPowersAsync(Player clone, string tag)
    {
        Creature creature = clone.Creature;
        HookPlayerChoiceContext choiceContext = new(clone, clone.NetId, GameActionType.CombatPlayPhaseOnly);

        await PowerCmd.Apply<FourElementsJoyPower>(choiceContext, creature, 1m, creature, null, silent: true);
        await PowerCmd.Apply<FourElementsWrathPower>(choiceContext, creature, 1m, creature, null, silent: true);
        await PowerCmd.Apply<FourElementsSorrowPower>(choiceContext, creature, 1m, creature, null, silent: true);

        // 乐 = 召唤时【再生 4】（用户 2026-12-04 口径：比"每回合回 1 血"弱一点、也不吃治疗加成）。
        await PowerCmd.Apply<RegenPower>(
            choiceContext, creature, FourElementsPolicy.RegenAmount, creature, null, silent: true);

        LocalMultiControlLogger.Info(
            $"{tag} 四色 buff 已就位: seat={clone.NetId}, 喜=1, 怒=1, 哀=1, 乐=再生{FourElementsPolicy.RegenAmount}");
    }

    /// <summary>
    /// 「1/4 属性」里的**第一个遗物**：把本体 `Relics[0]` 复制给分身。
    ///
    /// 说明：`Player.CreateForNewRun` 已经给分身发了**该角色的起始遗物**（`PopulateStartingInventory`），
    /// 所以大多数情况下这里会因"已有同件"直接跳过；真正起作用的是"本体第一个遗物被换过"的情况
    /// （Boss 换遗物 / 第三方吞噬遗物后再补发 / mod 角色首遗物不在起始表里）。
    /// ⚠ 跳过【四权之神】自己，避免"分身再带一件触发源"。
    /// </summary>
    private static IReadOnlyList<RelicModel> CopyOwnerFirstRelic(Player clone, Player owner, string tag)
    {
        List<RelicModel> copied = new();
        try
        {
            RelicModel? first = owner.Relics.FirstOrDefault();
            if (first == null)
            {
                LocalMultiControlLogger.Info($"{tag} 本体没有遗物可继承（分身只用角色起始遗物）: owner={owner.NetId}");
                return copied;
            }

            if (first is LocalWakuuFourElementsRelic)
            {
                LocalMultiControlLogger.Info(
                    $"{tag} 本体第一个遗物就是【四权之神】⇒ 不复制（避免分身自带触发源）: owner={owner.NetId}");
                return copied;
            }

            if (clone.Relics.Any((existing) => existing.Id == first.Id))
            {
                LocalMultiControlLogger.Info(
                    $"{tag} 分身已持有该遗物（角色起始遗物）⇒ 不重复: seat={clone.NetId}, 遗物={first.Id.Entry}");
                return copied;
            }

            RelicModel relic = first.ToMutable();
            relic.FloorAddedToDeck = Math.Max(1, clone.RunState.TotalFloor);
            clone.AddRelicInternal(relic);
            copied.Add(relic);
            LocalMultiControlLogger.Info(
                $"{tag} 分身继承本体第一个遗物: seat={clone.NetId}, 遗物={relic.Id.Entry}");
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn(
                $"{tag} 分身继承第一个遗物失败（已跳过，不影响生成）: seat={clone.NetId}, error={exception.Message}");
        }

        return copied;
    }

    private static string DescribeFirstRelic(Player owner)
    {
        try
        {
            RelicModel? first = owner.Relics.FirstOrDefault();
            return first?.Id.Entry ?? "（无）";
        }
        catch
        {
            return "（读取失败）";
        }
    }

    /// <summary>
    /// 战后奖励**发放之前**的清理（由 `CombatRoomOfferRoomEndRewardsPatch` 在既有战灵清理之后调用）：
    /// 把在册分身摘出战斗。幂等；已经被 <see cref="HellwarWarGodFactory.CleanupCombat"/> 顺带摘掉的
    /// （它按"所有临时席位"过滤）只清登记，不重复摘。
    /// </summary>
    internal static int CleanupCombat(CombatState? state, string tag)
    {
        if (_clones.Count == 0)
        {
            return 0;
        }

        int removed = 0;
        foreach (Registration registration in _clones.ToList())
        {
            Player clone = registration.Player;
            try
            {
                bool stillInCombat = state != null
                    && state.Players.Any((player) => ReferenceEquals(player, clone));
                if (stillInCombat && clone.Creature != null)
                {
                    HellwarWarGodFactory.RemoveWarGodFromCombat(state!, clone.Creature, tag);
                    removed++;
                }
            }
            catch (Exception exception)
            {
                LocalMultiControlLogger.Warn(
                    $"{tag} 摘除分身失败（已跳过它、继续摘剩下的）: seat={clone.NetId}, error={exception.Message}");
            }
            finally
            {
                _clones.Remove(registration);
            }
        }

        LocalMultiControlLogger.Info(
            $"{tag} 战后清理分身: 本次移除={removed}, 剩余登记={_clones.Count}, "
            + $"战斗内 Players={state?.Players.Count}");

        return removed;
    }

    /// <summary>退局兜底（<c>LocalMultiControlRuntime.OnRunCleanup</c>）：清空登记与在途标记。</summary>
    internal static void ResetRun(string tag, string reason)
    {
        int count = _clones.Count;
        _clones.Clear();
        _spawningOwners.Clear();
        _lastCombatState = null;
        if (count > 0)
        {
            LocalMultiControlLogger.Info($"{tag} 退局复位：清空分身登记 {count} 个（reason={reason}）");
        }
    }

    private static void RollbackClone(CombatState state, Player? clone, string tag)
    {
        if (clone == null)
        {
            return;
        }

        try
        {
            if (clone.Creature != null && state.Players.Any((player) => ReferenceEquals(player, clone)))
            {
                HellwarWarGodFactory.RemoveWarGodFromCombat(state, clone.Creature, tag);
            }
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn(
                $"{tag} 分身回滚失败（残留由战后清理兜底）: seat={clone.NetId}, error={exception.Message}");
        }
        finally
        {
            _clones.RemoveAll((registration) => ReferenceEquals(registration.Player, clone));
        }
    }
}
