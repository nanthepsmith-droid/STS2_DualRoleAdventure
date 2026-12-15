using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using LocalMultiControl.Scripts.Runtime;
using MegaCrit.Sts2.Core.ControllerInput;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.RestSite;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.RestSite;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Vfx;
using MegaCrit.Sts2.Core.Runs;

namespace LocalMultiControl.Scripts.Patch;

[HarmonyPatch(typeof(RestSiteOption), nameof(RestSiteOption.Generate))]
internal static class RestSiteOptionPatch
{
    [HarmonyPostfix]
    private static void Postfix(Player player, ref List<RestSiteOption> __result)
    {
        // 需求调整：休息区保留原多人联机选项，不再删减。
        //
        // 2026-10-05 起：瓦库四功能之「净化」在这里给**真人席位**追加一条自定义选项
        // （开关 purifyWakuu，默认关）。目标瓦库由局内「选玩家」选择器选定 —— 见
        // PurifyWakuuRestSiteOption / PurifyWakuuRestSiteRuntime。
        // 2026-10-06 起：「炼化」走同一注入点（开关 refineVakuu，默认关）——
        // 见 RefineWakuuRestSiteOption / RefineWakuuRestSiteRuntime。
        // 整段兜异常：休息区选项生成失败会直接影响进房，绝不能因本功能把流程炸掉。
        try
        {
            PurifyWakuuRestSiteRuntime.TryInjectPurifyOption(player, __result);
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"注入瓦库净化选项失败: {exception.Message}");
        }

        try
        {
            RefineWakuuRestSiteRuntime.TryInjectRefineOption(player, __result);
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"注入瓦库炼化选项失败: {exception.Message}");
        }

        // 2026-10-09 起：战灵召唤（原 ④「地狱战神」）的【分裂精神】走同一注入点
        // （开关 hellwarGod，默认关）—— 见 HellwarSplitSpiritOption / HellwarSummonRuntime。
        try
        {
            HellwarSummonRuntime.TryInjectSplitSpiritOption(player, __result);
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"[地狱战神] 注入【分裂精神】选项失败: {exception.Message}");
        }

        // 2026-12-04 起：「四权之神」的【逆光】（原【四权裂生】）走同一注入点（开关 fourElements，默认关）；
        // 2026-12-09 起同一入口再注入【听元首演讲】（分身共享属性池 +1 份）。
        try
        {
            FourElementsRestOptionRuntime.TryInjectOption(player, __result);
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"[四权之神] 注入休息处选项失败: {exception.Message}");
        }
    }
}

[HarmonyPatch(typeof(HealRestSiteOption), nameof(HealRestSiteOption.OnSelect))]
internal static class HealRestSiteOptionPatch
{
    [HarmonyPrefix]
    private static bool Prefix(HealRestSiteOption __instance, ref Task<bool> __result)
    {
        // 需求调整：休息区回血按角色独立结算，不再拦截为全体恢复。
        return true;
    }
}

[HarmonyPatch(typeof(RestSiteSynchronizer), nameof(RestSiteSynchronizer.ChooseLocalOption))]
internal static class RestSiteSynchronizerChooseLocalOptionPatch
{
    [HarmonyPostfix]
    private static void Postfix(RestSiteSynchronizer __instance, int index, ref Task<bool> __result)
    {
        if (!LocalSelfCoopContext.IsEnabled || !LocalSelfCoopContext.UseSingleAdventureMode)
        {
            return;
        }

        __result = WrapChooseLocalOptionAsync(__instance, index, __result);
    }

    private static async Task<bool> WrapChooseLocalOptionAsync(RestSiteSynchronizer synchronizer, int optionIndex, Task<bool> originalTask)
    {
        // R3 B4：回环上下文读侧走唯一取数入口（等价旧写法 `LocalContext.NetId`）；取不到再回退同步器私有字段。
        ulong? localPlayerId = LocalSeatSource.ContextSeatId();
        if (!localPlayerId.HasValue)
        {
            localPlayerId = ReadLocalPlayerIdFromSynchronizer(synchronizer);
        }

        List<RestSiteOption> sourceOptionsSnapshot = new List<RestSiteOption>();
        if (localPlayerId.HasValue)
        {
            sourceOptionsSnapshot = synchronizer.GetOptionsForPlayer(localPlayerId.Value).ToList();
        }

        bool success = await originalTask;
        if (!localPlayerId.HasValue)
        {
            LocalMultiControlLogger.Warn($"休息区升级切换失败：无法识别当前本地角色，optionIndex={optionIndex}");
            return success;
        }

        if (!success)
        {
            // OnSelect 返回 false —— 对**我方自定义选项**（净化 / 炼化）而言这是**正常**的取消路径
            // （玩家在自建选择器里点了取消 ⇒ 选项不被消费），故措辞里点明，免得日后误当异常。
            LocalMultiControlLogger.Warn(
                $"休息区选项返回 false，不触发自动切人（我方自定义选项的取消属正常）: "
                + $"player={localPlayerId.Value}, optionIndex={optionIndex}, snapshot={DescribeOptions(sourceOptionsSnapshot)}");
            return success;
        }

        if (TryFindNextSelectablePlayer(synchronizer, localPlayerId.Value, out ulong nextPlayerId))
        {
            LocalMultiControlLogger.Info(
                $"休息区选择成功，已排队切换到下一位待选角色（不代选）: {localPlayerId.Value} -> {nextPlayerId}, optionIndex={optionIndex}, snapshot={DescribeOptions(sourceOptionsSnapshot)}");
            Callable.From(delegate
            {
                RestSiteAutoSwitchUtil.SwitchToPlayerAndEnsureOptions(nextPlayerId, "rest-site-next-player-choice");
            }).CallDeferred();
        }
        else
        {
            LocalMultiControlLogger.Info(
                $"休息区选择完成：所有可选角色都已选择。player={localPlayerId.Value}, optionIndex={optionIndex}");
            Callable.From(delegate
            {
                RestSiteAutoSwitchUtil.ShowAllPlayersSelectedNotice();
            }).CallDeferred();
        }

        return success;
    }

    private static bool TryFindNextSelectablePlayer(RestSiteSynchronizer synchronizer, ulong currentPlayerId, out ulong nextPlayerId)
    {
        IReadOnlyList<ulong> orderedPlayerIds = LocalMultiControlRuntime.SessionState.OrderedPlayerIds;
        if (orderedPlayerIds.Count < 2)
        {
            nextPlayerId = 0;
            return false;
        }

        int currentIndex = IndexOfPlayer(orderedPlayerIds, currentPlayerId);
        if (currentIndex < 0)
        {
            currentIndex = 0;
        }

        for (int step = 1; step < orderedPlayerIds.Count; step++)
        {
            int index = (currentIndex + step) % orderedPlayerIds.Count;
            ulong candidatePlayerId = orderedPlayerIds[index];
            if (candidatePlayerId == currentPlayerId)
            {
                continue;
            }

            IReadOnlyList<RestSiteOption> candidateOptions = synchronizer.GetOptionsForPlayer(candidatePlayerId);
            if (candidateOptions.Count > 0)
            {
                nextPlayerId = candidatePlayerId;
                return true;
            }
        }

        nextPlayerId = 0;
        return false;
    }

    private static int IndexOfPlayer(IReadOnlyList<ulong> orderedPlayerIds, ulong playerId)
    {
        for (int i = 0; i < orderedPlayerIds.Count; i++)
        {
            if (orderedPlayerIds[i] == playerId)
            {
                return i;
            }
        }

        return -1;
    }

    private static ulong? ReadLocalPlayerIdFromSynchronizer(RestSiteSynchronizer synchronizer)
    {
        return SynchronizerLocalPlayerId.TryRead(synchronizer, typeof(RestSiteSynchronizer));
    }

    private static string DescribeOptions(IReadOnlyList<RestSiteOption> options)
    {
        if (options.Count == 0)
        {
            return "[]";
        }

        return "[" + string.Join(", ", options.Select((option, index) => $"{index}:{option.GetType().Name}")) + "]";
    }
}

[HarmonyPatch(typeof(NRestSiteRoom), "AfterSelectingOptionAsync")]
internal static class NRestSiteRoomAfterSelectingOptionPatch
{
    [HarmonyPostfix]
    private static void Postfix(ref Task __result)
    {
        // 选择后的自动切人由 RestSiteSynchronizerChooseLocalOptionPatch 统一处理。
    }
}

[HarmonyPatch(typeof(NRestSiteRoom), "OnPlayerChangedHoveredRestSiteOption")]
internal static class NRestSiteRoomHoverGuardPatch
{
    [HarmonyPrefix]
    private static bool Prefix(NRestSiteRoom __instance, ulong playerId)
    {
        if (!LocalSelfCoopContext.IsEnabled || !LocalSelfCoopContext.UseSingleAdventureMode)
        {
            return true;
        }

        IRunState? runState = AccessTools.Field(typeof(NRestSiteRoom), "_runState")?.GetValue(__instance) as IRunState;
        if (runState == null || runState.Players.Count <= 1)
        {
            return false;
        }

        NRestSiteCharacter? character = __instance.Characters.FirstOrDefault((candidate) => candidate.Player.NetId == playerId);
        if (character == null)
        {
            return false;
        }

        int? hoveredOptionIndex = RunManager.Instance.RestSiteSynchronizer.GetHoveredOptionIndex(playerId);
        RestSiteOption? option = null;
        if (hoveredOptionIndex.HasValue)
        {
            IReadOnlyList<RestSiteOption> options = RunManager.Instance.RestSiteSynchronizer.GetOptionsForPlayer(playerId);
            if (hoveredOptionIndex.Value >= 0 && hoveredOptionIndex.Value < options.Count)
            {
                option = options[hoveredOptionIndex.Value];
            }
            else if (hoveredOptionIndex.Value >= 0)
            {
                LocalMultiControlLogger.Warn($"休息区悬停索引越界，已忽略: player={playerId}, index={hoveredOptionIndex.Value}, options={options.Count}");
            }
            // 负数 = 「当前没有悬停任何选项」的哨兵（`RestSiteSynchronizer.GetHoveredOptionIndex`
            // 的**有值**语义里 -1 就是"鼠标不在任何选项上"，null 才是"没记录"）⇒ 静默保持
            // option = null（等于把上一次的悬停气泡清掉）。历史上这条被当成越界打 WARN，
            // 每次鼠标移开都会刷一条，纯噪声、还会污染"异常族期望 0"的判读（待查-5，2026-10-24 修）。
        }

        character.ShowHoveredRestSiteOption(option);
        return false;
    }
}

[HarmonyPatch(typeof(NRestSiteButton), "SelectOption")]
internal static class NRestSiteButtonSelectGuardPatch
{
    [HarmonyPrefix]
    private static bool Prefix(RestSiteOption option, ref Task __result)
    {
        if (!LocalSelfCoopContext.IsEnabled || !LocalSelfCoopContext.UseSingleAdventureMode)
        {
            return true;
        }

        NRestSiteRoom? room = NRestSiteRoom.Instance;
        if (room == null)
        {
            return true;
        }

        if (FindOptionIndex(room.Options, option) >= 0)
        {
            return true;
        }

        RestSiteUiRefreshUtil.TryRefresh("button-option-mismatch");
        room = NRestSiteRoom.Instance;
        if (room != null && FindOptionIndex(room.Options, option) >= 0)
        {
            return true;
        }

        RunManager.Instance.RestSiteSynchronizer.LocalOptionHovered(null);
        LocalMultiControlLogger.Warn("休息区按钮与当前选项列表不一致，已拒绝本次点击并刷新。");
        __result = Task.CompletedTask;
        return false;
    }

    private static int FindOptionIndex(IReadOnlyList<RestSiteOption> options, RestSiteOption target)
    {
        for (int i = 0; i < options.Count; i++)
        {
            if (options[i] == target)
            {
                return i;
            }
        }

        return -1;
    }
}

[HarmonyPatch(typeof(NRestSiteRoom), nameof(NRestSiteRoom._Ready))]
internal static class NRestSiteRoomReadyPatch
{
    [HarmonyPostfix]
    private static void Postfix(NRestSiteRoom __instance)
    {
        if (!LocalSelfCoopContext.IsEnabled || !LocalSelfCoopContext.UseSingleAdventureMode)
        {
            return;
        }

        Callable.From(delegate
        {
            EnsurePrimaryPlayerOptionsVisible(__instance, attempt: 0, loadingSettledFramesLeft: 2, switchedToPrimary: false);
        }).CallDeferred();
    }

    private static void EnsurePrimaryPlayerOptionsVisible(
        NRestSiteRoom room,
        int attempt,
        int loadingSettledFramesLeft,
        bool switchedToPrimary)
    {
        if (!LocalSelfCoopContext.IsEnabled || !LocalSelfCoopContext.UseSingleAdventureMode || !RunManager.Instance.IsInProgress)
        {
            return;
        }

        if (NRestSiteRoom.Instance != room)
        {
            return;
        }

        bool isLoading = LocalSelfCoopContext.NetService?.IsGameLoading ?? false;
        if (isLoading)
        {
            Callable.From(delegate
            {
                EnsurePrimaryPlayerOptionsVisible(room, attempt, loadingSettledFramesLeft: 2, switchedToPrimary);
            }).CallDeferred();
            return;
        }

        if (loadingSettledFramesLeft > 0)
        {
            Callable.From(delegate
            {
                EnsurePrimaryPlayerOptionsVisible(room, attempt, loadingSettledFramesLeft - 1, switchedToPrimary);
            }).CallDeferred();
            return;
        }

        if (!switchedToPrimary)
        {
            // 2026-12-06 用户反馈：进入火堆时若「第一个玩家」是**瓦库托管席位**（`PrimaryPlayerId`），
            // 强制切过去会把视角从进火堆前的位置拽走 —— 而这一席的选项本来就会自动作答，
            // 切过去既没东西可点、又会看到空选项列表（日志：`options=0, localOptions=0`）。
            // 所以：主玩家是瓦库时**保持进火堆前的视角**；只有主玩家是真人（非托管）时才照旧切过去。
            ulong primaryPlayerId = LocalSelfCoopContext.PrimaryPlayerId;
            ulong? currentSeat = LocalSeatSource.ContextSeatId();
            if (LocalSelfCoopContext.IsWakuuEnabled(primaryPlayerId) && currentSeat.HasValue)
            {
                LocalMultiControlLogger.Info(
                    $"休息区进入不强制切到瓦库主玩家（保持进火堆前的视角）: primary={primaryPlayerId}, "
                    + $"current={currentSeat.Value}, attempt={attempt}");
            }
            else
            {
                LocalMultiControlRuntime.SwitchControlledPlayerTo(primaryPlayerId, $"rest-site-enter-primary-{attempt}");
            }

            switchedToPrimary = true;
        }

        RestSiteSynchronizer restSiteSynchronizer = RunManager.Instance.RestSiteSynchronizer;
        ulong? localSeatId = LocalSeatSource.ContextSeatId();
        ulong primaryPlayerIdForProbe = LocalSelfCoopContext.PrimaryPlayerId;
        bool hasChosenOption = false;
        if (localSeatId.HasValue)
        {
            try
            {
                hasChosenOption = restSiteSynchronizer.GetChosenOptionIndex(localSeatId.Value).HasValue;
            }
            catch (Exception exception)
            {
                LocalMultiControlLogger.Warn(
                    $"读取休息区已选选项失败（按未答完处理）: player={localSeatId.Value}, error={exception.Message}");
            }
        }

        int optionCount = room.Options.Count;
        int localOptionCount = restSiteSynchronizer.GetLocalOptions().Count;
        bool seatFinished = RestSiteReadyRefreshPolicy.IsSeatFinished(hasChosenOption, localOptionCount);
        if (RestSiteReadyRefreshPolicy.ShouldRefresh(seatFinished, localOptionCount))
        {
            RestSiteUiRefreshUtil.TryRefresh($"rest-site-enter-primary-{attempt}");
        }
        else if (seatFinished)
        {
            // 待查-19（r478）：当前席位已经答完（瓦库在 BeginRestSite 当场自动作答 / 读档前答过）⇒ 绝不调
            // TryRefresh —— 原版 `UpdateRestSiteOptions` 会先 QueueFree 掉全部按钮再按剩余选项重建，
            // 已答完的席位重建结果就是空列表（r454 日志 `休息区选项已刷新 ×7` → `options=0, localOptions=0`）。
            LocalMultiControlLogger.Info(
                $"休息区就绪刷新跳过（当前席位已答完，避免清空选项列表）: source=rest-site-enter-primary-{attempt}, "
                + $"前台={localSeatId?.ToString() ?? "null"}, 第一玩家={primaryPlayerIdForProbe}, "
                + $"selected={hasChosenOption}, options={optionCount}, localOptions={localOptionCount}");
        }

        if (!RestSiteReadyRefreshPolicy.ShouldRetry(seatFinished, optionCount, localOptionCount, attempt, maxAttempts: 6))
        {
            // 待查-19 探针：前台 / 第一玩家 / 已答完席位（读档进火堆时用来区分是谁的选项被清空了）。
            List<ulong> finishedSeatIds = new List<ulong>();
            foreach (ulong seatId in LocalMultiControlRuntime.SessionState.OrderedPlayerIds)
            {
                try
                {
                    if (restSiteSynchronizer.GetChosenOptionIndex(seatId).HasValue)
                    {
                        finishedSeatIds.Add(seatId);
                    }
                }
                catch (Exception)
                {
                }
            }

            LocalMultiControlLogger.Info(
                $"休息区进入后选项检查: attempt={attempt}, options={optionCount}, localOptions={localOptionCount}, "
                + $"switchedToPrimary={switchedToPrimary}, 前台={localSeatId?.ToString() ?? "null"}, "
                + $"第一玩家={primaryPlayerIdForProbe}, seatFinished={seatFinished}, "
                + $"已答完={RestSiteReadyRefreshPolicy.DescribeFinishedSeats(finishedSeatIds)}");

            // 房间已就绪：第三方席位在 BeginRestSite 当场答完的选择这时才画得出来（纯表现兜底）。
            LocalRestSiteSeatBubble.TryApplyPending($"rest-site-ready-{attempt}");

            // 选项变多会横向溢出屏幕（我们注入的净化/炼化/分裂精神 + 其它 mod 的选项）⇒ 溢出时才包一层横向滚动条。
            RestSiteOptionScrollRuntime.TryEnsureScrollable(room);
            return;
        }

        Callable.From(delegate
        {
            EnsurePrimaryPlayerOptionsVisible(room, attempt + 1, loadingSettledFramesLeft: 1, switchedToPrimary);
        }).CallDeferred();
    }
}

internal static class RestSiteAutoSwitchUtil
{
    private const int MaxRefreshAttempts = 5;

    internal static void SwitchToPlayerAndEnsureOptions(ulong targetPlayerId, string source)
    {
        EnsureOptionsAfterSwitch(targetPlayerId, source, attempt: 0, switched: false);
    }

    internal static void ShowAllPlayersSelectedNotice()
    {
        if (!LocalSelfCoopContext.IsEnabled || !LocalSelfCoopContext.UseSingleAdventureMode)
        {
            return;
        }

        NGame.Instance?.AddChildSafely(NFullscreenTextVfx.Create(LocalModText.RestSiteAllChosen));
        LocalMultiControlLogger.Info("休息区提示文本已弹出：所有可选角色都已选择。");
    }

    private static void EnsureOptionsAfterSwitch(ulong targetPlayerId, string source, int attempt, bool switched)
    {
        if (!LocalSelfCoopContext.IsEnabled || !LocalSelfCoopContext.UseSingleAdventureMode || !RunManager.Instance.IsInProgress)
        {
            return;
        }

        NRestSiteRoom? room = NRestSiteRoom.Instance;
        if (room == null)
        {
            return;
        }

        if (!switched)
        {
            LocalMultiControlRuntime.SwitchControlledPlayerTo(targetPlayerId, source);
            switched = true;
        }

        RestSiteUiRefreshUtil.TryRefresh($"{source}-attempt-{attempt}");

        int targetOptionCount = RunManager.Instance.RestSiteSynchronizer.GetOptionsForPlayer(targetPlayerId).Count;
        int localOptionCount = RunManager.Instance.RestSiteSynchronizer.GetLocalOptions().Count;
        if (targetOptionCount > 0 && localOptionCount > 0)
        {
            LocalMultiControlLogger.Info(
                $"休息区已自动切换到下一位待选角色并刷新成功: target={targetPlayerId}, attempt={attempt}, targetOptions={targetOptionCount}, localOptions={localOptionCount}");
            return;
        }

        if (attempt >= MaxRefreshAttempts)
        {
            LocalMultiControlLogger.Warn(
                $"休息区自动切换后仍未恢复选项显示: target={targetPlayerId}, attempts={attempt + 1}, targetOptions={targetOptionCount}, localOptions={localOptionCount}");
            return;
        }

        Callable.From(delegate
        {
            EnsureOptionsAfterSwitch(targetPlayerId, source, attempt + 1, switched);
        }).CallDeferred();
    }
}

internal static class RestSiteUiRefreshUtil
{
    internal static bool TryRefresh(string source)
    {
        NRestSiteRoom? room = NRestSiteRoom.Instance;
        if (room == null)
        {
            return false;
        }

        try
        {
            RunManager.Instance.RestSiteSynchronizer.LocalOptionHovered(null);
            AccessTools.Field(typeof(NRestSiteRoom), "_lastFocused")?.SetValue(room, null);
            AccessTools.Method(typeof(NRestSiteRoom), "UpdateRestSiteOptions")?.Invoke(room, null);
            EnsureChoicesVisibleForLocalPlayer(room, source);
            // 每次刷新都同步一次滚动条（按钮被 `UpdateRestSiteOptions` 全部重建过 ⇒ 需要的宽度可能变了）。
            RestSiteOptionScrollRuntime.TryEnsureScrollable(room);
            LocalMultiControlLogger.Info($"休息区选项已刷新: source={source}, player={LocalContext.NetId?.ToString() ?? "null"}");
            return true;
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"休息区选项刷新失败: source={source}, error={exception.Message}");
            return false;
        }
    }

    internal static void EnsureChoicesVisibleForLocalPlayer(NRestSiteRoom room, string source)
    {
        try
        {
            int localOptionCount = RunManager.Instance.RestSiteSynchronizer.GetLocalOptions().Count;
            if (localOptionCount <= 0)
            {
                return;
            }

            Control? choicesScreen = AccessTools.Field(typeof(NRestSiteRoom), "_choicesScreen")?.GetValue(room) as Control;
            if (choicesScreen != null)
            {
                Color modulate = choicesScreen.Modulate;
                if (modulate.A < 0.99f)
                {
                    modulate.A = 1f;
                    choicesScreen.Modulate = modulate;
                }
            }

            AccessTools.Method(typeof(NRestSiteRoom), "EnableOptions")?.Invoke(room, null);
            AccessTools.Method(typeof(NRestSiteRoom), "AnimateDescriptionUp")?.Invoke(room, null);
            EnsureControllerFocus(room, source);
            LocalMultiControlLogger.Info($"休息区选项可见性已恢复: source={source}, options={localOptionCount}");
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"恢复休息区选项可见性失败: source={source}, error={exception.Message}");
        }
    }

    private static void EnsureControllerFocus(NRestSiteRoom room, string source)
    {
        if (!(NControllerManager.Instance?.InputType == InputType.Controller))
        {
            return;
        }

        try
        {
            // v0.111.0 的 NRestSiteRoom 已无 UpdateNavigation（焦点邻居导航在 UpdateRestSiteOptions 内
            // 创建按钮时一并完成）。此旧版本遗留调用自加入起就被 ?. 静默跳过，从未生效，直接删除。
            Control? focusTarget = FindFirstFocusableRestSiteButton(room) ?? FindFirstFocusableControl(room);
            if (focusTarget == null)
            {
                LocalMultiControlLogger.Warn($"休息区手柄焦点恢复失败：未找到可聚焦控件。source={source}");
                return;
            }

            focusTarget.GrabFocus();
            LocalMultiControlLogger.Info($"休息区手柄焦点已恢复: source={source}, target={focusTarget.Name}");
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"恢复休息区手柄焦点失败: source={source}, error={exception.Message}");
        }
    }

    private static Control? FindFirstFocusableRestSiteButton(Node root)
    {
        // R2：子树遍历收到 LocalNodeTree（原本这里有一份私有副本）
        foreach (Node node in LocalNodeTree.EnumerateDescendants(root))
        {
            if (node is NRestSiteButton button &&
                button.Visible &&
                button.FocusMode != Control.FocusModeEnum.None)
            {
                return button;
            }
        }

        return null;
    }

    private static Control? FindFirstFocusableControl(Node root)
    {
        foreach (Node node in LocalNodeTree.EnumerateDescendants(root))
        {
            if (node is Control control &&
                control.Visible &&
                control.FocusMode != Control.FocusModeEnum.None)
            {
                return control;
            }
        }

        return null;
    }
}
