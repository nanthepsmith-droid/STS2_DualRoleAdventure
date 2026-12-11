using System.Reflection;
using System.Threading.Tasks;
using HarmonyLib;
using LocalMultiControl.Scripts.Runtime;
using MegaCrit.Sts2.Core.Multiplayer.Game;

namespace LocalMultiControl.Scripts.Patch;

/// <summary>
/// 0.115：<c>RunManager.ExitRoom</c> 新增 <c>CurrentRoom.BeforeExit</c>，商店离店时会
/// <c>await MerchantSynchronizer.WaitForAllPlayersLeaving()</c> —— 本地多控的假席位永远不会发
/// <c>ExitingMerchantRoomMessage</c> ⇒ 转场永久黑屏（选下一个节点时卡在 <c>MoveToMapCoordAction began executing</c>）。
///
/// 修法：本地多控下直接返回已完成任务（细节与口径见 <see cref="LocalMerchantLeavePolicy"/>）。
/// </summary>
[HarmonyPatch(typeof(MerchantSynchronizer), nameof(MerchantSynchronizer.WaitForAllPlayersLeaving))]
internal static class MerchantSynchronizerLeaveWaitPatch
{
    [HarmonyPrefix]
    private static bool Prefix(ref Task __result)
    {
        bool skip = LocalMerchantLeavePolicy.ShouldSkipWaitingForEveryPlayer(
            LocalSelfCoopContext.IsEnabled, LocalSelfCoopContext.UseSingleAdventureMode);
        if (!skip)
        {
            return true;
        }

        LocalMultiControlLogger.Info(
            "[商店离店] " + LocalMerchantLeavePolicy.DescribeSkip(true)
            + "（0.115 BeforeExit 等不到假席位的 ExitingMerchantRoomMessage）");
        __result = Task.CompletedTask;
        return false;
    }
}
