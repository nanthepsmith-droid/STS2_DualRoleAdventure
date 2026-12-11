using Godot;
using LocalMultiControl.Scripts.Runtime;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;

namespace LocalMultiControl.Scripts.UI;

/// <summary>
/// 瓦库托管设置页：一个真正的 NSubmenu 子菜单（BaseLib 的 NModConfigSubmenu 同款思路），
/// 由注入按钮经 PushSubmenuType 推入原版子菜单栈，观感与游戏自带设置页一致：
/// 无黑幕弹层、无浮动圆角面板，原生返回按钮 + 居中内容列。
/// 开关控件沿用游戏原生外观勾选框（LocalWakuuConfigTickbox），
/// 改动经 LocalWakuuAutopilotConfig.TrySetAndSave 即时写回 vakuu_autopilot.json。
/// </summary>
internal sealed partial class LocalWakuuConfigSubmenu : NSubmenu
{
    /// <summary>滚动条槽宽（沿用 BaseLib NNativeScrollableContainer 的 ScrollbarGutterWidth）。</summary>
    private const float ScrollbarGutterWidth = 60f;

    private const float ScrollbarInset = 64f;

    private LocalWakuuConfigTickbox? _firstToggle;

    private Control? _clipper;

    private VBoxContainer? _column;

    private CenterContainer? _scrollContent;

    public LocalWakuuConfigSubmenu()
    {
        // NSubmenu 是全屏 Control；由子菜单栈负责 Visible 切换
        SetAnchorsPreset(LayoutPreset.FullRect);
        GrowHorizontal = GrowDirection.End;
        GrowVertical = GrowDirection.End;
        MouseFilter = MouseFilterEnum.Stop;
    }

    protected override Control? InitialFocusedControl => _firstToggle;

    /// <summary>
    /// 注意：NSubmenu 基类约定子类不要调 base._Ready()，改为直接调 ConnectSignals()；
    /// ConnectSignals 会按节点名 "BackButton" 找原生返回按钮并接上 _stack.Pop()，
    /// 因此返回按钮必须先于本调用加入子树。
    /// </summary>
    public override void _Ready()
    {
        AddChild(CreateBackButton());
        ConnectSignals();
        BuildContent();
        // 返回按钮移到子节点末尾（置顶），避免被全屏滚动容器遮挡而无法点击
        MoveChild(GetNode("BackButton"), -1);
        LocalMultiControlLogger.Info("瓦库托管设置子菜单已构建");
    }

    /// <summary>
    /// 修复「首次点进设置页内容不显示，只有退出按钮和滚动条，退出重进才显示」。
    ///
    /// 根因：本页实例在子菜单栈下是懒建并缓存的，创建时 Visible=false，
    /// BuildContent/_Ready 阶段 clipper 尚未完成布局（FullRect 尺寸为 0），
    /// OnScrollContentResized 会把 _scrollContent 宽压成 1px，内容列被裁剪到不可见。
    /// 重进时缓存实例已带上一轮布局好的 clipper 尺寸，故能正常显示。
    ///
    /// 对策：每次显示（含首次）都延迟一帧重算滚动内容尺寸，等 clipper 拿到真实尺寸后再排版，
    /// 保证首次进入内容即可见；同时保留 Resized 事件兜底覆盖后续窗口缩放。
    /// </summary>
    protected override void OnSubmenuShown()
    {
        base.OnSubmenuShown();
        CallDeferred(nameof(RecomputeScrollContentDeferred));
    }

    private void RecomputeScrollContentDeferred()
    {
        if (!IsInsideTree() || !IsInstanceValid(this))
        {
            return;
        }

        OnScrollContentResized();
    }

    private static NBackButton CreateBackButton()
    {
        PackedScene? scene = ResourceLoader.Load<PackedScene>(
            SceneHelper.GetScenePath("ui/back_button"), null, ResourceLoader.CacheMode.Reuse);
        NBackButton backButton = scene != null
            ? scene.Instantiate<NBackButton>()
            : new NBackButton();
        backButton.Name = "BackButton";
        return backButton;
    }

    private void BuildContent()
    {
        // 滚动容器：沿用游戏原生 NScrollableContainer + ui/scrollbar 场景，
        // 天然支持鼠标拖拽/滚轮、键盘上下、手柄与焦点跟随滚动（与古明地恋/BaseLib 同思路）。
        NScrollableContainer scrollArea = new()
        {
            Name = "ScrollArea",
            // 裁剪子节点，配合 Mask 形成可视滚动区域
            ClipChildren = ClipChildrenMode.AndDraw,
        };
        scrollArea.SetAnchorsPreset(LayoutPreset.FullRect);

        // Mask/Clipper：裁剪可视区，右侧留出滚动条槽
        TextureRect mask = new()
        {
            Name = "Mask",
            ClipChildren = ClipChildrenMode.AndDraw,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        mask.SetAnchorsPreset(LayoutPreset.FullRect);

        Control clipper = new()
        {
            Name = "Clipper",
            ClipContents = true,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        clipper.SetAnchorsPreset(LayoutPreset.FullRect);
        clipper.OffsetRight = -ScrollbarGutterWidth;
        mask.AddChild(clipper);

        // 滚动条（游戏原生场景，含 %Handle 唯一名）
        PackedScene? scrollbarScene = ResourceLoader.Load<PackedScene>(
            SceneHelper.GetScenePath("ui/scrollbar"), null, ResourceLoader.CacheMode.Reuse);
        NScrollbar scrollbar = scrollbarScene != null
            ? scrollbarScene.Instantiate<NScrollbar>()
            : new NScrollbar();
        scrollbar.Name = "Scrollbar";
        scrollbar.SetAnchorsPreset(LayoutPreset.RightWide, false);
        scrollbar.OffsetLeft = -48f;
        scrollbar.OffsetRight = 0f;
        scrollbar.OffsetTop = ScrollbarInset;
        scrollbar.OffsetBottom = -ScrollbarInset;

        scrollArea.AddChild(mask);
        scrollArea.AddChild(scrollbar);
        // Mask/Scrollbar 就绪后再入树，确保 NScrollableContainer._Ready 能取到 Scrollbar 子节点
        AddChild(scrollArea);

        // 内容列（所有开关/策略行）
        VBoxContainer column = new()
        {
            Name = "Column",
        };
        column.AddThemeConstantOverride("separation", 14);

        Label title = CreateLabel(LocalModText.Select("瓦 库 托 管", "V A K U U  A U T O P I L O T"), 42, new Color(1f, 0.95f, 0.75f));
        column.AddChild(title);
        column.AddChild(CreateDivider(new Color(0.55f, 0.45f, 0.25f, 0.9f)));
        column.AddChild(CreateLabel(
            LocalModText.Select(
                "改动立即保存到 vakuu_autopilot.json（总开关在下一局开局时生效）。",
                "Changes save to vakuu_autopilot.json immediately (the master toggle takes effect at the start of the next run)."),
            20, new Color(0.72f, 0.72f, 0.72f)));
        column.AddChild(CreateSpacer(10));

        AddToggleRow(column,
            LocalModText.Select("瓦库形态托管（总开关）", "Vakuu Form Autopilot (Master Toggle)"),
            LocalModText.Select(
                "开启后勾选瓦库的角色改发【瓦库形态】遗物并进入托管；关闭时保持原版\"永久低语耳环\"行为。",
                "When on, characters flagged as Vakuu receive the [Vakuu Form] relic and are autopiloted. When off, keeps the original \"Permanent Whispering Earring\" behavior."),
            () => LocalWakuuAutopilotConfig.UseVakuuForm,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("useVakuuForm", value));
        AddToggleRow(column,
            LocalModText.Select("打光所有手牌", "Play All Cards"),
            LocalModText.Select(
                "瓦库每回合自动出完所有可出牌；关闭时沿用原版低语耳环每回合最多 13 张的上限。",
                "Vakuu plays every playable card each turn. When off, keeps the vanilla Whispering Earring cap of 13 cards per turn."),
            () => LocalWakuuAutopilotConfig.PlayAllCards,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("playAllCards", value));
        AddToggleRow(column,
            LocalModText.Select("全瓦库局：打光后自动结束回合（默认开）", "All-Vakuu Party: Auto End Turn When Done (default ON)"),
            LocalModText.Select(
                "默认开。整桌所有活着的可行动角色都是托管角色（瓦库形态 / 战神）时，托管把手牌打到「托管口径下无牌可打」并稳定 0.8 秒后，自动替它们结束回合。全瓦库局没有真人会去点「结束回合」，不自动收就停在原地（实测上一局 99 次收口里 96 次是真人点的）。有真人角色在场的局无论本开关如何都一律不抢——真人可能就想自己打最后一张。关掉 = 完全回到旧行为（必须真人点「结束回合」推进）；改完立即生效，当前观察窗会被清掉。",
                "On by default. When every alive, action-capable character in the party is autopiloted (Vakuu Form / War God), the autopilot ends their turns automatically once it has no playable card left under the hosted rule and that state holds for 0.8s. Nobody presses \"End Turn\" in an all-Vakuu party, so turns otherwise stall (last run: 96 of 99 turn-end triggers were manual clicks). Parties containing a human character are never touched regardless of this switch — the human may want to play the last card themselves. Off = exactly the old behavior (a human must end the turn); changes take effect immediately and the current observation window is discarded."),
            () => LocalWakuuAutopilotConfig.AllVakuuAutoEndTurn,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("allVakuuAutoEndTurn", value));
        AddToggleRow(column,
            LocalModText.Select("瓦库出牌加速（跳过卡牌堆动画）", "Fast Vakuu Plays (Skip Pile Animations)"),
            LocalModText.Select(
                "默认关。瓦库自动出牌时跳过「牌飞向出牌区 + 烟雾特效 + 各牌堆补间」与打出/收尾的两段固定等待（约 0.4~0.65 秒/张）。多瓦库是串行出牌的，每张牌的耗时会直接相加成整回合时长（实测约 1.0~1.4 秒/张），所以这是提速最明显的一项。下方两个「走动作队列」实验档的出牌同样吃本项（队列路径能跳过的只有收尾等待与结算堆补间，约省 0.15~0.3 秒/张）。关闭后恢复完整的出牌动画（与旧版观感一致）。",
                "Off by default. Vakuu auto-plays skip the \"card flies to play area + smoke effect + pile tweens\" and two fixed waits (about 0.4-0.65s/card). Vakuu play serially, so per-card time adds up to the whole turn (about 1.0-1.4s/card measured), making this the biggest speedup. The two experimental \"action queue\" modes below also benefit (the queue path can only skip the settle wait and discard-pile tween, saving ~0.15-0.3s/card). Turning it off restores full play animations (as before)."),
            () => LocalWakuuAutopilotConfig.FastWakuuPlay,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("fastVakuuPlay", value));
        AddToggleRow(column,
            LocalModText.Select("瓦库出牌走动作队列（默认开）", "Vakuu Plays via Action Queue (default ON)"),
            LocalModText.Select(
                "默认开（2026-09-26 由实验档转正，依据见方案 §12.15）：开启后瓦库出牌不再用模组内联的自动出牌，而是像真人/远端玩家那样「把出牌动作排进自己的动作队列」（原版多人模式的同一条路径），换来多人模式的真实语义——某个瓦库在等自己的选牌时不挡住其他瓦库与真人。代价是三条刻意接受的语义变化：① 瓦库的出牌不再按「自动出牌」处理（虚无形态、佩尔之眼、不歇之巅等对自动出牌有特判的牌会开始把瓦库出牌算进去）；② 需要指定目标的牌若当刻解析不到目标，牌会留在手里（旧行为是打出去进弃牌堆）；③ 队列路径的演出比内联自动出牌略多（原版 PlayCardAction 自己没带跳过动画的参数，模组靠前缀补丁补上），但仍然吃上面的「瓦库出牌加速」：开着加速时队列出牌同样会跳过收尾固定等待与结算堆补间（约省 0.15~0.3 秒/张），只是「牌从手牌飞出」那段真人分支动画省不掉，所以仍比内联路径稍慢一点。关掉「瓦库出牌加速」即恢复完整演出。关闭本项即恢复既有行为；遇到任何异常请关掉本项并保留 godot.log。",
                "On by default (promoted from experimental on 2026-09-26; see plan §12.15): Vakuu plays no longer use the mod's inline auto-play; they enqueue plays into their own action queue like humans/remote players (the vanilla multiplayer path), gaining true multiplayer semantics — a Vakuu waiting on its own pick no longer blocks other Vakuu or humans. Three accepted trade-offs: 1) plays are no longer treated as \"auto-play\" (cards with special auto-play checks such as Void Form, Perr's Eye, Unresting Summit start counting Vakuu plays); 2) a targeted card stays in hand if no target resolves right now (old behavior played it into the discard); 3) the queue path shows slightly more animation than inline plays (vanilla PlayCardAction has no skip-anim flag; the mod adds one via a Prefix), but it still benefits from \"Fast Vakuu Plays\" above: it skips the settle wait and discard-pile tween (~0.15-0.3s/card); only the \"card flying out of hand\" human-branch animation remains, so it's slightly slower than the inline path. Turn off \"Fast Vakuu Plays\" to restore full animation. Turning this off restores prior behavior; if anything looks wrong, turn it off and keep godot.log."),
            () => LocalWakuuAutopilotConfig.WakuuPlayQueue,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("vakuuPlayQueue", value));
        AddToggleRow(column,
            LocalModText.Select("瓦库并发出牌（不互相等，默认开）", "Vakuu Concurrent Plays (No Mutual Waiting; default ON)"),
            LocalModText.Select(
                "默认开（2026-09-26 转正：1 真人 + 3 瓦库实测启动延迟增量中位 14ms，8 个多瓦库回合无一达到秒级）。必须先开上面那项「瓦库出牌走动作队列」才生效。这是上一项实验档的第二步（最终目标）：开启后多个瓦库不再排队等「全局出牌闸门」，一个瓦库在等自己的选牌时，其他瓦库与真人照常出牌（原版多人模式的真实语义）。代价：① 瓦库出牌期间不再把「当前玩家」钉在瓦库身上（出牌改由游戏动作泵执行、归属按角色分发），所以瓦库出牌的前台视觉演出会更少（更接近后台托管，伤害与效果照常）；② 视角档位设成「全程跟随」时，多个瓦库可能来回抢视角（建议配合默认的「不跟随」使用）。只想稳就先别开；遇到任何异常请关掉本项并保留 godot.log。",
                "On by default (promoted 2026-09-26; 3-Vakuu measured start-latency spread: 14 ms median; see plan §12.15). Requires \"Vakuu Plays via Action Queue\" above. This is the second step of that experiment (end goal): multiple Vakuu no longer queue on the \"global play gate\" — a Vakuu waiting on its own pick no longer holds up other Vakuu or humans (true multiplayer semantics). Costs: 1) Vakuu plays no longer pin the \"current player\" to the Vakuu (plays run on the game action pump, attribution by character), so Vakuu plays have less foreground visual flair (closer to background autopilot; damage/effects work as normal); 2) with \"Always Follow\" camera, multiple Vakuu may fight over the camera (best used with the default \"Never\"). If you want stability first, leave it off; if anything looks wrong, turn it off and keep godot.log."),
            () => LocalWakuuAutopilotConfig.WakuuPlayOverlap,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("vakuuPlayOverlap", value));
        AddToggleRow(column,
            LocalModText.Select("后台托管（不切前台）", "Background Autopilot (No Camera Switch)"),
            LocalModText.Select(
                "瓦库回合不再强制切换到该角色视角，全程后台自动出牌与结束回合。关闭时下方「瓦库托管视角」档位不生效（等同全程跟随）。",
                "Vakuu turns no longer force the camera onto that character; all plays and turn-end happen in the background. When off, the \"Vakuu View Mode\" below is ignored (always follows)."),
            () => LocalWakuuAutopilotConfig.BackgroundMode,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("backgroundMode", value));
        column.AddChild(CreateViewModeRow(
            LocalModText.Select("瓦库托管视角", "Vakuu View Mode"),
            LocalModText.Select(
                "本档位细化「后台托管」的跟随程度，默认不跟随。不跟随：瓦库全程不抢视角，只保留两处防软锁兜底（作用域外需要你自己操作的选牌、安全网超时救援）；仅关键节点：瓦库回合开始时跳过去看一眼（看到轮到谁、抽了什么），约 1 秒后自动切回你自己，日常出牌不跟随；全程跟随：回合开始/结束、Hook 入队、瓦库出牌前都切过去（约等于关闭「后台托管」的观感）。仅当上方「后台托管（不切前台）」开启时生效。",
                "Finer control over \"Background Autopilot\" above (default: Never). Never: Vakuu never takes the camera, except two softlock guards (out-of-scope card picks that need you, and the safety-net timeout rescue); Key Moments Only: at Vakuu turn start, peek at that character (see whose turn it is and what's drawn), auto-switch back in ~1s; daily plays don't follow; Always Follow: switch over at turn start/end, hook enqueue, and before each Vakuu play (~like turning \"Background Autopilot\" off). Only effective when \"Background Autopilot (No Camera Switch)\" is on.")));
        column.AddChild(CreateBrainModeRow(
            LocalModText.Select("战斗决策大脑", "Combat Decision Brain"),
            LocalModText.Select(
                "瓦库战斗里「打哪张牌 / 打谁」怎么决定，默认评分（2026-12-06 起 = 用户当前配置）。启发式：取手牌最左的那张可打牌（模组一直以来的行为，最稳、可预期）。评分：给每张可打牌打分再挑最高的一张——能力牌/0 费/能击杀敌人/该补格挡的牌会被优先；手牌里有牌可打时最后才打 X 费牌（把 X 值攒到最大）；需要指定敌人时优先能击杀的目标，否则打有效血量最低的敌人（集火），队友增益优先给真人。⚠ 评分用的是「卡面数值 + 力量/敏捷」的粗估（不含易伤/虚弱等额外修正），且本期没有跨回合计划；体感不对随时切回「启发式」。自动探测：留给将来的外部求解器（现在未装时等同启发式）。三者都不影响选牌/事件/商店等其它决策链。",
                "How Vakuu decides \"which card to play / at whom\" in combat. Default is Scored (2026-12-06 onward = the user's current config). Heuristic: play the leftmost playable card (the mod's long-standing behavior; most stable and predictable). Scored: score every playable card and take the best — Powers / 0-cost / lethal-on-an-enemy / needed-block cards rank higher; X-cost cards are played last while any other playable card remains (to maximize X); for single-enemy cards it prefers a killable target, otherwise the enemy with the lowest effective HP (focus fire) and gives ally buffs to human players first. ⚠ Scoring uses a rough estimate (card values + Strength/Dexterity, no Vulnerable/Weak modifiers) and has no cross-turn planning; switch back to Heuristic anytime if it feels off. Auto: reserved for a future external solver (currently identical to Heuristic). None of these affect card picks / events / shops.")));
        AddToggleRow(column,
            LocalModText.Select("压制原版低语耳环", "Suppress Vanilla Earring"),
            LocalModText.Select(
                "持有【瓦库形态】时，局内再获得的原版低语耳环只保留 +1 能量，不再重复触发自动出牌。",
                "While holding [Vakuu Form], an in-run vanilla Whispering Earring only keeps its +1 energy and no longer re-triggers auto-play."),
            () => LocalWakuuAutopilotConfig.SuppressVanillaEarring,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("suppressVanillaEarring", value));
        AddToggleRow(column,
            LocalModText.Select("防止瓦库形态丢失", "Keep Vakuu Form Secure"),
            LocalModText.Select(
                "默认开。第三方遗物/事件（已见案例：东方「无底之胃」——拾起时吞噬初始遗物与先古遗物以外的全部遗物）会把【瓦库形态】一起移除，而托管判据只看是否持有该遗物，移除后瓦库会彻底停止自动操作。开启后：本 mod 会拦下对托管遗物的移除，并在遗物真的没了时按瓦库名单继续托管并补发。关闭 = 回到旧行为（可被移除，移除后瓦库停摆）。",
                "On by default. Third-party relics/events (seen: Touhou \"Bottomless Stomach\" — devours all relics except starter & ascend relics) can remove [Vakuu Form]; the autopilot check only looks at the relic, so Vakuu would stop entirely. When on, this mod blocks removal of the autopilot relic and, if it's ever gone, keeps autopiloting per the Vakuu list and re-issues it. Off = old behavior (can be removed; Vakuu stalls after removal)."),
            () => LocalWakuuAutopilotConfig.KeepWakuuFormRelic,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("keepVakuuFormRelic", value));

        column.AddChild(CreateSpacer(8));

        AddToggleRow(column,
            LocalModText.Select("火堆自动选择", "Auto-Choose at Rest Sites"),
            LocalModText.Select(
                "低血(<50%)先救比例最低的人（自己睡觉 / 队友愈合）；否则依次拿 进化 > 克隆(牌库里带克隆的牌越多越降档) > 孵化 > 点燃 > 举重 > 烹饪(有≥2张垃圾) > 挖掘 > 恢复宠物 > 锻造，睡觉/愈合放最后；帐篷多选时按同一顺序全拿。锻造按“还能不能再升”判断（黯淡匕首这类可重复升级的牌，升过也仍会继续锻造）。",
                "Below 50% HP, heal whoever is lowest (sleep for self / mend for a teammate); otherwise prefer Evolve > Clone (demoted as more Clone-enchanted cards pile up) > Hatch > Kindle > Lift > Cook (with 2+ junk cards) > Dig > Restore pet > Smith, with sleep/mend last; take all options in that order at multi-choice tents. Smith checks whether a card can still be upgraded, so repeatable-upgrade cards (e.g. Dingy Dagger) keep counting after they are upgraded."),
            () => LocalWakuuAutopilotConfig.AutoRestChoice,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("autoRestChoice", value));
        AddToggleRow(column,
            LocalModText.Select("火堆净化（瓦库四功能）", "Purify at Rest Sites (Wakuu Feature)"),
            LocalModText.Select(
                "默认开。开启后休息处会给你（真人）多出一条「净化」选项：选中后先选一个瓦库，再删它卡组里最多 5 张牌（走原版删牌界面，可取消）。",
                "On by default. When on, rest sites give you an extra \"Purify\" option: pick a Vakuu, then remove up to 5 cards from its deck (the vanilla removal screen, cancelable)."),
            () => LocalWakuuAutopilotConfig.PurifyWakuu,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("purifyVakuu", value));
        AddToggleRow(column,
            LocalModText.Select("战斗联合（瓦库四功能）", "Unite in Combat (Wakuu Feature)"),
            LocalModText.Select(
                "默认关。开启后战斗中会多出一个「我们联合」按钮（每场战斗一次）：先把自己卡组里的一张牌复制给某个瓦库的手牌，再从某个瓦库卡组复制一张牌到自己手牌（两向都是复制，不改卡组）。",
                "Off by default. When on, combat shows an \"Unite\" button (once per combat): copy one card from your deck into a chosen Vakuu's hand, then copy one card from a chosen Vakuu's deck into your hand (both are copies; decks are unchanged)."),
            () => LocalWakuuAutopilotConfig.UniteVakuu,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("uniteVakuu", value));
        AddToggleRow(column,
            LocalModText.Select("火堆炼化（瓦库四功能）", "Refine at Rest Sites (Wakuu Feature)"),
            LocalModText.Select(
                "默认关。开启后休息处会给你（真人）多出一条「炼化」选项：选中后先选一个瓦库，再依次 ① 从它卡组自选若干张牌（张数上限见下方档位，可以一张都不选）② 多选收编它的遗物（件数上限见下方档位；【永久低语耳环】与【瓦库形态】不可选）③ 任选它的几瓶药水（上限 = 你自己药水栏的空位数）④ 按下方比例收编它的血量与血上限 ⑤ 把它炼掉——它的血量与血上限清零、就此退场（不缩队、不退名单，血上限被加回来还能复活）。⚠ 炼化不可撤销，选目标前请确认。",
                "Off by default. When on, rest sites give you an extra \"Refine\" option: pick a Vakuu, then ① take cards from its deck (limit below; you may take none) ② multi-select relics to take (limit below; the Whispering Earring and Vakuu Form are excluded) ③ take as many of its potions as you want (cap = your free potion slots) ④ absorb a share of its HP and Max HP per the ratio below ⑤ melt it down — its HP and Max HP are zeroed and it leaves the fight (the party isn't shrunk and the roster keeps it; if Max HP is ever restored it can come back). ⚠ Refining is irreversible; confirm before picking a target."),
            () => LocalWakuuAutopilotConfig.RefineVakuu,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("refineVakuu", value));
        column.AddChild(CreateCycleRow(
            LocalModText.Select("炼化 · 收编血量比例", "Refine · Absorbed HP Ratio"),
            LocalModText.Select(
                "炼化时从目标瓦库身上收编多少血量与血上限（基数是它的血上限）。三档循环：全部（100%）→ 一半（50%）→ 四分之一（25%）。默认四分之一。仅影响已开启的「火堆炼化」。",
                "How much HP and Max HP to absorb from the target Vakuu when refining (based on its Max HP). Cycles: All (100%) → Half (50%) → Quarter (25%). Default Quarter. Only affects \"Refine at Rest Sites\" when enabled."),
            "refineHpRatio",
            () => LocalWakuuAutopilotConfig.RefineHpRatio,
            NextRefineHpRatio,
            GetRefineHpRatioDisplayText));
        column.AddChild(CreateCycleRow(
            LocalModText.Select("炼化 · 卡牌张数上限", "Refine · Card Limit"),
            LocalModText.Select(
                "炼化时最多能从目标瓦库卡组里拿走几张牌。三档循环：不限（可拿全部）→ 20 张 → 5 张。默认 5 张。可以一张都不选（直接确认即继续；想中止炼化请在「选目标 / 选遗物 / 选药水」三步里取消）。仅影响已开启的「火堆炼化」。",
                "How many cards you may take from the target Vakuu's deck when refining. Cycles: Unlimited (all) → 20 → 5. Default 5. You may take none (just confirm to continue; to abort the refine, cancel one of the target / relic / potion steps). Only affects \"Refine at Rest Sites\" when enabled."),
            "refineCardLimit",
            () => LocalWakuuAutopilotConfig.RefineCardLimit,
            NextRefineCardLimit,
            GetRefineCardLimitDisplayText));
        column.AddChild(CreateCycleRow(
            LocalModText.Select("炼化 · 遗物件数上限", "Refine · Relic Limit"),
            LocalModText.Select(
                "炼化时最多能从目标瓦库身上拿走几件遗物。四档循环：不限（可全拿）→ 5 件 → 3 件 → 1 件。默认 3 件 —— 只让拿 1 件的话炼化收益太低（不如让瓦库活着）。仅影响已开启的「火堆炼化」；关掉上面的「收编瓦库的牌与遗物」则根本不碰遗物。",
                "How many relics you may take from the target Vakuu when refining. Cycles: Unlimited (all) → 5 → 3 → 1. 3 by default — capping it at 1 makes refining too weak to be worth it (you'd rather keep the Vakuu alive). Only affects \"Refine at Rest Sites\" when enabled; turning off \"Take the Vakuu's Cards & Relics\" above leaves relics untouched entirely."),
            "refineRelicLimit",
            () => LocalWakuuAutopilotConfig.RefineRelicLimit,
            NextRefineRelicLimit,
            GetRefineRelicLimitDisplayText));
        AddToggleRow(column,
            LocalModText.Select("炼化时收编瓦库的牌与遗物（默认开）", "Refine · Take the Vakuu's Cards & Relics (default ON)"),
            LocalModText.Select(
                "默认开（= 当前行为）。开启后炼化会先让你从目标瓦库的卡组自选若干张牌、再自选 1 件遗物，收编到自己名下。关掉则炼化只按下方比例收编它的血量与血上限、然后把它炼掉，瓦库的卡组与遗物原样留在它身上 —— 给「日后把瓦库复活」留活路（不然核心牌被拿走，复活也白复活）。",
                "On by default (= current behavior). When on, refining lets you take cards from the target Vakuu's deck and 1 relic into your own name. When off, refining only absorbs its HP/Max HP at the ratio below and melts it down — the Vakuu's deck and relics stay on it untouched, leaving a future revival viable (its key cards won't have been taken)."),
            () => LocalWakuuAutopilotConfig.RefineTakeVakuuAssets,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("refineTakeVakuuAssets", value));
        AddToggleRow(column,
            LocalModText.Select("炼化时收编瓦库的药水（默认开）", "Refine · Take the Vakuu's Potions (default ON)"),
            LocalModText.Select(
                "默认开。开启后炼化流程里多一步：把目标瓦库的药水全列出来任你挑几瓶拿（多选，上限 = 你自己药水栏的空位数，与『战斗奖励拿药水』同一口径：没空位就拿不了；弹层标题下会显示 已选 x/N），确认后没拿的那些也一并移除。若有一步都拿不了（自己没空位 / 瓦库没药水）则整步跳过、也不动它的药水；确认时一瓶都不拿同样不动它的药水。关掉则不碰药水。",
                "On by default. Adds a step to refining: all of the target Vakuu's potions are listed and you pick as many as you want (multi-select; the cap is your free potion slots, same rule as taking a potion as a combat reward — a full belt can't take any; the panel shows selected x/N). Confirming also removes the ones you didn't take. If the step can't run at all (no free slot / the Vakuu has no potions) it is skipped and its potions are left alone; confirming with nothing selected also leaves them alone. When off, potions are untouched."),
            () => LocalWakuuAutopilotConfig.RefineTakeVakuuPotions,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("refineTakeVakuuPotions", value));
        AddToggleRow(column,
            LocalModText.Select("瓦库的爹（瓦库四功能）", "Vakuu's Daddy (Wakuu Feature)"),
            LocalModText.Select(
                "默认开。开启后开局给你的真人席位发一件遗物【瓦库的爹】：每场战斗开始时获得【我挡】【你攻】【合体】各一张（0 费技能牌）。【我挡】选一个队友，本回合它受到的攻击伤害改由你承受、但你只承受一半（你的格挡照常生效）；【你攻】选一个敌人，本回合瓦库优先攻击它；【合体】选一个瓦库，它的手牌与能量归你，本回合你抽牌/弃牌在双方的抽牌堆与弃牌堆之间随机。三张牌都抽 1 张牌、升级加「保留」；不会通过任何奖励/商店入口出现。瓦库席位不发这件遗物。开关在下一局开局时生效。",
                "On by default. When on, your human seats begin the run with the relic Vakuu's Daddy: each combat starts with one 【I Block】, 【You Attack】 and 【Merge】 in hand (0-cost skills). 【I Block】: choose an ally — attack damage it takes this turn is redirected to you, halved (your own Block still applies). 【You Attack】: choose an enemy — every Vakuu prioritizes attacking it this turn. 【Merge】: choose a Vakuu — its hand and energy become yours, and this turn your draws/discards randomly use either side's draw/discard piles. All three draw 1 card and gain Retain when upgraded; they never appear in rewards or shops. Vakuu seats don't get this relic. Takes effect at the start of the next run."),
            () => LocalWakuuAutopilotConfig.VakuuDaddy,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("vakuuDaddy", value));
        AddToggleRow(column,
            LocalModText.Select("地狱战神（瓦库四功能）", "War God Summon"),
            LocalModText.Select(
                "默认关。开启后开局给你的真人席位发一件遗物【地狱耳环】：休息处多出一条【分裂精神】选项（按下方档位扣当前血量）为它 +1 计数。每场战斗的每个回合开始可以花计数召唤「战神」（临时玩家）：四档单点（普通 1 / 罕见 2 / 稀有 3 / 先古 4 计数，各带自己的预设卡组与遗物）+ 两个大招 ——【无尽战神】（12 计数，一次把空位补满、逐位随机开档）与【终极九连环】（上限满 12 才能开，固定 9 个先古，永久扣计数上限）。战神会自己出牌（托管）、有独立立绘与血条，战死会留场、绑主可在自己回合开始花同档计数复活；它们不占队伍席位、也不拿战斗奖励。已消耗的计数在本场战斗结束后自动补满。瓦库席位不发这件遗物。开关在下一局开局时生效。",
                "Off by default. When on, your human seats begin the run with the relic Hell Earring and rest sites gain a Split Spirit option (HP cost per the option below) that adds 1 charge to it. At the start of every combat turn you may spend charges to summon a \"war god\" (a temporary player): four single tiers (Common 1 / Rare 2 / Epic 3 / Ancient 4 charges, each with its own preset deck and relics) plus two ultimates — 【Endless War Gods】 (12 charges, fills every free seat, rolls a tier per seat) and 【Ultimate Nine-Chain】 (needs a cap of 12, summons 9 Ancients, and permanently lowers your charge cap). War gods play their own cards (autopilot), have their own portrait and HP bar, stay on the field when they die, and their owner can revive them for the same tier's cost at the start of their turn; they don't take a party slot and get no combat rewards. Spent charges refill after combat. Vakuu seats don't get this relic. Takes effect at the start of the next run."),
            () => LocalWakuuAutopilotConfig.HellwarGod,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("hellwarGod", value));
        AddToggleRow(column,
            LocalModText.Select("至今犹存的四权之神（死亡爆 4 个分身）", "Four Elements The Great Enemy (split into 4 clones on death)"),
            LocalModText.Select(
                "默认关。开启后开局给你的真人席位发一件遗物【至今犹存的四权之神】：你被打死时消耗 1 次计数 —— 回到 20% 生命、"
                + "获得 1 层【无实体】，并在本场第一次复活时分裂出分身（最多补到 12 个，栏位不够就不召唤；同一场战斗只召唤一次，"
                + "之后的复活会把已经死掉的分身满血复活）。"
                + "每个分身有你的 2/3 生命上限、继承你的第一个遗物，各带一种四权之力（第 1~4 个 = 喜、怒、哀、乐："
                + "喜每回合塞一张【喜悦】，怒造成与承受的伤害都翻倍，哀回合结束时把手牌里的一张变成【悲伤】，"
                + "乐出现时获得【再生 4】），并且会替本体承受一半攻击伤害。每次复活都要在 心灵腐化 / 懒惰 / 衰朽 里"
                + "选一个代价（同一场战斗不能重复选）。分身由瓦库托管、不占队伍席位、不拿战斗奖励，战斗结束就消失；"
                + "战斗结束时，存活的分身会按剩余生命的 1/4 回馈给你（给你回血）。"
                + "计数初始 1、上限 3，休息处多出一条【逆光】选项可以 +1（用掉这次休息）；"
                + "另有【听元首演讲】可以给分身共享的属性池 +1 份（上限 3 份；分身生命按 1/6 → 1/3 → 1/2 → 2/3 逐档提升）。"
                + "瓦库席位不发这件遗物。开关在下一局开局时生效。",
                "Off by default. When on, your human seats begin the run with the relic Four Elements The Great Enemy: when you are killed, "
                + "spend 1 charge — return to 20% HP, gain 1【Intangible】, and, on this combat's first revival, split into clones "
                + "(up to 12 in total — "
                + "the player limit; not summoned if there is no free slot; only once per combat, and later revivals "
                + "bring dead clones back to full HP). Each clone has 1/6 of your max HP, inherits "
                + "your first relic, and carries one of the four powers (clones 1~4 = Joy, Wrath, Sorrow, Music: Joy adds a"
                + "【Joy】to hand each turn, Wrath deals and takes double damage, Sorrow transforms one card in hand into"
                + "【Sadness】at end of turn, Music grants【Regen 4】on arrival), and clones absorb half of the attack damage "
                + "you take. Every revival also costs one of Mind Rot / Sloth / Waste Away (cannot repeat one within the same "
                + "combat). Clones are Vakuu-controlled, don't take a party slot, get no combat rewards, and vanish after "
                + "combat; at combat end, surviving clones heal you for a quarter of their remaining HP. Charges start at 1, max 3; "
                + "rest sites gain a Backlight option that adds 1 (uses up that rest) and a Hear the President option that adds "
                + "1 share to the clones' shared attribute pool (max 3 shares; clone HP steps 1/6 → 1/3 → 1/2 → 2/3). "
                + "Vakuu seats don't get this relic. Takes effect at the start of the next run."),
            () => LocalWakuuAutopilotConfig.FourElements,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("fourElements", value));
        column.AddChild(CreateCycleRow(
            LocalModText.Select("地狱战神 · 【分裂精神】扣血档位", "War God Summon · Split Spirit HP Cost"),
            LocalModText.Select(
                "【分裂精神】每次消耗当前血量的百分比（基数是当前血量，向下取整，且不会把人扣死——最低留 1 点）。四档循环：不扣血（0%） → 10% → 15% → 20%（默认）。仅影响已开启的「地狱战神」。",
                "How much of your current HP Split Spirit spends each use (based on current HP, rounded down, and it never kills you — at least 1 HP is left). Cycles: No cost (0%) → 10% → 15% → 20% (default). Only affects \"War God Summon\" when enabled."),
            "hellwarSplitHpRatio",
            () => LocalWakuuAutopilotConfig.HellwarSplitHpRatio,
            NextHellwarSplitHpRatio,
            GetHellwarSplitHpRatioDisplayText));
        AddToggleRow(column,
            LocalModText.Select("地狱战神 · 【分裂精神】不占用整次休息（默认开）", "War God Summon · Split Spirit Doesn't Use the Whole Rest (default ON)"),
            LocalModText.Select(
                "默认开。开启后用完【分裂精神】还能继续休息 / 锻造（等同原版【迷你帐篷】的「多选一次」）。关掉则它按原版规则占用整次休息（用完就离店）。仅影响已开启的「地狱战神」。",
                "On by default. When on, using Split Spirit still lets you rest / smith afterwards (like the vanilla Miniature Tent's extra pick). When off, it follows the vanilla rule and uses up the whole rest (you leave right after). Only affects \"War God Summon\" when enabled."),
            () => LocalWakuuAutopilotConfig.HellwarSplitFree,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("hellwarSplitFree", value));
        AddToggleRow(column,
            LocalModText.Select("地狱战神 · 每进入新的一幕自动获得计数（默认开）", "War God Summon · Gain Charges Each New Act (default ON)"),
            LocalModText.Select(
                "默认开。开启后每进入新的一幕（含第 1 幕）自动给【地狱耳环】加一次计数（数量见下方档位）。用途：只靠休息处【分裂精神】攒不出后续大招的量。同一幕只会发一次（存档里记了已发到哪一幕 ⇒ 读档续局不会补发、也不会重复发）。仅影响已开启的「地狱战神」。",
                "On by default. When on, entering each new act (including act 1) automatically adds charges to the Hell Earring (amount below). Purpose: Split Spirit alone can't fund the later big summons. Each act grants only once (the save records the last act rewarded, so reloading mid-act never re-grants or double-grants). Only affects \"War God Summon\" when enabled."),
            () => LocalWakuuAutopilotConfig.HellwarActGain,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("hellwarActGain", value));
        column.AddChild(CreateCycleRow(
            LocalModText.Select("地狱战神 · 每幕自动获得的计数数量", "War God Summon · Charges per Act"),
            LocalModText.Select(
                "进入每一幕时自动获得几个计数。三档循环：1 个 → 2 个 → 3 个（默认）。仅影响已开启的「地狱战神 · 每进入新的一幕自动获得计数」。",
                "How many charges each new act grants. Cycles: 1 → 2 → 3 (default). Only affects \"War God Summon · Gain Charges Each New Act\" when enabled."),
            "hellwarActGainAmount",
            () => LocalWakuuAutopilotConfig.HellwarActGainAmount,
            NextHellwarActGainAmount,
            GetHellwarActGainDisplayText));
        AddToggleRow(column,
            LocalModText.Select(
                "地狱战神 · 【无尽战神】可能开出先古（默认关）",
                "War God Summon · Endless War Gods may roll Ancient (default OFF)"),
            LocalModText.Select(
                "默认关。开启后【无尽战神】的随机池加入【先古】档 —— 原本只有 普通 / 罕见 / 稀有（先古是【终极九连环】的专属）。只影响【无尽战神】；四档单点召唤与【九连环】不变。",
                "Off by default. When on, the 【Endless War Gods】 random pool includes the 【Ancient】 tier — by default it only rolls Common / Rare / Epic (Ancient is exclusive to 【Ultimate Nine-Chain】). Affects 【Endless War Gods】 only; single-tier summons and 【Nine-Chain】 are unchanged."),
            () => LocalWakuuAutopilotConfig.HellwarEndlessAncient,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("hellwarEndlessAncient", value));
        AddInfoRow(column,
            LocalModText.Select("地狱战神 · 战神的预设卡组（改配置文件）", "War God Summon · War God Preset Decks (edit the config file)"),
            LocalModText.Select(
                "只在配置文件里改（设置页不做输入框）：%APPDATA%\\SlayTheSpire2\\vakuu_autopilot.json 的四个键 —— "
                + "hellwarDeckCommon（普通档：默认空 = 用你本人角色的初始卡组）/ hellwarDeckRare（罕见=静默猎手皮）/ "
                + "hellwarDeckEpic（稀有=铁甲战士皮）/ hellwarDeckAncient（先古=摄政王皮，【终极九连环】也是这一档）。"
                + "留空 = 用内置默认（每档 14 张、已按「托管 AI 好驾驭」挑过：罕见=毒+格挡+敏捷 / 稀有=易伤+力量+大格挡 / 先古=攒星+花星）。"
                + "写法：逗号/分号/换行分隔的卡牌 id（游戏里的 ModelId.Entry，如 BASH、DEMON_FORM），"
                + "CARD. 前缀可省、大小写不敏感；末尾加 + = 这一张单独升级（贴着写，别加空格）；写几遍就是几张。"
                + "末尾加 [附魔] = 这一张带某个附魔（如 BASH[SHARP]、BASH+[SHARP:3]；不写数量 = 1，"
                + "+ 与 [附魔] 顺序随便）—— 认不出 / 这张牌不能带时只跳过附魔、卡照给（日志锚点 ①d 预设附魔）。"
                + "⚠ 认不出的 id 会被跳过并在日志里打 WARN（不崩、不阻塞召唤）；一条都没认出来就回落角色初始卡组。"
                + "日志里那句 ①a 预设卡组已替换 会打印内置默认卡组的完整文本，复制过来改最省事。",
                "Config file only (no input box in this page): the four keys in %APPDATA%\\SlayTheSpire2\\vakuu_autopilot.json — "
                + "hellwarDeckCommon (default empty = your own character's starting deck) / hellwarDeckRare (Silent skin) / "
                + "hellwarDeckEpic (Ironclad skin) / hellwarDeckAncient (Regent skin; 【Ultimate Nine-Chain】uses this tier too). "
                + "Empty = built-in default (14 cards per tier, hand-picked to be AI-friendly). "
                + "Format: card ids separated by comma / semicolon / newline (the game's ModelId.Entry, e.g. BASH, DEMON_FORM); "
                + "the CARD. prefix is optional and case-insensitive; a trailing + marks that single card as upgraded (no space before it); "
                + "write an id N times for N copies. A trailing [enchantment] gives that card an enchantment "
                + "(e.g. BASH[SHARP], BASH+[SHARP:3]; no amount means 1; + and [...] may be in either order) — "
                + "if it's unknown or the card can't take it, only the enchantment is skipped and the card is still given "
                + "(log anchor ①d 预设附魔). ⚠ Unknown ids are skipped with a WARN log (never blocks the summon). "
                + "The log line ①a 预设卡组已替换 prints the built-in deck as ready-to-copy config text."));
        column.AddChild(CreateExportContentCatalogRow(
            LocalModText.Select(
                "地狱战神 · 导出内容目录（给预设构筑器用）",
                "War God Summon · Export Content Catalog (for the preset builder)"),
            LocalModText.Select(
                "点一下把本机的全部卡牌 / 遗物 / 角色导出成 "
                + "%APPDATA%\\SlayTheSpire2\\content_catalog.json（含你装的第三方 mod 内容，会逐条标注来源 mod）—— "
                + "外部「预设构筑器」读它来列卡 / 图 / 中英文名，不吃游戏源码、也不联网。"
                + "装 / 卸 mod 或游戏更新后要重新点一次（文件里记了导出时间与游戏版本，方便自查新旧）。"
                + "只读操作，不改游戏任何状态；台账看日志锚点 [内容目录]（条数 + 路径）。",
                "Click to export every card / relic / character of this machine to "
                + "%APPDATA%\\SlayTheSpire2\\content_catalog.json (includes third-party mod content, each row tagged with its source mod). "
                + "The external \"preset builder\" reads it for the card list / art / localized names — it never parses game source and never goes online. "
                + "Click again after installing or removing mods, or after a game update (the file records the export time and game version so you can tell how old it is). "
                + "Read-only: it changes no game state. Check the log anchor [内容目录] for counts + path.")));
        AddToggleRow(column,
            LocalModText.RestSiteOptionScrollTitle,
            LocalModText.Select(
                "默认开。休息处选项变多时会横向溢出屏幕（我们自己注入的净化 / 炼化 / 分裂精神，加上其它 mod 的选项，5 个以上就会挤出屏幕两端、点不到）。开启后把选项容器包进可拖动 / 滚轮的横向滚动条；只在你真的溢出的房间才启用，选项少时与原版完全一致。⚠ 可能与其它 mod 的同类功能重合（别人也在改这块布局）—— 若发现界面对拼或异常，关掉这个开关即可。",
                "On by default. With many rest-site options the row overflows the screen (our Purify / Refine / Split Spirit plus other mods' options; 5+ pushes the end buttons off-screen and unreachable). When on, the option container is wrapped in a draggable / wheel-scrollable horizontal scrollbar — only in rooms that actually overflow, so few options look exactly like vanilla. ⚠ May conflict with another mod doing the same thing; turn this off if the layout looks wrong."),
            () => LocalWakuuAutopilotConfig.RestSiteOptionScroll,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("restSiteOptionScroll", value));
        AddToggleRow(column,
            LocalModText.Select("战斗中自动用药水", "Auto-Use Potions in Combat"),
            LocalModText.Select(
                "默认开。按药水规则表逐药自动使用：血液/再生低血自用；果汁到手即喝；混沌药水填空位；力量等增益与火焰等攻击类精英/Boss战首回合；格挡/免伤类回合结束前按敌方意图伤害兜底；能量/迅捷/异蛇剩能量补牌；灰水/赌徒等定向消耗坏牌；故障机器人/储君/亡灵契约师/铁甲战士专属药水自动给对应队友，复制/超巨化优先给真人；污浊药水只在商人投掷；mod 药水普通战斗随机回合消耗。\n\n另外，身上有【白兽雕像】/【娇嫩蕨草】/【石化蟾蜍】时，会忽略条件、按稀有度从低到高额外用掉药水来腾空药水栏：白兽雕像=留出 1 个空栏（战斗结束必定掉药水）；娇嫩蕨草=尽量清空 uncommon/common（战斗开始会填满空栏）；石化蟾蜍=只用 common 留出 1 个空栏（战斗开始发一瓶药水石头）。Event / 药水石头 / 瓶中精灵等自动生效药水不参与。",
                "On by default. Uses the potion rule table per potion: Blood/Regrowth self-use at low HP; Juice drank as soon as acquired; Chaos fills an empty slot; Strength-type buffs and Fire-type attacks on elite/boss fight first turns; Block/mitigation as a turn-end fallback based on enemy intent damage; Energy/Celerity/Isonade draw cards with leftover energy; Greywater/Gambler discard bad cards on purpose; class potions for Defect/Haveankh/Necrobinder/Ironclad auto-given to the matching teammate, Duplication/Gigantification to humans first; Dirty Water only thrown at the merchant; mod potions consumed on random turns in normal combat.\n\nWith White Beast Statue / Delicate Frond / Petrified Toad, extra potions are used regardless of their conditions, lowest rarity first, to free up potion slots: Statue = keep 1 slot open (guaranteed potion drop after combat); Frond = dump as many uncommon/common as possible (it refills empty slots at combat start); Toad = common only, keep 1 slot open (it grants a potion-shaped rock at combat start). Event-rarity, the rock, and auto-trigger potions (e.g. Fairy in a Bottle) are never dumped."),
            () => LocalWakuuAutopilotConfig.AutoUsePotions,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("autoUsePotions", value));
        AddToggleRow(column,
            LocalModText.Select("卡牌奖励自动领（最左）", "Auto-Claim Card Rewards (Leftmost)"),
            LocalModText.Select(
                "战后瓦库自己的卡牌奖励自动领最左边一张；金币与遗物同规则自动领取。",
                "Auto-claims the leftmost card of Vakuu's own post-combat card reward; gold and relics follow the same rule."),
            () => LocalWakuuAutopilotConfig.AutoClaimCards,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("autoClaimCards", value));
        column.AddChild(CreateCycleRow(
            LocalModText.Select("抓牌形态档位", "Card Pick Tier"),
            LocalModText.Select(
                "默认中卡组。中卡组：三张的抓取率都不达标就不替瓦库抓（奖励留在奖励屏上给你自己点），卡组 ≥40 张时要求再抬一档，前三次卡牌奖励一律抓（开局牌太少，不许它自己跳过）。小卡组：同样的规则，但牌组到 30 张就开始收紧（更薄的卡组），抓取率门槛比中卡组更严。大卡组（原版大盘）：永不跳过卡牌奖励，且删牌只删 诅咒/状态/打击/防御。\n\n二、三层会自动提高抓取率要求 —— 中卡组 20% / 30% / 40%，小卡组 30% / 40% / 50%（过渡牌在后两幕本来就不该抓，不用单独识别）。另外：有【浮木】时三张都不达标就先重掷再看，重掷完还是烂、且有【佩尔之翼】才献祭。",
                "Default: Normal. Normal: if none of the three cards reaches the pick-rate bar, Vakuu does not take the reward (it stays on the rewards screen for you to click); the bar rises once the deck reaches 40 cards; the first three card rewards are always taken. Small: same rules but the deck bar kicks in at 30 cards, and its pick-rate bar is stricter than Normal. Big (vanilla-style): never skip a card reward, and card removal only removes Curses / Status / Strike / Defend.\n\nThe bar rises by act: Normal 20% / 30% / 40%, Small 30% / 40% / 50% — transition cards naturally lose pick rate later, so no separate detection is needed. With Driftwood, a below-bar reward is rerolled first; if the rerolled cards are still below the bar and you have Pael's Wing, the reward is then sacrificed."),
            "vakuuCardPickTier",
            () => LocalWakuuAutopilotConfig.CardPickTier,
            NextCardPickTier,
            GetCardPickTierDisplayText));
        AddToggleRow(column,
            LocalModText.Select("金币/遗物奖励自动领", "Auto-Claim Gold/Relic Rewards"),
            LocalModText.Select(
                "战后瓦库的金币与遗物奖励自动领取。",
                "Auto-claims Vakuu's post-combat gold and relic rewards."),
            () => LocalWakuuAutopilotConfig.AutoClaimGoldRelics,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("autoClaimGoldRelics", value));
        AddToggleRow(column,
            LocalModText.Select("药水奖励自动领取", "Auto-Claim Potion Rewards"),
            LocalModText.Select(
                "战后与事件中药水奖励自动领取。有空位直接领；满栏时先喝栏内鲜血药水腾位；否则奖励稀有度高于栏内最低才丢最低换领，等价或更低放弃。事件中的卡牌/金币/遗物奖励同上方开关。",
                "Auto-claims potion rewards after combat and in events. Grabs if there's a free slot; when full, drinks a Blood potion to free one; otherwise only replaces the lowest-rarity potion when the reward is higher rarity (equal or lower is skipped). Card/gold/relic rewards in events follow the toggles above."),
            () => LocalWakuuAutopilotConfig.AutoClaimPotions,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("autoClaimPotions", value));
        AddToggleRow(column,
            LocalModText.Select("事件自动选择", "Auto-Choose Events"),
            LocalModText.Select(
                "非共享事件按下方策略自动选择；触发战斗/小游戏/致死选项即停住等真人。",
                "Non-shared events are auto-chosen by the strategy below; events that trigger combat / minigames / lethal options stop and wait for a human."),
            () => LocalWakuuAutopilotConfig.AutoChooseEvents,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("autoChooseEvents", value));
        AddToggleRow(column,
            LocalModText.Select("社区统计辅助（需装 SkadaHelper）", "Community Stats Assist (Requires SkadaHelper)"),
            LocalModText.Select(
                "默认开。开启后瓦库的卡牌奖励与事件选项优先参考「皮皮军师: SkadaHelper」的社区大数据（卡牌：选取率 + 拿了之后的胜率增益；事件选项：胜率最高）。未装该 mod、查无数据或样本量不足时，静默回退到原来的最左 / 事件选项策略，行为与关闭时完全一致。",
                "On by default. When on, Vakuu's card rewards and event options prefer \"Pipsi Strategist: SkadaHelper\" community data (cards: pick rate + win-rate gain when taken; events: highest win-rate option). If the mod isn't installed, no data, or the sample is too small, it silently falls back to the leftmost / event strategy — identical to being off."),
            () => LocalWakuuAutopilotConfig.SkadaAssist,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("skadaAssist", value));
        AddToggleRow(column,
            LocalModText.Select("智能选牌优先级", "Smart Card Pick Priority"),
            LocalModText.Select(
                "默认开。开启后事件里的牌库删除 / 变化选牌按优先级表自动选取：删除优先 诅咒→状态→打击→基础防御→其余→任务牌最后（唯一例外【愧疚】：它在 5 场战斗后自己从牌组消失，删它等于白删一次，排在打击/防御之后）；变化优先变掉打击/防御并避开诅咒/状态/任务。关闭或场景未知时维持原选牌策略，行为与关闭时完全一致。",
                "On by default. In events, deck-removal / transform picks follow a priority table: removal prefers Curse > Status > Strike > basic Defend > rest > Quest last (with one exception: \"Guilty\" removes itself after 5 combats, so deleting it wastes the removal — it ranks after Strikes/Defends); transform prefers Strikes/Defends and avoids Curses/Status/Quests. Off or unknown scenario keeps the existing pick strategy — identical to being off."),
            () => LocalWakuuAutopilotConfig.SmartPick,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("smartPick", value));
        AddToggleRow(column,
            LocalModText.Select("附魔智能选牌", "Smart Enchant Pick"),
            LocalModText.Select(
                "默认开。开启后瓦库附魔选牌按「原版附魔一览表」里填写的规则挑牌（例如：伶俐/墨影/灵巧选费用最低的牌，腐化/本能选伤害最高的攻击牌，注能选能抽 3 张以上的技能牌，克隆按是否持有不休陀螺走两套优先级）。关闭后回到原来的选牌策略。",
                "On by default. Vakuu enchant picks follow the rules in the \"vanilla enchant table\" (e.g. Sly/Ink/Swift picks the cheapest card; Corrupt/Instinct picks the highest-damage attack; Infuse picks a skill that draws 3+ cards; Clone uses two priority sets depending on whether you hold the Never-Tire Spinning Top). Turning it off returns to the old pick strategy."),
            () => LocalWakuuAutopilotConfig.SmartEnchant,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("smartEnchant", value));
        AddToggleRow(column,
            LocalModText.Select("个人偏好记录", "Personal Preference Recorder"),
            LocalModText.Select(
                "默认开。记录你自己点选的卡牌奖励与事件选项（只记真人决策，瓦库自动操作不记），写入 personal_stats.json，供「个人统计决策辅助」使用。只统计打完（胜/负）的局；进行中/半途退出的局不计。",
                "On by default. Records your own card-reward and event-option picks (human decisions only; Vakuu auto plays aren't recorded) into personal_stats.json, used by \"Personal Stats Assist\". Only finished runs (win/loss) count; in-progress / abandoned runs don't."),
            () => LocalWakuuAutopilotConfig.PersonalRecorder,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("personalRecorder", value));
        AddToggleRow(column,
            LocalModText.Select("个人统计决策辅助", "Personal Stats Assist"),
            LocalModText.Select(
                "默认开。开启后瓦库选牌/选事件优先参考你自己打出的个人统计（多人局优先参考多人局数据）：事件选项按你的「选择率」（遇到这个事件时你多选哪个）+ 胜率综合选取，用稳定 loc key 查表、不受界面语言影响；选牌按抓取率 + 拿了之后的胜率增益。个人样本不足或无倾向时回退社区统计与默认策略。样本越多越贴合你的打法（含 mod 卡）。",
                "On by default. Vakuu card/event picks prefer your own statistics (multiplayer-run data first in multiplayer): events by your \"choose rate\" + win rate, matched via stable loc keys (language-independent); cards by take-rate + win-rate gain. Falls back to community stats and the default strategy when your sample is short or inconclusive. More samples fit your play better (incl. mod cards)."),
            () => LocalWakuuAutopilotConfig.PersonalAssist,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("personalAssist", value));
        column.AddChild(CreatePersonalTierRow(
            LocalModText.Select("个人统计偏好档位", "Personal Stats Tier"),
            LocalModText.Select(
                "用个人统计做决策时按哪个切片查表。角色优先：先看本角色，不足再放宽（默认）；总量优先：角色样本不足时直接信跨角色总样本；只看角色：绝不用其他角色的数据兜底（适合角色专属牌）。影响瓦库卡牌奖励与事件选项两条决策链。",
                "Which slice of your personal stats to use when deciding. Character First: that character first, then relax (default); Volume First: trust cross-character totals when the character sample is short; Character Only: never use other characters' data as fallback (for character-specific cards). Affects both the card-reward and event decision chains.")));
        AddToggleRow(column,
            LocalModText.Select("商店自动买卡", "Auto-Buy at Shop"),
            LocalModText.Select(
                "默认开（Phase 4 实验）。开启后瓦库角色的商店视图打开时，自动买「社区统计胜率 ≥ 20% 且付完仍保留 ≥ 50 金币」的卡。这是下面三个子开关的总开关。",
                "On by default (Phase 4 experimental). When a Vakuu character's shop view opens, auto-buys cards with community win rate >= 20% that keep >= 50 gold after purchase. This is the master switch for the three sub-options below."),
            () => LocalWakuuAutopilotConfig.ShopAssist,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("shopAssist", value));
        AddToggleRow(column,
            LocalModText.Select("商店买卡·无统计数据也买", "Shop: Buy Without Stats Too"),
            LocalModText.Select(
                "默认开。需「商店自动买卡」开启。商店里查不到社区统计胜率的卡（多为 mod 卡，皮皮军师未收录）也会按「付完仍保留 ≥ 50 金币」买入，否则无数据的卡静默跳过。",
                "On by default; requires \"Auto-Buy at Shop\". Cards with no community win-rate data (mostly mod cards, not indexed by SkadaHelper) are also bought under the \"keep >= 50 gold\" rule; otherwise data-less cards are silently skipped."),
            () => LocalWakuuAutopilotConfig.ShopAssistBuyNoData,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("shopAssistBuyNoData", value));
        AddToggleRow(column,
            LocalModText.Select("商店自动买遗物", "Auto-Buy Relics at Shop"),
            LocalModText.Select(
                "默认开。需「商店自动买卡（总开关）」开启。遗物没有社区统计可查，只按「买得起且付完仍保留 ≥ 50 金币」买入（不会挑稀有度）。遗物获得时若触发选牌，由瓦库托管的自动作答处理。",
                "On by default; requires the \"Auto-Buy at Shop\" master switch. Relics have no community stats, so they're bought purely by \"affordable and still >= 50 gold after paying\" (no rarity bias). If obtaining a relic triggers a card pick, the Vakuu auto-answer chain handles it."),
            () => LocalWakuuAutopilotConfig.ShopAssistBuyRelics,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("shopAssistBuyRelics", value));
        AddToggleRow(column,
            LocalModText.Select("商店自动买药水", "Auto-Buy Potions at Shop"),
            LocalModText.Select(
                "默认开。需「商店自动买卡（总开关）」开启。与遗物同一口径（按价格 + 付完保留 ≥ 50 金币），额外要求药水栏还有空位；栏位满了就停手。",
                "On by default; requires the \"Auto-Buy at Shop\" master switch. Same rule as relics (price + keep >= 50 gold), plus a free potion slot is required; stops once the bar is full."),
            () => LocalWakuuAutopilotConfig.ShopAssistBuyPotions,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("shopAssistBuyPotions", value));
        AddToggleRow(column,
            LocalModText.Select("商店自动删牌", "Auto Card Removal at Shop"),
            LocalModText.Select(
                "默认开。需「商店自动买卡（总开关）」开启。金币保底允许时就替瓦库买一次删牌服务并自动挑一张删掉：开「智能选牌优先级」时按删牌优先级挑（诅咒 > 状态 > 打击 > 基础防御 > 【愧疚】 > 其余 > 任务牌；【愧疚】会在 5 场战斗后自己消失，所以排在打击/防御之后），否则按「战斗内选牌策略」。",
                "On by default; requires the \"Auto-Buy at Shop\" master switch. Buys the card-removal service once (when the gold floor allows) and auto-picks a card: with \"Smart Pick Priority\" on it follows the removal priority (Curse > Status > Strike > Defend > \"Guilty\" > rest > Quest; \"Guilty\" removes itself after 5 combats, so it ranks after Strikes/Defends), otherwise the in-combat card-pick strategy."),
            () => LocalWakuuAutopilotConfig.ShopAssistBuyRemoval,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("shopAssistBuyRemoval", value));
        AddToggleRow(column,
            LocalModText.Select("极速模式商店自动购买", "Blitz Shop Auto-Buy"),
            LocalModText.Select(
                "默认开。极速模式（Blitz）商店与原版不同：6 个格子、每次进店只有 3 次购买机会、条目都不花钱（代价是诅咒/牌组变化）。"
                + "开启后进店即替所有瓦库形态席位按填好的规则表买满次数：低血先回满（商店后面必是精英）→ 次数不够时用「诅咒选择」补 → 卡牌奖励类 → 遗物 → 升级稀有卡 → 删牌 → 升级/附魔/变化 → 药水；"
                + "次数用不完时允许用非诅咒档填满。需要「奖励自动领取」的三个开关保持开启（否则会弹奖励屏等人点）。",
                "On by default. The Blitz shop works differently: 6 slots, only 3 purchases per shop, and every entry costs no gold (the price is curses / deck changes). When on, all Vakuu seats buy on entering the shop following the user-filled rule table: heal to full when low (an elite always follows the shop) -> more choices via the cursed choice entry when picks are short -> card rewards -> relics -> upgraded rare card -> card removal -> upgrade/enchant/transform -> potions; leftover picks are spent on non-cursed entries. Requires the three reward auto-claim switches to stay on (otherwise reward screens pop up and wait for a click)."),
            () => LocalWakuuAutopilotConfig.BlitzShopAutoBuy,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("blitzShopAutoBuy", value));
        column.AddChild(CreateStrategyRow(
            LocalModText.Select("事件选项策略", "Event Choice Strategy"),
            LocalModText.Select(
                "事件自动选择时挑哪个选项。很多事件一直选第一个会死，可切到最后一个或随机规避。",
                "Which event option to pick when auto-choosing. Many events kill you if you always take the first; switch to Last or Random to dodge."),
            "eventChoiceMode",
            () => LocalWakuuAutopilotConfig.EventChoiceMode));
        column.AddChild(CreateStrategyRow(
            LocalModText.Select("战斗内选牌策略", "In-Combat Card Pick Strategy"),
            LocalModText.Select(
                "效果类选牌（酒狐合成、开局遗物二选一、从手牌选 N 张、事件附魔/升级/变化选牌等）取哪张。默认最后；稀有度最高优先选 Ancient/Rare。卡牌奖励始终领最左。",
                "Which card to take for effect picks (Fox-Sake fusion, starter-relic choice, pick N from hand, event enchant/upgrade/transform picks, etc.). Default: last; Rarest prefers Ancient/Rare. Card rewards always take the leftmost card."),
            "cardPickMode",
            () => LocalWakuuAutopilotConfig.CardPickMode,
            allowRare: true));
        AddToggleRow(column,
            LocalModText.Select("涅奥开局自动选", "Auto-Choose NEOW Bonus"),
            LocalModText.Select(
                "允许自动选择涅奥（NEOW）开局奖励；默认关闭。",
                "Allows automatically choosing the NEOW (start) bonus; off by default."),
            () => LocalWakuuAutopilotConfig.NeowAutoChoose,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("neowAutoChoose", value));

        BuildOtherSection(column);

        column.AddChild(CreateSpacer(6));
        column.AddChild(CreateDivider(new Color(0.35f, 0.35f, 0.35f, 0.7f)));
        column.AddChild(CreateLabel(
            LocalModText.Select("点左下角返回按钮或再次打开本页可随时退出。", "Use the Back button (bottom-left) or reopen this page anytime to exit."),
            18, new Color(0.6f, 0.6f, 0.6f)));
        column.AddChild(CreateSpacer(ScrollbarInset));

        // 滚动内容：CenterContainer 水平居中内容列；宽 = 裁剪区宽、高 = 内容高，供 NScrollableContainer 计算滚动范围
        CenterContainer scrollContent = new()
        {
            Name = "ContentPanel",
            MouseFilter = MouseFilterEnum.Ignore,
        };
        scrollContent.SetAnchorsPreset(LayoutPreset.TopLeft, false);
        scrollContent.AddChild(column);

        // 关键顺序：先把内容加入 clipper（使其有 parent），再 SetContent。
        // NScrollableContainer.SetContent → UpdatePadding → UpdateScrollLimitBottom → ScrollViewportSize
        // 会访问 _content.GetParent<Control>()，parent 缺失会抛 NullReferenceException。
        clipper.AddChild(scrollContent);
        scrollArea.SetContent(scrollContent);
        _clipper = clipper;
        _column = column;
        _scrollContent = scrollContent;

        // 内容/裁剪区尺寸变化时同步滚动范围（列自动换行导致高度变化、窗口缩放导致宽度变化）
        column.Resized += OnScrollContentResized;
        clipper.Resized += OnScrollContentResized;
        scrollContent.Resized += OnScrollContentResized;

        // 首个布局帧后校准一次滚动内容尺寸（此时列宽已定，自动换行高度才准确）
        OnScrollContentResized();
    }

    /// <summary>
    /// 「其它设置」分区（r83）：与瓦库托管无强关联的开关集中放到页面末尾，并用分隔线隔开，
    /// 避免和上方「瓦库托管」区块混在一起——这些功能即便关闭瓦库形态总开关也照常按自身开关生效。
    /// </summary>
    private void BuildOtherSection(VBoxContainer column)
    {
        column.AddChild(CreateSpacer(18));
        column.AddChild(CreateDivider(new Color(0.55f, 0.45f, 0.25f, 0.9f)));
        column.AddChild(CreateLabel(LocalModText.Select("其 它 设 置", "O T H E R   S E T T I N G S"), 34, new Color(1f, 0.95f, 0.75f)));
        column.AddChild(CreateDivider(new Color(0.55f, 0.45f, 0.25f, 0.9f)));
        column.AddChild(CreateLabel(
            LocalModText.Select(
                "以下功能与「瓦库形态托管（总开关）」无关：即使不开托管也按各自的开关生效，改动同样立即写入 vakuu_autopilot.json。",
                "These features are independent of \"Vakuu Form Autopilot (Master Toggle)\": each works by its own toggle even without autopilot. Changes also write to vakuu_autopilot.json immediately."),
            20, new Color(0.72f, 0.72f, 0.72f)));
        column.AddChild(CreateSpacer(10));

        AddToggleRow(column,
            LocalModText.Select("跨角色卡组（战后奖励）", "Cross-Character Card Offers (Post-Combat)"),
            LocalModText.Select(
                "默认关。开启后每个角色的战后卡牌奖励追加一组从「其他角色」卡池抽取的 3 选 1（原作者未完成的 v1.30 设计）。",
                "Off by default. Each character's post-combat card reward gets an extra 3-choose-1 drawn from other characters' pools (the original author's unfinished v1.30 design)."),
            () => LocalWakuuAutopilotConfig.ExtraCrossCharacterCardReward,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("extraCrossCharacterCardReward", value));
        AddToggleRow(column,
            LocalModText.Select("小键盘快速切人（默认开）", "Numpad Quick Switch (default ON)"),
            LocalModText.Select(
                "默认开。局内按小键盘 1~9、/、*、- 直接切到第 1~12 号本地席位（号位 = 与 Tab 循环相同的会话席位序，不是立绘左右顺序）。⚠ 刻意不用大键盘数字键 —— 原版把大键盘 1~0 绑成「选第 N 张手牌」，会撞车。只在本地多角色的局里响应，且只在局内：局外的大键盘 - / = 仍是「本地人数增减」热键，不受本开关影响。按到不存在的号位、或该号位这一场不在战斗里（逃跑/阵亡）时会弹一行提示，不会硬切。关掉 = 完全回到只有 Tab 循环切人的旧行为。",
                "On by default. In a run, press NUMPAD 1-9, /, *, - to jump straight to local seats 1-12 (seat order is the same session order used by Tab cycling, not the left-to-right portrait order). ⚠ Main-keyboard digits are deliberately NOT used — vanilla binds 1-0 to \"select the Nth hand card\", which would collide. Only responds in local multi-control runs, and only in-run: outside a run the main-keyboard - / = stay bound to \"change local player count\" and are unaffected by this switch. Pressing a nonexistent seat, or a seat that is not in this combat (escaped/dead), shows a one-line notice instead of switching. Off = exactly the old behavior (Tab cycling only)."),
            () => LocalWakuuAutopilotConfig.SeatHotkeySwitch,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("seatHotkeySwitch", value));
        // 2026-12-01（候选-5 可改键第一步）：只做「切人」两个动作，改过的动作写进
        // 独立的 dual_role_adventure_controls.json；没改过的动作继续走旧版写死的键位。
        column.AddChild(CreateHotkeyRow(
            ControlAction.SwitchNext,
            LocalModText.Select("快捷键：切到下一位", "Hotkey: Switch Next"),
            LocalModText.Select(
                "默认 Tab / ] / R / /（局内外都生效）。点「改为…」后按下一个键即绑定；按 Esc 或 30 秒不按自动放弃。改过之后只认这一个组合（旧别名全部失效），想回退点「恢复默认」。小键盘 1~12 的位置切人不在这里改（它是号位而不是动作）。",
                "Defaults to Tab / ] / R / / (works in and out of a run). Click \"Rebind…\" then press a key; Esc or 30s idle cancels. After rebinding only that combo works (the old aliases stop responding); \"Reset\" restores the defaults. Numpad 1-12 seat jumps are positional and not part of this.")));
        column.AddChild(CreateHotkeyRow(
            ControlAction.SwitchPrevious,
            LocalModText.Select("快捷键：切到上一位", "Hotkey: Switch Previous"),
            LocalModText.Select(
                "默认 Shift+Tab / [ / T。改键方式同上；与「切到下一位」绑同一组合会被拒绝（会互相抢）。",
                "Defaults to Shift+Tab / [ / T. Same rebinding flow; binding the same combo as \"Switch Next\" is rejected (they would fight each other).")));
        column.AddChild(CreateHotkeyRow(
            ControlAction.ToggleGhostHands,
            LocalModText.Select("快捷键：开关幽灵手牌", "Hotkey: Toggle Ghost Hands"),
            LocalModText.Select(
                "默认 F8（局内外都生效）。幽灵手牌 = 屏幕角落镜像显示其他席位手牌的小窗，用来提前看到队友有什么牌。改键方式同上；Ctrl+方向键微调窗口位置不受这里影响。",
                "Defaults to F8 (works in and out of a run). Ghost hands = a small mirror of the other seats' hands in a screen corner, so you can see what your teammates hold. Same rebinding flow; Ctrl+arrow nudging of the window position is unaffected.")));
        AddToggleRow(column,
            LocalModText.Select("召唤物血量显示", "Summon HP Display"),
            LocalModText.Select(
                "默认开。本地多控时，顶部每个玩家的状态条旁显示其持有的全部召唤物/宠物血条（每只一行，含名字与血量，如亡灵契约师的奥斯蒂 Osty）。判据是「该玩家是否拥有召唤物」而非职业——奥斯蒂也可以由亡灵契约师为其他玩家召唤、或其它角色合法持有 Necrobinder 卡召唤；女王 mod 等走原版宠物体系的召唤物同样会显示。召唤物死亡后显示 0-X（置灰），提示需要复活/再召唤。",
                "On by default. In local multi-control, each top player bar also shows HP bars for all summons/pets that player holds (one line each, name + HP, e.g. Osty for Necrobinder). The judge is \"does this player have summons\", not class — Osty can be summoned for another player, or other classes can legally hold Necrobinder cards; Queen-mod summons through the vanilla pet system show too. Dead summons show 0-X (greyed) to prompt a revive/re-summon."),
            () => LocalWakuuAutopilotConfig.PetHpBadge,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("petHpBadge", value));
        AddToggleRow(column,
            LocalModText.Select("玩家状态角标（污染/沙坑）", "Seat Status Badge (Tainted / Sandpit)"),
            LocalModText.Select(
                "默认开。本地多控时，顶部每个玩家的状态条旁再显示该玩家自己的「污染」与「沙坑」层数（0 层不显示）。污染是他身上的 debuff；沙坑是无厌沙虫身上的 buff，但每个玩家各算一份——这里按「属于本人那一份」取值，与切到该玩家后 tooltip 上的数字一致。只做显示，不改变玩法。",
                "On by default. In local multi-control, each top player bar also shows that player's own Tainted and Sandpit stacks (hidden at 0). Tainted is a debuff on them; Sandpit is a buff on The Insatiable, but every player has their own instance — this reads the one belonging to that player, matching the tooltip after switching to them. Display only."),
            () => LocalWakuuAutopilotConfig.SeatStatusBadge,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("seatStatusBadge", value));
        AddToggleRow(column,
            LocalModText.Select("前台角色脚下光环", "Active Character Aura"),
            LocalModText.Select(
                "默认开。战斗里给「当前前台（正在操作）的角色」脚下画一个柔光金环，12 席且立绘相近时一眼看出现在是谁在行动。纯视觉、不挡鼠标、不动任何战斗数据；切人时环跟手，角色死亡或离场自动隐藏，战斗结束随房间一起清掉。",
                "On by default. Draws a soft golden ring under the character you are currently controlling, so with 12 seats (and similar portraits) you can tell at a glance whose turn it is. Purely visual, ignores the mouse, touches no combat data; the ring follows switches, hides when the character dies or leaves, and is cleaned up with the room."),
            () => LocalWakuuAutopilotConfig.ActiveSeatAura,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("activeSeatAura", value));
        AddToggleRow(column,
            LocalModText.Select("角色头顶号位标签", "Seat Number Labels"),
            LocalModText.Select(
                "默认开。战斗里给每个本地席位的立绘头顶挂一个小徽标：P3 = 第 3 号真人席位、B3 = 第 3 号瓦库席位（编号与顶部玩家条上的 Player 3 / Bot 3 同源，不是立绘左右顺序）；当前前台那一席金色、瓦库淡青、其余真人白色。12 席且立绘相近时不用来回看顶部。只挂本地席位（战神/分身这类临时席位不挂），死亡或逃跑当拍就摘；纯视觉、不挡鼠标、不改变玩法。",
                "On by default. Draws a small badge above each local seat's portrait: P3 = human seat 3, B3 = Vakuu seat 3 (same numbering as the top bar's Player 3 / Bot 3, not left-to-right portrait order). The currently controlled seat is gold, Vakuu seats pale cyan, other humans white — handy with 12 similar portraits. Local seats only (temporary seats like War Gods/clones are skipped); removed as soon as the seat dies or escapes. Purely visual, ignores the mouse."),
            () => LocalWakuuAutopilotConfig.SeatIndexLabel,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("seatIndexLabel", value));
        AddToggleRow(column,
            LocalModText.Select("队友血条/格挡条常显", "Always Show Party HP / Block"),
            LocalModText.Select(
                "默认关。原版对「不是本机玩家」的立绘血条是「悬停才显示」，所以队友掉了多少血、身上有多少格挡基本看不见。开启后只要该席位「血量不满 或 格挡 > 0」就把它的血条常显；满血且没格挡时照旧隐藏，12 席不挤屏。只改显示，不改变玩法。",
                "Off by default. Vanilla only shows a non-local player's creature HP bar while hovered, so you can barely see how hurt a teammate is or how much block they have. When on, that bar stays visible whenever the seat is below full HP OR has block > 0; at full HP with no block it stays hidden (no clutter with 12 seats). Display only."),
            () => LocalWakuuAutopilotConfig.AlwaysShowPartyStatus,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("alwaysShowPartyStatus", value));
        AddToggleRow(column,
            LocalModText.Select("顶栏切人箭头", "Switch Arrows (Top Bar)"),
            LocalModText.Select(
                "默认开。本地多控时，顶部每位玩家的状态条右侧有一个 ◀ 箭头按钮，点一下切到该角色（它会顶掉原来的玩家编号）。关掉 = 隐藏这些箭头、状态条恢复显示玩家编号；切人仍可用 Tab / 小键盘 / 右键点该行 / 队友面板里的「切到这个角色」按钮。只影响显示，不改变玩法。",
                "On by default. In local multi-control each player's top status bar has a ◀ arrow button on its right — click it to switch to that character (it replaces the player number). Off = hide those arrows and restore the player number; switching still works via Tab / numpad / right-clicking the row / the \"switch to this character\" button in the party panel. Display only."),
            () => LocalWakuuAutopilotConfig.SwitchArrows,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("switchArrows", value));
        // r419：「读档校验噪音过滤」已拆成独立的本地 mod（D:\Download\pain\ProgressParseNoiseFilter\，
        // 不进 git / 不发布）⇒ 本页不再提供这个开关；要关掉它设 PPN_DISABLE=1。
        AddToggleRow(column,
            LocalModText.Select("跳过他人回合开始抽牌演出", "Skip Other Players' Turn-Start Draw Animations"),
            LocalModText.Select(
                "默认开。本地多控下每回合开始会依次把前台切到每个真人玩家、逐个播完自动抽牌动画才轮到下一个，10 人以上时要等很久。开启后回合开始只保留「当前正在看的那位」的抽牌演出，其他人的回合开始不再切前台——原版对非本地玩家的抽牌本来就不做动画（只走数据），所以他们的抽牌瞬时生效，之后切到该角色时会立刻看到完整手牌。",
                "On by default. In local multi-control each turn start switches the camera to every human player in turn and plays the auto-draw animation, which takes a while with 10+ players. When on, only the currently-watched player's draw animation plays; other players' turn starts no longer switch the camera — vanilla already draws no animation for non-local players (data-only), so their draws complete instantly and you see the full hand when you switch to them."),
            () => LocalWakuuAutopilotConfig.SkipTurnStartDrawAnim,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("skipTurnStartDrawAnim", value));
        AddToggleRow(column,
            LocalModText.Select("自有统计角标", "Own Stats Badge"),
            LocalModText.Select(
                "默认开。开启后在「奖励选牌卡/商店卡/事件选项按钮」的角标位置（见下方「自有统计角标位置」）显示你自己记录的总抓取率/总选择率（XX%），鼠标悬停弹出分幕首抓/重复抓取率、胜率的详情。只显示本地个人统计，与皮皮军师（SkadaHelper）社区统计 UI 分开、互不覆盖。",
                "On by default. Shows your own recorded take-rate / choose-rate (XX%) in the badge corner of reward-pick cards / shop cards / event-option buttons (see \"Own Stats Badge Corner\" below); hovering pops up act-split first-take / repeat rates and win-rate details. Personal local stats only, kept separate from SkadaHelper's community UI."),
            () => LocalWakuuAutopilotConfig.StatBadge,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("statBadge", value));
        column.AddChild(CreateStatBadgeSourceRow(
            LocalModText.Select("统计角标数据来源", "Stats Badge Data Source"),
            LocalModText.Select(
                "角标百分比怎么算（始终只显示一个数字）：仅个人=只用你自己打出的统计；个人+社区兜底=该卡没有个人记录时才用皮皮军师的社区抓取率补足；融合=个人与社区按伪计数加权合成一个抓取率（个人样本越多越主导，个人 5 次以上即与社区平手以上）。社区数据来自皮皮军师（SkadaHelper）的数据接口；未装或查无数据时退回个人统计/0%。",
                "How the badge percentage is computed (always one number): Personal Only = your own stats only; Personal + Community Fallback = only when there's no personal record for the card, fill in SkadaHelper's community take-rate; Blended = personal & community weighted by pseudo-counts into one rate (more personal samples dominate; 5+ personal samples already tie or exceed the community). Community data comes from SkadaHelper's interface; if it's not installed or there's no data, falls back to personal stats / 0%.")));
        column.AddChild(CreateStatBadgeCornerRow(
            LocalModText.Select("自有统计角标位置", "Own Stats Badge Corner"),
            LocalModText.Select(
                "角标挂在目标（卡/事件选项）的哪个角，点右侧按钮在 左下 → 右下 → 右上 → 左上 之间循环。默认 右下（2026-12-06 起 = 用户当前配置）；左下曾是默认，因为皮皮军师（SkadaHelper）会把社区统计标签画在卡的右侧；若右下与它重叠，可切回左下。",
                "Which corner the badge sits on (cards / event options); click the button on the right to cycle Bottom-Left → Bottom-Right → Top-Right → Top-Left. Default Bottom-Right (2026-12-06 onward = the user's current config). Bottom-Left used to be the default because SkadaHelper draws its own community label on the card's right side; switch back to Bottom-Left if they overlap.")));
    }

    /// <summary>
    /// 根据内容列的实际最小尺寸与裁剪区宽度，校准滚动内容（宽/高），从而让 NScrollableContainer
    /// 的滚动范围与滚动条正确。列高超过裁剪区高时 NScrollableContainer 自动显示滚动条。
    /// </summary>
    private void OnScrollContentResized()
    {
        if (_scrollContent == null || _column == null || _clipper == null)
        {
            return;
        }

        float width = Mathf.Max(1f, _clipper.Size.X);
        float height = Mathf.Max(1f, Mathf.Ceil(_column.GetMinimumSize().Y));
        _scrollContent.Size = new Vector2(width, height);
    }

    /// <summary>
    /// 策略切换行（通用）：右侧按钮在 第一个 → 最后一个 → 随机 [→ 稀有度最高] 间循环
    /// （allowRare=false 时为三档，用于事件选项策略），
    /// 按钮文本显示当前值，点击经 TrySetAndSaveString 即时写回 json。
    /// </summary>
    private Control CreateStrategyRow(string title, string description, string configKey, Func<string> currentModeGetter, bool allowRare = false)
    {
        HBoxContainer row = new();
        row.AddThemeConstantOverride("separation", 28);

        VBoxContainer textColumn = new();
        textColumn.CustomMinimumSize = new Vector2(880f, 0f);
        textColumn.SizeFlagsHorizontal = (SizeFlags)3; // ExpandFill
        textColumn.AddThemeConstantOverride("separation", 2);

        Label titleLabel = CreateLabel(title, 26, new Color(1f, 0.85f, 0.35f));
        titleLabel.HorizontalAlignment = HorizontalAlignment.Left;
        textColumn.AddChild(titleLabel);

        Label descLabel = CreateLabel(description, 19, new Color(0.8f, 0.78f, 0.72f));
        descLabel.HorizontalAlignment = HorizontalAlignment.Left;
        descLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        textColumn.AddChild(descLabel);

        row.AddChild(textColumn);

        LocalSimpleTextButton modeButton = new()
        {
            ButtonText = GetChoiceModeDisplayText(currentModeGetter()),
            FontSize = 24,
            SizeFlagsVertical = (SizeFlags)4, // ShrinkCenter
        };
        modeButton.CustomMinimumSize = new Vector2(220f, 64f);
        modeButton.Connect(NClickableControl.SignalName.Released, Callable.From<NClickableControl>(_ =>
        {
            string next = NextChoiceMode(currentModeGetter(), allowRare);
            if (LocalWakuuAutopilotConfig.TrySetAndSaveString(configKey, next))
            {
                modeButton.ButtonText = GetChoiceModeDisplayText(currentModeGetter());
                LocalMultiControlLogger.Info($"策略已切换: {configKey}={next}");
            }
        }));
        row.AddChild(modeButton);
        return row;
    }

    private static string GetChoiceModeDisplayText(string mode)
    {
        return mode switch
        {
            LocalWakuuAutopilotConfig.LastChoiceMode => LocalModText.Select("最后一个", "Last"),
            LocalWakuuAutopilotConfig.RandomChoiceMode => LocalModText.Select("随机", "Random"),
            LocalWakuuAutopilotConfig.RareChoiceMode => LocalModText.Select("稀有度最高", "Rarest"),
            _ => LocalModText.Select("第一个", "First"),
        };
    }

    /// <summary>
    /// 按「档位值」（语言无关的配置键）循环，不能按按钮显示文本循环——
    /// 显示文本已本地化，按文本判断在英文环境下会落到错误分支。
    /// </summary>
    private static string NextChoiceMode(string currentMode, bool allowRare)
    {
        if (allowRare)
        {
            return currentMode switch
            {
                LocalWakuuAutopilotConfig.FirstChoiceMode => LocalWakuuAutopilotConfig.LastChoiceMode,
                LocalWakuuAutopilotConfig.LastChoiceMode => LocalWakuuAutopilotConfig.RandomChoiceMode,
                LocalWakuuAutopilotConfig.RandomChoiceMode => LocalWakuuAutopilotConfig.RareChoiceMode,
                _ => LocalWakuuAutopilotConfig.FirstChoiceMode,
            };
        }

        return currentMode switch
        {
            LocalWakuuAutopilotConfig.FirstChoiceMode => LocalWakuuAutopilotConfig.LastChoiceMode,
            LocalWakuuAutopilotConfig.LastChoiceMode => LocalWakuuAutopilotConfig.RandomChoiceMode,
            _ => LocalWakuuAutopilotConfig.FirstChoiceMode,
        };
    }

    /// <summary>
    /// 个人统计偏好档位切换行（三档：角色优先 → 总量优先 → 只看角色，循环）。
    /// 档位取值经 TrySetAndSaveString("personalTier", ...) 即时写回 json。
    /// </summary>
    private Control CreatePersonalTierRow(string title, string description)
    {
        HBoxContainer row = new();
        row.AddThemeConstantOverride("separation", 28);

        VBoxContainer textColumn = new();
        textColumn.CustomMinimumSize = new Vector2(880f, 0f);
        textColumn.SizeFlagsHorizontal = (SizeFlags)3; // ExpandFill
        textColumn.AddThemeConstantOverride("separation", 2);

        Label titleLabel = CreateLabel(title, 26, new Color(1f, 0.85f, 0.35f));
        titleLabel.HorizontalAlignment = HorizontalAlignment.Left;
        textColumn.AddChild(titleLabel);

        Label descLabel = CreateLabel(description, 19, new Color(0.8f, 0.78f, 0.72f));
        descLabel.HorizontalAlignment = HorizontalAlignment.Left;
        descLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        textColumn.AddChild(descLabel);

        row.AddChild(textColumn);

        LocalSimpleTextButton tierButton = new()
        {
            ButtonText = GetPersonalTierDisplayText(LocalWakuuAutopilotConfig.PersonalTier),
            FontSize = 24,
            SizeFlagsVertical = (SizeFlags)4, // ShrinkCenter
        };
        tierButton.CustomMinimumSize = new Vector2(220f, 64f);
        tierButton.Connect(NClickableControl.SignalName.Released, Callable.From<NClickableControl>(_ =>
        {
            string next = NextPersonalTier(LocalWakuuAutopilotConfig.PersonalTier);
            if (LocalWakuuAutopilotConfig.TrySetAndSaveString("personalTier", next))
            {
                tierButton.ButtonText = GetPersonalTierDisplayText(LocalWakuuAutopilotConfig.PersonalTier);
                LocalMultiControlLogger.Info($"个人统计偏好档位已切换: {next}");
            }
        }));
        row.AddChild(tierButton);
        return row;
    }

    private static string GetPersonalTierDisplayText(string tier)
    {
        return tier switch
        {
            LocalWakuuAutopilotConfig.VolumeFirstTier => LocalModText.Select("总量优先", "Volume First"),
            LocalWakuuAutopilotConfig.CharacterOnlyTier => LocalModText.Select("只看角色", "Character Only"),
            _ => LocalModText.Select("角色优先", "Character First"),
        };
    }

    private static string NextPersonalTier(string tier)
    {
        return tier switch
        {
            LocalWakuuAutopilotConfig.CharacterFirstTier => LocalWakuuAutopilotConfig.VolumeFirstTier,
            LocalWakuuAutopilotConfig.VolumeFirstTier => LocalWakuuAutopilotConfig.CharacterOnlyTier,
            _ => LocalWakuuAutopilotConfig.CharacterFirstTier,
        };
    }

    /// <summary>抓牌形态档位显示文本（小卡组 → 中卡组 → 大卡组，循环）。</summary>
    private static string GetCardPickTierDisplayText(string tier)
    {
        return WakuuCardPickPolicy.NormalizeTier(tier) switch
        {
            WakuuCardPickPolicy.SmallTier => LocalModText.Select("小卡组", "Small Deck"),
            WakuuCardPickPolicy.BigTier => LocalModText.Select("大卡组", "Big Deck"),
            _ => LocalModText.Select("中卡组", "Normal Deck"),
        };
    }

    private static string NextCardPickTier(string tier)
    {
        return WakuuCardPickPolicy.NormalizeTier(tier) switch
        {
            WakuuCardPickPolicy.SmallTier => WakuuCardPickPolicy.NormalTier,
            WakuuCardPickPolicy.NormalTier => WakuuCardPickPolicy.BigTier,
            _ => WakuuCardPickPolicy.SmallTier,
        };
    }

    /// <summary>
    /// 通用「字符串档位循环行」：右侧按钮按 <paramref name="next"/> 在当前档位间循环，
    /// 按钮文本由 <paramref name="display"/> 渲染；点击经 <c>TrySetAndSaveString(配置键, 值)</c> 即时写回 json。
    /// 用于炼化血量比例 / 卡牌张数上限这类自定义档位（游戏自带策略档位另有专用行）。
    /// </summary>
    private static Control CreateCycleRow(
        string title,
        string description,
        string configKey,
        Func<string> getter,
        Func<string, string> next,
        Func<string, string> display)
    {
        HBoxContainer row = new();
        row.AddThemeConstantOverride("separation", 28);

        VBoxContainer textColumn = new();
        textColumn.CustomMinimumSize = new Vector2(880f, 0f);
        textColumn.SizeFlagsHorizontal = (SizeFlags)3; // ExpandFill
        textColumn.AddThemeConstantOverride("separation", 2);

        Label titleLabel = CreateLabel(title, 26, new Color(1f, 0.85f, 0.35f));
        titleLabel.HorizontalAlignment = HorizontalAlignment.Left;
        textColumn.AddChild(titleLabel);

        Label descLabel = CreateLabel(description, 19, new Color(0.8f, 0.78f, 0.72f));
        descLabel.HorizontalAlignment = HorizontalAlignment.Left;
        descLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        textColumn.AddChild(descLabel);

        row.AddChild(textColumn);

        LocalSimpleTextButton modeButton = new()
        {
            ButtonText = display(getter()),
            FontSize = 24,
            SizeFlagsVertical = (SizeFlags)4, // ShrinkCenter
        };
        modeButton.CustomMinimumSize = new Vector2(260f, 64f);
        modeButton.Connect(NClickableControl.SignalName.Released, Callable.From<NClickableControl>(_ =>
        {
            string nextValue = next(getter());
            if (LocalWakuuAutopilotConfig.TrySetAndSaveString(configKey, nextValue))
            {
                modeButton.ButtonText = display(getter());
                LocalMultiControlLogger.Info($"策略已切换: {configKey}={nextValue}");
            }
        }));
        row.AddChild(modeButton);
        return row;
    }

    private static string GetRefineHpRatioDisplayText(string ratio)
    {
        return LocalModText.RefineHpRatioLabel(ratio);
    }

    private static string GetHellwarSplitHpRatioDisplayText(string ratio)
    {
        return LocalModText.HellwarSplitHpRatioLabel(ratio);
    }

    private static string GetHellwarActGainDisplayText(string amount)
    {
        return LocalModText.HellwarActGainLabel(amount);
    }

    private static string NextHellwarActGainAmount(string amount)
    {
        return amount switch
        {
            "1" => "2",
            "2" => "3",
            _ => "1",
        };
    }

    /// <summary>【分裂精神】扣血档位循环：不扣血（0%）→ 10% → 15% → 20% → 回到 0%。</summary>
    private static string NextHellwarSplitHpRatio(string ratio)
    {
        return ratio switch
        {
            HellwarSummonPolicy.SplitHpRatioNone => HellwarSummonPolicy.SplitHpRatio10,
            HellwarSummonPolicy.SplitHpRatio10 => HellwarSummonPolicy.SplitHpRatio15,
            HellwarSummonPolicy.SplitHpRatio15 => HellwarSummonPolicy.SplitHpRatio20,
            _ => HellwarSummonPolicy.SplitHpRatioNone,
        };
    }

    private static string NextRefineHpRatio(string ratio)
    {
        return ratio switch
        {
            WakuuRefinePolicy.HpRatioAll => WakuuRefinePolicy.HpRatioHalf,
            WakuuRefinePolicy.HpRatioHalf => WakuuRefinePolicy.HpRatioQuarter,
            _ => WakuuRefinePolicy.HpRatioAll,
        };
    }

    private static string GetRefineCardLimitDisplayText(string limit)
    {
        return LocalModText.RefineCardLimitLabel(limit);
    }

    private static string GetRefineRelicLimitDisplayText(string limit)
    {
        return LocalModText.RefineRelicLimitLabel(limit);
    }

    private static string NextRefineRelicLimit(string limit)
    {
        return limit switch
        {
            WakuuRefinePolicy.RelicLimitAny => WakuuRefinePolicy.RelicLimit5,
            WakuuRefinePolicy.RelicLimit5 => WakuuRefinePolicy.RelicLimit3,
            WakuuRefinePolicy.RelicLimit3 => WakuuRefinePolicy.RelicLimit1,
            _ => WakuuRefinePolicy.RelicLimitAny,
        };
    }

    private static string NextRefineCardLimit(string limit)
    {
        return limit switch
        {
            WakuuRefinePolicy.CardLimitAny => WakuuRefinePolicy.CardLimit20,
            WakuuRefinePolicy.CardLimit20 => WakuuRefinePolicy.CardLimit5,
            _ => WakuuRefinePolicy.CardLimitAny,
        };
    }

    /// <summary>
    /// 「瓦库托管视角」策略切换行（三档：不跟随 → 仅关键节点 → 全程跟随，循环，改进-2 Phase 0）。
    /// 默认不跟随；取值经 TrySetAndSaveString("vakuuViewMode", ...) 即时写回 json。
    /// 仅当「后台托管（不切前台）」开启时生效（关闭时一律按全程跟随，向后兼容）。
    /// </summary>
    private Control CreateViewModeRow(string title, string description)
    {
        HBoxContainer row = new();
        row.AddThemeConstantOverride("separation", 28);

        VBoxContainer textColumn = new();
        textColumn.CustomMinimumSize = new Vector2(880f, 0f);
        textColumn.SizeFlagsHorizontal = (SizeFlags)3; // ExpandFill
        textColumn.AddThemeConstantOverride("separation", 2);

        Label titleLabel = CreateLabel(title, 26, new Color(1f, 0.85f, 0.35f));
        titleLabel.HorizontalAlignment = HorizontalAlignment.Left;
        textColumn.AddChild(titleLabel);

        Label descLabel = CreateLabel(description, 19, new Color(0.8f, 0.78f, 0.72f));
        descLabel.HorizontalAlignment = HorizontalAlignment.Left;
        descLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        textColumn.AddChild(descLabel);

        row.AddChild(textColumn);

        LocalSimpleTextButton viewButton = new()
        {
            ButtonText = GetViewModeDisplayText(LocalWakuuAutopilotConfig.ViewMode),
            FontSize = 24,
            SizeFlagsVertical = (SizeFlags)4, // ShrinkCenter
        };
        viewButton.CustomMinimumSize = new Vector2(260f, 64f);
        viewButton.Connect(NClickableControl.SignalName.Released, Callable.From<NClickableControl>(_ =>
        {
            string next = NextViewMode(LocalWakuuAutopilotConfig.ViewMode);
            if (LocalWakuuAutopilotConfig.TrySetAndSaveString("vakuuViewMode", next))
            {
                viewButton.ButtonText = GetViewModeDisplayText(LocalWakuuAutopilotConfig.ViewMode);
                LocalMultiControlLogger.Info($"瓦库托管视角已切换: {next}");
            }
        }));
        row.AddChild(viewButton);
        return row;
    }

    private static string GetViewModeDisplayText(string mode)
    {
        return mode switch
        {
            LocalWakuuAutopilotConfig.ViewModeKeyNodes => LocalModText.Select("仅关键节点", "Key Moments Only"),
            LocalWakuuAutopilotConfig.ViewModeAlways => LocalModText.Select("全程跟随", "Always Follow"),
            _ => LocalModText.Select("不跟随", "Never"),
        };
    }

    private static string NextViewMode(string mode)
    {
        return mode switch
        {
            LocalWakuuAutopilotConfig.ViewModeNever => LocalWakuuAutopilotConfig.ViewModeKeyNodes,
            LocalWakuuAutopilotConfig.ViewModeKeyNodes => LocalWakuuAutopilotConfig.ViewModeAlways,
            _ => LocalWakuuAutopilotConfig.ViewModeNever,
        };
    }

    /// <summary>
    /// 战斗决策大脑切换行（三档：启发式 → 评分 → 自动探测，循环，2026-09-20 §18.2）。
    /// 取值经 TrySetAndSaveString("vakuuBrain", ...) 即时写回 json；切换后由
    /// LocalWakuuAutopilotConfig 的 Reload 链路调 WakuuBrainFactory.Reset 让新档位生效。
    /// </summary>
    private Control CreateBrainModeRow(string title, string description)
    {
        HBoxContainer row = new();
        row.AddThemeConstantOverride("separation", 28);

        VBoxContainer textColumn = new();
        textColumn.CustomMinimumSize = new Vector2(880f, 0f);
        textColumn.SizeFlagsHorizontal = (SizeFlags)3; // ExpandFill
        textColumn.AddThemeConstantOverride("separation", 2);

        Label titleLabel = CreateLabel(title, 26, new Color(1f, 0.85f, 0.35f));
        titleLabel.HorizontalAlignment = HorizontalAlignment.Left;
        textColumn.AddChild(titleLabel);

        Label descLabel = CreateLabel(description, 19, new Color(0.8f, 0.78f, 0.72f));
        descLabel.HorizontalAlignment = HorizontalAlignment.Left;
        descLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        textColumn.AddChild(descLabel);

        row.AddChild(textColumn);

        LocalSimpleTextButton brainButton = new()
        {
            ButtonText = GetBrainModeDisplayText(LocalWakuuAutopilotConfig.BrainMode),
            FontSize = 24,
            SizeFlagsVertical = (SizeFlags)4, // ShrinkCenter
        };
        brainButton.CustomMinimumSize = new Vector2(220f, 64f);
        brainButton.Connect(NClickableControl.SignalName.Released, Callable.From<NClickableControl>(_ =>
        {
            string next = NextBrainMode(LocalWakuuAutopilotConfig.BrainMode);
            if (LocalWakuuAutopilotConfig.TrySetAndSaveString("vakuuBrain", next))
            {
                brainButton.ButtonText = GetBrainModeDisplayText(LocalWakuuAutopilotConfig.BrainMode);
                LocalMultiControlLogger.Info($"战斗决策大脑已切换: {next}");
            }
        }));
        row.AddChild(brainButton);
        return row;
    }

    private static string GetBrainModeDisplayText(string mode)
    {
        return mode switch
        {
            LocalWakuuAutopilotConfig.ScoredBrainMode => LocalModText.Select("评分", "Scored"),
            LocalWakuuAutopilotConfig.AutoBrainMode => LocalModText.Select("自动探测", "Auto"),
            _ => LocalModText.Select("启发式", "Heuristic"),
        };
    }

    private static string NextBrainMode(string mode)
    {
        return mode switch
        {
            LocalWakuuAutopilotConfig.HeuristicBrainMode => LocalWakuuAutopilotConfig.ScoredBrainMode,
            LocalWakuuAutopilotConfig.ScoredBrainMode => LocalWakuuAutopilotConfig.AutoBrainMode,
            _ => LocalWakuuAutopilotConfig.HeuristicBrainMode,
        };
    }

    /// <summary>
    /// 统计角标数据来源切换行（三档：仅个人 → 个人+社区兜底 → 融合，循环）。
    /// 取值经 TrySetAndSaveString("statBadgeSource", ...) 即时写回 json。
    /// </summary>
    private Control CreateStatBadgeSourceRow(string title, string description)
    {
        HBoxContainer row = new();
        row.AddThemeConstantOverride("separation", 28);

        VBoxContainer textColumn = new();
        textColumn.CustomMinimumSize = new Vector2(880f, 0f);
        textColumn.SizeFlagsHorizontal = (SizeFlags)3; // ExpandFill
        textColumn.AddThemeConstantOverride("separation", 2);

        Label titleLabel = CreateLabel(title, 26, new Color(1f, 0.85f, 0.35f));
        titleLabel.HorizontalAlignment = HorizontalAlignment.Left;
        textColumn.AddChild(titleLabel);

        Label descLabel = CreateLabel(description, 19, new Color(0.8f, 0.78f, 0.72f));
        descLabel.HorizontalAlignment = HorizontalAlignment.Left;
        descLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        textColumn.AddChild(descLabel);

        row.AddChild(textColumn);

        LocalSimpleTextButton sourceButton = new()
        {
            ButtonText = GetStatBadgeSourceDisplayText(LocalWakuuAutopilotConfig.StatBadgeSource),
            FontSize = 24,
            SizeFlagsVertical = (SizeFlags)4, // ShrinkCenter
        };
        sourceButton.CustomMinimumSize = new Vector2(260f, 64f);
        sourceButton.Connect(NClickableControl.SignalName.Released, Callable.From<NClickableControl>(_ =>
        {
            string next = NextStatBadgeSource(LocalWakuuAutopilotConfig.StatBadgeSource);
            if (LocalWakuuAutopilotConfig.TrySetAndSaveString("statBadgeSource", next))
            {
                sourceButton.ButtonText = GetStatBadgeSourceDisplayText(LocalWakuuAutopilotConfig.StatBadgeSource);
                LocalMultiControlLogger.Info($"统计角标数据来源已切换: {next}");
            }
        }));
        row.AddChild(sourceButton);
        return row;
    }

    private static string GetStatBadgeSourceDisplayText(string source)
    {
        return source switch
        {
            WakuuStatBadgeSource.PersonalThenCommunity => LocalModText.Select("个人+社区兜底", "Personal + Community"),
            WakuuStatBadgeSource.Blended => LocalModText.Select("融合", "Blended"),
            _ => LocalModText.Select("仅个人", "Personal Only"),
        };
    }

    private static string NextStatBadgeSource(string source)
    {
        return source switch
        {
            WakuuStatBadgeSource.PersonalOnly => WakuuStatBadgeSource.PersonalThenCommunity,
            WakuuStatBadgeSource.PersonalThenCommunity => WakuuStatBadgeSource.Blended,
            _ => WakuuStatBadgeSource.PersonalOnly,
        };
    }

    /// <summary>
    /// 自有统计角标位置切换行（四档：左下 → 右下 → 右上 → 左上，循环）。
    /// 默认左下：皮皮军师（SkadaHelper）会自己把社区统计标签画在卡的右侧，放右下会与它重叠。
    /// 取值经 TrySetAndSaveString("statBadgeCorner", ...) 即时写回 json。
    /// </summary>
    /// <summary>
    /// 「快捷键」行（2026-12-01 候选-5）：左侧标题/说明，右侧两个按钮 ——
    /// 主按钮显示当前绑定（默认时显示旧别名），点一下进入捕获态；副按钮恢复默认。
    /// 捕获本身由 <see cref="LocalControlBindingsStore"/> + `NGameInputPatch` 完成（Esc / 30s 超时放弃）。
    /// </summary>
    private Control CreateHotkeyRow(ControlAction action, string title, string description)
    {
        HBoxContainer row = new();
        row.AddThemeConstantOverride("separation", 28);

        VBoxContainer textColumn = new();
        textColumn.CustomMinimumSize = new Vector2(880f, 0f);
        textColumn.SizeFlagsHorizontal = (SizeFlags)3; // ExpandFill
        textColumn.AddThemeConstantOverride("separation", 2);

        Label titleLabel = CreateLabel(title, 26, new Color(1f, 0.85f, 0.35f));
        titleLabel.HorizontalAlignment = HorizontalAlignment.Left;
        textColumn.AddChild(titleLabel);

        Label descLabel = CreateLabel(description, 19, new Color(0.8f, 0.78f, 0.72f));
        descLabel.HorizontalAlignment = HorizontalAlignment.Left;
        descLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        textColumn.AddChild(descLabel);

        row.AddChild(textColumn);

        HBoxContainer buttons = new();
        buttons.AddThemeConstantOverride("separation", 12);

        LocalSimpleTextButton rebindButton = new()
        {
            ButtonText = DescribeHotkey(action),
            FontSize = 22,
            SizeFlagsVertical = (SizeFlags)4, // ShrinkCenter
        };
        rebindButton.CustomMinimumSize = new Vector2(230f, 64f);
        rebindButton.Connect(NClickableControl.SignalName.Released, Callable.From<NClickableControl>(_ =>
        {
            LocalControlBindingsStore.BeginCapture(action);
            rebindButton.ButtonText = LocalModText.Select("请按键…（Esc 取消）", "Press a key… (Esc cancels)");
        }));
        buttons.AddChild(rebindButton);

        LocalSimpleTextButton resetButton = new()
        {
            ButtonText = LocalModText.Select("恢复默认", "Reset"),
            FontSize = 22,
            SizeFlagsVertical = (SizeFlags)4,
        };
        resetButton.CustomMinimumSize = new Vector2(150f, 64f);
        resetButton.Connect(NClickableControl.SignalName.Released, Callable.From<NClickableControl>(_ =>
        {
            LocalControlBindingsStore.Reset(action);
            rebindButton.ButtonText = DescribeHotkey(action);
        }));
        buttons.AddChild(resetButton);

        row.AddChild(buttons);
        return row;
    }

    private static string DescribeHotkey(ControlAction action)
    {
        if (LocalControlBindingsStore.TryGetCustom(action, out ControlKeyBinding binding))
        {
            return LocalControlBindingsStore.DescribeKey(binding);
        }

        return action switch
        {
            ControlAction.SwitchNext => LocalModText.Select("默认 Tab / ] / R / /", "Default Tab / ] / R / /"),
            _ => LocalModText.Select("默认 Shift+Tab / [ / T", "Default Shift+Tab / [ / T"),
        };
    }

    private Control CreateStatBadgeCornerRow(string title, string description)
    {
        HBoxContainer row = new();
        row.AddThemeConstantOverride("separation", 28);

        VBoxContainer textColumn = new();
        textColumn.CustomMinimumSize = new Vector2(880f, 0f);
        textColumn.SizeFlagsHorizontal = (SizeFlags)3; // ExpandFill
        textColumn.AddThemeConstantOverride("separation", 2);

        Label titleLabel = CreateLabel(title, 26, new Color(1f, 0.85f, 0.35f));
        titleLabel.HorizontalAlignment = HorizontalAlignment.Left;
        textColumn.AddChild(titleLabel);

        Label descLabel = CreateLabel(description, 19, new Color(0.8f, 0.78f, 0.72f));
        descLabel.HorizontalAlignment = HorizontalAlignment.Left;
        descLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        textColumn.AddChild(descLabel);

        row.AddChild(textColumn);

        LocalSimpleTextButton cornerButton = new()
        {
            ButtonText = GetStatBadgeCornerDisplayText(LocalWakuuAutopilotConfig.StatBadgeCorner),
            FontSize = 24,
            SizeFlagsVertical = (SizeFlags)4, // ShrinkCenter
        };
        cornerButton.CustomMinimumSize = new Vector2(220f, 64f);
        cornerButton.Connect(NClickableControl.SignalName.Released, Callable.From<NClickableControl>(_ =>
        {
            string next = NextStatBadgeCorner(LocalWakuuAutopilotConfig.StatBadgeCorner);
            if (LocalWakuuAutopilotConfig.TrySetAndSaveString("statBadgeCorner", next))
            {
                cornerButton.ButtonText = GetStatBadgeCornerDisplayText(LocalWakuuAutopilotConfig.StatBadgeCorner);
                LocalMultiControlLogger.Info($"自有统计角标位置已切换: {next}");
            }
        }));
        row.AddChild(cornerButton);
        return row;
    }

    private static string GetStatBadgeCornerDisplayText(string corner)
    {
        return corner switch
        {
            WakuuStatBadgeCorner.BottomRight => LocalModText.Select("右下", "Bottom-Right"),
            WakuuStatBadgeCorner.TopRight => LocalModText.Select("右上", "Top-Right"),
            WakuuStatBadgeCorner.TopLeft => LocalModText.Select("左上", "Top-Left"),
            _ => LocalModText.Select("左下", "Bottom-Left"),
        };
    }

    private static string NextStatBadgeCorner(string corner)
    {
        return corner switch
        {
            WakuuStatBadgeCorner.BottomLeft => WakuuStatBadgeCorner.BottomRight,
            WakuuStatBadgeCorner.BottomRight => WakuuStatBadgeCorner.TopRight,
            WakuuStatBadgeCorner.TopRight => WakuuStatBadgeCorner.TopLeft,
            _ => WakuuStatBadgeCorner.BottomLeft,
        };
    }

    /// <summary>
    /// 「导出内容目录」行（**一次性动作按钮** —— 本页唯一不持久化状态的行）：
    /// 点击 ⇒ <see cref="LocalContentCatalogExporter.RequestExport"/>（内容表还没就绪则排队，`ModelDb.Preload`
    /// 之后自动补一次），按钮文案当场反映结果，细节看日志锚点 `[内容目录]`。
    /// 排版抄 <see cref="CreateStatBadgeSourceRow"/>，只把右侧换成"点一下就跑一次"的按钮。
    /// </summary>
    private Control CreateExportContentCatalogRow(string title, string description)
    {
        HBoxContainer row = new();
        row.AddThemeConstantOverride("separation", 28);

        VBoxContainer textColumn = new();
        textColumn.CustomMinimumSize = new Vector2(880f, 0f);
        textColumn.SizeFlagsHorizontal = (SizeFlags)3; // ExpandFill
        textColumn.AddThemeConstantOverride("separation", 2);

        Label titleLabel = CreateLabel(title, 26, new Color(1f, 0.85f, 0.35f));
        titleLabel.HorizontalAlignment = HorizontalAlignment.Left;
        textColumn.AddChild(titleLabel);

        Label descLabel = CreateLabel(description, 19, new Color(0.8f, 0.78f, 0.72f));
        descLabel.HorizontalAlignment = HorizontalAlignment.Left;
        descLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        textColumn.AddChild(descLabel);

        row.AddChild(textColumn);

        LocalSimpleTextButton exportButton = new()
        {
            ButtonText = LocalModText.Select("导出", "Export"),
            FontSize = 24,
            SizeFlagsVertical = (SizeFlags)4, // ShrinkCenter
        };
        exportButton.CustomMinimumSize = new Vector2(220f, 64f);
        exportButton.Connect(NClickableControl.SignalName.Released, Callable.From<NClickableControl>(_ =>
        {
            ContentCatalogExportResult result = LocalContentCatalogExporter.RequestExport("settings-button");
            exportButton.ButtonText = result switch
            {
                ContentCatalogExportResult.Exported => LocalModText.Select("已导出", "Exported"),
                ContentCatalogExportResult.Queued => LocalModText.Select("已排队", "Queued"),
                _ => LocalModText.Select("失败", "Failed"),
            };
        }));
        row.AddChild(exportButton);
        return row;
    }

    private void AddToggleRow(VBoxContainer column, string title, string description, Func<bool> getter, Action<bool> setter)
    {
        HBoxContainer row = new();
        row.AddThemeConstantOverride("separation", 28);

        VBoxContainer textColumn = new();
        textColumn.CustomMinimumSize = new Vector2(880f, 0f);
        textColumn.SizeFlagsHorizontal = (SizeFlags)3; // ExpandFill
        textColumn.AddThemeConstantOverride("separation", 2);

        Label titleLabel = CreateLabel(title, 26, new Color(1f, 0.85f, 0.35f));
        titleLabel.HorizontalAlignment = HorizontalAlignment.Left;
        textColumn.AddChild(titleLabel);

        Label descLabel = CreateLabel(description, 19, new Color(0.8f, 0.78f, 0.72f));
        descLabel.HorizontalAlignment = HorizontalAlignment.Left;
        descLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        textColumn.AddChild(descLabel);

        row.AddChild(textColumn);

        LocalWakuuConfigTickbox tickbox = new(getter, setter)
        {
            SizeFlagsVertical = (SizeFlags)4, // ShrinkCenter：勾选框在行内垂直居中
        };
        _firstToggle ??= tickbox;
        row.AddChild(tickbox);

        column.AddChild(row);
    }

    /// <summary>
    /// 「只有说明、右侧不放控件」的信息行（排版抄 <see cref="AddToggleRow"/>）：
    /// 用于**只能在配置文件里改**的项 —— 当前 = 地狱战神的预设卡组（`hellwarDeck*` 四个键），
    /// 设置页负责把"改哪个键 / 什么格式 / 去哪改"讲清楚，不做输入框。
    /// </summary>
    private static void AddInfoRow(VBoxContainer column, string title, string description)
    {
        HBoxContainer row = new();
        row.AddThemeConstantOverride("separation", 28);

        VBoxContainer textColumn = new();
        textColumn.CustomMinimumSize = new Vector2(880f, 0f);
        textColumn.SizeFlagsHorizontal = (SizeFlags)3; // ExpandFill
        textColumn.AddThemeConstantOverride("separation", 2);

        Label titleLabel = CreateLabel(title, 26, new Color(1f, 0.85f, 0.35f));
        titleLabel.HorizontalAlignment = HorizontalAlignment.Left;
        textColumn.AddChild(titleLabel);

        Label descLabel = CreateLabel(description, 19, new Color(0.8f, 0.78f, 0.72f));
        descLabel.HorizontalAlignment = HorizontalAlignment.Left;
        descLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        textColumn.AddChild(descLabel);

        row.AddChild(textColumn);
        column.AddChild(row);
    }

    private static Label CreateLabel(string text, int fontSize, Color color)
    {
        Label label = new()
        {
            Text = text,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        label.AddThemeFontSizeOverride("font_size", fontSize);
        label.AddThemeColorOverride("font_color", color);
        return label;
    }

    private static ColorRect CreateDivider(Color color)
    {
        return new ColorRect
        {
            Color = color,
            CustomMinimumSize = new Vector2(0f, 2f),
        };
    }

    private static Control CreateSpacer(float height)
    {
        return new Control { CustomMinimumSize = new Vector2(0f, height) };
    }
}
