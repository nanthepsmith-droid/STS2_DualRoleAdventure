using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;
using LocalMultiControl.Scripts.Patch;
using MegaCrit.Sts2.Core.CardSelection;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Gold;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Potions;
using MegaCrit.Sts2.Core.Entities.Relics;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Events;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Screens.Shops;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

namespace LocalMultiControl.Scripts.Runtime;

/// <summary>
/// 瓦库商店自动化（Phase 4，可行性分析 §9.3；总开关 shopAssist，默认关）：
/// 瓦库角色的商店库存被打开（NMerchantInventory.Initialize）后，等界面就绪，依次自动：
/// ① 买卡（v1，r64）——角色卡 + 无色卡按「社区统计胜率 ≥ 门槛 + 支付后保留 ≥ 金币保底」；
/// ② 买遗物（v2，2026-09-18，开关 shopAssistBuyRelics）——无评级可查，只按价格 + 金币保底；
/// ③ 买药水（v2，2026-09-18，开关 shopAssistBuyPotions）——同上，且药水栏必须还有空位；
/// ④ 删牌服务（v3，2026-09-18，开关 shopAssistBuyRemoval）——**自实现**原版流程的后半段
///    （原版入口 `OneOffSynchronizer.DoLocalMerchantCardRemoval` 会广播消息、且读同步器自己的
///    `_localPlayerId`，多控下不安全，详见该方法注释）。
///
/// **个人统计（②③）**：`personalAssist` 开启且样本足够时，用「买过它的局 vs 其他局」的胜率差
/// 做**负面否决**（买过反而更容易输就不买）；**只否决、不主动挑选** ——
/// 遗物 / 药水没有选择率、样本远少于卡牌，"用统计决定该买什么"是过度解读。
/// 无数据 / 开关关闭 → 不干预，回退纯价格规则（行为与本功能未接入时一致）。
///
/// ⚠ **同一家商店只采购一次**（<see cref="_handled"/> 按 (room, player) 去重，用户 2026-09-18 拍板接受）：
/// 买完再用控制台加钱不会补买；真实游戏里金币只会在商店界面**之外**变化，不存在该场景。
///
/// **采购顺序**（2026-11-10 用户口径，<see cref="WakuuShopOrderPolicy"/>）：
/// 牌组有诅咒且删牌买得起 ⇒ 先删诅咒；牌组 ≥40 张且店里没有胜率 ≥0.35 的强卡 ⇒ 先遗物、再删牌；
/// 其余保持「卡 → 遗物 → 药水 → 删牌」。实际顺序每店打一条 `瓦库商店采购顺序: …`。
///
/// 与污浊药水投掷（LocalWakuuMerchantFoulThrow）同入口体系但独立触发时机：库存打开才买。
/// 为什么开库存触发而不是进房触发：合并屏/多控下只有切到该角色的商店视图，其库存才会被
/// Initialize——即"瓦库到店要消费"的可见时机，避免后台凭空花钱。
///
/// 作用域：整个采购过程把 PurchaseOwnerId 置位（AsyncLocal），个人记录器据此不把瓦库自动购买
/// 记成真人决策（与领奖/选事件的排除哲学一致）。
/// </summary>
internal static class LocalWakuuMerchantAuto
{
    /// <summary>等商店 UI 就绪的延迟（房间切换/库存绑定后给界面一帧缓冲）。</summary>
    private const int ReadyDelayMs = 500;

    /// <summary>同一（房间 × 玩家）只自动采购一次，防止反复切库存重复触发。</summary>
    private static readonly HashSet<(AbstractRoom Room, ulong Player)> _handled = new();

    private static readonly object _lock = new();

    /// <summary>
    /// 当前正在瓦库商店自动采购的归属者（沿异步链流动）。个人记录器据此跳过自动购买。
    /// ⚠ 私有 + 经 <see cref="PurchaseOwnerId"/> 属性暴露：**绝不要把 AsyncLocal 字段本身拿去比较**
    /// —— 2026-09-13 的 BUG-12 就是调用方写成 `PurchaseOwnerId == null`（字段恒非 null ⇒ 恒 false），
    /// 于是删牌记录被整块守卫吞掉、全历史 0 行。与
    /// <see cref="LocalWakuuRewardAutoClaim.AutoClaimCardOwnerId"/> 保持同一套「属性给值」的写法。
    /// </summary>
    private static readonly AsyncLocal<ulong?> _purchaseOwnerId = new();

    /// <summary>当前正在自动采购的归属者 NetId（null = 没有在采购）。个人记录器只据此值比较判断。</summary>
    internal static ulong? PurchaseOwnerId => _purchaseOwnerId.Value;

    /// <summary>由 NMerchantInventoryPatch（库存绑定到当前角色后）调用。</summary>
    public static void OnMerchantInventoryShown(Player? player)
    {
        try
        {
            if (!LocalSelfCoopContext.IsEnabled
                || !LocalWakuuAutopilotConfig.ShopAssist
                || !RunManager.Instance.IsInProgress
                || player == null
                || !LocalWakuuRelicRuntime.IsVakuuFormMode(player))
            {
                return;
            }

            if (player.RunState?.CurrentRoom is not MerchantRoom room)
            {
                return;
            }

            lock (_lock)
            {
                if (!_handled.Add((room, player.NetId)))
                {
                    return; // 本店本角色已采购过
                }
            }

            LocalMultiControlLogger.Info($"瓦库商店自动采购启动: player={player.NetId}");
            TaskHelper.RunSafely(RunAsync(room, player, inventoryOverride: null));
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"瓦库商店自动采购启动失败: {exception.Message}");
        }
    }

    /// <summary>
    /// 假商人（<c>FakeMerchant</c>）事件库存初始化时调用（r425，由 <c>NMerchantInventoryPatch</c> 分派）。
    ///
    /// <para><b>为什么要单开一条</b>：假商人是**共享的自定义布局事件**，库存挂在每个角色自己的
    /// <c>FakeMerchant.Inventory</c> 上（不是 `MerchantRoom`），而 <see cref="OnMerchantInventoryShown"/>
    /// 的门禁是 `CurrentRoom is MerchantRoom` ⇒ 瓦库在假商人**一件都不买**（2026-12-01 实机日志确认：
    /// 事件期间只有角标刷新，没有任何 `商店库存绑定到当前角色` / `自动采购启动`）。</para>
    ///
    /// <para>触发时机与普通商店保持一致：仍是"该角色的库存被 Initialize"（= 切到该角色、其事件界面按角色
    /// 重建的时刻），所以后台席位不会凭空花钱。归属者取 <c>inventory.Player</c>（事件实例的主人），
    /// 不依赖回环上下文当前对着谁 —— 共享事件重建时上下文可能正停在别人身上。</para>
    /// </summary>
    public static void OnFakeMerchantInventoryShown(MerchantInventory? inventory)
    {
        try
        {
            if (!LocalSelfCoopContext.IsEnabled
                || !LocalWakuuAutopilotConfig.ShopAssist
                || !RunManager.Instance.IsInProgress
                || inventory == null)
            {
                return;
            }

            Player? player = inventory.Player;
            if (player == null || !LocalWakuuRelicRuntime.IsVakuuFormMode(player))
            {
                return;
            }

            if (RunManager.Instance.DebugOnlyGetState()?.CurrentRoom is not EventRoom room)
            {
                return;
            }

            // 只认"这份库存就是该玩家假商人事件的库存"——避免别的事件也拿 MerchantInventory 初始化时误触发。
            if (!IsFakeMerchantInventoryOf(player, inventory))
            {
                return;
            }

            lock (_lock)
            {
                if (!_handled.Add((room, player.NetId)))
                {
                    return; // 本事件本角色已采购过
                }
            }

            LocalMultiControlLogger.Info(
                $"瓦库假商人采购启动: player={player.NetId}, 遗物={inventory.RelicEntries.Count}, "
                + $"金币={player.Gold}");
            TaskHelper.RunSafely(RunAsync(room, player, inventoryOverride: inventory));
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"瓦库假商人采购启动失败: {exception.Message}");
        }
    }

    private static bool IsFakeMerchantInventoryOf(Player player, MerchantInventory inventory)
    {
        try
        {
            return RunManager.Instance.EventSynchronizer.GetEventForPlayer(player) is FakeMerchant fake
                   && ReferenceEquals(fake.Inventory, inventory);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static async Task RunAsync(AbstractRoom room, Player player, MerchantInventory? inventoryOverride)
    {
        // R3 B4：钉扎前保存原值走唯一取数入口（读侧；写侧与还原照旧）。
        ulong? previousNetId = LocalSeatSource.ContextSeatId();
        try
        {
            await Task.Delay(ReadyDelayMs);
            if (!RunManager.Instance.IsInProgress || player.Creature?.IsDead == true)
            {
                return;
            }

            // 假商人（inventoryOverride）是事件房间：延迟期间真人可能已经离开事件，别再隔着房间花钱。
            if (inventoryOverride != null
                && RunManager.Instance.DebugOnlyGetState()?.CurrentRoom != room)
            {
                LocalMultiControlLogger.Info(
                    $"瓦库假商人采购取消：已离开事件房间。player={player.NetId}");
                return;
            }

            MerchantInventory inventory;
            if (inventoryOverride != null)
            {
                inventory = inventoryOverride;
            }
            else
            {
                MerchantRoom merchantRoom = (MerchantRoom)room;
                inventory = LocalMerchantInventoryRuntime.GetOrCreateInventory(merchantRoom, player);
                LocalMerchantInventoryRuntime.BindInventoryToRoom(merchantRoom, player, inventory);
            }

            AlignContext(player.NetId);
            _purchaseOwnerId.Value = player.NetId;
            try
            {
                // 2026-11-10：顺序不再固定，按牌组状况排（见 WakuuShopOrderPolicy）
                int deckSize = CountDeckCards(player, null);
                int allCurseCount = CountDeckCards(player, CardType.Curse);
                // r401（用户口径 B）：只有**可删的普通诅咒**才算"该先删牌"——
                // ①【永恒】词条的不可删诅咒（进阶 5 起送的【进阶之灾】等）删牌屏根本不显示；
                // ②【愧疚】5 场战斗后自己离场。两类都不值得花钱删。
                int curseCount = CountRemovalWorthyCurses(player);
                bool hasGoodCard = HasGoodCardCandidate(player, inventory, out string? bestCardId, out double bestCardWinRate);
                bool removalAffordable = IsRemovalAffordable(player, inventory);
                IReadOnlyList<WakuuShopStep> fullOrder = WakuuShopOrderPolicy.Decide(
                    deckSize, curseCount, hasGoodCard, removalAffordable);

                // r425：按库存实际有的品类裁剪（假商人只有遗物 ⇒ 不再空跑买卡/买药水/删牌，
                // 每席位省两条无意义日志）。裁剪只决定跑哪些步骤，顺序仍是 fullOrder 的相对次序。
                bool hasCardStock = inventory.CardEntries.Any();
                bool hasRelicStock = inventory.RelicEntries.Count > 0;
                bool hasPotionStock = inventory.PotionEntries.Count > 0;
                bool hasRemovalStock = inventory.CardRemovalEntry != null;
                IReadOnlyList<WakuuShopStep> order = WakuuShopOrderPolicy.FilterByStock(
                    fullOrder, hasCardStock, hasRelicStock, hasPotionStock, hasRemovalStock);
                List<WakuuShopStep> emptyCategories = fullOrder
                    .Where((step) => !WakuuShopOrderPolicy.HasStock(
                        step, hasCardStock, hasRelicStock, hasPotionStock, hasRemovalStock))
                    .ToList();

                // 2026-11-10 用户反馈「大卡组还是不删牌」：卡组已很厚时**先把删牌钱扣出来**，
                // 否则买卡会把金币花到只剩保底线，删牌永远执行不到（实测 r339：买了 6 张卡花 388，
                // 金币从 450 掉到 62 < 75 ⇒ 删牌跳过）。预留只在"大卡组 + 删得起"时生效。
                int removalReserve = 0;
                if (deckSize >= WakuuShopOrderPolicy.BigDeckThreshold
                    && removalAffordable
                    && inventory.CardRemovalEntry != null)
                {
                    removalReserve = SafeCost(inventory.CardRemovalEntry);
                }

                LocalMultiControlLogger.Info(
                    $"瓦库商店采购顺序: player={player.NetId}, 卡组={deckSize}, "
                    + $"诅咒={curseCount}(全部={allCurseCount}), "
                    + $"店里有好牌={hasGoodCard}(胜率≥{WakuuShopOrderPolicy.GoodCardWinRate}"
                    + (hasGoodCard ? $"，最好={bestCardId}@{bestCardWinRate:F2}" : string.Empty) + "), "
                    + $"删牌可用={removalAffordable}, 预留删牌金={removalReserve}, "
                    + $"金币={player.Gold}, 顺序=[{string.Join(",", order)}]"
                    + (emptyCategories.Count > 0
                        ? $", 本店无该品类=[{string.Join(",", emptyCategories)}]"
                        : string.Empty));

                int reserve = removalReserve;
                foreach (WakuuShopStep step in order)
                {
                    switch (step)
                    {
                        case WakuuShopStep.Cards:
                            await TryAutoBuyCardsAsync(player, inventory, reserve);
                            break;
                        case WakuuShopStep.Relics:
                            await TryAutoBuyRelicsAsync(player, inventory, reserve);
                            break;
                        case WakuuShopStep.Potions:
                            await TryAutoBuyPotionsAsync(player, inventory, reserve);
                            break;
                        case WakuuShopStep.Removal:
                            await TryAutoBuyRemovalAsync(player, inventory);
                            reserve = 0; // 删牌已执行（或已尝试）：后面的步骤可以用全部余额
                            break;
                    }
                }
            }
            finally
            {
                _purchaseOwnerId.Value = null;
            }
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"瓦库商店自动采购异常: player={player.NetId}, error={exception.Message}");
        }
        finally
        {
            RestoreContext(previousNetId);
        }
    }

    private static async Task TryAutoBuyCardsAsync(Player player, MerchantInventory inventory, int reserve)
    {
        string characterId = player.Character?.Id?.Entry?.ToUpperInvariant() ?? string.Empty;
        List<MerchantCardEntry> entries = inventory.CardEntries.ToList();

        // 候选与条目**成对**收集（2026-09-18 顺手修）：原实现跳过占位卡/未上架条目时只 continue、
        // 不往候选里补位，于是 candidates 的下标与 entries 错开 —— 店里一旦出现 Null 占位卡，
        // 后续 picks 里的下标就会买到"错位的那张"（连读到的价格都是别人的）。成对收集后下标恒等。
        List<(MerchantCardEntry Entry, WakuuMerchantCardCandidate Candidate)> plan = new(entries.Count);
        foreach (MerchantCardEntry entry in entries)
        {
            CardModel? card = entry.CreationResult?.Card;
            if (card?.Id == null)
            {
                continue;
            }

            // 跳过游戏内置的 Null 占位卡（Id.Entry="NULL"，社区统计里也有数据会被选中）——
            // 它不是真正可打出的牌，买下来纯属浪费金币（2026-09-07 实测：自动采购买过 id=NULL）。
            if (card is MegaCrit.Sts2.Core.Models.Cards.Null)
            {
                continue;
            }

            double? winRate = WakuuSkadaAdapter.TryGetCardSignal(characterId, card.Id.Entry)?.WinRateHeld;
            plan.Add((entry, new WakuuMerchantCardCandidate(card.Id.Entry, SafeCost(entry), winRate)));
        }

        List<WakuuMerchantCardCandidate> candidates = plan.Select((p) => p.Candidate).ToList();
        bool buyNoData = LocalWakuuAutopilotConfig.ShopAssistBuyNoData;
        List<int> picks = WakuuMerchantPicking.SelectCardBuys(candidates, player.Gold - reserve, buyNoData: buyNoData);
        if (picks.Count == 0)
        {
            // 带上金币与最便宜候选价：不买的原因通常是「付完就跌破保底」，没有这两个数字事后无法判断
            int cheapest = candidates.Count == 0
                ? 0
                : candidates.Min((c) => c.Price);
            LocalMultiControlLogger.Info(
                $"瓦库商店自动买卡: 无符合条件候选，不买。player={player.NetId}, buyNoData={buyNoData}, "
                + $"候选={candidates.Count}, 金币={player.Gold}(可用{player.Gold - reserve}), 最便宜={cheapest}, "
                + $"有数据门槛胜率≥{WakuuMerchantPicking.DefaultMinBuyWinRate}, 保留≥{WakuuMerchantPicking.DefaultGoldFloor}金");
            return;
        }

        int bought = 0;
        int spent = 0;
        foreach (int index in picks)
        {
            if (!RunManager.Instance.IsInProgress)
            {
                break;
            }

            if (index < 0 || index >= plan.Count)
            {
                continue;
            }

            MerchantCardEntry entry = plan[index].Entry;
            WakuuMerchantCardCandidate candidate = plan[index].Candidate;
            try
            {
                bool success = await entry.OnTryPurchaseUnsynchronized(inventory, ignoreCost: false);
                if (success)
                {
                    bought++;
                    spent += candidate.Price;
                    LocalMultiControlLogger.Info(
                        $"瓦库商店自动买卡成功: player={player.NetId}, card={candidate.CardId}, gold={candidate.Price}");
                }
                else
                {
                    LocalMultiControlLogger.Warn(
                        $"瓦库商店自动买卡未成交: player={player.NetId}, card={candidate.CardId}（可能已被买走/金币变动）");
                }
            }
            catch (Exception exception)
            {
                LocalMultiControlLogger.Warn(
                    $"瓦库商店自动买卡失败: player={player.NetId}, card={candidate.CardId}, error={exception.Message}");
            }
        }

        LocalMultiControlLogger.Info(
            $"瓦库商店自动买卡完成: player={player.NetId}, 买了={bought}, 花={spent}");
    }

    /// <summary>
    /// 自动买遗物（v2，2026-09-18，开关 <c>shopAssistBuyRelics</c>，默认关）。
    ///
    /// 遗物**没有社区评级**（SkadaHelper 只有卡牌统计，`game-entities.md` 只是实体清单），
    /// 所以只按「买得起 + 付完仍保留 ≥ 金币保底」决策（见 <see cref="WakuuMerchantPicking.SelectPricedBuys"/>）。
    ///
    /// 生效条件 = 外层 <see cref="OnMerchantInventoryShown"/> 已判的「本地多角色模式启用
    /// （<see cref="LocalSelfCoopContext.IsEnabled"/>）+ 该角色是瓦库形态 + 当前在商店房」+ 本开关。
    ///
    /// ⚠ r138 订正：这里原先还有一道 `UseSingleAdventureMode` 门禁（理由写的是"遗物获得可能触发选牌，
    /// 那条链只在单机冒险模式下接管"）—— 那个属性在 <see cref="LocalSelfCoopContext"/> 里是
    /// **`=> true` 的常量**，门禁恒不成立 ⇒ 纯死代码，还让文档/日志描述了一个并不存在的条件。
    /// 遗物获得触发的选牌（如 YUI 灵草丹的变化）由 <see cref="LocalWakuuRelicEffectAutoChoice"/>
    /// 在非战斗期照常自动作答，不需要额外门禁。
    /// </summary>
    private static async Task TryAutoBuyRelicsAsync(Player player, MerchantInventory inventory, int reserve)
    {
        if (!LocalWakuuAutopilotConfig.ShopAssistBuyRelics)
        {
            return;
        }

        List<MerchantRelicEntry> entries = inventory.RelicEntries.ToList();
        List<(MerchantRelicEntry Entry, WakuuMerchantPricedItem Candidate, string Rarity)> plan = new(entries.Count);
        foreach (MerchantRelicEntry entry in entries)
        {
            RelicModel? relic = entry.Model;
            if (relic?.Id?.Entry == null)
            {
                continue; // 未上架 / 已被买走（ClearAfterPurchase 会把 Model 置 null）
            }

            // 蛇眼判据（2026-12-01 用户口径）：混乱类遗物只在卡组平均费用 > 1.5 时才买
            // （异蛇之眼？？？只给混乱，低费卡组买了纯亏）。第三方往商店里塞的同名遗物走同一条。
            if (!LocalWakuuConfusedRelicGate.ShouldConsiderRelic(player, relic.Id.Entry, "商店遗物"))
            {
                continue;
            }

            plan.Add((
                entry,
                new WakuuMerchantPricedItem(
                    relic.Id.Entry,
                    SafeCost(entry),
                    TryGetShopSignal(player, WakuuPersonalQuery.ShopKindRelic, relic.Id.Entry)),
                relic.Rarity.ToString()));
        }

        (List<WakuuMerchantPricedItem> candidates, long personalMinSample) = BuildPricedCandidates(plan);
        List<int> picks = WakuuMerchantPicking.SelectPricedBuys(
            candidates, player.Gold - reserve, personalMinSample: personalMinSample);
        if (picks.Count == 0)
        {
            int cheapest = candidates.Count == 0 ? 0 : candidates.Min((c) => c.Price);
            LocalMultiControlLogger.Info(
                $"瓦库商店自动买遗物: 无符合条件候选，不买。player={player.NetId}, "
                + $"候选={candidates.Count}, 金币={player.Gold}(可用{player.Gold - reserve}), 最便宜={cheapest}, "
                + $"保留≥{WakuuMerchantPicking.DefaultGoldFloor}金, "
                + DescribePersonalStats(candidates, personalMinSample));
            return;
        }

        int bought = 0;
        int spent = 0;
        foreach (int index in picks)
        {
            if (!RunManager.Instance.IsInProgress)
            {
                break;
            }

            if (index < 0 || index >= plan.Count)
            {
                continue;
            }

            MerchantRelicEntry entry = plan[index].Entry;
            WakuuMerchantPricedItem candidate = plan[index].Candidate;
            try
            {
                bool success = await entry.OnTryPurchaseUnsynchronized(inventory, ignoreCost: false);
                if (success)
                {
                    bought++;
                    spent += candidate.Price;
                    LocalMultiControlLogger.Info(
                        $"瓦库商店自动买遗物成功: player={player.NetId}, relic={candidate.ItemId}, "
                        + $"rarity={plan[index].Rarity}, gold={candidate.Price}");
                }
                else
                {
                    LocalMultiControlLogger.Warn(
                        $"瓦库商店自动买遗物未成交: player={player.NetId}, relic={candidate.ItemId}（可能已被买走/金币变动）");
                }
            }
            catch (Exception exception)
            {
                LocalMultiControlLogger.Warn(
                    $"瓦库商店自动买遗物失败: player={player.NetId}, relic={candidate.ItemId}, error={exception.Message}");
            }
        }

        LocalMultiControlLogger.Info(
            $"瓦库商店自动买遗物完成: player={player.NetId}, 买了={bought}, 花={spent}");
    }

    /// <summary>
    /// 自动买药水（v2，2026-09-18，开关 <c>shopAssistBuyPotions</c>，默认关）。
    ///
    /// 与遗物同样**没有评级数据**，只按价格 + 金币保底；额外要求**药水栏还有空位**
    /// （<see cref="Player.HasOpenPotionSlots"/>）—— 原版 `PotionCmd.TryToProcure` 自己也会判空间，
    /// 但先判一层可以避免"白试一次 + 打一条没有意义的失败日志"；每买一瓶后再判一次
    /// （买第 2 瓶时栏位可能刚好满了）。
    /// </summary>
    private static async Task TryAutoBuyPotionsAsync(Player player, MerchantInventory inventory, int reserve)
    {
        if (!LocalWakuuAutopilotConfig.ShopAssistBuyPotions)
        {
            return;
        }

        if (!player.HasOpenPotionSlots)
        {
            LocalMultiControlLogger.Info(
                $"瓦库商店自动买药水跳过：药水栏已满。player={player.NetId}, 上限={player.MaxPotionCount}");
            return;
        }

        List<MerchantPotionEntry> entries = inventory.PotionEntries.ToList();
        List<(MerchantPotionEntry Entry, WakuuMerchantPricedItem Candidate, string Rarity)> plan = new(entries.Count);
        foreach (MerchantPotionEntry entry in entries)
        {
            PotionModel? potion = entry.Model;
            if (potion?.Id?.Entry == null)
            {
                continue;
            }

            plan.Add((
                entry,
                new WakuuMerchantPricedItem(
                    potion.Id.Entry,
                    SafeCost(entry),
                    TryGetShopSignal(player, WakuuPersonalQuery.ShopKindPotion, potion.Id.Entry)),
                potion.Rarity.ToString()));
        }

        (List<WakuuMerchantPricedItem> candidates, long personalMinSample) = BuildPricedCandidates(plan);
        List<int> picks = WakuuMerchantPicking.SelectPricedBuys(
            candidates, player.Gold - reserve, personalMinSample: personalMinSample);
        if (picks.Count == 0)
        {
            int cheapest = candidates.Count == 0 ? 0 : candidates.Min((c) => c.Price);
            LocalMultiControlLogger.Info(
                $"瓦库商店自动买药水: 无符合条件候选，不买。player={player.NetId}, "
                + $"候选={candidates.Count}, 金币={player.Gold}(可用{player.Gold - reserve}), 最便宜={cheapest}, "
                + $"保留≥{WakuuMerchantPicking.DefaultGoldFloor}金, "
                + DescribePersonalStats(candidates, personalMinSample));
            return;
        }

        int bought = 0;
        int spent = 0;
        foreach (int index in picks)
        {
            if (!RunManager.Instance.IsInProgress)
            {
                break;
            }

            if (!player.HasOpenPotionSlots)
            {
                LocalMultiControlLogger.Info(
                    $"瓦库商店自动买药水：药水栏已满，停止后续购买。player={player.NetId}, 已买={bought}");
                break;
            }

            if (index < 0 || index >= plan.Count)
            {
                continue;
            }

            MerchantPotionEntry entry = plan[index].Entry;
            WakuuMerchantPricedItem candidate = plan[index].Candidate;
            try
            {
                bool success = await entry.OnTryPurchaseUnsynchronized(inventory, ignoreCost: false);
                if (success)
                {
                    bought++;
                    spent += candidate.Price;
                    LocalMultiControlLogger.Info(
                        $"瓦库商店自动买药水成功: player={player.NetId}, potion={candidate.ItemId}, "
                        + $"rarity={plan[index].Rarity}, gold={candidate.Price}");
                }
                else
                {
                    LocalMultiControlLogger.Warn(
                        $"瓦库商店自动买药水未成交: player={player.NetId}, potion={candidate.ItemId}（可能药水栏已满/金币变动）");
                }
            }
            catch (Exception exception)
            {
                LocalMultiControlLogger.Warn(
                    $"瓦库商店自动买药水失败: player={player.NetId}, potion={candidate.ItemId}, error={exception.Message}");
            }
        }

        LocalMultiControlLogger.Info(
            $"瓦库商店自动买药水完成: player={player.NetId}, 买了={bought}, 花={spent}");
    }

    /// <summary>
    /// **自动删牌服务**（v3，2026-09-18，开关 <c>shopAssistBuyRemoval</c>，默认关）。
    ///
    /// ⚠ **刻意手写删牌链，不走原版入口**（0.112 及更早：原版经
    /// `OneOffSynchronizer.DoLocalMerchantCardRemoval`，它 ① 用同步器自己的 `_localPlayerId`（不是
    /// `LocalContext`）—— 多控下不对齐就删错人的牌；② 会广播 `MerchantCardRemovalMessage`，接收端对
    /// 「sender == LocalPlayer」直接抛 `InvalidOperationException`，而本地多控下"其他玩家"全在同一进程
    /// ⇒ 要么重复执行、要么刷错误日志。**0.113 上游把这条链改成 `MerchantCardRemovalEntry.DoCardRemoval`
    /// 本地直接执行、不再广播** —— 上述 ①② 已消失，但我们仍保留手写版本：它"只认传入的 player"，
    /// 而原版 DoCardRemoval 依赖调用点自己传对 player（多控下由前台/归属决定，不可控）。
    /// 这里**复刻它的后半段**（选牌 → 扣钱 → 从牌组移除 → 计数 → 收尾），只认传入的 player。
    ///
    /// 收尾三件事与原版一致：`Inventory.OnCardRemovalUsed()`（标记条目 Used + 刷新视觉）、
    /// `Hook.AfterItemPurchased`（会员卡之类折扣遗物靠它）、`InvokePurchaseCompleted`（触发库存刷新）。
    ///
    /// 选牌用 <see cref="WakuuPickScenario.Remove"/> 的策略选择器（与事件 / 营地删牌同一套优先级表）；
    /// 并写入选牌归属者 —— `CardSelectCmd.FromDeckGeneric` **不在** `CardSelectForegroundSwitchPatch`
    /// 的 6 个 From* 前缀清单里，不写就会被 `CardSelectCmdSelectorGuardPatch` 按异步链残留的旧归属者
    /// 把选择器摘掉（r134 卡牌奖励踩过同一个坑）。
    /// </summary>
    private static async Task TryAutoBuyRemovalAsync(Player player, MerchantInventory inventory)
    {
        if (!LocalWakuuAutopilotConfig.ShopAssistBuyRemoval)
        {
            return;
        }

        MerchantCardRemovalEntry? entry = inventory.CardRemovalEntry;
        if (entry == null || entry.Used)
        {
            LocalMultiControlLogger.Info(
                $"瓦库商店自动删牌跳过：本店删牌服务不可用。player={player.NetId}, used={entry?.Used}");
            return;
        }

        // 大卡组档（2026-11-19 用户口径）：删牌只删 诅咒/状态/打击/防御 ⇒ 没有可删的垃圾就**别花这笔钱**。
        if (WakuuCardPickPolicy.IsRemovalJunkOnly(LocalWakuuAutopilotConfig.CardPickTierValue)
            && CountJunkableRemovalCards(player) == 0)
        {
            LocalMultiControlLogger.Info(
                $"瓦库商店自动删牌跳过：大卡组档只删 诅咒/状态/打击/防御，牌组里没有可删的。player={player.NetId}");
            return;
        }

        int cost = SafeCost(entry);
        if (cost <= 0 || cost > player.Gold - WakuuMerchantPicking.DefaultGoldFloor)
        {
            LocalMultiControlLogger.Info(
                $"瓦库商店自动删牌: 金币不足或价格异常，不删。player={player.NetId}, "
                + $"价格={cost}, 金币={player.Gold}, 保留≥{WakuuMerchantPicking.DefaultGoldFloor}金");
            return;
        }

        ulong? previousChoiceOwner = CardSelectForegroundSwitchPatch.CurrentChoicePlayerId.Value;
        CardSelectForegroundSwitchPatch.CurrentChoicePlayerId.Value = player.NetId;
        try
        {
            CardSelectorPrefs prefs = new(CardSelectorPrefs.RemoveSelectionPrompt, 1)
            {
                Cancelable = true,
                RequireManualConfirmation = true,
            };

            using (WakuuSelectorRegistry.Open(player.NetId, new LocalWakuuStrategySelector(WakuuPickScenario.Remove)
            {
                LogLabel = "商店删牌服务",
            }))
            {
                CardModel? card = (await CardSelectCmd.FromDeckForRemoval(player, prefs)).FirstOrDefault();
                if (card == null)
                {
                    LocalMultiControlLogger.Info(
                        $"瓦库商店自动删牌: 没有选出可删的牌，放弃。player={player.NetId}");
                    return;
                }

                await PlayerCmd.LoseGold(cost, player, GoldLossType.Spent);
                await CardPileCmd.RemoveFromDeck(card);
                player.ExtraFields.CardShopRemovalsUsed++;

                // ⚠ 数据侧必须自己补 `SetUsed()`（2026-11-18 实机）：原版是在
                // `MerchantCardRemovalEntry.OnTryPurchaseInternal` 里调它的，而我们是手写链，
                // 之前只调了**节点**的 `Inventory.OnCardRemovalUsed()`（纯视觉刷新）⇒
                // `entry.Used` 仍是 false（`IsStocked` 仍为 true）⇒ 切到该席位还能**再删一次**（实测同店删了两次，75→100 金）。
                entry.SetUsed();

                // 视觉刷新只在本店当前显示的库存**就是这一份**时做：商店界面按席位绑定库存
                // （`NMerchantInventoryPatch` → `GetOrCreateInventory(player)`），显示的是别人的库存时
                // 这个节点上挂的是别人的 `CardRemovalEntry`，不能拿它去刷（原版那行在 IsMe 保护里，
                // 我们直接判引用相等更准）。该席位下次被显示时 `FillSlot → UpdateVisual` 读 `Used` 自然变灰。
                NMerchantInventory? shownNode = NRun.Instance?.MerchantRoom?.Inventory;
                MerchantInventory? shownInventory = shownNode?.Inventory;
                bool refreshed = false;
                if (shownNode != null
                    && shownInventory != null
                    && ReferenceEquals(shownInventory.CardRemovalEntry, entry))
                {
                    shownNode.OnCardRemovalUsed();
                    refreshed = true;
                }

                // 判读锚点（2026-11-19）：把"数据侧已消费 + 视觉有没有当场刷新"写成一行，
                // 下一局只要看到这行就能确认删牌服务不会再被重复使用，不必再去数删牌次数。
                LocalMultiControlLogger.Info(
                    $"瓦库商店自动删牌: 删牌服务已标记已用(entry.Used=true), "
                    + $"当前界面库存={(refreshed ? "本席位已当场置灰" : "别的席位(切过去时 FillSlot 会按 Used 置灰)")}: "
                    + $"player={player.NetId}");

                await Hook.AfterItemPurchased(player.RunState, player, entry, cost);
                entry.InvokePurchaseCompleted(entry);

                LocalMultiControlLogger.Info(
                    $"瓦库商店自动删牌成功: player={player.NetId}, card={card.Id.Entry}, gold={cost}");
            }
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn(
                $"瓦库商店自动删牌失败: player={player.NetId}, error={exception.Message}");
        }
        finally
        {
            CardSelectForegroundSwitchPatch.CurrentChoicePlayerId.Value = previousChoiceOwner;
        }
    }

    /// <summary>
    /// 查单个商品的个人统计信号（仅当「个人统计决策辅助」开启时；关闭 / 无数据一律返回 null = 不干预）。
    /// 判据与兜底见 <see cref="WakuuMerchantPicking.IsPersonalStatsVeto"/>。
    /// </summary>
    private static WakuuShopSignal? TryGetShopSignal(Player player, string kind, string itemId)
    {
        if (!LocalWakuuAutopilotConfig.PersonalAssist || string.IsNullOrEmpty(itemId))
        {
            return null;
        }

        PersonalStore store = LocalPersonalRecorder.Snapshot();
        if (store.shopPurchases.Count == 0)
        {
            return null;
        }

        bool isMulti = player.RunState?.Players.Count > 1;
        string characterId = player.Character?.Id?.Entry?.ToUpperInvariant() ?? string.Empty;
        return WakuuPersonalQuery.TryGetShopDecisionSignal(
            store, kind, itemId, isMulti, characterId,
            tierPreference: LocalWakuuAutopilotConfig.PersonalTier);
    }

    /// <summary>把「条目 ↔ 候选」配对表拆成纯逻辑候选列表，并给出个人统计样本门槛（开关关时为 0 = 不干预）。</summary>
    private static (List<WakuuMerchantPricedItem> Candidates, long PersonalMinSample) BuildPricedCandidates<T>(
        List<(T Entry, WakuuMerchantPricedItem Candidate, string Rarity)> plan)
    {
        List<WakuuMerchantPricedItem> candidates = plan.Select((p) => p.Candidate).ToList();
        long minSample = LocalWakuuAutopilotConfig.PersonalAssist
            ? WakuuPersonalQuery.DefaultMinPersonalCount
            : 0;
        return (candidates, minSample);
    }

    /// <summary>
    /// 日志用：个人统计链的样本概况。把「开关没开」「开了但一件都没数据」「有几件被否决」区分开
    /// —— 否则"统计没生效"与"没数据"在日志里长得一样（r115 的教训）。
    /// </summary>
    private static string DescribePersonalStats(
        IReadOnlyList<WakuuMerchantPricedItem> candidates,
        long personalMinSample)
    {
        if (personalMinSample <= 0)
        {
            return "个人统计=关";
        }

        int withSignal = candidates.Count((c) => c.Signal.HasValue);
        int vetoed = candidates.Count((c) => WakuuMerchantPicking.IsPersonalStatsVeto(c.Signal, personalMinSample));
        return $"个人统计样本={withSignal}/{candidates.Count}, 否决={vetoed}, 门槛={personalMinSample}局";
    }

    /// <summary>
    /// 牌组张数（<paramref name="type"/> 为 null 时统计全部）。读不到牌组一律返回 0
    /// —— 采购顺序是"锦上添花"，不能因为它读失败就把整店采购卡住。
    /// </summary>
    private static int CountDeckCards(Player player, CardType? type)
    {
        try
        {
            CardPile? deck = player.Deck;
            if (deck == null)
            {
                return 0;
            }

            int count = 0;
            foreach (CardModel card in deck.Cards)
            {
                if (card == null)
                {
                    continue;
                }

                if (type == null || card.Type == type)
                {
                    count++;
                }
            }

            return count;
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"读取牌组张数失败（按 0 处理）: player={player.NetId}, error={exception.Message}");
            return 0;
        }
    }

    /// <summary>
    /// 店里是否有"很好的牌"（社区胜率 ≥ <see cref="WakuuShopOrderPolicy.GoodCardWinRate"/>）。
    /// 没有统计数据的卡（多为 mod 卡）**不算**很好 —— 这正是"大卡组先买遗物"的判据输入。
    /// </summary>
    private static bool HasGoodCardCandidate(
        Player player,
        MerchantInventory inventory,
        out string? bestCardId,
        out double bestCardWinRate)
    {
        bestCardId = null;
        bestCardWinRate = 0.0;
        string characterId = player.Character?.Id?.Entry?.ToUpperInvariant() ?? string.Empty;
        foreach (MerchantCardEntry entry in inventory.CardEntries)
        {
            CardModel? card = entry.CreationResult?.Card;
            if (card?.Id == null || card is MegaCrit.Sts2.Core.Models.Cards.Null)
            {
                continue;
            }

            double? winRate = WakuuSkadaAdapter.TryGetCardSignal(characterId, card.Id.Entry)?.WinRateHeld;
            if (!winRate.HasValue)
            {
                continue;
            }

            // 记下最高的那张：判读"好牌门槛是否合理"时，光看 True/False 猜不出来（2026-11-10）。
            if (winRate.Value > bestCardWinRate)
            {
                bestCardWinRate = winRate.Value;
                bestCardId = card.Id.Entry;
            }
        }

        return bestCardId != null && bestCardWinRate >= WakuuShopOrderPolicy.GoodCardWinRate;
    }

    /// <summary>删牌服务现在能不能买（未使用 + 价格有效 + 付完仍保留金币保底 + 大卡组档还有可删的垃圾）。</summary>
    private static bool IsRemovalAffordable(Player player, MerchantInventory inventory)
    {
        MerchantCardRemovalEntry? entry = inventory.CardRemovalEntry;
        if (entry == null || entry.Used)
        {
            return false;
        }

        if (WakuuCardPickPolicy.IsRemovalJunkOnly(LocalWakuuAutopilotConfig.CardPickTierValue)
            && CountJunkableRemovalCards(player) == 0)
        {
            return false;
        }

        int cost = SafeCost(entry);
        return cost > 0 && cost <= player.Gold - WakuuMerchantPicking.DefaultGoldFloor;
    }

    /// <summary>
    /// 牌组里有多少张「大卡组档允许删」的牌（诅咒/状态/打击/防御；牌组读不到时按 0 处理）。
    /// r401：额外要求 `IsRemovable` —— 带【永恒】词条的牌（如【进阶之灾】）删牌屏根本不显示，
    /// 算进来会让"有垃圾才买删牌"这道闸门永远放行、白花钱。
    /// </summary>
    private static int CountJunkableRemovalCards(Player player)
    {
        try
        {
            IReadOnlyList<CardModel>? cards = player.Deck?.Cards;
            if (cards == null)
            {
                return 0;
            }

            int count = 0;
            foreach (CardModel card in cards)
            {
                if (card == null || !card.IsRemovable)
                {
                    continue;
                }

                WakuuCardKind kind = WakuuPriorityPicking.ClassifyCard(
                    card.Id.Entry, (int)card.Type, card.IsSlyThisTurn, (int)card.Rarity);
                if (WakuuCardPickPolicy.IsRemovableInJunkOnly(kind))
                {
                    count++;
                }
            }

            return count;
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>
    /// 牌组里"值得为它买删牌服务"的诅咒张数（r401 用户口径 B）：
    /// 只算**可删的普通诅咒** —— 不可删（【永恒】词条，如【进阶之灾】）与会自己消失的【愧疚】都不算。
    /// 牌组读不到时按 0 处理（宁可不动采购顺序，也不能把整店采购卡住）。
    /// </summary>
    private static int CountRemovalWorthyCurses(Player player)
    {
        try
        {
            IReadOnlyList<CardModel>? cards = player.Deck?.Cards;
            if (cards == null)
            {
                return 0;
            }

            int count = 0;
            foreach (CardModel card in cards)
            {
                if (card == null)
                {
                    continue;
                }

                WakuuCardKind kind = WakuuPriorityPicking.ClassifyCard(
                    card.Id.Entry, (int)card.Type, card.IsSlyThisTurn, (int)card.Rarity);
                if (WakuuCardPickPolicy.IsRemovalWorthyCurse(kind, card.IsRemovable))
                {
                    count++;
                }
            }

            return count;
        }
        catch
        {
            return 0;
        }
    }

    private static int SafeCost(MerchantEntry entry)
    {
        try
        {
            return entry.Cost;
        }
        catch
        {
            return int.MaxValue; // 读不到价格就不买（肯定过不了保底）
        }
    }

    /// <summary>
    /// 采购期间把「本地玩家」上下文对齐到瓦库归属者：RewardSynchronizer 的 SyncLocal*、
    /// 以及商人奖励归属都用 _localPlayerId 定位，不齐会归属到错误的玩家身上。
    /// 结束后由 RestoreContext 恢复。
    /// </summary>
    private static void AlignContext(ulong playerId)
    {
        try
        {
            LocalContext.NetId = playerId;
            LocalSelfCoopContext.NetService?.SetCurrentSenderId(playerId);
            SetSynchronizerLocalPlayerId(playerId);
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"瓦库商店自动采购上下文对齐失败(忽略): {exception.Message}");
        }
    }

    private static void SetSynchronizerLocalPlayerId(ulong playerId)
    {
        if (!RunManager.Instance.IsInProgress)
        {
            return;
        }

        TrySetLocalPlayerId(RunManager.Instance.RewardsSetSynchronizer, playerId);
        TrySetLocalPlayerId(RunManager.Instance.RewardSynchronizer, playerId);
    }

    private static void TrySetLocalPlayerId(object? target, ulong playerId)
    {
        try
        {
            if (target == null)
            {
                return;
            }

            // R3 B3：反射读写一律走唯一入口（本方法保留"每次失败都 WARN"的既有语义）。
            SynchronizerLocalPlayerId.TryWrite(target, playerId);
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"同步 {target?.GetType()?.Name ?? "?"} 的 _localPlayerId 失败(忽略): {exception.Message}");
        }
    }

    private static void RestoreContext(ulong? previousNetId)
    {
        try
        {
            if (previousNetId.HasValue)
            {
                LocalContext.NetId = previousNetId.Value;
                LocalSelfCoopContext.NetService?.SetCurrentSenderId(previousNetId.Value);
                SetSynchronizerLocalPlayerId(previousNetId.Value);
            }
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"瓦库商店自动采购上下文恢复失败(忽略): {exception.Message}");
        }
    }
}
