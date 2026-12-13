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
                "开启后勾选为瓦库托管的席位获得【瓦库形态】遗物，并且使下面瓦库托管相关的选项生效。关闭时则是开局发【永久低语耳环】。请尽量不要在同一局内开关此选项，"
                + "否则可能出现一些问题，如瓦库同时有【永久低语耳环】和【瓦库形态】美滋滋地玩无代价5费爽局。",
                "When on, seats flagged as Vakuu get the [Vakuu Form] relic and the autopilot "
                + "options below apply. When off, they start with the [Permanent Whispering "
                + "Earring] instead. Avoid toggling this mid-run: a Vakuu could end up with "
                + "both relics and enjoy unlimited 5-energy turns."),
            () => LocalWakuuAutopilotConfig.UseVakuuForm,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("useVakuuForm", value));
        AddToggleRow(column,
            LocalModText.Select("打光所有手牌", "Play All Cards"),
            LocalModText.Select(
                "瓦库每回合自动打出手牌（上限60张），关闭时上限沿用原版【低语耳环】的13张。",
                "Vakuu plays every playable card each turn (up to 60); when off, the vanilla "
                + "[Whispering Earring] cap of 13 applies."),
            () => LocalWakuuAutopilotConfig.PlayAllCards,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("playAllCards", value));
        AddToggleRow(column,
            LocalModText.Select("全瓦库局：打光后自动结束回合（默认开）", "All-Vakuu Party: Auto End Turn When Done (default ON)"),
            LocalModText.Select(
                "默认开。场上只有托管角色（瓦库、战神、遗分体）活着并且没有结束回合时，它们会在手牌打完0.8秒后自动结束回合。改完立刻生效。关掉需要自己手点结束回合。",
                "On by default. When only autopiloted characters (Vakuu, War Gods, clones) "
                + "are alive and no turn has been ended, they end their turns 0.8s after "
                + "running out of cards. Changes apply immediately; when off you must click "
                + "End Turn yourself."),
            () => LocalWakuuAutopilotConfig.AllVakuuAutoEndTurn,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("allVakuuAutoEndTurn", value));
        AddToggleRow(column,
            LocalModText.Select("瓦库出牌加速（跳过卡牌堆动画）", "Fast Vakuu Plays (Skip Pile Animations)"),
            LocalModText.Select(
                "默认关。瓦库出牌跳过「牌飞向出牌区 + 烟雾特效 + 各牌堆补间」与打出/收尾的两段固定等待（约 0.4~0.65 秒/张），可以直观的减少瓦库打牌需要的时间。",
                "Off by default. Vakuu plays skip the card-fly / smoke / pile tweens and "
                + "two fixed waits (about 0.4-0.65s per card), visibly shortening how long "
                + "Vakuu turns take."),
            () => LocalWakuuAutopilotConfig.FastWakuuPlay,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("fastVakuuPlay", value));
        AddToggleRow(column,
            LocalModText.Select("瓦库出牌走动作队列（默认开）", "Vakuu Plays via Action Queue (default ON)"),
            LocalModText.Select(
                "默认开。让瓦库像原版多人游戏的玩家一样出牌，不会挡住其他瓦库和真人，并且不能像原版自动出牌一样霸道地绕过虚空形态、华丽收场等限制出牌。可能增加瓦库打牌时间。"
                + "关掉变回去。",
                "On by default. Vakuu plays like a vanilla multiplayer player, so it no "
                + "longer blocks other Vakuu or humans, and it can no longer ignore restrictions "
                + "such as Void Form or Grand Finale the way vanilla auto-play does. May "
                + "make Vakuu turns take longer. Off restores the old behavior."),
            () => LocalWakuuAutopilotConfig.WakuuPlayQueue,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("vakuuPlayQueue", value));
        AddToggleRow(column,
            LocalModText.Select("瓦库并发出牌（不互相等，默认开）", "Vakuu Concurrent Plays (No Mutual Waiting; default ON)"),
            LocalModText.Select(
                "默认开。依赖「瓦库出牌走动作队列」。开启后瓦库和真人不用互相等，并且不会显示后台瓦库出牌的部分特效（如铁甲战士烧牌特效）。",
                "On by default. Requires \"Vakuu Plays via Action Queue\". Vakuu and humans "
                + "no longer wait for each other, and some visual effects of background Vakuu "
                + "plays (e.g. Ironclad card-burn VFX) are skipped."),
            () => LocalWakuuAutopilotConfig.WakuuPlayOverlap,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("vakuuPlayOverlap", value));
        AddToggleRow(column,
            LocalModText.Select("后台托管（不切前台）", "Background Autopilot (No Camera Switch)"),
            LocalModText.Select(
                "瓦库出牌不会强制切过去，全程后台。",
                "Vakuu plays never force the camera onto them; everything happens in the "
                + "background."),
            () => LocalWakuuAutopilotConfig.BackgroundMode,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("backgroundMode", value));
        column.AddChild(CreateViewModeRow(
            LocalModText.Select("瓦库托管视角", "Vakuu View Mode"),
            LocalModText.Select(
                "依赖「后台托管（不切前台）」。分成三个档位：「不跟随」：不会自动切换到瓦库，除非瓦库卡住了。「仅关键节点」：瓦库回合开始时切过去，1秒后切回来。"
                + "「全程跟随」：一直跟随。",
                "Requires \"Background Autopilot\". Three modes: Never: never switches to "
                + "a Vakuu unless it gets stuck. Key Moments Only: switches at the start "
                + "of a Vakuu turn and back after 1s. Always Follow: follows the Vakuu all "
                + "the time.")));
        column.AddChild(CreateBrainModeRow(
            LocalModText.Select("战斗决策大脑", "Combat Decision Brain"),
            LocalModText.Select(
                "瓦库打牌打法。「启发式」：一直选最左边那个，和原版差不多。「评分」：给每张牌打分再选，一般优先打能力牌/0 费/能击杀敌人/该补格挡的牌，最后打X费牌，"
                + "会集火残血的敌人，需要选队友时优先选真人。「自动探测」：还没做，现在选这个等于启发式",
                "How Vakuu plays. Heuristic: always takes the leftmost card, close to vanilla."
                + " Scored: scores each card and picks the best, usually preferring Powers "
                + "/ 0-cost / lethal / needed block, saving X-cost cards for last, focusing "
                + "low-HP enemies, and buffing humans first. Auto: not implemented yet; same "
                + "as Heuristic.")));
        AddToggleRow(column,
            LocalModText.Select("压制原版低语耳环", "Suppress Vanilla Earring"),
            LocalModText.Select(
                "有【瓦库形态】时原版的【低语耳环】不会触发自动出牌，保留+1能量功能。",
                "While holding [Vakuu Form], the vanilla [Whispering Earring] no longer "
                + "triggers auto-play and only keeps its +1 energy."),
            () => LocalWakuuAutopilotConfig.SuppressVanillaEarring,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("suppressVanillaEarring", value));
        AddToggleRow(column,
            LocalModText.Select("防止瓦库形态丢失", "Keep Vakuu Form Secure"),
            LocalModText.Select(
                "默认开。【瓦库形态】被删掉后自动补发，不补发瓦库就死了。关掉=放着不管，死了就死了",
                "On by default. If [Vakuu Form] is removed, it is re-issued automatically;"
                + " without it the Vakuu stops working. Off = leave it alone."),
            () => LocalWakuuAutopilotConfig.KeepWakuuFormRelic,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("keepVakuuFormRelic", value));

        column.AddChild(CreateSpacer(8));

        AddToggleRow(column,
            LocalModText.Select("火堆自动选择", "Auto-Choose at Rest Sites"),
            LocalModText.Select(
                "开启后瓦库会在火堆自动选。优先级：有人血量少于50%→回血，否则：进化 > 克隆(牌库里带克隆的牌越多越降档) > 孵化 > 点燃 > 举重 "
                + "> 烹饪(有≥2张垃圾) > 挖掘 > 恢复宠物 > 锻造 > 睡觉/愈合；有帐篷就全选了。锻造可以识别灼热攻击这种无限升级的牌，不会因为已经升级过就跳过它。",
                "When on, the Vakuu picks for you at rest sites. Priority: heal if anyone "
                + "is below 50% HP; otherwise Evolve > Clone (demoted as more Clone cards "
                + "pile up) > Hatch > Kindle > Lift > Cook (with 2+ junk cards) > Dig > Restore "
                + "pet > Smith > sleep/mend. With a multi-pick tent it takes everything. "
                + "Smith still picks repeatable upgrades such as Searing Blow after they "
                + "were upgraded."),
            () => LocalWakuuAutopilotConfig.AutoRestChoice,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("autoRestChoice", value));
        AddToggleRow(column,
            LocalModText.Select("火堆净化（瓦库四功能）", "Purify at Rest Sites (Wakuu Feature)"),
            LocalModText.Select(
                "默认开。开启后真人可以在休息处删除一个瓦库的牌（每次最多5张）。",
                "On by default. At rest sites the human can remove cards from a Vakuu's "
                + "deck (up to 5 per use)."),
            () => LocalWakuuAutopilotConfig.PurifyWakuu,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("purifyVakuu", value));
        AddToggleRow(column,
            LocalModText.Select("战斗联合（瓦库四功能）", "Unite in Combat (Wakuu Feature)"),
            LocalModText.Select(
                "默认关。开启后战斗中多出「我们联合」按钮，点击后复制自己卡组一张牌给指定一个瓦库到手牌，再从一个瓦库卡组复制一张牌到自己手牌。每场战斗一次",
                "Off by default. Adds a \"Unite\" button in combat: copy one card from your "
                + "deck into a chosen Vakuu's hand, then copy one card from a Vakuu's deck "
                + "into your hand. Once per combat."),
            () => LocalWakuuAutopilotConfig.UniteVakuu,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("uniteVakuu", value));
        AddToggleRow(column,
            LocalModText.Select("火堆炼化（瓦库四功能）", "Refine at Rest Sites (Wakuu Feature)"),
            LocalModText.Select(
                "默认关。开启后真人可以在休息处炼化一个瓦库，选若干张牌，拿若干件遗物（不能拿【永久低语耳环】和【瓦库形态】），拿任意瓶药水，按比例收编它的血量与血上限。"
                + "瓦库死了也可以敲牌什么的，要是有机会给瓦库加血上限还可以让瓦库复活。",
                "Off by default. At rest sites the human can refine a Vakuu: take some "
                + "of its cards, some relics (the [Permanent Whispering Earring] and [Vakuu "
                + "Form] are excluded) and any potions, and absorb a share of its HP and "
                + "Max HP. A dead Vakuu can still be smithed, and if its Max HP is restored "
                + "it can come back."),
            () => LocalWakuuAutopilotConfig.RefineVakuu,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("refineVakuu", value));
        column.AddChild(CreateCycleRow(
            LocalModText.Select("炼化 · 收编血量比例", "Refine · Absorbed HP Ratio"),
            LocalModText.Select(
                "炼化时从瓦库身上收编多少血量与血上限（基数是它的血上限）。三档：全部（100%）→ 一半（50%）→ 四分之一（25%）。默认四分之一。依赖「火堆炼化」",
                "How much HP and Max HP to absorb from the Vakuu when refining (based on "
                + "its Max HP). Three tiers: All (100%) -> Half (50%) -> Quarter (25%). Default "
                + "Quarter. Requires \"Refine at Rest Sites\"."),
            "refineHpRatio",
            () => LocalWakuuAutopilotConfig.RefineHpRatio,
            NextRefineHpRatio,
            GetRefineHpRatioDisplayText));
        column.AddChild(CreateCycleRow(
            LocalModText.Select("炼化 · 卡牌张数上限", "Refine · Card Limit"),
            LocalModText.Select(
                "炼化瓦库能拿多少牌。三档：不限（可拿全部）→ 20 张 → 5 张。默认 5 张。依赖「火堆炼化」和「炼化时收编瓦库的牌与遗物」",
                "How many cards you may take from the Vakuu when refining. Three tiers:"
                + " Unlimited -> 20 -> 5. Default 5. Requires \"Refine at Rest Sites\" and "
                + "\"Refine: Take the Vakuu's Cards & Relics\"."),
            "refineCardLimit",
            () => LocalWakuuAutopilotConfig.RefineCardLimit,
            NextRefineCardLimit,
            GetRefineCardLimitDisplayText));
        column.AddChild(CreateCycleRow(
            LocalModText.Select("炼化 · 遗物件数上限", "Refine · Relic Limit"),
            LocalModText.Select(
                "炼化时最多能从瓦库身上拿走几件遗物。四档：不限（可全拿）→ 5 件 → 3 件 → 1 件。默认 3 件。依赖「火堆炼化」和「炼化时收编瓦库的牌与遗物」",
                "How many relics you may take from the Vakuu when refining. Four tiers:"
                + " Unlimited -> 5 -> 3 -> 1. Default 3. Requires \"Refine at Rest Sites\" "
                + "and \"Refine: Take the Vakuu's Cards & Relics\"."),
            "refineRelicLimit",
            () => LocalWakuuAutopilotConfig.RefineRelicLimit,
            NextRefineRelicLimit,
            GetRefineRelicLimitDisplayText));
        AddToggleRow(column,
            LocalModText.Select("炼化时收编瓦库的牌与遗物（默认开）", "Refine · Take the Vakuu's Cards & Relics (default ON)"),
            LocalModText.Select(
                "默认开。开启后炼化瓦库才能拿牌和遗物，不然只能生吃。",
                "On by default. Only when on can refining take cards and relics; otherwise "
                + "you just absorb its HP."),
            () => LocalWakuuAutopilotConfig.RefineTakeVakuuAssets,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("refineTakeVakuuAssets", value));
        AddToggleRow(column,
            LocalModText.Select("炼化时收编瓦库的药水（默认开）", "Refine · Take the Vakuu's Potions (default ON)"),
            LocalModText.Select(
                "默认开。开启后炼化瓦库可以拿走瓦库的药水，但是如果拿了药水，没拿的也会消失。",
                "On by default. Refining can take the Vakuu's potions; the ones you leave "
                + "behind are destroyed."),
            () => LocalWakuuAutopilotConfig.RefineTakeVakuuPotions,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("refineTakeVakuuPotions", value));
        AddToggleRow(column,
            LocalModText.Select("瓦库的爹（瓦库四功能）", "Vakuu's Daddy (Wakuu Feature)"),
            LocalModText.Select(
                "默认开。开启后开局给真人发遗物【瓦库的爹】：每场战斗开始时获得【我挡】【你攻】【合体】各一张（0费抽1技能牌，升级后加保留）.【我挡】：选一个队友给它挡伤害，"
                + "但到你身上只有一半伤害；【你攻】选一个敌人，本回合所有托管角色（瓦库、战神、遗分体）优先攻击它；【合体】选一个托管角色（瓦库、战神、遗分体）"
                + "，它的手牌与能量归你，本回合你抽牌/弃牌在双方的抽牌堆与弃牌堆之间随机。",
                "On by default. Human seats start with [Vakuu's Daddy]: each combat gives "
                + "one [I Block], [You Attack] and [Merge] (0-cost draw-1 skills; gain Retain "
                + "when upgraded). [I Block]: an ally's attack damage is redirected to you,"
                + " halved. [You Attack]: all autopiloted characters (Vakuu, War Gods, clones) "
                + "focus the chosen enemy this turn. [Merge]: a chosen autopiloted character's "
                + "hand and energy become yours, and this turn your draws/discards randomly "
                + "use either side's piles."),
            () => LocalWakuuAutopilotConfig.VakuuDaddy,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("vakuuDaddy", value));
        AddToggleRow(column,
            LocalModText.Select("地狱战神（瓦库四功能）", "War God Summon"),
            LocalModText.Select(
                "默认关。开启后开局给真人发遗物【地狱耳环】，休息处多出【分裂精神】可以加计数。每场战斗每个回合可以花计数召唤「战神」（临时玩家，瓦库代打，没有战斗奖励）"
                + "，召唤的那个回合有无实体但是不会打牌。在下一个回合才开始打牌并且给你挡伤害。有四个档位（普通 1 / 罕见 2 / 稀有 3 / 先古 4 "
                + "计数，有各自的预设卡组和遗物，可以用附带的工具自己搓想要的预设。兼容一般的mod角色和卡牌和遗物）。有12个计数后可以开2个大招：【无尽战神】随机召唤战神直到栏位填满；"
                + "【终极九连环】召唤9个先古战神但是永久扣计数上限。战神死了可以消耗相应档位的计数复活。出自《海虎》",
                "Off by default. Human seats start with the [Hell Earring]; rest sites "
                + "gain [Split Spirit] to add charges. Each combat turn you may spend charges "
                + "to summon a War God (a temporary player, autopiloted by Vakuu, no combat "
                + "rewards). It has Intangible on the summon turn but does not play cards;"
                + " it starts playing and blocking for you next turn. Four tiers (Common "
                + "1 / Rare 2 / Epic 3 / Ancient 4 charges, each with its own preset deck "
                + "and relics; use the bundled tool to build your own, compatible with most "
                + "mod characters, cards and relics). At 12 charges two ultimates unlock:"
                + " [Endless War Gods] fills every free seat with random War Gods; [Ultimate "
                + "Nine-Chain] summons 9 Ancient War Gods but permanently lowers your charge "
                + "cap. Dead War Gods can be revived for the same tier's cost. From the Hong "
                + "Kong comic \"Sea Tiger\"."),
            () => LocalWakuuAutopilotConfig.HellwarGod,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("hellwarGod", value));
        AddToggleRow(column,
            LocalModText.Select("至今犹存的四权之神（死亡爆 4 个分身）", "Four Elements The Great Enemy (split into 4 clones on death)"),
            LocalModText.Select(
                "默认关。开启后开局给真人发遗物【至今犹存的四权之神】（计数初始1，上限3），被打死后消耗1计数回20%血，获得1无实体，爆4个遗分体（临时玩家。"
                + "瓦库代打。没有战斗奖励。档位不够就不召唤。重复召唤会给遗分体回满血），召唤的那个回合有无实体但是不会打牌。在下一个回合才开始打牌并且给你挡伤害。"
                + "每次用【至今犹存的四权之神】复活都要在 心灵腐化 / 懒惰 / 衰朽 里选一个代价（同一场战斗不能重复选）。也可以用【血量召唤】按钮每场战斗一次不消耗计数主动分出分身，"
                + "但是需要扣当前生命的一半（向下取整、至少留1血）。遗分体继承你的第一个遗物。每个遗分体都有各自的专属buff：【喜】每个回合塞一张【喜悦】；"
                + "【怒】打人2倍伤害被打也2倍伤害；【哀】变一张手牌为【悲伤】；【乐】4层再生。战斗结束时，存活的分身剩余的血的1/4会还给你。休息处可以用选项【逆光】加1计数，"
                + "可以用【听（地球国家）元首演讲】提升分身血上限（比例1/6 → 1/3 → 1/2 → 2/3）。出自《FGO》（Fabulous Gorgeous "
                + "Olgamally）",
                "Off by default. Human seats start with [Four Elements The Great Enemy] "
                + "(1 charge, max 3). When killed, spend 1 charge to heal to 20% HP, gain "
                + "1 Intangible and split into 4 clones (temporary players, autopiloted by "
                + "Vakuu, no combat rewards; skipped if there are not enough free seats; "
                + "summoning again restores dead clones to full HP). They have Intangible "
                + "on the summon turn but do not play cards; they start playing and blocking "
                + "for you next turn. Every revival also costs one of Mind Rot / Sloth / "
                + "Waste Away (cannot repeat within the same combat). You can also press "
                + "[Summon (HP)] once per combat to split without spending a charge, at the "
                + "cost of half your current HP (rounded down, at least 1 HP left). Clones "
                + "inherit your first relic. Each clone carries one power: Joy adds a [Joy] "
                + "to hand each turn; Wrath deals and takes double damage; Sorrow transforms "
                + "one card in hand into [Sadness]; Music grants 4 Regen. At combat end, "
                + "a quarter of the surviving clones' remaining HP is returned to you. At "
                + "rest sites, [Backlight] adds 1 charge and [Hear the (Earth Nation's) President] "
                + "raises clone max HP (1/6 -> 1/3 -> 1/2 -> 2/3). From FGO (Fabulous Gorgeous "
                + "Olgamally)."),
            () => LocalWakuuAutopilotConfig.FourElements,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("fourElements", value));
        column.AddChild(CreateCycleRow(
            LocalModText.Select("地狱战神 · 【分裂精神】扣血档位", "War God Summon · Split Spirit HP Cost"),
            LocalModText.Select(
                "调整【分裂精神】消耗的当前血量的百分比（向下取整，不会死）。四个档位：不扣血（0%）→10%→15%→20%（默认）。依赖「地狱战神」",
                "Adjusts the percentage of current HP spent by [Split Spirit] (rounded "
                + "down; never lethal). Four tiers: no cost (0%) -> 10% -> 15% -> 20% (default)."
                + " Requires \"War God Summon\"."),
            "hellwarSplitHpRatio",
            () => LocalWakuuAutopilotConfig.HellwarSplitHpRatio,
            NextHellwarSplitHpRatio,
            GetHellwarSplitHpRatioDisplayText));
        AddToggleRow(column,
            LocalModText.Select("地狱战神 · 【分裂精神】不占用整次休息（默认开）", "War God Summon · Split Spirit Doesn't Use the Whole Rest (default ON)"),
            LocalModText.Select(
                "默认开。开启后用了【分裂精神】还可以在休息处干别的，但是需要先用【分裂精神】。关了就占用整个休息。依赖「地狱战神」",
                "On by default. After using [Split Spirit] you can still do something else "
                + "at the rest site, but [Split Spirit] must be used first. Off makes it "
                + "use the whole rest. Requires \"War God Summon\"."),
            () => LocalWakuuAutopilotConfig.HellwarSplitFree,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("hellwarSplitFree", value));
        AddToggleRow(column,
            LocalModText.Select("地狱战神 · 每进入新的一幕自动获得计数（默认开）", "War God Summon · Gain Charges Each New Act (default ON)"),
            LocalModText.Select(
                "默认开。开启后每进入新的一幕（包括第一幕）就给【地狱耳环】加一次计数。会很爽。同一幕只发一次。依赖「地狱战神」",
                "On by default. Each new act (including act 1) adds one charge to the [Hell "
                + "Earring]. Feels great. Only once per act. Requires \"War God Summon\"."),
            () => LocalWakuuAutopilotConfig.HellwarActGain,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("hellwarActGain", value));
        column.AddChild(CreateCycleRow(
            LocalModText.Select("地狱战神 · 每幕自动获得的计数数量", "War God Summon · Charges per Act"),
            LocalModText.Select(
                "进入每一幕时获得计数数量，三个档位：1个→2个→3个（默认）。依赖「地狱战神 · 每进入新的一幕自动获得计数」",
                "Charges gained when entering each act. Three tiers: 1 -> 2 -> 3 (default)."
                + " Requires \"War God Summon - Gain Charges Each New Act\"."),
            "hellwarActGainAmount",
            () => LocalWakuuAutopilotConfig.HellwarActGainAmount,
            NextHellwarActGainAmount,
            GetHellwarActGainDisplayText));
        AddToggleRow(column,
            LocalModText.Select(
                "地狱战神 · 【无尽战神】可能开出先古（默认关）",
                "War God Summon · Endless War Gods may roll Ancient (default OFF)"),
            LocalModText.Select(
                "默认关。开启后【无尽战神】可能开出先古战神，不开只能开出普通、罕见、稀有。",
                "Off by default. When on, [Endless War Gods] can roll Ancient War Gods;"
                + " when off it only rolls Common / Rare / Epic."),
            () => LocalWakuuAutopilotConfig.HellwarEndlessAncient,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("hellwarEndlessAncient", value));
        AddInfoRow(column,
            LocalModText.Select("地狱战神 · 战神的预设卡组（改配置文件）", "War God Summon · War God Preset Decks (edit the config file)"),
            LocalModText.Select(
                "可以在配置文件改战神预设。路径：%APPDATA%\\SlayTheSpire2\\hellwar_presets.json（推荐）。一条预设=档位+角色皮+卡组+遗物+额外血上限+是否“默认”；"
                + "一套可挂多档； 同 id 会整条覆盖内置那套（不会重复出现）；召唤时在“选角色预设”里作为一行列出。另一个路径：%APPDATA%\\SlayTheSpire2\\vakuu_autopilot."
                + "json 的四个键：只改该档「内置默认」那一行的卡组（兜底，只能手改 json）：hellwarDeckCommon（普通档；空 = 不替换 "
                + "= 角色初始卡组 + 初始遗物）、hellwarDeckRare（罕见档，「内置默认」那行是静默猎手皮）、hellwarDeckEpic（稀有档，"
                + "「内置默认」那行是铁甲战士皮）、hellwarDeckAncient（先古档，「内置默认」那行是储君皮，额外 +25 血上限），留空 = 改用该档硬编码的 "
                + "14 张内置卡组（普通档 = 不替换）。只要某套预设自己写了 deck（内置那 21 套都写了），这四个键对它完全不生效。不过比起这个，用附带的工具搓会比较好吧？",
                "War God presets can be edited in config: %APPDATA%\\SlayTheSpire2\\hellwar_presets."
                + "json (recommended). One preset = tier + character skin + deck + relics "
                + "+ bonus Max HP + whether it is \"default\"; one set may serve several tiers;"
                + " the same id fully overrides the built-in entry; each preset is listed "
                + "as one row in the summon preset picker. Alternatively, the four keys in "
                + "%APPDATA%\\SlayTheSpire2\\vakuu_autopilot.json change only the built-in "
                + "default row of each tier (hand-edit fallback): hellwarDeckCommon (Common;"
                + " empty = no override = starting deck + starting relic), hellwarDeckRare "
                + "(Rare; the built-in default uses the Silent skin), hellwarDeckEpic (Epic;"
                + " the built-in default uses the Ironclad skin), hellwarDeckAncient (Ancient;"
                + " the built-in default uses the Regent skin and +25 Max HP). Empty = the "
                + "hard-coded 14-card deck for that tier (Common = no override). These four "
                + "keys do nothing for any preset that defines its own deck (all 21 built-in "
                + "sets do). Better yet, use the bundled tool to build presets."));
        column.AddChild(CreateExportContentCatalogRow(
            LocalModText.Select(
                "地狱战神 · 导出内容目录（给预设构筑器用）",
                "War God Summon · Export Content Catalog (for the preset builder)"),
            LocalModText.Select(
                "点击导出你的全部卡牌/遗物/角色（包括mod）成%APPDATA%\\SlayTheSpire2\\content_catalog.json，用于外部工具搓战神预设。"
                + "如果安装/卸载mod或者游戏需要重新导出。",
                "Exports all your cards / relics / characters (including mods) to %APPDATA%\\SlayTheSpire2\\content_catalog."
                + "json for the external War God preset builder. Export again after installing/removing "
                + "mods or updating the game.")));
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
                "默认开。让瓦库托管按照药水规则表自动喝药：血液/再生低血自用；果汁直接喝；混沌药水填空位；力量等增益与火焰等攻击类精英/Boss战首回合；格挡/免伤类回合结束前按敌方意图伤害兜底；"
                + "能量/迅捷/异蛇剩能量补牌；灰水/赌徒等定向消耗坏牌；故障机器人/储君/亡灵契约师/铁甲战士专属药水自动给对应队友，复制/超巨化优先给真人；"
                + "污浊药水只在商人投掷；mod 药水普通战斗随机回合消耗。身上有【白兽雕像】/【娇嫩蕨草】/【石化蟾蜍】时，会忽略条件、按稀有度从低到高额外用掉药水来腾空药水栏："
                + "白兽雕像=留出 1 个空栏（战斗结束必定掉药水）；娇嫩蕨草=尽量清空 普通/罕见（战斗开始会填满空栏）；石化蟾蜍=只用 普通 留出 1 个空栏（战斗开始发一瓶药水石头）"
                + "。事件药水 / 药水石头 / 瓶中精灵等自动生效药水不参与。",
                "On by default. Vakuu follows the potion rule table automatically: healing "
                + "potions at low HP; Juice drunk immediately; Chaos fills an empty slot;"
                + " Strength-type buffs and Fire-type attacks on elite/boss first turns; "
                + "Block/mitigation as a turn-end fallback based on enemy intent; Energy/Celerity/Isonade "
                + "to keep drawing; Greywater/Gambler to discard bad cards; class potions "
                + "handed to the matching teammate, Duplication/Gigantification to humans "
                + "first; Dirty Water only at the merchant; mod potions on random turns in "
                + "normal combat. With [White Beast Statue] / [Delicate Frond] / [Petrified "
                + "Toad], extra potions are used regardless of conditions, lowest rarity "
                + "first, to free slots: Statue = keep 1 slot open (guaranteed drop after "
                + "combat); Frond = dump as many common/uncommon as possible (refills empty "
                + "slots at combat start); Toad = common only, keep 1 slot open (grants a "
                + "potion-shaped rock at combat start). Event potions, the rock, and auto-trigger "
                + "potions such as Fairy in a Bottle are never used."),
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
                "默认中卡组。中卡组：三张的抓取率都不达标就跳过（奖励留给真人可以自己点），卡组 ≥40 张时要求再抬一档，前三次卡牌奖励一律抓。小卡组：同样的规则，"
                + "但牌组到30张就开始收紧，抓取率门槛比中卡组更严。大卡组（原版大盘）：永不跳过卡牌奖励，且删牌只删 诅咒/状态/打击/防御。二、三层会自动提高抓取率要求："
                + "中卡组 20% / 30% / 40%，小卡组 30% / 40% / 50%。有【浮木】时三张都不达标会重掷，有【佩尔之翼】会献祭。",
                "Default: Normal. Normal: skip the reward when none of the three reaches "
                + "the pick-rate bar (it stays for you to click), raise the bar at 40 cards,"
                + " and always take the first three card rewards. Small: same rules but the "
                + "deck bar starts at 30 cards and is stricter. Big (vanilla-style): never "
                + "skip a card reward, and removal only targets Curses/Status/Strike/Defend."
                + " The bar rises by act: Normal 20% / 30% / 40%, Small 30% / 40% / 50%. "
                + "With [Driftwood], reroll below-bar rewards; with [Pael's Wing], sacrifice "
                + "them."),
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
                "瓦库自动领取药水奖励，没有空位会自动扔掉稀有度低的药水。鲜血药水不会直接扔而是直接喝掉。",
                "Vakuu auto-claims potion rewards and discards the lowest-rarity potion "
                + "when the belt is full. Blood potions are drunk instead of discarded."),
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
                "默认开。开启后瓦库抓牌和事件选项会参考「皮皮军师: SkadaHelper」的社区大数据（卡牌：对应幕的选取率 + 拿了之后的胜率增益；事件选项："
                + "胜率最高）。未装该 mod、查无数据或样本量不足时，静默回退到原来的最左/事件选项策略，行为与关闭时完全一致。",
                "On by default. Vakuu card rewards and event options prefer \"SkadaHelper\" "
                + "community data (cards: act pick rate + win-rate gain when taken; events:"
                + " highest win rate). Without the mod, data, or enough samples it silently "
                + "falls back to the old leftmost / event strategy, identical to being off."),
            () => LocalWakuuAutopilotConfig.SkadaAssist,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("skadaAssist", value));
        AddToggleRow(column,
            LocalModText.Select("智能选牌优先级", "Smart Card Pick Priority"),
            LocalModText.Select(
                "默认开。开启后瓦库删牌、变化牌会看优先级表：删除优先 诅咒→状态→打击→基础防御→其余→任务牌最后（不包括【愧疚】：它会自己删自己，排在打击/防御之后）"
                + "；变化优先变掉打击/防御并避开诅咒/状态/任务。关闭或场景未知时维持原选牌策略，行为与关闭时完全一致。",
                "On by default. Event deck-removal and transform picks follow a priority "
                + "table: removal prefers Curse > Status > Strike > basic Defend > rest > "
                + "Quest last ([Guilty] removes itself, so it ranks after Strike/Defend);"
                + " transform prefers Strikes/Defends and avoids Curses/Status/Quests. Off "
                + "or unknown scenario keeps the old strategy, identical to being off."),
            () => LocalWakuuAutopilotConfig.SmartPick,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("smartPick", value));
        AddToggleRow(column,
            LocalModText.Select("附魔智能选牌", "Smart Enchant Pick"),
            LocalModText.Select(
                "默认开。开启后瓦库附魔选牌按照规则选（例如：伶俐/墨影/灵巧选费用最低的牌，腐化/本能选伤害最高的攻击牌，注能选能抽 3 张以上的技能牌，克隆按是否持有不休陀螺走两套优先级）"
                + "。关闭后回到原来的选牌策略。",
                "On by default. Vakuu enchant picks follow the rule table (e.g. Sly/Ink/Swift "
                + "picks the cheapest card; Corrupt/Instinct picks the highest-damage attack;"
                + " Infuse picks a skill that draws 3+; Clone uses two priority sets depending "
                + "on whether you hold the Never-Tire Spinning Top). Off returns to the old "
                + "pick strategy."),
            () => LocalWakuuAutopilotConfig.SmartEnchant,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("smartEnchant", value));
        AddToggleRow(column,
            LocalModText.Select("个人偏好记录", "Personal Preference Recorder"),
            LocalModText.Select(
                "默认开。记录真人选的卡牌奖励和事件选项，写入personal_stats.json，供「个人统计决策辅助」使用。只记录打完的局，没打完或者放弃了的不算。",
                "On by default. Records the card rewards and event options you pick into "
                + "personal_stats.json for \"Personal Stats Assist\". Only finished runs count;"
                + " unfinished or abandoned runs do not."),
            () => LocalWakuuAutopilotConfig.PersonalRecorder,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("personalRecorder", value));
        AddToggleRow(column,
            LocalModText.Select("个人统计决策辅助", "Personal Stats Assist"),
            LocalModText.Select(
                "默认开。开启后瓦库抓牌和事件选项会参考你自己打出的个人统计（多人局优先参考多人局数据）：事件选项按你的选择率+ 胜率综合选取，选牌按抓取率 "
                + "+ 拿了之后的胜率增益。个人样本不足或无倾向时回退社区统计与默认策略。支持mod卡。",
                "On by default. Vakuu card rewards and event options prefer your own stats "
                + "(multiplayer data first in multiplayer): events by your choose rate + "
                + "win rate, cards by take rate + win-rate gain. Falls back to community "
                + "stats and the default strategy with too few samples. Mod cards are supported."),
            () => LocalWakuuAutopilotConfig.PersonalAssist,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("personalAssist", value));
        column.AddChild(CreatePersonalTierRow(
            LocalModText.Select("个人统计偏好档位", "Personal Stats Tier"),
            LocalModText.Select(
                "用个人统计做决策时怎么查表。角色优先：先看本角色抓牌数据，不足再放宽（默认）；总量优先：角色样本不足时看所有角色抓这张牌的数据；只看角色：绝不用其他角色的数据兜底（适合角色专属牌）"
                + "。影响瓦库卡牌奖励与事件选项两条决策链。",
                "How your personal stats are sliced when deciding. Character First: that "
                + "character first, then relax (default); Volume First: trust cross-character "
                + "totals when the character sample is short; Character Only: never use other "
                + "characters' data (for character-specific cards). Affects both card rewards "
                + "and event options.")));
        AddToggleRow(column,
            LocalModText.Select("商店自动买卡", "Auto-Buy at Shop"),
            LocalModText.Select(
                "默认开。开启后商店切到瓦库视角自动买东西。购买卡牌时买「社区统计胜率 ≥ 20% 且付完仍保留 ≥ 50 金币」的卡。是下面几个选项的总开关，",
                "On by default. Opens the shop from the Vakuu's view and buys automatically."
                + " Buys cards with community win rate >= 20% that leave >= 50 gold. This "
                + "is the master switch for the options below."),
            () => LocalWakuuAutopilotConfig.ShopAssist,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("shopAssist", value));
        AddToggleRow(column,
            LocalModText.Select("商店买卡·无统计数据也买", "Shop: Buy Without Stats Too"),
            LocalModText.Select(
                "默认开。开启后瓦库可以买没有统计数据的牌。依赖「商店自动买卡」。",
                "On by default. Vakuu may also buy cards without stats data. Requires \"Auto-Buy "
                + "at Shop\"."),
            () => LocalWakuuAutopilotConfig.ShopAssistBuyNoData,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("shopAssistBuyNoData", value));
        AddToggleRow(column,
            LocalModText.Select("商店自动买遗物", "Auto-Buy Relics at Shop"),
            LocalModText.Select(
                "默认开。目前没有商店购买统计所以瓦库买得起并且能留50金币就买。依赖「商店自动买卡」。",
                "On by default. There are no shop-purchase stats, so Vakuu buys any relic "
                + "it can afford while keeping 50 gold. Requires \"Auto-Buy at Shop\"."),
            () => LocalWakuuAutopilotConfig.ShopAssistBuyRelics,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("shopAssistBuyRelics", value));
        AddToggleRow(column,
            LocalModText.Select("商店自动买药水", "Auto-Buy Potions at Shop"),
            LocalModText.Select(
                "默认开。目前没有商店购买统计所以瓦库买得起并且能留50金币并且药水栏有位置就买，依赖「商店自动买卡」。",
                "On by default. No shop-purchase stats, so Vakuu buys potions it can afford "
                + "while keeping 50 gold and having a free slot. Requires \"Auto-Buy at Shop\"."),
            () => LocalWakuuAutopilotConfig.ShopAssistBuyPotions,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("shopAssistBuyPotions", value));
        AddToggleRow(column,
            LocalModText.Select("商店自动删牌", "Auto Card Removal at Shop"),
            LocalModText.Select(
                "默认开，金币够多时瓦库在商店自动买删牌。开启「智能选牌优先级」时自动删牌才会按删牌优先级选。依赖「商店自动买卡」。",
                "On by default. When gold allows, Vakuu buys the card-removal service. "
                + "Removal priority only applies when \"Smart Card Pick Priority\" is on. Requires "
                + "\"Auto-Buy at Shop\"."),
            () => LocalWakuuAutopilotConfig.ShopAssistBuyRemoval,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("shopAssistBuyRemoval", value));
        AddToggleRow(column,
            LocalModText.Select("极速模式商店自动购买", "Blitz Shop Auto-Buy"),
            LocalModText.Select(
                "默认开。开启后进店即替所有瓦库形态席位按填好的规则表买满次数：低血先回满（商店后面必是精英）→ 次数不够时用「诅咒选择」补 → 卡牌奖励类 "
                + "→ 遗物 → 升级稀有卡 → 删牌 → 升级/附魔/变化 → 药水；次数用不完时允许用非诅咒档填满。需要「奖励自动领取」的三个开关保持开启（否则会弹奖励屏需要真人手点）"
                + "。",
                "On by default. On entering the shop, every Vakuu seat buys up to the limit "
                + "following the rule table: heal to full when low (an elite follows the "
                + "shop) -> fill missing picks with the curse option -> card rewards -> relics "
                + "-> upgrade a rare card -> removal -> upgrade/enchant/transform -> potions;"
                + " leftover picks go to non-cursed entries. Keep the three reward auto-claim "
                + "switches on (otherwise reward screens wait for a human click)."),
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
                "效果类选牌（开局遗物二选一、从手牌选 N 张、事件附魔/升级/变化选牌等）取哪张。默认最后；稀有度最高优先选 先古/稀有。",
                "Which card to take for effect picks (starting relic choice, choose N from "
                + "hand, event enchant/upgrade/transform, etc.). Default Last; Highest Rarity "
                + "prefers Ancient/Rare."),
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
                "默认关。开启后每个角色战斗卡牌奖励加一个其他角色（不包括本场战斗没有人选的角色）的卡牌奖励。",
                "Off by default. Each character's combat card reward also offers cards "
                + "from other characters (excluding characters nobody picked this run)."),
            () => LocalWakuuAutopilotConfig.ExtraCrossCharacterCardReward,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("extraCrossCharacterCardReward", value));
        AddToggleRow(column,
            LocalModText.Select("小键盘快速切人（默认开）", "Numpad Quick Switch (default ON)"),
            LocalModText.Select(
                "默认开。局内按小键盘 1~9、/、*、- 直接切到第 1~12 号本地席位。没有小键盘就很抱歉了，因为大键盘的数字已经被游戏自己用了。",
                "On by default. In a run, NUMPAD 1-9, /, *, - jump to local seats 1-12."
                + " Sorry if you have no numpad: the main-keyboard digits are already used "
                + "by the game."),
            () => LocalWakuuAutopilotConfig.SeatHotkeySwitch,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("seatHotkeySwitch", value));
        // 2026-12-01（候选-5 可改键第一步）：只做「切人」两个动作，改过的动作写进
        // 独立的 dual_role_adventure_controls.json；没改过的动作继续走旧版写死的键位。
        column.AddChild(CreateHotkeyRow(
            ControlAction.SwitchNext,
            LocalModText.Select("快捷键：切到下一位", "Hotkey: Switch Next"),
            LocalModText.Select(
                "默认 Tab / ] / R / /（局内外都生效）。点「改为…」后按下一个键即绑定；按 Esc 或 30 秒不按自动放弃。改过之后只认这一个组合（旧别名全部失效）"
                + "，想回退点「恢复默认」。",
                "Defaults to Tab / ] / R / / (in and out of runs). Click \"Rebind...\" then "
                + "press a key; Esc or 30s idle cancels. After rebinding only that combo "
                + "works (old aliases stop); click \"Reset\" to revert.")));
        column.AddChild(CreateHotkeyRow(
            ControlAction.SwitchPrevious,
            LocalModText.Select("快捷键：切到上一位", "Hotkey: Switch Previous"),
            LocalModText.Select(
                "默认 Shift+Tab / [ / T。点「改为…」后按下一个键即绑定；按 Esc 或 30 秒不按自动放弃；与「切到下一位」绑同一组合会被拒绝（会互相抢）。",
                "Defaults to Shift+Tab / [ / T. Same rebinding flow; Esc or 30s idle cancels;"
                + " binding the same combo as \"Switch Next\" is rejected (they would conflict).")));
        column.AddChild(CreateHotkeyRow(
            ControlAction.ToggleGhostHands,
            LocalModText.Select("快捷键：开关幽灵手牌", "Hotkey: Toggle Ghost Hands"),
            LocalModText.Select(
                "默认 F8（局内外都生效）。幽灵手牌 = 显示其他席位手牌，用来看队友有什么牌。点「改为…」后按下一个键即绑定；按 Esc 或 30 秒不按自动放弃；"
                + "Ctrl+方向键微调窗口位置不受这里影响。",
                "Defaults to F8 (in and out of runs). Ghost hands shows the other seats' "
                + "hands so you can see what teammates hold. Same rebinding flow; Ctrl+arrows "
                + "still nudge the window.")));
        column.AddChild(CreateHotkeyRow(
            ControlAction.ForceEndTurn,
            LocalModText.Select("快捷键：强行结束托管回合", "Hotkey: Force End Hosted Turns"),
            LocalModText.Select(
                "默认 End（只在局内生效；不用 F12 是因为 Steam 拿它截图）。等同战斗界面上的「强行结束回合」按钮：让托管席位（瓦库 / 战神）本回合停手，"
                + "真人席位不受影响。出牌或选牌进行中按下只会提示、不会生效。点「改为…」后按下一个键即绑定；按 Esc 或 30 秒不按自动放弃。",
                "Defaults to End (in runs only; F12 is left free because Steam uses it for "
                + "screenshots). Same as the \"Force End\" button in combat: stops hosted seats "
                + "(Vakuu / war gods) for this turn; human seats are untouched. While a card "
                + "play or selection is in flight it only shows a notice. Same rebinding flow; "
                + "Esc or 30s idle cancels.")));
        AddToggleRow(column,
            LocalModText.Select("召唤物血量显示", "Summon HP Display"),
            LocalModText.Select(
                "默认开。本地多角色模式中玩家小血条旁边加上召唤物（如亡灵契约师的奥斯提）的血条。也兼容了其它mod的一些召唤物。因为我没做区分，【佩尔的士兵】和【异鸟宝宝】在战斗中也会显示为有9999血的宠物。",
                "On by default. In local multi-control, summons' HP bars (e.g. Necrobinder's "
                + "Osty) are shown next to each player's bar. Some mod summons are covered "
                + "too. Because there is no filtering, [Pael's Soldier] and [Baby Bird] show "
                + "as 9999-HP pets in combat."),
            () => LocalWakuuAutopilotConfig.PetHpBadge,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("petHpBadge", value));
        AddToggleRow(column,
            LocalModText.Select("玩家状态角标（污染/沙坑）", "Seat Status Badge (Tainted / Sandpit)"),
            LocalModText.Select(
                "默认开。本地多角色模式中玩家的小血条旁边显示自己的污染、沙坑层数（0层不显示）。",
                "On by default. In local multi-control, each player's bar also shows their "
                + "own Tainted and Sandpit stacks (hidden at 0)."),
            () => LocalWakuuAutopilotConfig.SeatStatusBadge,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("seatStatusBadge", value));
        AddToggleRow(column,
            LocalModText.Select("前台角色脚下光环", "Active Character Aura"),
            LocalModText.Select(
                "默认开。战斗中给前台的角色下面加一个金环。",
                "On by default. Draws a golden ring under the currently controlled character "
                + "in combat."),
            () => LocalWakuuAutopilotConfig.ActiveSeatAura,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("activeSeatAura", value));
        AddToggleRow(column,
            LocalModText.Select("角色头顶号位标签", "Seat Number Labels"),
            LocalModText.Select(
                "默认开。战斗中给每个玩家头上加个标记。PX = 第几个真人、BX = 第几个瓦库。前台的是金色、瓦库是淡青色、真人是白色。临时玩家没有。",
                "On by default. Adds a badge above each player in combat: PX = human seat "
                + "X, BX = Vakuu seat X. The controlled seat is gold, Vakuu pale cyan, humans "
                + "white. Temporary players get none."),
            () => LocalWakuuAutopilotConfig.SeatIndexLabel,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("seatIndexLabel", value));
        AddToggleRow(column,
            LocalModText.Select("队友血条/格挡条常显", "Always Show Party HP / Block"),
            LocalModText.Select(
                "默认关。开启后所有玩家只要有格挡或者不是满血就显示血条。",
                "Off by default. Shows every player's HP bar whenever they have block or "
                + "are below full HP."),
            () => LocalWakuuAutopilotConfig.AlwaysShowPartyStatus,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("alwaysShowPartyStatus", value));
        AddToggleRow(column,
            LocalModText.Select("顶栏切人箭头", "Switch Arrows (Top Bar)"),
            LocalModText.Select(
                "默认开。本地多角色模式中每个玩家小血条旁边加个箭头，点击即切换。",
                "On by default. In local multi-control, each player's bar gets an arrow;"
                + " click it to switch."),
            () => LocalWakuuAutopilotConfig.SwitchArrows,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("switchArrows", value));
        // r419：「读档校验噪音过滤」已拆成独立的本地 mod（D:\Download\pain\ProgressParseNoiseFilter\，
        // 不进 git / 不发布）⇒ 本页不再提供这个开关；要关掉它设 PPN_DISABLE=1。
        AddToggleRow(column,
            LocalModText.Select("跳过他人回合开始抽牌演出", "Skip Other Players' Turn-Start Draw Animations"),
            LocalModText.Select(
                "默认开。开启后每个回合开始时不会切换到每一个活着的玩家展示超绝抽卡动画。",
                "On by default. When on, turn start no longer switches to every living "
                + "player to show the draw animation."),
            () => LocalWakuuAutopilotConfig.SkipTurnStartDrawAnim,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("skipTurnStartDrawAnim", value));
        AddToggleRow(column,
            LocalModText.Select("自有统计角标", "Own Stats Badge"),
            LocalModText.Select(
                "默认开。开启后在「奖励选牌卡/商店卡/事件选项按钮」选择你自己的选择率，鼠标悬停可以看卡牌的分幕的首次/重复抓取率和胜率。",
                "On by default. Shows your own pick/choose rate on reward-pick cards / "
                + "shop cards / event options; hover for per-act first/repeat pick rates "
                + "and win rate."),
            () => LocalWakuuAutopilotConfig.StatBadge,
            value => LocalWakuuAutopilotConfig.TrySetAndSave("statBadge", value));
        column.AddChild(CreateStatBadgeSourceRow(
            LocalModText.Select("统计角标数据来源", "Stats Badge Data Source"),
            LocalModText.Select(
                "改变角标百分比计算方式：仅个人=只有个人数据；个人+社区兜底：没有个人数据时用【皮皮军师（SkadaHelper）】的数据补；融合=个人数据和【皮皮军师】的数据合为一体，"
                + "按伪计数加权合成一个抓取率（个人样本越多越主导，个人 5 次以上即与社区平手以上）",
                "Changes how the badge number is computed: Personal Only = personal data "
                + "only; Personal + Community = fill in with SkadaHelper data when you have "
                + "none; Blended = merge personal and SkadaHelper data into one rate weighted "
                + "by pseudo-counts (more personal samples dominate; 5+ personal samples "
                + "already match the community).")));
        column.AddChild(CreateStatBadgeCornerRow(
            LocalModText.Select("自有统计角标位置", "Own Stats Badge Corner"),
            LocalModText.Select(
                "角标放在什么地方。分别是：左下、右下（默认）、右上、左上",
                "Where the badge sits: Bottom-Left, Bottom-Right (default), Top-Right, Top-Left.")));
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

        // 捕获结束（成功绑定 / Esc 取消 / 超时 / 冲突）后把文字刷新回当前按键。
        // 2026-12-13 用户实机反馈：原来只有点击那一刻改成「请按键…」，之后一直停在那一句。
        void RefreshHotkeyText()
        {
            if (!IsInstanceValid(rebindButton))
            {
                return;
            }

            bool capturingThis = LocalControlBindingsStore.IsCapturing
                && LocalControlBindingsStore.PendingCaptureAction == action;
            if (!capturingThis)
            {
                rebindButton.ButtonText = DescribeHotkey(action);
            }
        }

        LocalControlBindingsStore.Changed += RefreshHotkeyText;
        rebindButton.TreeExiting += () => LocalControlBindingsStore.Changed -= RefreshHotkeyText;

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
            ControlAction.SwitchPrevious => LocalModText.Select("默认 Shift+Tab / [ / T", "Default Shift+Tab / [ / T"),
            ControlAction.ToggleGhostHands => LocalModText.Select("默认 F8", "Default F8"),
            ControlAction.ForceEndTurn => LocalModText.Select("默认 End", "Default End"),
            _ => LocalModText.Select("未设置", "Not set"),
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
