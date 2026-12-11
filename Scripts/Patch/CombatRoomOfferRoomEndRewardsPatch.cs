using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using LocalMultiControl.Scripts.Rewards;
using LocalMultiControl.Scripts.Runtime;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.TestSupport;

namespace LocalMultiControl.Scripts.Patch;

/// <summary>
/// 战后奖励入口拦截：原版 CombatRoom.OfferRoomEndRewards 会先为每个角色 GenerateForRoomEnd
/// 预生成一套奖励（Populate 时遗物的 TryModifyCardRewardOptions/…Late 钩子被消耗，
/// 例如华美发束 SilkenTress 会在这一步置 IsUsed=true 并把附魔打到这套即将被丢弃的卡上），
/// 之后 mod 的 RewardsSet.Offer 汇总拦截又重新生成一套展示——遗物早已被消耗，
/// 导致玩家看到的卡牌奖励没有被附魔（华美发束显示"已生效"但卡没有华彩）。
///
/// 这里在本地多控模式下整体接管 OfferRoomEndRewards：每个角色的奖励只生成一次，
/// 附魔/升级/额外遗物等钩子在真正展示的奖励上生效。旧的两个汇总补丁
/// （RewardsCmdPatch / RewardsSetPatch）保留作兜底路径，由 TryMarkRoomMerged 去重。
/// </summary>
[HarmonyPatch(typeof(CombatRoom), nameof(CombatRoom.OfferRoomEndRewards))]
internal static class CombatRoomOfferRoomEndRewardsPatch
{
    [HarmonyPrefix]
    private static bool Prefix(CombatRoom __instance, ref Task __result)
    {
        // 战灵召唤 Phase 0 POC：**发奖之前**把临时玩家（战神）从战斗里摘掉 ——
        // 原版 OfferRoomEndRewards 会遍历 CombatState.Players 发奖（设计文档 §5.8 / §13.3.1）。
        // 在同一补丁里做 ⇒ 不新增 Harmony 目标；环境变量没开时立即返回。
        HellwarPocRuntime.CleanupBeforeRewards(__instance.CombatState);

        // 战灵召唤 Phase 2：同样的时机 —— 摘掉正式召唤出来的战神 + 把"本场已花"的计数自动补满（R3）。
        HellwarSummonCombatRuntime.CleanupBeforeRewards(__instance.CombatState);

        // 四权之神（2026-12-09）：**先结算战后回馈**（按存活分身剩余血回血），再摘分身 ——
        // 清理会把登记与剩余血量一起丢掉，顺序反了就测不到（见 FourElementsCloneFactory.SettleRemainingHpReward）。
        FourElementsCloneFactory.SettleRemainingHpReward(__instance.CombatState, "[四权之神]");

        // 四权之神（2026-12-04）：分身同样是临时席位，**发奖前必须摘干净**（否则原版遍历 Players 会发它一份）。
        // 放在战灵清理之后：战灵清理按"所有临时席位"过滤，若已顺带摘掉分身，这里只清登记（幂等）。
        FourElementsCloneFactory.CleanupCombat(__instance.CombatState, "[四权之神]");

        // 战灵召唤 R12（Phase 5）异常锚点：清理之后**不该**还有临时席位留在战斗里。
        // 这里只观测 + 报警（真正的排除闸门在纯策略 CombatRewardMergePolicy.ShouldExcludeFromRewards，
        // 三个入口都过它）—— 正常情况这条永远不响；响了说明上游清理失败，需要查 CleanupBeforeRewards。
        WarnIfTemporarySeatSurvivesRewards(__instance);

        if (!LocalSelfCoopContext.IsEnabled
            || !LocalSelfCoopContext.UseSingleAdventureMode
            || __instance.CombatState?.RunState == null
            || __instance.CombatState.RunState.Players.Count <= 1)
        {
            return true;
        }

        if (!CombatRewardMergeContext.TryMarkRoomMerged(__instance))
        {
            LocalMultiControlLogger.Info($"检测到重复战后奖励入口调用，已忽略: room={__instance.RoomType}");
            __result = Task.CompletedTask;
            return false;
        }

        // 读档重放路径（PreFinished 战斗房在转场黑幕遮盖下进入）：若同步等待玩家领奖，
        // 会阻塞 LoadRun→FadeIn 链导致永久黑屏。改为后台执行合并奖励流程，立即返回
        // 完成信号，与原版 reward.Offer() 的 fire-and-forget 语义保持一致。
        if (__instance.IsPreFinished || LocalOverlayDiagnostics.IsLoadReplayTransitionCovering())
        {
            LocalMultiControlLogger.Info(
                $"读档重放路径检测到战后奖励，转为后台弹出: room={__instance.RoomType}, "
                + $"isPreFinished={__instance.IsPreFinished}, transitionCovering={LocalOverlayDiagnostics.IsLoadReplayTransitionCovering()}");
            __result = Task.CompletedTask;
            TaskHelper.RunSafely(OfferMergedRewardsGeneratedOnceAsync(__instance));
            return false;
        }

        __result = OfferMergedRewardsGeneratedOnceAsync(__instance);
        return false;
    }

    private static async Task OfferMergedRewardsGeneratedOnceAsync(CombatRoom combatRoom)
    {
        IRunState runState = combatRoom.CombatState.RunState;
        List<Player> allPlayers = runState.Players.ToList();
        if (allPlayers.Count == 0)
        {
            return;
        }

        // 第三方席位（Co-op Bots 合成 Bot）的战后奖励**不进我们的合并展示集**，交回原版 Offer() 流程：
        // CB 自己 patch 了 `RewardsSet.Offer`（只认 `BotRegistry.IsBot`）会整批接管并自动领取。
        // 2026-09-25 实机：并进合并集后，真人奖励界面上出现「[未知角色]」的奖励，而 CB 侧一条 reward 日志都没有
        // —— 既没被 CB 领取，又要真人替它点。
        await OfferThirdPartySeatsRewardsAsync(combatRoom, allPlayers);

        // 标记进入汇总奖励流程，抑制遗物/药水/金币的镜像复制
        CombatRewardMergeContext.Enter();
        try
        {
            await OfferMergedCore(combatRoom, allPlayers);
        }
        finally
        {
            CombatRewardMergeContext.Exit();
        }
    }

    /// <summary>
    /// 把**第三方席位**的战后奖励交回原版流程（与原版 `OfferRoomEndRewards` 同款 fire-and-forget）。
    /// 我们只负责"生成奖励集 + 调 `Offer()`"；生成与领取都由第三方（Co-op Bots）自己完成。
    /// </summary>
    private static async Task OfferThirdPartySeatsRewardsAsync(CombatRoom combatRoom, List<Player> allPlayers)
    {
        bool shouldGiveRewards = CombatRewardMergePolicy.ShouldGiveRewards(combatRoom.Encounter?.ShouldGiveRewards);
        foreach (Player player in allPlayers)
        {
            if (!CombatRewardMergePolicy.ShouldOfferBackToVanilla(
                    player.Creature?.IsDead == true,
                    LocalSeatSource.IsLocalSeat(player.NetId),
                    LocalSelfCoopContext.IsTemporarySeat(player.NetId)))
            {
                // R12：临时席位（战神）必须在这里被挡住 —— 它会走到上面那条"第三方席位"分支，
                // 把奖励交给原版 ⇒ 真人奖励界面上出现「[未知角色]」的奖励。
                LogRewardExclusionIfTemporarySeat("third-party-vanilla", player);
                continue;
            }

            try
            {
                RewardsSet thirdPartySet = shouldGiveRewards
                    ? new RewardsSet(player).WithRewardsFromRoom(combatRoom)
                    : new RewardsSet(player).EmptyForRoom(combatRoom);

                // 与原版 OfferRoomEndRewards 一致：展示前结算 BeforeCombatRewardOffered（持久奶糖等依赖它）。
                await Hook.BeforeCombatRewardOffered(thirdPartySet, player.RunState!, combatRoom);

                LocalMultiControlLogger.Info(
                    $"第三方席位战后奖励已交回原版流程: player={player.NetId}, "
                    + $"驱动={(CoopBotsAdapter.Drives(player.NetId) ? "Co-op Bots" : "未识别（未装/未就绪）")}");

                // fire-and-forget：与原版同款；生成与领取都由第三方（Co-op Bots）自己完成。
                // 显式丢弃（async 方法里不丢弃会报 CS4014）。
                _ = TaskHelper.RunSafely(thirdPartySet.Offer());
            }
            catch (Exception exception)
            {
                LocalMultiControlLogger.Warn(
                    $"第三方席位战后奖励交回原版流程失败（已忽略，该席位本场无奖励）: player={player.NetId}, err={exception.Message}");
            }
        }
    }

    private static async Task OfferMergedCore(CombatRoom combatRoom, List<Player> allPlayers)
    {
        bool shouldGiveRewards = CombatRewardMergePolicy.ShouldGiveRewards(combatRoom.Encounter?.ShouldGiveRewards);
        List<RewardsSet> generatedSets = new();

        foreach (Player player in allPlayers)
        {
            // 第三方席位在上面已经单独交回原版流程（这里再兜一道，防止将来有人只改一处）。
            if (!CombatRewardMergePolicy.ShouldIncludeInMergedSet(
                    player.Creature?.IsDead == true,
                    LocalSeatSource.IsLocalSeat(player.NetId),
                    LocalSelfCoopContext.IsTemporarySeat(player.NetId)))
            {
                // R12：同上，临时席位（战神）不参与合并集（§5.8 三个入口的第一个）。
                LogRewardExclusionIfTemporarySeat("merged-set", player);
                continue;
            }

            // 关键差异：这里是每个角色唯一一次奖励生成，
            // 遗物的卡牌修改钩子（华美发束附魔、蛋类升级、银坩埚等）直接作用于将要展示的卡。
            RewardsSet perPlayerSet = shouldGiveRewards
                ? new RewardsSet(player).WithRewardsFromRoom(combatRoom)
                : new RewardsSet(player).EmptyForRoom(combatRoom);

            // 诊断埋点（方案 C）：生成前打印卡池/解锁态摘要，用于证实或排除「空卡池 = 坑 7 提前终结
            // 破坏 Character.CardPool/UnlockState」的假设，以及「双人 run 多人卡牌过滤清空观者池」的假设
            // （见《击杀后战斗不结束诊断与修复方案》§6 与本次观者无奖励分析）。
            try
            {
                List<CardModel> all = player.Character?.CardPool?.AllCards?.ToList() ?? new List<CardModel>();
                int singleOnly = all.Count((CardModel c) => c.MultiplayerConstraint == CardMultiplayerConstraint.SingleplayerOnly);
                int multiOnly = all.Count((CardModel c) => c.MultiplayerConstraint == CardMultiplayerConstraint.MultiplayerOnly);
                int noConstraint = all.Count((CardModel c) => c.MultiplayerConstraint == CardMultiplayerConstraint.None);
                int possibleCards = all.Count;
                if (player.Character?.CardPool != null)
                {
                    possibleCards = new CardCreationOptions(new[] { player.Character.CardPool },
                        CardCreationSource.Encounter, CardRarityOddsType.RegularEncounter).GetPossibleCards(player).Count();
                }

                LocalMultiControlLogger.Info(
                    $"战后奖励生成前诊断: player={player.NetId}, character={player.Character?.Id?.Entry}, "
                    + $"playersCount={player.RunState?.Players?.Count ?? 0}, "
                    + $"multiConstraint={player.RunState?.CardMultiplayerConstraint}, "
                    + $"cardPool={all.Count}, "
                    + $"constraintDistro=(none:{noConstraint},singleOnly:{singleOnly},multiOnly:{multiOnly}), "
                    + $"possibleCards={possibleCards}");
            }
            catch (Exception diagnosticException)
            {
                LocalMultiControlLogger.Warn($"战后奖励生成前诊断打印异常: {diagnosticException.Message}");
            }

            try
            {
                await perPlayerSet.GenerateWithoutOffering();
            }
            catch (Exception rewardException)
            {
                // 容错（方案 B 修正版）：单个玩家卡牌奖励生成失败（如空卡池）不再整体中止流程，
                // 也不丢弃该玩家所有奖励。GenerateWithoutOffering 按顺序 Populate 金币→药水→卡牌，
                // 卡牌失败时金币/药水/遗物通常已就绪。这里只保留已成功就绪的奖励（IsPopulated），
                // 丢弃失败/未就绪的（通常是空池的卡牌奖励），其余奖励照常展示，避免玩家卡在奖励界面
                // 或丢失金币/遗物。
                int beforeCount = perPlayerSet.Rewards.Count;
                perPlayerSet.Rewards.RemoveAll((Reward r) => !r.IsPopulated);
                LocalMultiControlLogger.Warn(
                    $"角色奖励生成失败，仅丢弃未就绪奖励并继续流程: player={player.NetId}, "
                    + $"before={beforeCount}, kept={perPlayerSet.Rewards.Count}, "
                    + $"cardPool={player.Character?.CardPool?.AllCards?.Count()}, "
                    + $"err={rewardException.Message}");
            }

            generatedSets.Add(perPlayerSet);
            LocalMultiControlLogger.Info(
                $"角色独立奖励已生成(OfferRoomEnd): player={player.NetId}, rewardCount={perPlayerSet.Rewards.Count}");
        }

        // 可选功能：跨角色卡组（设置键 extraCrossCharacterCardReward，默认关）。
        // 在各角色奖励生成完毕后、BeforeCombatRewardOffered 结算前追加，保证钩子能看到完整奖励集。
        AddExtraCrossCharacterCardRewards(combatRoom, allPlayers, generatedSets, shouldGiveRewards);

        List<Reward> mergedRewards = new();
        foreach (RewardsSet perPlayerSet in generatedSets)
        {
            Player player = perPlayerSet.Player;
            try
            {
                // 与原版保持一致：结算 BeforeCombatRewardOffered（持久奶糖计数等依赖它）
                await Hook.BeforeCombatRewardOffered(perPlayerSet, player.RunState!, combatRoom);
            }
            catch (Exception hookException)
            {
                // 钩子失败不丢弃已生成的奖励，仅打 WARN 留痕。
                LocalMultiControlLogger.Warn(
                    $"角色奖励 BeforeCombatRewardOffered 结算失败: player={player.NetId}, err={hookException.Message}");
            }

            foreach (Reward reward in perPlayerSet.Rewards)
            {
                RewardPlayerLabelRegistry.Register(reward, player.NetId);
            }

            mergedRewards.AddRange(perPlayerSet.Rewards);
        }

        // 切换到第一个存活角色的控制上下文来展示奖励界面（判定走纯函数，R1b）
        Player displayPlayer = allPlayers[CombatRewardMergePolicy.SelectDisplayPlayerIndex(
            allPlayers.Select((p) => p.Creature?.IsDead == true).ToList())];

        // 瓦库角色的卡牌（最左）/金币/遗物奖励先自动结算并从展示列表移除（Phase 2），
        // 失败或非瓦库奖励原样保留给真人。须在 Enter() 生效期间调用以抑制镜像复制。
        mergedRewards = await LocalWakuuRewardAutoClaim.SettleAsync(mergedRewards);

        LocalMultiControlRuntime.SwitchControlledPlayerTo(displayPlayer.NetId, "merged-rewards-offer-room-end");
        RewardsSet displaySet = new RewardsSet(displayPlayer).WithCustomRewards(mergedRewards);

        if (TestMode.IsOn)
        {
            foreach (Reward reward in mergedRewards)
            {
                await reward.SelectUnsynchronized();
            }

            return;
        }

        bool isTerminal = true; // CombatRoom 的奖励界面始终是 terminal
        // 自建的展示集必须显式登记到同步器（原版 Offer() 内部会做这一步），
        // 否则 Id 停在 -1，奖励屏退出时 NRewardsScreen 会报后端未完成
        CombatRewardMergeContext.BeginDisplaySet(displaySet);
        LocalOverlayDiagnostics.EnsureOverlayNotCoveredForRewards("merged-rewards-offer-room-end");
        NRewardsScreen rewardScreen = NRewardsScreen.ShowScreen(displaySet, isTerminal, displayPlayer.RunState);
        LocalOverlayDiagnostics.DumpControlVisibilityChain(rewardScreen, "merged-rewards-offer-room-end");
        Callable.From(delegate
        {
            // 延迟一帧再扫，捕捉"弹出后被转场层盖住"的时序。
            LocalOverlayDiagnostics.DumpTransitionOverlayState("merged-rewards-offer-room-end");
        }).CallDeferred();
        await rewardScreen.ToSignal(rewardScreen, NRewardsScreen.SignalName.Completed);
        CombatRewardMergeContext.CompleteDisplaySet(displaySet, "merged-rewards-offer-room-end");
    }

    /// <summary>
    /// 战灵召唤 R12 异常锚点：清理之后**不该**还有临时席位（战神）留在战斗里。
    /// 正常情况永远静默；响了 ⇒ 上游 <c>CleanupBeforeRewards</c> 没摘干净（查那里，不是查这里）。
    /// </summary>
    private static void WarnIfTemporarySeatSurvivesRewards(CombatRoom combatRoom)
    {
        List<Player>? players = combatRoom.CombatState?.Players?.ToList();
        if (players == null)
        {
            return;
        }

        foreach (Player player in players)
        {
            LogRewardExclusionIfTemporarySeat("combat-still-has-temporary-seat", player);
        }
    }

    /// <summary>
    /// 日志：某个**临时席位（战神）**在 <paramref name="entry"/> 这个奖励入口被排除（战灵召唤 R12）。
    ///
    /// 只在真的遇到临时席位时打印 —— 正常情况下三个入口一个都不会命中（战神早被
    /// <c>HellwarSummonCombatRuntime.CleanupBeforeRewards</c> 摘出战斗，且从不进 `runState.Players`）
    /// ⇒ 这条 WARN 出现 = 上游漏了，按设计文档 §5.8「奖励排除的三个入口」逐条查。
    /// </summary>
    private static void LogRewardExclusionIfTemporarySeat(string entry, Player player)
    {
        if (!LocalSelfCoopContext.IsTemporarySeat(player.NetId))
        {
            return;
        }

        LocalMultiControlLogger.Warn(
            $"[地狱战神] R12 战后奖励遇到临时席位并已排除（正常不该出现，请查上游清理）: "
            + $"入口={entry}, player={player.NetId}");
    }

    /// <summary>
    /// 可选（设置键 "extraCrossCharacterCardReward"，默认关）：每个角色的战后奖励追加一组
    /// 从「其他角色」卡池抽取的 3 选 1 卡牌奖励——原作者未完成的 v1.30 设计。
    /// 奖励直接以接收者身份创建（旧的 combatRoom.AddExtraReward(otherPlayer, ...) 会把奖励
    /// 挂到错误玩家的 ExtraRewards 键下导致永不显示）。
    /// </summary>
    private static void AddExtraCrossCharacterCardRewards(CombatRoom combatRoom, List<Player> allPlayers, List<RewardsSet> generatedSets, bool shouldGiveRewards)
    {
        if (!LocalWakuuAutopilotConfig.ExtraCrossCharacterCardReward)
        {
            return;
        }

        if (!shouldGiveRewards)
        {
            return;
        }

        foreach (RewardsSet perPlayerSet in generatedSets)
        {
            Player player = perPlayerSet.Player;
            // 判定走纯函数（R1b）；只取本地席位的卡池：第三方席位（Co-op Bots 的 Bot）
            // 不是我们的队友选择，别把它的角色池混进来。
            // ⚠ R3 B2 复核：`IsSelf` 是「候选 vs 本次归属」的**两两比较**（不是"我是谁"），故不走席位入口；
            // 真正需要身份的是 `IsLocalSeat` 那一项（已走 LocalSeatSource）。
            List<int> poolOwnerIndices = CombatRewardMergePolicy.SelectCrossCharacterPoolCandidateIndices(
                allPlayers
                    .Select((candidate) => (
                        IsSelf: candidate.NetId == player.NetId,
                        IsDead: candidate.Creature?.IsDead == true,
                        IsLocalSeat: LocalSeatSource.IsLocalSeat(candidate.NetId),
                        HasPool: candidate.Character != null))
                    .ToList());
            List<CardPoolModel> otherPools = poolOwnerIndices
                .Select((index) => allPlayers[index].Character!.CardPool)
                .Distinct()
                .ToList();
            if (otherPools.Count == 0)
            {
                continue;
            }

            try
            {
                CardCreationOptions options = CardCreationOptions
                    .ForRoom(player, combatRoom.RoomType)
                    .WithCardPools(otherPools);
                CardReward extraReward = new(options, 3, player);
                extraReward.Populate();
                perPlayerSet.Rewards.Add(extraReward);
                LocalMultiControlLogger.Info(
                    $"跨角色卡组已追加: player={player.NetId}, pools={otherPools.Count}");
            }
            catch (Exception exception)
            {
                LocalMultiControlLogger.Warn($"跨角色卡组生成失败: player={player.NetId}, err={exception.Message}");
            }
        }
    }
}
