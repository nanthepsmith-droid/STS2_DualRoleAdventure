using HarmonyLib;
using LocalMultiControl.Scripts.Runtime;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Rewards;

namespace LocalMultiControl.Scripts.Patch;

/// <summary>
/// 点开"别人那份"奖励前，先把受控席位切到这份奖励的归属者（2026-12-01 候选-3）。
///
/// 为什么需要：合并奖励屏 / 多席位奖励屏会把几个席位的奖励并排列出来，而卡牌奖励的选择界面、
/// `LocalContext.GetMe` 都按**当前受控席位**解释 —— 不切的话会出现"点的是 B 的奖励、
/// 牌进了当前前台那一席的牌组 / 药水进了错的药水栏"。
///
/// 只处理**真人席位**：瓦库托管的席位由自动领取链路自己点，切前台只会让画面莫名其妙跳一下。
/// 切换走既有守卫入口（占卜小游戏 / 假商人投掷进行中会拒绝），失败也**不影响奖励本身**。
/// </summary>
[HarmonyPatch(typeof(Reward), nameof(Reward.SelectUnsynchronized))]
internal static class RewardSelectSwitchForegroundPatch
{
    [HarmonyPrefix]
    private static void Prefix(Reward __instance)
    {
        if (!LocalSelfCoopContext.IsEnabled)
        {
            return;
        }

        try
        {
            Player? owner = __instance?.Player;
            if (owner == null || __instance == null)
            {
                return;
            }

            string rewardName = __instance.GetType().Name;

            // 瓦库席位：自动领取自己会走完整链路，别把前台拽过去。
            if (LocalSelfCoopContext.IsWakuuEnabled(owner.NetId))
            {
                return;
            }

            ulong foreground = LocalSeatSource.ForegroundSeatId();
            if (foreground == owner.NetId)
            {
                return;
            }

            if (LocalControlSwitchGuard.TrySwitchTo(owner.NetId, "reward-select"))
            {
                LocalMultiControlLogger.Info(
                    $"奖励归属视角: 前台 {foreground} → {owner.NetId}（reward={rewardName}）");
            }
            else
            {
                // 守卫拒绝（占卜中 / 投掷中 / 战斗未结束…）：奖励照领，只留一条原因，便于实机对照。
                LocalMultiControlLogger.Warn(
                    $"奖励归属视角切换被拒，按当前前台领取: 目标={owner.NetId}, 当前={foreground}, "
                    + $"reward={rewardName}");
            }
        }
        catch (System.Exception exception)
        {
            LocalMultiControlLogger.Warn($"奖励归属视角切换异常（不影响领取）: {exception.Message}");
        }
    }
}
