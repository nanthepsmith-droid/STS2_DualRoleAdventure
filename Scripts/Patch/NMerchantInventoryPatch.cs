using HarmonyLib;
using LocalMultiControl.Scripts.Runtime;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Nodes.Screens.Shops;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

namespace LocalMultiControl.Scripts.Patch;

[HarmonyPatch(typeof(NMerchantInventory), nameof(NMerchantInventory.Initialize))]
internal static class NMerchantInventoryPatch
{
    [HarmonyPrefix]
    private static void Prefix(ref MerchantInventory inventory)
    {
        if (!LocalSelfCoopContext.IsEnabled || !LocalSelfCoopContext.UseSingleAdventureMode)
        {
            return;
        }

        RunState? runState = RunManager.Instance.DebugOnlyGetState();
        if (runState?.CurrentRoom is not MerchantRoom merchantRoom)
        {
            // r425：假商人（FakeMerchant）是**共享自定义布局事件**，库存挂在各角色自己的事件实例上，
            // 房间类型是 EventRoom ⇒ 上面那条 MerchantRoom 门禁会让瓦库在假商人一件都不买
            // （2026-12-01 实机日志：事件期间没有任何「商店库存绑定到当前角色」/「自动采购启动」）。
            // 这里把"库存初始化"这个时机分派给假商人专用入口；归属者取 inventory.Player（事件实例的主人）。
            if (runState?.CurrentRoom is EventRoom)
            {
                LocalWakuuMerchantAuto.OnFakeMerchantInventoryShown(inventory);
            }

            return;
        }

        // R3 B2：商店库存要绑到「回环上下文当前对着的那位」，逐字等价于旧写法
        // `LocalContext.NetId ?? PrimaryPlayerId`（不是前台口径）。
        ulong currentPlayerId = LocalSeatSource.ContextSeatId() ?? LocalSelfCoopContext.PrimaryPlayerId;
        Player? currentPlayer = runState.GetPlayer(currentPlayerId) ?? LocalContext.GetMe(runState);
        if (currentPlayer == null)
        {
            return;
        }

        inventory = LocalMerchantInventoryRuntime.GetOrCreateInventory(merchantRoom, currentPlayer);
        LocalMerchantInventoryRuntime.BindInventoryToRoom(merchantRoom, currentPlayer, inventory);
        LocalMultiControlLogger.Info($"商店库存绑定到当前角色: player={currentPlayer.NetId}");

        // Phase 4：瓦库角色的商店视图打开 → 触发自动采购（默认关 shopAssist）
        LocalWakuuMerchantAuto.OnMerchantInventoryShown(currentPlayer);
    }
}
