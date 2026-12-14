using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using LocalMultiControl.Scripts.Runtime;
using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.Screens.PauseMenu;
using MegaCrit.Sts2.Core.Nodes.Vfx;
using MegaCrit.Sts2.Core.Runs;

namespace LocalMultiControl.Scripts.Patch;

[HarmonyPatch(typeof(NPauseMenu), nameof(NPauseMenu._Ready))]
internal static class NPauseMenuRestartRoomPatch
{
    private const string RestartRoomButtonName = "LocalRestartRoomButton";

    private static bool _isRestarting;

    [HarmonyPostfix]
    private static void Postfix(NPauseMenu __instance)
    {
        try
        {
            if (!ShouldInjectRestartButton())
            {
                return;
            }

            Control? buttonContainer = AccessTools.Field(typeof(NPauseMenu), "_buttonContainer")?.GetValue(__instance) as Control;
            NPauseMenuButton? saveAndQuitButton = AccessTools.Field(typeof(NPauseMenu), "_saveAndQuitButton")?.GetValue(__instance) as NPauseMenuButton;
            if (buttonContainer == null || saveAndQuitButton == null)
            {
                return;
            }

            if (buttonContainer.GetNodeOrNull<NPauseMenuButton>(RestartRoomButtonName) != null)
            {
                return;
            }

            Node.DuplicateFlags duplicateFlags = Node.DuplicateFlags.Groups |
                                                 Node.DuplicateFlags.Scripts |
                                                 Node.DuplicateFlags.UseInstantiation;
            NPauseMenuButton? restartRoomButton = saveAndQuitButton.Duplicate((int)duplicateFlags) as NPauseMenuButton;
            if (restartRoomButton == null)
            {
                LocalMultiControlLogger.Warn("ESC 菜单重启按钮复制失败。");
                return;
            }

            restartRoomButton.Name = RestartRoomButtonName;
            restartRoomButton.Connect(
                NClickableControl.SignalName.Released,
                Callable.From<NButton>((_) => OnRestartRoomPressed(__instance)));

            MegaLabel? label = restartRoomButton.GetNodeOrNull<MegaLabel>("Label");
            label?.SetTextAutoSize(LocalModText.RestartRoomButton);

            buttonContainer.AddChild(restartRoomButton);
            buttonContainer.MoveChild(restartRoomButton, saveAndQuitButton.GetIndex());
            RefreshFocusNeighbors(buttonContainer);
            LocalMultiControlLogger.Info("已注入 ESC 重启房间按钮。");
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Error($"注入 ESC 重启房间按钮失败: {exception}");
        }
    }

    private static bool ShouldInjectRestartButton()
    {
        if (!LocalSelfCoopContext.IsEnabled || !RunManager.Instance.IsInProgress)
        {
            return false;
        }

        if (RunManager.Instance.NetService.Type == NetGameType.Client)
        {
            return false;
        }

        return true;
    }

    private static void RefreshFocusNeighbors(Control buttonContainer)
    {
        List<NPauseMenuButton> buttons = buttonContainer
            .GetChildren()
            .OfType<NPauseMenuButton>()
            .Where((button) => button.Visible)
            .ToList();
        for (int index = 0; index < buttons.Count; index++)
        {
            NPauseMenuButton button = buttons[index];
            button.FocusNeighborLeft = button.GetPath();
            button.FocusNeighborRight = button.GetPath();
            button.FocusNeighborTop = (index > 0 ? buttons[index - 1] : button).GetPath();
            button.FocusNeighborBottom = (index < buttons.Count - 1 ? buttons[index + 1] : button).GetPath();
        }
    }

    private static void OnRestartRoomPressed(NPauseMenu pauseMenu)
    {
        if (_isRestarting)
        {
            return;
        }

        TaskHelper.RunSafely(RestartRoomAsync(pauseMenu));
    }

    private static async Task RestartRoomAsync(NPauseMenu pauseMenu)
    {
        _isRestarting = true;
        // r475（P3 SL）：从按下按钮那一刻起封住所有输入（含后面退回主菜单的旧链路），
        // 免得"等写盘 ≤10s + 拆局 + 重建"这段时间里手一抖点进房间 / 打出一张牌。
        LocalInputSwallowGuard.Begin("pause-restart-room");
        try
        {
            DisablePauseMenuButtons(pauseMenu);
            LocalSelfCoopSaveTag.MarkCurrentProfile(
                LocalSelfCoopContext.LocalPlayerIds.Take(LocalSelfCoopContext.DesiredLocalPlayerCount).ToList(),
                LocalSelfCoopContext.GetWakuuPlayerIdsSnapshot());

            NGame? game = NGame.Instance;
            if (game == null)
            {
                LocalMultiControlLogger.Warn("快速重启失败：NGame.Instance 为空。");
                _isRestarting = false;
                return;
            }

            // r473（P3 局内 SL 第一版）：先试**原地读档**（局内拆局重读，不经过主菜单）；
            // 任何前置不成立 / 中途失败都落到下面那条旧链路，玩家感知与旧版一致（回主菜单再读档）。
            LocalMultiControlLogger.Info("收到 ESC 重启房间请求：先尝试原地读档（不经过主菜单）。");
            if (await LocalInPlaceSaveLoader.TryReloadInPlaceAsync())
            {
                return;
            }

            LocalMultiControlLogger.Warn("原地读档未完成，退回「回主菜单 + 快速读档」旧链路。");
            LocalSelfCoopContext.Disable("pause-restart-room");
            await game.ReturnToMainMenu();
            bool loaded = await LocalQuickRestartLoader.TryLoadDirectlyAsync();
            if (!loaded)
            {
                game.AddChildSafely(NFullscreenTextVfx.Create(LocalModText.RestartRoomFailed));
            }
        }
        catch (Exception exception)
        {
            _isRestarting = false;
            LocalMultiControlLogger.Error($"ESC 重启房间失败: {exception}");
        }
        finally
        {
            _isRestarting = false;
            // 成功 / 失败 / 异常三条路径都在这里解闸（超时兜底在 guard 内部，双保险）。
            LocalInputSwallowGuard.End("pause-restart-room-done");
        }
    }

    private static void DisablePauseMenuButtons(NPauseMenu pauseMenu)
    {
        Control? buttonContainer = AccessTools.Field(typeof(NPauseMenu), "_buttonContainer")?.GetValue(pauseMenu) as Control;
        if (buttonContainer != null)
        {
            foreach (NPauseMenuButton button in buttonContainer.GetChildren().OfType<NPauseMenuButton>())
            {
                button.Disable();
            }
        }

        NBackButton? backButton = AccessTools.Field(typeof(NPauseMenu), "_backButton")?.GetValue(pauseMenu) as NBackButton;
        backButton?.Disable();
    }
}
