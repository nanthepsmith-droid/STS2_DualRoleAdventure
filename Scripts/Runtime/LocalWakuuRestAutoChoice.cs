using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using HarmonyLib;
using MegaCrit.Sts2.Core.CardSelection;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.CardRewardAlternatives;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.RestSite;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Enchantments;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes.RestSite;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.TestSupport;

namespace LocalMultiControl.Scripts.Runtime;

/// <summary>
/// 瓦库火堆自动选择（可开关 autoRestChoice）。决策规则见
/// <see cref="WakuuRestPriorityPolicy"/>（2026-12-05 拍板）：
/// - 自己/队友 &lt; 50%：救比例最低者（自己 HEAL / 队友 MEND）；
/// - 否则按 进化 &gt; 克隆(按张数降档) &gt; 孵化 &gt; 点燃 &gt; 举重 &gt; 烹饪 &gt; 挖掘 &gt; 恢复宠物 &gt; 锻造；
/// - 睡觉/愈合压到最后；帐篷多选时循环套用同一张表。
///
/// ⚠ **"遗物选项"必须按来源判**（BUG-27，2026-09-30）：旧实现只写"OptionId 不等于 SMITH/MEND"，
/// 于是第三方 mod 加的休息区选项（如 CalypsosHappyHour 的 `CHH_MUTUAL_AID`）被当成遗物项 ⇒
/// 一进房就走随机分支、把上面两条规则全部短路（实机表现：瓦库一直选 MEND 回血，即使双方血都 &gt;50%）。
/// 判据见 <see cref="IsGameProvidedOption"/>；决策原因会打进取 `<c>reason=</c>` 一并留证。
/// 每条分支返回前都设置 <c>reason</c>，便于实机核对"到底走了哪条"。
///
/// 实现要点：
/// - 选择落点用私有 RestSiteSynchronizer.ChooseOption(Player, int)（反射缓存）——
///   公开的 ChooseLocalOption 绑定的是构造时的 _localPlayerId，永远指向真人；
/// - 锻造的选牌子流程（FromDeckForUpgrade，支持一次升 2 张）通过压入
///   LocalWakuuSmithSelector 自动作答：过滤打击/防御后取最后 SmithCount 张，
///   RequireManualConfirmation 会被选择器分支绕过（游戏测试模式同款机制）。
/// - MEND 的目标由 <see cref="GetPreferredTeammateNetId"/> 决定：存活队友里**血量最低**者。
/// </summary>
internal static class LocalWakuuRestAutoChoice
{
    private const string HealOptionId = "HEAL";
    private const string SmithOptionId = "SMITH";
    private const string MendOptionId = "MEND";
    private const string CloneOptionId = "CLONE";
    private const string CookOptionId = "COOK";
    private const string DigOptionId = "DIG";
    private const string EvolveOptionId = "EVOLVE";
    private const string HatchOptionId = "HATCH";
    private const string KindleOptionId = "KINDLE";
    private const string LiftOptionId = "LIFT";
    private const string RestoreOptionId = "RESTORE";

    /// <summary>原版 11 个休息区选项 id（用于"游戏本体但本表没列出的选项"判定）。</summary>
    private static readonly HashSet<string> KnownOptionIds = new(StringComparer.OrdinalIgnoreCase)
    {
        HealOptionId, SmithOptionId, MendOptionId, CloneOptionId, CookOptionId, DigOptionId,
        EvolveOptionId, HatchOptionId, KindleOptionId, LiftOptionId, RestoreOptionId,
    };

    private const int OptionsReadyTimeoutMs = 5000;
    private const int MaxPicksPerRest = 10;

    /// <summary>正在自动选择的玩家（防 BeginRestSite postfix 与翻页刷新重复触发）。</summary>
    private static readonly HashSet<ulong> _inFlightOwners = new();
    private static readonly object _flightLock = new();

    private static readonly MethodInfo? _chooseOptionMethod = AccessTools.Method(
        AccessTools.TypeByName("MegaCrit.Sts2.Core.Multiplayer.Game.RestSiteSynchronizer"),
        "ChooseOption", new[] { typeof(Player), typeof(int) });

    /// <summary>
    /// 游戏本体程序集名（`sts2`）—— 用于判定某个休息区选项是不是**游戏本体**提供的。
    /// 只作比较用（不解析任何游戏类型），见 <see cref="IsGameProvidedOption"/> 与 references 坑 P。
    /// </summary>
    private static readonly string? GameAssemblyName = typeof(RestSiteOption).Assembly.GetName().Name;

    /// <summary>由 RestSiteSynchronizerBeginRestSitePatch postfix 调用。</summary>
    public static void TryBeginPending()
    {
        try
        {
            if (!LocalSelfCoopContext.IsEnabled
                || !LocalWakuuAutopilotConfig.AutoRestChoice
                || !RunManager.Instance.IsInProgress)
            {
                return;
            }

            RunState? runState = RunManager.Instance.DebugOnlyGetState();
            if (runState?.Players == null || runState.Players.Count <= 1)
            {
                return;
            }

            foreach (Player player in runState.Players.ToList())
            {
                if (player != null && LocalWakuuRelicRuntime.IsVakuuFormMode(player))
                {
                    TryBeginFor(player);
                }
            }
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"扫描瓦库休息区失败: {exception.Message}");
        }
    }

    private static void TryBeginFor(Player player)
    {
        ulong ownerId = player.NetId;
        lock (_flightLock)
        {
            if (!_inFlightOwners.Add(ownerId))
            {
                return;
            }
        }

        LocalMultiControlLogger.Info($"瓦库火堆自动选择启动: player={ownerId}");
        TaskHelper.RunSafely(RunAsync(player, ownerId));
    }

    private static async Task RunAsync(Player player, ulong ownerId)
    {
        // 本次访问中已证实不可用（失败/抛异常）的选项，重试时排除
        HashSet<string> brokenOptionIds = new(StringComparer.OrdinalIgnoreCase);

        try
        {
            // 等待选项就绪（进房瞬间可能尚未生成）
            int waitedMs = 0;
            while (RunManager.Instance.IsInProgress
                   && GetOptions(player.NetId).Count == 0
                   && waitedMs < OptionsReadyTimeoutMs)
            {
                await Task.Delay(150);
                waitedMs += 150;
            }

            // 等待真正进入休息区房间：BeginRestSite 在转场期间就会触发，
            // 此时房间尚未加载完成，立即选择会踩空引用（r9 实测异常交还真人）
            waitedMs = 0;
            while (RunManager.Instance.IsInProgress
                   && RunManager.Instance.DebugOnlyGetState()?.CurrentRoom is not RestSiteRoom
                   && waitedMs < OptionsReadyTimeoutMs)
            {
                await Task.Delay(150);
                waitedMs += 150;
            }

            // 等待 UI 房间节点就绪：AfterPlayerOptionChosen 等"角色头顶选择气泡"
            // 依赖的事件在 NRestSiteRoom._Ready 里才订阅，过早选择会选成功但不显示
            waitedMs = 0;
            while (RunManager.Instance.IsInProgress
                   && (NRestSiteRoom.Instance == null || NRestSiteRoom.Instance.GetCharacterForPlayer(player) == null)
                   && waitedMs < OptionsReadyTimeoutMs)
            {
                await Task.Delay(150);
                waitedMs += 150;
            }

            for (int pick = 0; pick < MaxPicksPerRest; pick++)
            {
                if (!RunManager.Instance.IsInProgress)
                {
                    return;
                }

                IReadOnlyList<RestSiteOption> options = GetOptions(ownerId);
                if (options.Count == 0)
                {
                    break; // 选完/被跳过补完，正常结束
                }

                RestSiteOption? choice = Decide(player, options, brokenOptionIds, out string reason);
                if (choice == null)
                {
                    LocalMultiControlLogger.Info(
                        $"瓦库火堆无可自动选择的选项，停住等真人处理: player={ownerId}, reason={reason}");
                    return;
                }

                int index = options.ToList().IndexOf(choice);
                if (index < 0)
                {
                    return;
                }

                // 选择前：角色头顶先显示"正在考虑"气泡（与真人悬停时的表现一致）
                ShowCharacterBubble(player, choice, selecting: true);

                bool success;
                try
                {
                    using (PushSelectorFor(choice, player))
                    {
                        IsAwaitingOptionExecution = true;
                        try
                        {
                            object? result = _chooseOptionMethod?.Invoke(
                                RunManager.Instance.RestSiteSynchronizer, new object?[] { player, index });
                            success = await (Task<bool>)(result ?? Task.FromResult(false));
                        }
                        finally
                        {
                            IsAwaitingOptionExecution = false;
                        }
                    }
                }
                catch (Exception pickException)
                {
                    // 单个选项执行失败（转场期依赖未就绪 / mod 选项内部异常）：
                    // 标记为不可用并换下一个，不再整轮放弃
                    brokenOptionIds.Add(choice.OptionId);
                    LocalMultiControlLogger.Warn(
                        $"瓦库火堆选项执行异常，换下一个: player={ownerId}, option={choice.OptionId}, "
                        + $"error={pickException.Message}");
                    continue;
                }

                LocalMultiControlLogger.Info(
                    $"瓦库火堆已自动选择: player={ownerId}, option={choice.OptionId}, "
                    + $"hp={player.Creature?.CurrentHp}/{player.Creature?.MaxHp}, "
                    + $"全员≥50%={IsEveryoneAboveHpRatio(WakuuRestPicking.DefaultHealthyHpRatio)}, "
                    + $"reason={reason}, success={success}");
                if (!success)
                {
                    // OnSelect 返回 false（选项自身判定不可用，如 CHH_MUTUAL_AID）：排除后换下一个
                    brokenOptionIds.Add(choice.OptionId);
                    continue;
                }

                // r360：本地房间玩家的选项是**我们**替它选的（没走 NRestSiteButton 的点击链），
                // 而原版「离开火堆」按钮只在 ① 本地玩家点完选项后的 AfterSelectingOptionAsync
                // ② ActiveScreenContext.Updated 时才启用 ⇒ 全瓦库（连前台角色也托管）时选项选完了
                // 按钮却永远不出现，得开菜单再回来才刷新（用户 2026-11-15 实机报）。
                // 这里对"本地房间玩家"补一次原版收尾（与真人点击等价：隐藏选项 → 视觉 → 重建选项 → 启用离开）。
                DriveVanillaRestSiteCompletionIfLocalRoomPlayer(player, choice);

                await Task.Delay(400);
            }
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn(
                $"瓦库火堆自动选择异常，剩余交还真人: player={ownerId}, error={exception.Message}");
        }
        finally
        {
            lock (_flightLock)
            {
                _inFlightOwners.Remove(ownerId);
            }
        }
    }

    /// <summary>
    /// 决策：收集快照 → 交给 <see cref="WakuuRestPriorityPolicy"/> → 映射回选项。
    /// null 只在"同屏一个能用的都没有"时返回；正常情况下总会兜底点一个，避免火堆卡住。
    /// <paramref name="reason"/> 出参 = 走了哪条分支（打进日志供实机核对，不含玩家数据）。
    /// </summary>
    private static RestSiteOption? Decide(
        Player player, IReadOnlyList<RestSiteOption> options, HashSet<string> brokenOptionIds, out string reason)
    {
        List<RestSiteOption> enabled = options
            .Where((o) => o.IsEnabled && !brokenOptionIds.Contains(o.OptionId))
            .ToList();

        WakuuRestSnapshot snapshot = BuildSnapshot(player, enabled);
        WakuuRestDecision decision = WakuuRestPriorityPolicy.Decide(snapshot);
        reason = decision.Reason;

        int preferredUpgradeCount = player.Deck.Cards.Count(IsPreferredUpgradeCandidate);
        int repeatableUpgradeCount = player.Deck.Cards.Count(IsRepeatableUpgradeCandidate);

        // 实机验收锚点：每轮决策一行，直接看 option/reason 与五个关键量（r389 口径：闸门要带原因）
        LocalMultiControlLogger.Info(
            $"瓦库火堆决策: player={player.NetId}, option={decision.Pick}, reason={decision.Reason}, "
            + $"selfHp={Pct(snapshot.SelfHpRatio)}, allyLow={Pct(snapshot.AllyLowestHpRatio)}, "
            + $"full={snapshot.EveryoneFull}, junk={snapshot.RemovableJunkCount}, "
            + $"upg={preferredUpgradeCount}, repeat={repeatableUpgradeCount}, "
            + $"clone={snapshot.CloneCount}, wuppy={Pct(snapshot.WuppyHpRatio)}");

        return ResolveOption(decision.Pick, enabled);
    }

    private static string Pct(decimal ratio)
    {
        return (ratio * 100m).ToString("0.#") + "%";
    }

    /// <summary>把"可用选项 + 玩家/宠物/牌库状态"压成纯逻辑快照。</summary>
    private static WakuuRestSnapshot BuildSnapshot(Player player, List<RestSiteOption> enabled)
    {
        (Player? _, decimal allyRatio, bool hasLivingAlly) = FindLowestAliveTeammate(player);

        int cloneCount = 0;
        bool allCloneBasic = true;
        int removableJunk = 0;
        foreach (CardModel card in player.Deck.Cards)
        {
            if (card.Enchantment is Clone)
            {
                cloneCount++;
                allCloneBasic &= IsBasicStrikeOrDefend(card);
            }

            if (card.IsRemovable && IsRemovalJunk(card))
            {
                removableJunk++;
            }
        }

        bool Has(string optionId) => enabled.Any(
            (o) => string.Equals(o.OptionId, optionId, StringComparison.OrdinalIgnoreCase) && IsGameProvidedOption(o));

        return new WakuuRestSnapshot(
            HasHeal: Has(HealOptionId),
            HasSmith: Has(SmithOptionId),
            HasMend: Has(MendOptionId),
            HasClone: Has(CloneOptionId),
            HasCook: Has(CookOptionId),
            HasDig: Has(DigOptionId),
            HasEvolve: Has(EvolveOptionId),
            HasHatch: Has(HatchOptionId),
            HasKindle: Has(KindleOptionId),
            HasLift: Has(LiftOptionId),
            HasRestore: Has(RestoreOptionId),
            HasOtherGameProvided: enabled.Any(
                (o) => IsGameProvidedOption(o) && !KnownOptionIds.Contains(o.OptionId)),
            HasThirdParty: enabled.Any((o) => !IsGameProvidedOption(o)),
            SelfHpRatio: GetHpRatio(player),
            AllyLowestHpRatio: allyRatio,
            HasLivingAlly: hasLivingAlly,
            EveryoneFull: IsEveryoneFull(),
            HasPreferredUpgrade: player.Deck.Cards.Any(IsPreferredUpgradeCandidate),
            HasAnyUpgrade: player.Deck.Cards.Any(IsAnyUpgradeCandidate),
            RemovableJunkCount: removableJunk,
            CloneCount: cloneCount,
            CloneOnBasicOnly: cloneCount > 0 && allCloneBasic,
            WuppyHpRatio: GetWuppyHpRatio(player));
    }

    /// <summary>把纯逻辑的选择映射回同屏选项；找不到已知 id 时退回第一个可用项（避免空转卡房）。</summary>
    private static RestSiteOption? ResolveOption(WakuuRestPick pick, List<RestSiteOption> enabled)
    {
        if (enabled.Count == 0)
        {
            return null;
        }

        string? knownId = pick switch
        {
            WakuuRestPick.Heal => HealOptionId,
            WakuuRestPick.Smith => SmithOptionId,
            WakuuRestPick.Mend => MendOptionId,
            WakuuRestPick.Clone => CloneOptionId,
            WakuuRestPick.Cook => CookOptionId,
            WakuuRestPick.Dig => DigOptionId,
            WakuuRestPick.Evolve => EvolveOptionId,
            WakuuRestPick.Hatch => HatchOptionId,
            WakuuRestPick.Kindle => KindleOptionId,
            WakuuRestPick.Lift => LiftOptionId,
            WakuuRestPick.Restore => RestoreOptionId,
            _ => null,
        };

        if (knownId != null)
        {
            return enabled.FirstOrDefault(
                    (o) => string.Equals(o.OptionId, knownId, StringComparison.OrdinalIgnoreCase))
                ?? enabled[0];
        }

        return pick switch
        {
            WakuuRestPick.OtherGameProvided => enabled.FirstOrDefault(
                    (o) => IsGameProvidedOption(o) && !KnownOptionIds.Contains(o.OptionId))
                ?? enabled[0],
            WakuuRestPick.ThirdParty => enabled.FirstOrDefault((o) => !IsGameProvidedOption(o)) ?? enabled[0],
            WakuuRestPick.AnyEnabled => enabled[0],
            _ => null,
        };
    }

    /// <summary>删除场景的"垃圾牌"口径：可删 + 诅咒/状态/打击/防御/会自己消失的诅咒（r401）。</summary>
    private static bool IsRemovalJunk(CardModel card)
    {
        WakuuCardKind kind = WakuuPriorityPicking.ClassifyCard(
            card.Id.Entry, (int)card.Type, isSly: false, rarity: (int)card.Rarity);
        return kind is WakuuCardKind.Curse
            or WakuuCardKind.Status
            or WakuuCardKind.BasicStrike
            or WakuuCardKind.BasicDefend
            or WakuuCardKind.SelfRemovingCurse;
    }

    /// <summary>玩家当前血量比例；拿不到生命数据按 1（不触发治疗）处理。</summary>
    private static decimal GetHpRatio(Player player)
    {
        Creature? creature = player.Creature;
        if (creature == null || creature.MaxHp <= 0m)
        {
            return 1m;
        }

        return Math.Clamp((decimal)creature.CurrentHp / creature.MaxHp, 0m, 1m);
    }

    /// <summary>Wuppy 血量比例；0 血也能被 RESTORE 复活，所以照实返回 0（不是 1）。</summary>
    private static decimal GetWuppyHpRatio(Player player)
    {
        Wuppy? wuppy = player.Relics.OfType<Wuppy>().FirstOrDefault();
        if (wuppy == null || wuppy.MaxHp <= 0)
        {
            return 1m;
        }

        return Math.Clamp((decimal)wuppy.CurrentHp / wuppy.MaxHp, 0m, 1m);
    }

    /// <summary>
    /// 存活队友里血量比例最低的一个（平手取 NetId 小者）。
    /// 无队友时返回 (null, 1, false) —— 调用方据此禁用 MEND。
    /// </summary>
    private static (Player? Teammate, decimal Ratio, bool HasLivingAlly) FindLowestAliveTeammate(Player owner)
    {
        RunState? runState = RunManager.Instance.DebugOnlyGetState();
        if (runState?.Players == null)
        {
            return (null, 1m, false);
        }

        Player? best = null;
        decimal bestRatio = decimal.MaxValue;
        foreach (Player candidate in runState.Players)
        {
            if (candidate == null
                || candidate.NetId == owner.NetId
                || candidate.Creature == null
                || candidate.Creature.IsDead)
            {
                continue;
            }

            decimal ratio = GetHpRatio(candidate);
            if (best == null
                || ratio < bestRatio
                || (ratio == bestRatio && candidate.NetId < best.NetId))
            {
                best = candidate;
                bestRatio = ratio;
            }
        }

        return best == null ? (null, 1m, false) : (best, bestRatio, true);
    }

    /// <summary>
    /// 该选项是不是**游戏本体**提供的（判据 = 运行期类型所在程序集名 == `RestSiteOption` 所在程序集名）。
    /// 第三方 mod 加的休息区选项不算"遗物选项"，不得触发"睡觉以外随机"（BUG-27 / references 坑 P）。
    /// 拿不到来源时返回 false（保守：来源不明的选项不劫持决策），并留一条 WARN 供定性。
    /// </summary>
    private static bool IsGameProvidedOption(RestSiteOption option)
    {
        try
        {
            return WakuuRestPicking.IsGameProvidedOptionSource(
                option.GetType().Assembly.GetName().Name, GameAssemblyName);
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn(
                $"判定休息区选项来源失败（按非游戏本体处理，不参与遗物选项随机）: option={option.OptionId}, "
                + $"error={exception.Message}");
            return false;
        }
    }

    /// <summary>
    /// 全员血量比例判定：所有存活玩家（含瓦库自己与队友）当前生命占上限的比例都 ≥ ratio。
    /// 拿不到运行状态（如刚进房）时返回 false，保持既有日志状态不变。
    /// </summary>
    private static bool IsEveryoneAboveHpRatio(decimal ratio)
    {
        RunState? runState = RunManager.Instance.DebugOnlyGetState();
        if (runState?.Players == null)
        {
            return false;
        }

        List<(decimal CurrentHp, decimal MaxHp)> hpPairs = new();
        foreach (Player p in runState.Players)
        {
            if (p?.Creature == null || p.Creature.IsDead)
            {
                continue;
            }

            hpPairs.Add((p.Creature.CurrentHp, p.Creature.MaxHp));
        }

        return WakuuRestPicking.IsAllAboveHpRatio(hpPairs, ratio);
    }

    /// <summary>
    /// "打击/防御以外"的可升级牌（优先锻造目标）。
    /// ⚠ 用 <see cref="WakuuRestPicking.CanUpgrade"/>（current &lt; max），**不要**用 <c>IsUpgraded</c>：
    /// 【黯淡匕首】这类 <c>MaxUpgradeLevel</c> 很大的牌升过之后仍能继续升。
    /// </summary>
    private static bool IsPreferredUpgradeCandidate(CardModel card)
    {
        return IsAnyUpgradeCandidate(card) && !IsBasicStrikeOrDefend(card);
    }

    /// <summary>还能再升的牌（含打击/防御；满血时的兜底锻造用）。</summary>
    private static bool IsAnyUpgradeCandidate(CardModel card)
    {
        return WakuuRestPicking.CanUpgrade(card.CurrentUpgradeLevel, card.MaxUpgradeLevel);
    }

    /// <summary>可重复升级的牌（<c>MaxUpgradeLevel &gt; 1</c>，如黯淡匕首）：只用于日志核对。</summary>
    private static bool IsRepeatableUpgradeCandidate(CardModel card)
    {
        return card.MaxUpgradeLevel > 1 && IsAnyUpgradeCandidate(card);
    }

    /// <summary>
    /// 全员满血判定：所有存活玩家（含瓦库自己与队友）当前生命都等于上限。
    /// </summary>
    private static bool IsEveryoneFull()
    {
        RunState? runState = RunManager.Instance.DebugOnlyGetState();
        if (runState?.Players == null)
        {
            return false;
        }

        foreach (Player p in runState.Players)
        {
            if (p == null || p.Creature == null || p.Creature.IsDead)
            {
                continue;
            }

            if (p.Creature.CurrentHp < p.Creature.MaxHp)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// 基础打击/防御识别：卡 id 含 STRIKE/DEFEND **且稀有度 = Basic**
    /// （覆盖各角色变体与酒狐等 mod 命名；`ULTIMATE_DEFEND`(Uncommon) / `POMMEL_STRIKE`(Common) 不算）。
    ///
    /// ⚠ 2026-12-03 修：这里原来只做 id 子串匹配 ⇒ 「赌徒特酿换掉坏牌」会把 `ULTIMATE_DEFEND`
    /// 这种正常牌当垃圾换掉、火堆锻造也会跳过它去升别的牌（与 r412「过渡牌被当基础打击删掉」同源）。
    /// </summary>
    internal static bool IsBasicStrikeOrDefend(CardModel card)
    {
        return WakuuCardId.IsBasicStrikeOrDefendId(card.Id.Entry, (int)card.Rarity);
    }

    private static IDisposable PushSelectorFor(RestSiteOption option, Player player)
    {
        if (option is SmithRestSiteOption smith)
        {
            // 0.113：`SmithRestSiteOption.SmithCount` 已删除 —— 原版改成"每次 FromDeckForUpgrade 只升 1 张"
        // （见 OnSelect 的 CardSelectorPrefs(..., 1)），所以这里固定 1；多次锻造由原版逐次调用。
        return WakuuSelectorRegistry.Open(player.NetId, new LocalWakuuSmithSelector(1));
        }

        return WakuuSelectorRegistry.Open(player.NetId, new LocalWakuuStrategySelector());
    }

    private static IReadOnlyList<RestSiteOption> GetOptions(ulong playerId)
    {
        return RunManager.Instance.RestSiteSynchronizer.GetOptionsForPlayer(playerId);
    }

    /// <summary>
    /// r360：替「本地房间玩家」补一次原版选项收尾（<see cref="NRestSiteRoom.AfterSelectingOption"/>）。
    ///
    /// 原版的「离开火堆」按钮只在两处启用：本地玩家点选项后的
    /// <c>NRestSiteRoom.AfterSelectingOptionAsync</c>（内部 <c>ShowProceedButton</c>），
    /// 以及 <c>ActiveScreenContext.Updated</c>。瓦库自动作答走的是
    /// <c>RestSiteSynchronizer.ChooseOption</c>（反射私有方法），不经过
    /// <c>NRestSiteButton</c> 的点击链 ⇒ 全瓦库（本地房间玩家也是托管席位）时选项全部选完，
    /// 按钮却一直保持 <c>Disable()</c>，必须开一次菜单再回来（触发 ActiveScreenContext.Updated）才出现。
    ///
    /// 判据 = 「本地房间玩家」：<c>GetLocalOptions()</c> 与 <c>GetOptionsForPlayer(该玩家)</c>
    /// 返回的是同一个 List 实例（<c>_restSites[slot].options</c>）⇒ 用引用相等判定，
    /// 不依赖任何身份补丁；别人的选择不该动本机火堆 UI。
    /// </summary>
    private static void DriveVanillaRestSiteCompletionIfLocalRoomPlayer(Player player, RestSiteOption option)
    {
        try
        {
            RestSiteSynchronizer synchronizer = RunManager.Instance.RestSiteSynchronizer;
            if (!ReferenceEquals(synchronizer.GetLocalOptions(), synchronizer.GetOptionsForPlayer(player.NetId)))
            {
                return;
            }

            NRestSiteRoom? room = NRestSiteRoom.Instance;
            if (room == null || !room.IsInsideTree())
            {
                // 用户复测时若"离开按钮还是不出现"，靠这条区分"没驱动"与"驱动了但原版没启用"。
                LocalMultiControlLogger.Warn(
                    $"瓦库火堆本是本地房间玩家，但休息区节点未就绪，未能驱动原版收尾（离开按钮可能不出现）: "
                    + $"player={player.NetId}, room={(room == null ? "null" : "not-in-tree")}");
                return;
            }

            room.AfterSelectingOption(option);
            LocalMultiControlLogger.Info(
                $"瓦库火堆已驱动原版收尾（离开按钮/选项重建）: player={player.NetId}, option={option.OptionId}");
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn(
                $"瓦库火堆驱动原版收尾失败（仅影响离开按钮显示）: player={player.NetId}, option={option.OptionId}, "
                + $"error={exception.GetType().Name}: {exception.Message}");
        }
    }

    /// <summary>
    /// 显式驱动瓦库角色头顶的选项气泡（selecting=true 为"考虑中"思考泡，false 为确认图标）。
    /// 游戏本应由 AfterPlayerOptionChosen 等事件驱动，这里兜底保证多控下表现一致。
    /// </summary>
    private static void ShowCharacterBubble(Player player, RestSiteOption option, bool selecting)
    {
        try
        {
            NRestSiteCharacter? character = NRestSiteRoom.Instance?.GetCharacterForPlayer(player);
            if (character == null)
            {
                return;
            }

            if (selecting)
            {
                character.SetSelectingRestSiteOption(option);
            }
            else
            {
                character.SetSelectingRestSiteOption(null);
                character.ShowSelectedRestSiteOption(option);
            }
        }
        catch (Exception exception)
        {
            // 纯表现层兜底，失败不影响选择本身。
            // 带异常类型 + 栈顶一行：BUG-14 里那条 MEND 的 NRE 一直只有 message，判不出是谁空引用
            // （是角色节点还没 _Ready、还是 option.Icon/确认场景缺失）。
            string topFrame = exception.StackTrace?.Split('\n').FirstOrDefault()?.Trim() ?? "无栈";
            LocalMultiControlLogger.Warn(
                $"驱动瓦库火堆气泡失败: option={option.OptionId}, error={exception.GetType().Name}: {exception.Message}, at={topFrame}");
        }
    }

    /// <summary>
    /// 仅在瓦库火堆选项执行期间为 true：供 WaitForRemoteChoice 拦截补丁判定
    /// 该远端等待属于本流程（避免误伤事件/其他系统的同名等待）。
    /// </summary>
    internal static bool IsAwaitingOptionExecution { get; private set; }

    /// <summary>
    /// 为瓦库的"选一个队友"类等待指定目标：**存活队友里血量比例最低者**（平手取 NetId 小者）。
    /// 返回 null 表示没有可用队友（调用方可回退为无目标结果）。
    ///
    /// 2026-12-05：原来是"第一个存活队友" ⇒ 多席位时奶不到最危险的那个；改成最低比例后
    /// 与 <see cref="WakuuRestPriorityPolicy"/> 的 T0"救比例最低者"同源。
    ///
    /// ⚠ R3 B2 复核：`p.NetId != owner.NetId` 是**两两比较**（owner 是入参），不是身份判定
    /// ⇒ 不走席位唯一入口。
    /// </summary>
    internal static ulong? GetPreferredTeammateNetId(Player owner)
    {
        return FindLowestAliveTeammate(owner).Teammate?.NetId;
    }
}

/// <summary>
/// 火堆锻造专用作答选择器：优先升级"打击/防御以外"的牌并取最后 SmithCount 张；
/// 若这类牌不足 SmithCount 张（如只剩 1 张但本次可升 2 张），剩余槽位用打击/防御补齐
/// （同样取最后）。全部都无候选时退化为纯取最后（此时外层规则通常已改选睡觉）。
/// </summary>
internal sealed class LocalWakuuSmithSelector : ICardSelector
{
    private readonly int _smithCount;

    public LocalWakuuSmithSelector(int smithCount)
    {
        _smithCount = Math.Max(1, smithCount);
    }

    public Task<IEnumerable<CardModel>> GetSelectedCards(IEnumerable<CardModel> options, int minSelect, int maxSelect)
    {
        List<CardModel> selected = WakuuStrategyPicking.PickSmithCards(
            options.ToList(), _smithCount, LocalWakuuRestAutoChoice.IsBasicStrikeOrDefend);

        return Task.FromResult((IEnumerable<CardModel>)selected);
    }

    public CardRewardSelection GetSelectedCardReward(IReadOnlyList<CardCreationResult> options, IReadOnlyList<CardRewardAlternative> alternatives)
    {
        return new CardRewardSelection
        {
            card = options.FirstOrDefault()?.Card,
        };
    }
}
