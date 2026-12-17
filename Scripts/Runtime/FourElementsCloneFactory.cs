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
/// **本场第一次复活**时爆出分身（临时玩家，瓦库托管；总数不超过玩家人数上限 12、只补剩余空位），
/// **之后的复活**不再召唤新的，而是把已经死掉的分身**满血复活**（2026-12-04 第二轮口径）。
/// 各带 **1/6 血**（2026-12-10 用户改数值：未强化 1/6，火堆每份 +1 档到 2/3；此前是固定 2/3）+ 本体第一个遗物
/// + **一种**四色 buff（第 1~4 个 = 喜 / 怒 / 哀 / 乐）。
/// 召唤后会给本体挂【分身守卫】（替本体吃一半攻击伤害，与战神同款）。
/// **每次触发（召唤 / 重复复活）都给这些分身各补 1 层【无实体】**（2026-12-05 用户口径：
/// 分身被多段攻击两下就没，本体也会被连击补刀 ⇒ 触发时本体与分身一起上无实体）。
///
/// 生成顺序**逐项照抄** <see cref="HellwarWarGodFactory.TrySpawn"/>（那套顺序是四轮实机踩出来的）：
/// <code>
/// Player.CreateForNewRun(角色, unlock, 临时席位号)
///   → 血上限/当前血改成 本体 2/3
///   → AttachToRun（★ 漏了 ⇒ 卡组 Owner 空、受击统计缺条目 ⇒ "分身不会被打"）
///   → 复制本体第一个遗物
///   → state.AddPlayer + ResetCombatState + PopulateCombatState（★ 漏了 ⇒ 真人抽牌 NRE ⇒ turn loop died）
///   → 临时席位登记 + 动作队列
///   → CombatManager.AddCreature + NCombatRoom.AddCreature（立绘/血条）
///   → MarkReadyToEndTurnIfMidPlayerTurn（★ 漏了 ⇒ 真人不能结束回合）
///   → 异步收尾：AfterCreatureAdded / 遗物开战钩子 / 那一种四色 buff
///   → 全部生成完：统一站位 + 给本体挂【分身守卫】
/// </code>
///
/// ⚠ 三件**刻意不做**的事：
/// <list type="bullet">
/// <item>**不进 `runState.Players`**（H1 硬约束；进了就撞"结构外成员"整套补丁）；</item>
/// <item>**不拿战斗奖励**（临时席位，`CleanupBeforeRewards` 会在发奖前摘掉）；</item>
/// <item>**只给"触发时那 1 层【无实体】"，不做更多保命**（战神的召唤保护同样是 1 层；
///   分身的长期收益靠"死了能反复满血复活" + 替本体挡一半伤害，而不是永久免伤）。</item>
/// </list>
/// </summary>
internal static class FourElementsCloneFactory
{
    private sealed class Registration
    {
        internal Registration(Player player, ulong ownerNetId, FourElementsBuffKind? buff, int ordinal)
        {
            Player = player;
            OwnerNetId = ownerNetId;
            Buff = buff;
            Ordinal = ordinal;
        }

        internal Player Player { get; }

        internal ulong OwnerNetId { get; }

        /// <summary>
        /// 这个分身固定带的那一种 buff（重复复活时要按它补回 Power）；
        /// <c>null</c> = 满档额外那只**无 buff 白板**（2026-12-15 用户追加）。
        /// </summary>
        internal FourElementsBuffKind? Buff { get; }

        /// <summary>第几个分身（1~4，满档白板为 5；日志用）。</summary>
        internal int Ordinal { get; }

        internal int SpawnRound { get; set; }

        /// <summary>被重复复活过几次（日志用）。</summary>
        internal int ReviveCount { get; set; }
    }

    private static readonly List<Registration> _clones = new();

    /// <summary>正在生成中的本体（防同一帧内重入；生成结束即移除）。</summary>
    private static readonly HashSet<ulong> _spawningOwners = new();

    /// <summary>上一次见过玩家回合的战斗（换战斗时清掉上一场的残留登记）。</summary>
    private static CombatState? _lastCombatState;

    /// <summary>
    /// 本场战斗已选过的复活代价（key = 本体 NetId）。2026-12-04 用户口径：
    /// **同一场战斗里再次复活不能选之前选过的代价**（3 个代价 ⇒ 一场最多 3 次复活）。
    /// 换战斗即清空（<see cref="EnsureCombatLedger"/> 按 `CombatState` 引用判定）。
    /// </summary>
    private static readonly Dictionary<ulong, HashSet<FourElementsCostKind>> _chosenCosts = new();

    /// <summary>本场战斗已经"尝试过召唤分身"的本体（每场只召唤一次；之后的复活走「复活已死分身」）。</summary>
    private static readonly HashSet<ulong> _spawnAttemptedOwners = new();

    /// <summary>`_chosenCosts` / `_spawnAttemptedOwners` 所属的战斗（引用变了就整组清空）。</summary>
    private static CombatState? _ledgerCombatState;

    internal static bool HasTrackedClones => _clones.Count > 0;

    /// <summary>当前在册分身（诊断 / 站位用）。</summary>
    internal static IReadOnlyList<Player> SpawnedClones
        => _clones.Select((registration) => registration.Player).ToList();

    /// <summary>
    /// 该本体名下**在册**的全部遗分体（含已死、尸体还留在战斗里的 —— 本体血条旁按 0-X 置灰显示，
    /// 与战神口径一致；2026-12-17 用户追加）。返回快照，调用方只读。
    /// </summary>
    internal static List<(Player Player, FourElementsBuffKind? Buff)> CollectClonesOfSummoner(ulong ownerNetId)
    {
        List<(Player Player, FourElementsBuffKind? Buff)> result = new();
        foreach (Registration registration in _clones)
        {
            if (registration.OwnerNetId == ownerNetId && registration.Player != null)
            {
                result.Add((registration.Player, registration.Buff));
            }
        }

        return result;
    }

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
    /// 这个临时席位是不是**带【哀】buff 的四权之神分身**（2026-12-15 用户追加：【哀】分身单独失语，
    /// 出牌收尾台词从「唔」替换成「…」；其余三只与战灵照旧）。
    /// 只认在册分身的 <see cref="Registration.Buff"/>，战灵 / 普通临时席位一律 false。
    /// </summary>
    internal static bool IsSorrowClone(ulong netId)
    {
        foreach (Registration registration in _clones)
        {
            if (registration.Player.NetId == netId)
            {
                return registration.Buff == FourElementsBuffKind.Sorrow;
            }
        }

        return false;
    }

    /// <summary>
    /// **替本体承伤的分身**（「和战神一样」）：取该本体名下**第一个还活着、且已有资格承伤的分身**。
    /// 查不到（没分身 / 全死了 / 已被清理 / 绑主 NetId 为 0 / **刚出场还没满一个回合**）⇒ 返回 <c>null</c> ⇒
    /// `FourElementsCloneGuardPower` 的两个钩子都原样放行（等价于没有守卫）。
    ///
    /// ⚠ "资格" = <see cref="HellwarSummonPolicy.IsGuardEligible"/>（**与战灵守卫 R10 修订同一口径**，
    /// 2026-12-17 实机日志修正）：分身**出场那一回合不能当肉盾** —— 它那个回合自带 1 层【无实体】，
    /// 若同时还能替本体吃一半伤害，「打不死 + 白挡」叠加太强。复活也算重新出场（同样刷新 SpawnRound）。
    /// 资格过滤放在这里（而不是扩散到 Power 的两个钩子）⇒ 钩子判据不用改。
    /// </summary>
    /// <param name="currentRound">当前 `CombatState.RoundNumber`；拿不到（0 / 异常）时**一律判为无资格**
    /// （保守：状态不明时宁可不变肉盾，也不乱转伤害）。</param>
    internal static Creature? FindGuardCreature(ulong ownerNetId, int currentRound)
    {
        if (ownerNetId == 0UL)
        {
            return null;
        }

        foreach (Registration registration in _clones)
        {
            if (registration.OwnerNetId != ownerNetId)
            {
                continue;
            }

            if (!HellwarSummonPolicy.IsGuardEligible(registration.SpawnRound, currentRound))
            {
                continue;
            }

            Creature? creature = registration.Player.Creature;
            if (creature != null && creature.IsAlive)
            {
                return creature;
            }
        }

        return null;
    }

    /// <summary>
    /// 本场战斗已选过的代价（弹窗要用它过滤掉"不许再选"的项）。
    /// 会先按当前战斗做一次换场清账。
    /// </summary>
    internal static IReadOnlyCollection<FourElementsCostKind> ChosenCostsOf(CombatState? state, ulong ownerNetId)
    {
        EnsureCombatLedger(state);
        return _chosenCosts.TryGetValue(ownerNetId, out HashSet<FourElementsCostKind>? chosen)
            ? chosen
            : Array.Empty<FourElementsCostKind>();
    }

    /// <summary>记下本场战斗刚选的代价（同一场里再次复活就不会再弹出它）。</summary>
    internal static void MarkCostChosen(CombatState? state, ulong ownerNetId, FourElementsCostKind kind)
    {
        EnsureCombatLedger(state);
        if (!_chosenCosts.TryGetValue(ownerNetId, out HashSet<FourElementsCostKind>? chosen))
        {
            chosen = new HashSet<FourElementsCostKind>();
            _chosenCosts[ownerNetId] = chosen;
        }

        chosen.Add(kind);
    }

    /// <summary>本场战斗是否已经尝试过召唤分身（用户口径：每场只能召唤一次）。</summary>
    internal static bool HasSpawnAttemptedThisCombat(CombatState? state, ulong ownerNetId)
    {
        EnsureCombatLedger(state);
        return _spawnAttemptedOwners.Contains(ownerNetId);
    }

    /// <summary>按 `CombatState` 引用换场清账（竞技场对象变了 ⇒ 代价 / 召唤标记都归零）。</summary>
    private static void EnsureCombatLedger(CombatState? state)
    {
        if (state == null || ReferenceEquals(state, _ledgerCombatState))
        {
            return;
        }

        _ledgerCombatState = state;
        _chosenCosts.Clear();
        _spawnAttemptedOwners.Clear();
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
            // 换战斗 ⇒ 代价 / "本场已召唤" 标记一并清零（与分身登记的清理同源）。
            EnsureCombatLedger(state);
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

    /// <summary>
    /// 方案 3「血量召唤」：战斗内**主动**入口（战斗界面按钮点了之后走这里）。
    ///
    /// 口径（2026-12-12 用户拍板）：
    /// <list type="bullet">
    /// <item>成本 = **当前血量 × 50%**（向下取整，至少留 1 点，绝不自杀）；</item>
    /// <item>**每场一次**，与死亡触发共用同一个"本场已召唤"标记；</item>
    /// <item>**不消耗**遗物计数（计数只给死亡触发）；</item>
    /// <item>召唤出来的是同一批分身（含四色 buff / 分身守卫 / 战后 25% 剩余血回馈；生命仍按火堆份数曲线）；</item>
    /// <item>一个都没召出来（栏位已满 / 生成失败）⇒ **把血退回去**，不让玩家白付。</item>
    /// </list>
    /// </summary>
    internal static async Task<int> SummonActivelyAsync(Player owner, string tag)
    {
        if (!LocalWakuuAutopilotConfig.FourElements || owner?.Creature == null)
        {
            return 0;
        }

        CombatState? state = owner.Creature.CombatState as CombatState;
        if (state == null || !(CombatManager.Instance?.IsInProgress ?? false))
        {
            LocalMultiControlLogger.Info($"{tag} 血量召唤跳过（不在战斗内）: owner={owner.NetId}");
            return 0;
        }

        if (!owner.Creature.IsAlive)
        {
            LocalMultiControlLogger.Info($"{tag} 血量召唤跳过（本体已死）: owner={owner.NetId}");
            return 0;
        }

        if (_spawningOwners.Contains(owner.NetId))
        {
            LocalMultiControlLogger.Info($"{tag} 血量召唤忽略（上一次召唤还在进行中）: owner={owner.NetId}");
            return 0;
        }

        if (HasSpawnAttemptedThisCombat(state, owner.NetId))
        {
            LocalMultiControlLogger.Info(
                $"{tag} 血量召唤跳过（本场战斗已经召唤过分身；再触发只复活已死分身）: owner={owner.NetId}");
            return 0;
        }

        // 先看栏位：满了就别扣血（死亡触发是先扣计数再看栏位，主动入口反过来对玩家更友好）。
        if (FourElementsPolicy.ResolveSpawnCount(_clones.Count, ResolveAttributeShares(owner)) <= 0)
        {
            LocalMultiControlLogger.Info(
                $"{tag} 血量召唤跳过（分身栏位已满，不扣血）: owner={owner.NetId}, "
                + $"在册分身={_clones.Count}/{FourElementsPolicy.MaxCombatClones}");
            return 0;
        }

        int before = owner.Creature.CurrentHp;
        int cost = FourElementsPolicy.ResolveActiveSummonCost(before);
        if (cost <= 0)
        {
            LocalMultiControlLogger.Info(
                $"{tag} 血量召唤跳过（血量太低，扣不出成本）: owner={owner.NetId}, hp={before}/{owner.Creature.MaxHp}");
            return 0;
        }

        owner.Creature.SetCurrentHpInternal(before - cost);
        LocalMultiControlLogger.Info(
            $"{tag} 血量召唤：主动扣血 {cost}（当前血量的 {FourElementsPolicy.ActiveSummonHpCostPercent}%，至少留 1）: "
            + $"owner={owner.NetId}, hp {before} -> {owner.Creature.CurrentHp}/{owner.Creature.MaxHp}, "
            + $"不消耗遗物计数（剩余恢复次数={DescribeCharges(owner)}）");

        // 与死亡触发共用"本场已召唤"标记；先记下再召唤（SpawnClonesAsync 的复活分支已用 spawnNewClones 显式绕过）。
        EnsureCombatLedger(state);
        _spawnAttemptedOwners.Add(owner.NetId);

        int spawned = await SpawnClonesAsync(owner, tag, spawnNewClones: true);
        if (spawned <= 0)
        {
            // 一个都没出来（生成异常 / 栏位在等待期间被占）⇒ 退血，避免玩家白付。
            try
            {
                await CreatureCmd.Heal(owner.Creature, cost);
                LocalMultiControlLogger.Warn(
                    $"{tag} 血量召唤没有召出任何分身 ⇒ 已退回 {cost} 点生命: owner={owner.NetId}, "
                    + $"hp={owner.Creature.CurrentHp}/{owner.Creature.MaxHp}");
            }
            catch (Exception exception)
            {
                LocalMultiControlLogger.Warn(
                    $"{tag} 血量召唤退血失败（已忽略）: owner={owner.NetId}, error={exception.Message}");
            }
        }

        return spawned;
    }

    /// <summary>日志用：遗物剩余恢复次数（读取失败返回"?"）。</summary>
    private static string DescribeCharges(Player owner)
    {
        try
        {
            LocalWakuuFourElementsRelic? relic = owner.Relics
                .OfType<LocalWakuuFourElementsRelic>()
                .FirstOrDefault();
            return relic == null ? "（无遗物）" : relic.Charges.ToString();
        }
        catch
        {
            return "?";
        }
    }

    /// <summary>
    /// 主动召唤（方案 3）按钮的可见性判据（由战斗界面按钮的探针调用）。
    /// 只做**便宜的闸门**，遗物/血量这类读取由调用方决定是否已经做到（这里的读取都很轻）。
    /// </summary>
    internal static bool ShouldShowActiveSummonButton(Player owner, CombatState? state)
    {
        if (owner?.Creature == null || state == null)
        {
            return false;
        }

        if (owner.Relics.All((relic) => relic is not LocalWakuuFourElementsRelic))
        {
            return false;
        }

        // 栏位已满 / 正在生成时不显示（点了也只会打一条"跳过"日志，不如干脆不露）。
        if (FourElementsPolicy.ResolveSpawnCount(_clones.Count, ResolveAttributeShares(owner)) <= 0
            || _spawningOwners.Contains(owner.NetId))
        {
            return false;
        }

        bool inCombat = CombatManager.Instance?.IsInProgress ?? false;
        bool alreadySummoned = HasSpawnAttemptedThisCombat(state, owner.NetId);
        return FourElementsPolicy.CanActiveSummon(
            LocalWakuuAutopilotConfig.FourElements,
            inCombat,
            alreadySummoned,
            owner.Creature.CurrentHp);
    }

    /// <summary>爆出分身（一次最多 4 个，受剩余空位限制）；返回实际生成的数量（失败只 WARN，不抛）。</summary>
    /// <param name="spawnNewClones">
    /// 方案 3 用：true = 即使"本场已召唤"也走**新建分身**分支（调用方已确认这是主动召唤的首次）；
    /// false（默认，死亡触发路径）= 已召唤过就只复活已死分身。
    /// </param>
    internal static async Task<int> SpawnClonesAsync(Player owner, string tag, bool spawnNewClones = false)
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
        int shares = ResolveAttributeShares(owner);
        int baseHp = FourElementsPolicy.ResolveCloneHp(owner.Creature.MaxHp);
        int hp = FourElementsPolicy.ResolveCloneHp(owner.Creature.MaxHp, shares);
        try
        {
            EnsureCombatLedger(state);

            // 用户 2026-12-04 口径：**每场战斗只召唤一次分身**；但**再次复活时要把已死的分身一并复活**
            // （见 ReviveDeadClonesAsync）。分身总数不超过本 mod 的本地多控人数上限 12（只补剩余空位）。
            // 方案 3（主动召唤）会传 spawnNewClones:true 显式要求"新建"——它自己已经判过"本场没召唤过"。
            if (!spawnNewClones && _spawnAttemptedOwners.Contains(owner.NetId))
            {
                return await ReviveDeadClonesAsync(state, owner, tag);
            }

            int desiredCount = FourElementsPolicy.ResolveDesiredSpawnCount(shares);
            int spawnCount = FourElementsPolicy.ResolveSpawnCount(_clones.Count, shares);
            _spawnAttemptedOwners.Add(owner.NetId);
            if (spawnCount <= 0)
            {
                LocalMultiControlLogger.Info(
                    $"{tag} 分身栏位已满，不召唤（玩家人数上限={FourElementsPolicy.MaxCombatClones}）: "
                    + $"owner={owner.NetId}, 在册分身={_clones.Count}");
                return 0;
            }

            string bonusSuffix = desiredCount > FourElementsPolicy.CloneCount
                ? $"(+{desiredCount - FourElementsPolicy.CloneCount})"
                : string.Empty;
            LocalMultiControlLogger.Info(
                $"{tag} 开始爆分身: owner={owner.NetId}, "
                + $"份数={spawnCount}/{FourElementsPolicy.CloneCount}{bonusSuffix}, "
                + $"期望总数={desiredCount}, 白板={(desiredCount > FourElementsPolicy.CloneCount ? "1" : "0")}, "
                + $"基础血={baseHp}（本体上限={owner.Creature.MaxHp}）, 实际血={hp}, "
                + $"属性份={shares}/{FourElementsPolicy.MaxAttributeShares}, "
                + $"已有分身={_clones.Count}/{FourElementsPolicy.MaxCombatClones}, "
                + $"本体第一个遗物={DescribeFirstRelic(owner)}");

            for (int i = 0; i < spawnCount; i++)
            {
                if (!(CombatManager.Instance?.IsInProgress ?? false))
                {
                    break;
                }

                // 第 i+1 个分身只带一种 buff（1 喜 / 2 怒 / 3 哀 / 4 乐；满档第 5 只 = 无 buff 白板）。
                if (TrySpawnOne(
                        state,
                        owner,
                        hp,
                        i + 1,
                        FourElementsPolicy.ResolveCloneBuff(i + 1, shares),
                        desiredCount,
                        tag))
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

                // 「和战神一样」：本体受到的攻击伤害减半、另一半转给分身（见 FourElementsCloneGuardPower）。
                await EnsureGuardPowerAsync(owner, state, tag);
            }

            LocalMultiControlLogger.Info(
                $"{tag} 分身生成完成: owner={owner.NetId}, 成功={spawned}/{spawnCount}, "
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

    /// <summary>
    /// **重复复活：把已经死掉的分身一并复活**（2026-12-04 用户口径第二轮：战斗中再复活时，
    /// 不能让分身一直是尸体）。
    ///
    /// 口径：
    /// <list type="bullet">
    /// <item>只复活**已死**的分身；活着的分身**不补血、不重置**（保留当前血量与手牌）；</item>
    /// <item>复活 = 照抄 <see cref="HellwarWarGodFactory.ReviveWarGodAsync"/>（R9）那一套：
    ///   `CreatureCmd.Heal(MaxHp)`（死→活由原版自己触发 `Revived` + 激活动作链）→
    ///   `ResetCombatState` + `PopulateCombatState`（死亡时牌堆被清空，必须重填）→
    ///   球槽视觉对齐 → `MarkReadyToEndTurnIfMidPlayerTurn`；</item>
    /// <item>**补回它那一种 buff**：死亡会把 Power 清掉，不补就变成"复活了个白板"；</item>
    /// <item>**每次都补 1 层【无实体】**（2026-12-05 用户口径）：复活出来的和本来就活着的分身都各补 1 层，
    ///   与本体在死亡触发里拿到的 1 层同步 —— 否则 "刚复活" 会被下一次多段攻击打回尸体。</item>
    /// </list>
    /// </summary>
    /// <returns>实际复活的分身数量。</returns>
    private static async Task<int> ReviveDeadClonesAsync(CombatState state, Player owner, string tag)
    {
        List<Registration> mine = _clones
            .Where((registration) => registration.OwnerNetId == owner.NetId)
            .ToList();
        if (mine.Count == 0)
        {
            LocalMultiControlLogger.Info(
                $"{tag} 重复复活：本场没有在册分身可复活（可能已被清理）: owner={owner.NetId}");
            return 0;
        }

        int revived = 0;
        LocalMultiControlLogger.Info(
            $"{tag} 重复复活：开始复活已死分身: owner={owner.NetId}, "
            + $"在册={mine.Count}, 死亡={mine.Count((registration) => registration.Player.Creature?.IsAlive != true)}");

        foreach (Registration registration in mine)
        {
            Creature? creature = registration.Player.Creature;
            if (creature == null || creature.IsAlive)
            {
                continue;
            }

            try
            {
                await CreatureCmd.Heal(creature, creature.MaxHp);
                registration.Player.ResetCombatState();
                registration.Player.PopulateCombatState(registration.Player.RunState.Rng.Shuffle, state);
                WarGodOrbSlotBridge.SyncVisualSlots(registration.Player, tag);
                HellwarWarGodFactory.MarkReadyToEndTurnIfMidPlayerTurn(state, registration.Player, tag);
                await ApplyBuffPowerAsync(registration.Player, registration.Buff, tag);

                registration.ReviveCount++;
                // 与战灵守卫 R10 修订同一口径：复活也算"重新出场"（同样补一层【无实体】）⇒
                // 同样要等下一回合才能当肉盾（2026-12-17 实机日志修正）。
                registration.SpawnRound = state.RoundNumber;
                revived++;
                LocalMultiControlLogger.Info(
                    $"{tag} 分身已复活（重复复活）: seat={registration.Player.NetId}, "
                    + $"第 {registration.Ordinal} 个（buff={DescribeBuff(registration.Buff)}）, "
                    + $"hp={creature.CurrentHp}/{creature.MaxHp}, 第 {registration.ReviveCount} 次复活, "
                    + $"抽牌堆={registration.Player.PlayerCombatState?.DrawPile.Cards.Count ?? 0} 张, "
                    + "肉盾资格=下一回合起");
            }
            catch (Exception exception)
            {
                LocalMultiControlLogger.Warn(
                    $"{tag} 复活分身失败（跳过它、继续复活剩下的）: seat={registration.Player.NetId}, "
                    + $"error={exception.Message}");
            }
        }

        if (revived > 0)
        {
            // 复活同样是"重新出场" ⇒ 重排一次站位 + 确保守卫还在（幂等）。
            List<(Player, ulong)> snapshot = HellwarWarGodFactory.FormationSnapshot().ToList();
            snapshot.AddRange(_clones.Select((registration) => (registration.Player, registration.OwnerNetId)));
            WarGodFormationUi.Settle(state, snapshot, tag, spreadPlayers: true);
            await EnsureGuardPowerAsync(owner, state, tag);
        }

        // 2026-12-05 用户口径：**每次触发都给分身补 1 层【无实体】**（复活的 + 本来还活着的都算），
        // 与本体在死亡触发里拿到的 1 层同步；没复活成功也照做（它们这回合同样怕多段攻击）。
        await ApplyTriggerIntangibleAsync(mine, tag);

        LocalMultiControlLogger.Info(
            $"{tag} 重复复活完成: owner={owner.NetId}, 复活={revived}/{mine.Count}, "
            + $"在册分身={_clones.Count}, 战斗内 Players={state.Players.Count}");

        return revived;
    }

    /// <summary>生成单个分身（同步完成到"立绘已出现"；收尾是异步的，见 <see cref="FinishCloneAsync"/>）。</summary>
    private static bool TrySpawnOne(
        CombatState state,
        Player owner,
        int hp,
        int ordinal,
        FourElementsBuffKind? buff,
        int expectedTotal,
        string tag)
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

            _clones.Add(new Registration(clone, owner.NetId, buff, ordinal) { SpawnRound = state.RoundNumber });

            LocalMultiControlLogger.Info(
                $"{tag} 分身 {ordinal}/{expectedTotal} 已生成: seat={seatId}, "
                + $"hp={clone.Creature.CurrentHp}/{clone.Creature.MaxHp}, buff={DescribeBuff(buff)}, "
                + $"遗物={clone.Relics.Count} 件, 卡组={clone.Deck.Cards.Count} 张, "
                + $"临时席位=[{string.Join(",", LocalSelfCoopContext.TemporarySeatIds)}]");

            TaskHelper.RunSafely(FinishCloneAsync(state, clone, copiedRelics, buff, tag));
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

    /// <summary>异步收尾：广播"生物已加入"、补跑遗物钩子（获得时 / 开战）、挂**这一份**四色 buff。</summary>
    private static async Task FinishCloneAsync(
        CombatState state,
        Player clone,
        IReadOnlyList<RelicModel> copiedRelics,
        FourElementsBuffKind? buff,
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

            await ApplyBuffPowerAsync(clone, buff, tag);

            // 2026-12-05 用户口径：触发时本体与分身都上一层【无实体】（本体那层在遗物里、当场就给）。
            await ApplyTriggerIntangibleAsync(clone, tag);

            LocalMultiControlLogger.Info(
                $"{tag} 分身收尾完成: seat={clone.NetId}, buff={DescribeBuff(buff)}");
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn(
                $"{tag} 分身收尾失败（已忽略，不影响已生成的分身）: seat={clone.NetId}, error={exception}");
        }
    }

    /// <summary>
    /// 挂**这一份**分身唯一的一种 buff（2026-12-04 用户改口径：四个 buff 对应四个分身，不再每个分身都带四种）。
    /// 喜 / 怒 / 哀 三个自有 Power + 原版【再生 4】（乐）。
    /// </summary>
    private static async Task ApplyBuffPowerAsync(Player clone, FourElementsBuffKind? buff, string tag)
    {
        Creature creature = clone.Creature;
        HookPlayerChoiceContext choiceContext = new(clone, clone.NetId, GameActionType.CombatPlayPhaseOnly);
        if (buff is not FourElementsBuffKind kind)
        {
            // 满档额外那只白板：不挂四色 buff，只挂一个「昔想」标记状态（2026-12-16 用户追加，无效果）；
            // 重复复活时也照登记里的 null 走这里，补回「白板 + 昔想」。
            await PowerCmd.Apply<FourElementsBonusClonePower>(
                choiceContext, creature, 1m, creature, null, silent: true);
            LocalMultiControlLogger.Info(
                $"{tag} 分身为无 buff 白板（满档额外遗分体，不挂四色 buff）；标记状态【昔想】已就位: seat={clone.NetId}");
            return;
        }

        switch (kind)
        {
            case FourElementsBuffKind.Joy:
                await PowerCmd.Apply<FourElementsJoyPower>(choiceContext, creature, 1m, creature, null, silent: true);
                break;
            case FourElementsBuffKind.Wrath:
                await PowerCmd.Apply<FourElementsWrathPower>(choiceContext, creature, 1m, creature, null, silent: true);
                break;
            case FourElementsBuffKind.Sorrow:
                await PowerCmd.Apply<FourElementsSorrowPower>(choiceContext, creature, 1m, creature, null, silent: true);
                break;
            default:
                // 乐 = 召唤时【再生 4】（用户 2026-12-04 口径：比"每回合回 1 血"弱一点、也不吃治疗加成）。
                // 2026-12-16 追加：额外挂一个无效果的【四权·乐】标记状态，不然玩家看不出这是乐 buff。
                await PowerCmd.Apply<FourElementsMusicPower>(
                    choiceContext, creature, 1m, creature, null, silent: true);
                await PowerCmd.Apply<RegenPower>(
                    choiceContext, creature, FourElementsPolicy.RegenAmount, creature, null, silent: true);
                LocalMultiControlLogger.Info(
                    $"{tag} 标记状态【四权·乐】已就位（实际再生仍由原版 RegenPower 提供）: seat={clone.NetId}");
                break;
        }

        LocalMultiControlLogger.Info(
            $"{tag} 分身 buff 已就位: seat={clone.NetId}, buff={DescribeBuff(kind)}");
    }

    /// <summary>
    /// 给**这一批**分身各补 1 层【无实体】（2026-12-05 用户口径：本体触发时本体和分身都上一层，
    /// 否则分身会被多段攻击两下打死、刚回血的本体也会被连击补刀）。
    ///
    /// 语义与战神的召唤保护一致（`IntangiblePower`）：受击的 HP 损失被压到 **1**（立即生效），
    /// 层数在**敌方回合结束时**递减 —— 所以**在敌方回合中途拿到时只覆盖本回合剩下的攻击**，
    /// 这是原版刻意设计，用户 2026-12-05 明确**不要**补偿成 2 层。
    /// 只给活着的；失败只 WARN（保命是附加收益，不能影响已经复活/召唤出来的分身）。
    /// </summary>
    private static async Task ApplyTriggerIntangibleAsync(IReadOnlyList<Registration> registrations, string tag)
    {
        foreach (Registration registration in registrations)
        {
            await ApplyTriggerIntangibleAsync(registration.Player, tag);
        }
    }

    /// <summary>单体版本（召唤收尾 / 重复复活共用）。</summary>
    private static async Task ApplyTriggerIntangibleAsync(Player seat, string tag)
    {
        Creature? creature = seat.Creature;
        if (creature == null || !creature.IsAlive)
        {
            return;
        }

        try
        {
            HookPlayerChoiceContext choiceContext = new(seat, seat.NetId, GameActionType.CombatPlayPhaseOnly);
            await PowerCmd.Apply<IntangiblePower>(
                choiceContext, creature, FourElementsPolicy.RescueIntangibleLayers, creature, null);

            LocalMultiControlLogger.Info(
                $"{tag} 分身获得【无实体】{FourElementsPolicy.RescueIntangibleLayers} 层"
                + $"（触发时与本体同步）: seat={seat.NetId}, 层数={creature.GetPowerAmount<IntangiblePower>()}, "
                + $"hp={creature.CurrentHp}/{creature.MaxHp}");
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn(
                $"{tag} 给分身加【无实体】失败（已忽略，不影响分身本身）: seat={seat.NetId}, "
                + $"error={exception.Message}");
        }
    }

    /// <summary>日志用的 buff 名（与遗物描述、测试同一套称呼）；<c>null</c> = 满档额外白板。</summary>
    internal static string DescribeBuff(FourElementsBuffKind? buff)
    {
        if (buff is not FourElementsBuffKind kind)
        {
            return "无";
        }

        return kind switch
        {
            FourElementsBuffKind.Joy => "喜（每回合塞【喜悦】）",
            FourElementsBuffKind.Wrath => "怒（伤害双倍）",
            FourElementsBuffKind.Sorrow => "哀（回合末变【悲伤】）",
            _ => $"乐（再生 {FourElementsPolicy.RegenAmount}）",
        };
    }

    /// <summary>
    /// 「和战神一样」：给本体挂上 <see cref="FourElementsCloneGuardPower"/>（受到的**攻击**伤害减半、
    /// 另一半转给分身）。幂等（Power 是 Single 栈）；失败只 WARN，不影响已生成的分身。
    /// </summary>
    private static async Task EnsureGuardPowerAsync(Player owner, CombatState state, string tag)
    {
        try
        {
            Creature? creature = owner.Creature;
            if (creature == null || !creature.IsAlive)
            {
                return;
            }

            HookPlayerChoiceContext choiceContext = new(owner, owner.NetId, GameActionType.CombatPlayPhaseOnly);
            await PowerCmd.Apply<FourElementsCloneGuardPower>(choiceContext, creature, 1m, creature, null);

            LocalMultiControlLogger.Info(
                $"{tag} 已给本体挂上【分身守卫】（下一回合起分身替它吃一半攻击伤害）: 本体={owner.NetId}, "
                + $"round={state.RoundNumber}, 可承伤分身={DescribeGuardCandidates(owner.NetId, state.RoundNumber)}");
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn(
                $"{tag} 给本体挂【分身守卫】失败（已忽略，不影响分身）: 本体={owner.NetId}, error={exception.Message}");
        }
    }

    /// <summary>
    /// 日志用：该本体名下**在册且活着**的分身席位号（**不带**"满一个回合"资格过滤），
    /// 例如 <c>4096(本回合起承伤), 4097(出场回合 1，下一回合起可承伤)</c> —— 与战灵守卫同款日志口径。
    /// </summary>
    private static string DescribeGuardCandidates(ulong ownerNetId, int currentRound)
    {
        List<string> parts = new();
        foreach (Registration registration in _clones)
        {
            if (registration.OwnerNetId != ownerNetId || registration.Player.Creature?.IsAlive != true)
            {
                continue;
            }

            parts.Add(HellwarSummonPolicy.IsGuardEligible(registration.SpawnRound, currentRound)
                ? $"seat{registration.Player.NetId}(可承伤)"
                : $"seat{registration.Player.NetId}(出场回合 {registration.SpawnRound}，下一回合起可承伤)");
        }

        return parts.Count == 0 ? "无" : string.Join(", ", parts);
    }

    /// <summary>
    /// 「继承本体」里的**第一个遗物**：把本体 `Relics[0]` 复制给分身。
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
    /// 本体**共享属性池**的当前份数（没有遗物 / 读取失败 = 0）。火堆【听元首演讲】给这个池 +1。
    /// </summary>
    internal static int ResolveAttributeShares(Player? owner)
    {
        if (owner == null)
        {
            return 0;
        }

        try
        {
            LocalWakuuFourElementsRelic? relic = owner.Relics
                .OfType<LocalWakuuFourElementsRelic>()
                .FirstOrDefault();
            return relic?.AttributeShares ?? 0;
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn(
                $"[四权之神] 读取属性份数失败（按 0 处理）: owner={owner.NetId}, {exception.Message}");
            return 0;
        }
    }

    /// <summary>
    /// **战后回馈**（2026-12-09 用户拍板）：战斗结束、发奖之前，按每个本体名下**存活分身**的剩余生命之和
    /// × 50% 给本体回血。
    ///
    /// 口径：
    /// <list type="bullet">
    /// <item>只算**活着**的分身（死亡的分身不贡献）；全灭 ⇒ 0 回馈；</item>
    /// <item>回血走 `CreatureCmd.Heal`（它自带"不超过缺失生命"的截断，原版明确支持战斗外调用）；</item>
    /// <item>不按伤害占比 —— 瓦库托管打得不好时那等于惩罚玩家（用户 2026-12-09 明确否掉）。</item>
    /// </list>
    /// ⚠ 必须在 <see cref="CleanupCombat"/> **之前**调用：清理会把登记清空、分身摘出战斗，
    /// 之后就再也测不到剩余血量了。
    /// </summary>
    internal static void SettleRemainingHpReward(CombatState? state, string tag)
    {
        if (!LocalWakuuAutopilotConfig.FourElements || state == null || _clones.Count == 0)
        {
            return;
        }

        foreach (ulong ownerNetId in _clones.Select((registration) => registration.OwnerNetId).Distinct().ToList())
        {
            List<Registration> mine = _clones
                .Where((registration) => registration.OwnerNetId == ownerNetId)
                .ToList();

            int alive = 0;
            int remainingHpSum = 0;
            foreach (Registration registration in mine)
            {
                Creature? creature = registration.Player.Creature;
                if (creature == null || !creature.IsAlive)
                {
                    continue;
                }

                alive++;
                remainingHpSum += Math.Max(0, creature.CurrentHp);
            }

            int reward = FourElementsPolicy.ResolveCombatReward(remainingHpSum);
            Player? owner = state.Players.FirstOrDefault((player) => player.NetId == ownerNetId);
            Creature? ownerCreature = owner?.Creature;
            if (reward <= 0 || ownerCreature == null || !ownerCreature.IsAlive)
            {
                LocalMultiControlLogger.Info(
                    $"{tag} 战后回馈：本次没有回馈: owner={ownerNetId}, 存活分身={alive}/{mine.Count}, "
                    + $"剩余血之和={remainingHpSum}, 回馈={reward}");
                continue;
            }

            LocalMultiControlLogger.Info(
                $"{tag} 战后回馈：按存活分身剩余血的 {FourElementsPolicy.CloneRemainingHpRewardPercent}% 回血: "
                + $"owner={ownerNetId}, 存活分身={alive}/{mine.Count}, 剩余血之和={remainingHpSum}, "
                + $"回馈={reward}, 回血前={ownerCreature.CurrentHp}/{ownerCreature.MaxHp}");
            TaskHelper.RunSafely(HealOwnerAfterCombatAsync(ownerCreature, reward, tag));
        }
    }

    private static async Task HealOwnerAfterCombatAsync(Creature creature, int amount, string tag)
    {
        try
        {
            await CreatureCmd.Heal(creature, amount);
            LocalMultiControlLogger.Info(
                $"{tag} 战后回馈已结算: hp={creature.CurrentHp}/{creature.MaxHp}");
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn(
                $"{tag} 战后回馈回血失败（已忽略，不影响奖励流程）: error={exception.Message}");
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
        _ledgerCombatState = null;
        _chosenCosts.Clear();
        _spawnAttemptedOwners.Clear();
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
