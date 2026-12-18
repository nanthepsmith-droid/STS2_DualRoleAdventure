using MegaCrit.Sts2.Core.Localization;

namespace LocalMultiControl.Scripts.Runtime;

internal static class LocalModText
{
    private const string EnglishLanguageCode = "eng";

    public static bool IsEnglish => LocManager.Instance.Language == EnglishLanguageCode;

    public static string Select(string zh, string en)
    {
        return IsEnglish ? en : zh;
    }

    /// <summary>
    /// 解析不出本地席位身份时的兜底称呼（2026-11-18 §排期 6）。
    /// 正常情况下不该出现 —— 席位名统一走 <see cref="LocalSeatLabels"/>（<c>botN</c> / <c>playerN</c>）。
    /// </summary>
    public static string UnknownSeat => Select("未知角色", "Unknown Player");

    public static string RestartRoomButton => Select("重启房间", "Restart Room");
    public static string RestartRoomFailed => Select("重启失败，请手动继续游戏", "Restart failed, please continue manually");

    public static string LocalSelfCoopCardTitle => Select("单人多角色", "Local Multi-Control");
    public static string LocalSelfCoopCardDescription => Select(
        "在本机创建2~12名可切换角色，进行本地协作。\n进入后可用 +/- 调整人数。",
        "Create 2-12 switchable local players on this machine.\nUse +/- to change player count.");

    public static string EnteredLocalSelfCoopHint => Select(
        "已进入本地多角色：按 +/- 调整人数（2~12）",
        "Local multi-control enabled: use +/- to set player count (2-12)");

    /// <summary>联机菜单「单人多角色」卡片下方的小按钮：本地多角色自定义模式（官方自定义入口保持原样）。</summary>
    public static string LocalCustomSelfCoopButton => Select("本地·自定义模式", "Local Custom Run");

    /// <summary>联机菜单「单人多角色」卡片下方的小按钮：本地多角色每日挑战（官方每日入口保持原样）。</summary>
    public static string LocalDailySelfCoopButton => Select("本地·每日挑战", "Local Daily Run");

    public static string EnteredDailySelfCoopHint => Select(
        "已进入本地多角色每日挑战：按 +/- 调整人数（2~4）",
        "Local daily run enabled: use +/- to set player count (2-4)");

    /// <summary>联机菜单「单人多角色」卡片下方的小按钮：本地多角色恐惧模式（官方恐惧入口保持原样）。</summary>
    public static string LocalDreadSelfCoopButton => Select("本地·恐惧", "Local Dread Run");

    /// <summary>联机菜单「单人多角色」卡片下方的小按钮：本地多角色闪电战（官方闪电战入口保持原样）。</summary>
    public static string LocalBlitzSelfCoopButton => Select("本地·闪电战", "Local Blitz Run");

    public static string EnteredDreadSelfCoopHint => Select(
        "已进入本地多角色恐惧模式：按 +/- 调整人数",
        "Local Dread run enabled: use +/- to set player count");

    public static string EnteredBlitzSelfCoopHint => Select(
        "已进入本地多角色极速模式：按 +/- 调整人数",
        "Local Blitz run enabled: use +/- to adjust player count.");

    public static string GhostHandsOn => Select(
        "队友手牌已显示（Ctrl+方向键 调整位置，F8 关闭）",
        "Teammate hands shown (Ctrl+Arrows to move, F8 to hide)");

    public static string GhostHandsOff => Select(
        "队友手牌已隐藏（F8 重新显示）",
        "Teammate hands hidden (F8 to show)");

    /// <summary>大厅编辑席位提示。<paramref name="seatLabel"/> 由 <see cref="LocalSeatLabels.Describe"/> 给（botN / playerN）。</summary>
    public static string LobbyEditingSlot(string seatLabel)
    {
        return Select($"大厅编辑角色：{seatLabel}", $"Lobby Editor: {seatLabel}");
    }

    /// <summary>切人提示。<paramref name="seatLabel"/> 由 <see cref="LocalSeatLabels.Describe"/> 给（botN / playerN）。</summary>
    public static string ControlledSlot(string seatLabel)
    {
        return Select($"控制角色：{seatLabel}", $"Controlled Character: {seatLabel}");
    }

    public static string LocalPlayerCount(int count)
    {
        return Select($"本地人数：{count}", $"Local Players: {count}");
    }

    // ---- 数字键快速切人（2026-11-18 §排期 5）----

    /// <summary>号位不存在（超出当前本地席位数）。</summary>
    public static string SeatHotkeyNoSuchSeat(int seatNumber, int seatCount)
    {
        return Select(
            $"没有第 {seatNumber} 号角色（当前本地 {seatCount} 名）",
            $"No seat #{seatNumber} (local players: {seatCount})");
    }

    /// <summary>该号位不在这一场战斗里（已逃跑 / 已阵亡 / 没参战）。</summary>
    public static string SeatHotkeyNotInCombat(int seatNumber)
    {
        return Select($"第 {seatNumber} 号角色不在战斗中", $"Seat #{seatNumber} is not in this combat");
    }

    /// <summary>此刻不允许切人（出牌 / 选牌 / 非玩家回合 / 小游戏 / 会话未就绪）。</summary>
    public static string SeatHotkeyBlocked(int seatNumber)
    {
        return Select($"现在不能切换到第 {seatNumber} 号角色", $"Cannot switch to seat #{seatNumber} right now");
    }

    public static string RandomCharacterNotSupported => Select(
        "本地多控暂不支持随机角色",
        "Random character is not supported in local multi-control");

    public static string RestSiteAllChosen => Select(
        "休息区选择完成：所有可选角色都已选择",
        "Rest site complete: all selectable players finished");

    public static string RestSiteFocusHint => Select(
        "休息区提示：若未显示选项，请先按 R 或 ] 切换一次角色",
        "Rest site tip: if options are missing, press R or ] to switch once");

    /// <summary>通用「取消」按钮文案（选玩家选择器等自建弹层用）。</summary>
    public static string Cancel => Select("取消", "Cancel");

    // ---- 瓦库四功能（2026-10-05 开工）----

    /// <summary>净化：选玩家选择器的标题。</summary>
    public static string PurifyPickTitle => Select("净化 · 选择目标瓦库", "Purify · Choose a Vakuu");

    /// <summary>净化：休息区选项名（注入 rest_site_ui 表的 OPTION_LMC_PURIFY.name）。</summary>
    public static string PurifyOptionName => Select("净化", "Purify");

    /// <summary>
    /// 净化：休息区选项描述（注入 rest_site_ui 表的 OPTION_LMC_PURIFY.description）。
    /// `{Amount}` 是游戏 LocString 的占位符，由 PurifyWakuuRestSiteOption 用 Add("Amount", …) 填充 —— 
    /// 所以这里**必须是普通字符串字面量**，不能写成 C# 插值。
    /// </summary>
    public static string PurifyOptionDescription => Select(
        "删除目标瓦库卡组中最多 {Amount} 张牌。",
        "Remove up to {Amount} cards from the chosen Vakuu's deck.");

    /// <summary>我们联合：战斗界面按钮文案。</summary>
    public static string UniteButtonName => Select("我们联合", "Unite");

    /// <summary>强行结束回合：战斗界面按钮文案（r364，只对托管席位生效）。</summary>
    public static string ForceEndHostedButtonName => Select("强行结束回合", "Force End");

    /// <summary>强行结束回合被拒（有出牌/选牌在飞）。</summary>
    public static string ForceEndHostedSelectionBusy => Select(
        "强行结束回合：有出牌或选牌正在进行，稍后再点",
        "Force End: a play or card selection is in progress, try again shortly");

    /// <summary>强行结束回合被拒（托管席位都已经结束回合）。</summary>
    public static string ForceEndHostedNothingToForce => Select(
        "强行结束回合：托管席位当前没有要结束的回合",
        "Force End: hosted seats have nothing left to end");

    /// <summary>我们联合 ①（自己卡组 → 瓦库手牌）：选玩家选择器标题。</summary>
    public static string UniteGivePickTitle => Select("我们联合 · 选择目标瓦库", "Unite · Choose a Vakuu");

    /// <summary>我们联合 ②（瓦库卡组 → 自己手牌）：选玩家选择器标题。</summary>
    public static string UniteTakePickTitle => Select("我们联合 · 选择要复制的瓦库", "Unite · Choose a Vakuu to copy from");

    /// <summary>
    /// 我们联合 ①：选牌提示（从真人自己卡组里选 1 张复制给瓦库）。
    /// 注入到游戏 <c>card_selection</c> 表（键 <c>LMC_UNITE_GIVE</c>），见 <see cref="LocalWakuuUniteLocalization"/>。
    /// </summary>
    public static string UniteGivePrompt => Select("选择要复制给瓦库的牌", "Choose a card to copy to the Vakuu");

    /// <summary>
    /// 我们联合 ②：选牌提示（从瓦库卡组里选 1 张复制给真人）。
    /// 注入到游戏 <c>card_selection</c> 表（键 <c>LMC_UNITE_TAKE</c>）。
    /// </summary>
    public static string UniteTakePrompt => Select("选择要从瓦库复制的牌", "Choose a card to copy from the Vakuu");

    // ---- 瓦库四功能 · ③ 炼化（2026-10-06 开工）----

    /// <summary>炼化：选玩家选择器的标题。</summary>
    public static string RefinePickTitle => Select("炼化 · 选择目标瓦库", "Refine · Choose a Vakuu");

    /// <summary>炼化：休息区选项名（注入 rest_site_ui 表的 OPTION_LMC_REFINE.name）。</summary>
    public static string RefineOptionName => Select("炼化", "Refine");

    /// <summary>
    /// 炼化：休息区选项描述（注入 rest_site_ui 表的 OPTION_LMC_REFINE.description）。
    /// `{Cards}` / `{Relics}` / `{Ratio}` 是游戏 LocString 的占位符，由 <see cref="RefineWakuuRestSiteOption"/>
    /// 用 Add(...) 填充 —— 所以这里**必须是普通字符串字面量**，不能写成 C# 插值。
    /// </summary>
    public static string RefineOptionDescription => Select(
        "炼化一个瓦库：收编其 {Ratio} 的血量与血上限、自选最多 {Cards} 张牌与 {Relics} 遗物、任取它的药水，随后把它炼掉（血量与血上限清零，不可撤销）。",
        "Refine a Vakuu: absorb {Ratio} of its HP and Max HP, take up to {Cards} cards, {Relics} relics and any of its potions, then melt it down (HP and Max HP are zeroed; irreversible).");

    /// <summary>
    /// 炼化：卡组选牌提示（注入 card_selection 表，键 LMC_REFINE_CARDS）。
    /// r220 起**可以一张都不选**（用户：不能一张都不要会妨碍玩小卡组）—— 提示里写明，免得玩家以为必须选。
    /// </summary>
    public static string RefineCardsPrompt => Select(
        "选择要收编的牌（可以一张都不选，直接确认）",
        "Choose cards to absorb (you may take none — just confirm)");

    /// <summary>炼化：选遗物选择器的标题。</summary>
    public static string RefineRelicPickTitle => Select("炼化 · 选择要收编的遗物", "Refine · Choose a relic to absorb");

    /// <summary>炼化：选药水选择器的标题（任选 1 瓶拿走，其余全删）。</summary>
    public static string RefinePotionPickTitle => Select("炼化 · 选择要收编的药水", "Refine · Choose a potion to absorb");

    /// <summary>炼化：收编血量的比例档位按钮文案。</summary>
    public static string RefineHpRatioLabel(string ratioKey)
    {
        return ratioKey switch
        {
            WakuuRefinePolicy.HpRatioHalf => Select("一半（50%）", "Half (50%)"),
            WakuuRefinePolicy.HpRatioQuarter => Select("四分之一（25%）", "Quarter (25%)"),
            _ => Select("全部（100%）", "All (100%)"),
        };
    }

    /// <summary>炼化：卡组张数上限档位按钮文案。</summary>
    public static string RefineCardLimitLabel(string limitKey)
    {
        return limitKey switch
        {
            WakuuRefinePolicy.CardLimit20 => Select("20 张", "20 cards"),
            WakuuRefinePolicy.CardLimit5 => Select("5 张", "5 cards"),
            _ => Select("不限", "Unlimited"),
        };
    }

    /// <summary>炼化：遗物件数上限档位按钮文案（1 / 3 / 5 / 不限）。</summary>
    public static string RefineRelicLimitLabel(string limitKey)
    {
        return limitKey switch
        {
            WakuuRefinePolicy.RelicLimit1 => Select("1 件", "1 relic"),
            WakuuRefinePolicy.RelicLimit3 => Select("3 件", "3 relics"),
            WakuuRefinePolicy.RelicLimit5 => Select("5 件", "5 relics"),
            _ => Select("不限", "Unlimited"),
        };
    }

    // ---- 战灵召唤（原 ④「地狱战神」，#21）· Phase 1：遗物【地狱耳环】+ 休息处【分裂精神】----
    // 2026-10-09 开工。Phase 1 只做"计数"这条线（遗物 + 火堆换计数 + 纯逻辑档位），战斗内召唤见后续阶段。

    /// <summary>遗物【地狱耳环】的名称。</summary>
    public static string HellwarEarringTitle => Select("地狱耳环", "Hell Earring");

    /// <summary>
    /// 遗物【地狱耳环】的描述。
    /// ⚠ 遗物描述**不支持 Markdown**（`**` 会原样显示，2026-12-05 用户要求去掉）；
    /// 2026-12-05 用户要求**缩短**：具体规则（四档 / 两个大招 / 补计数口径）在设置页【瓦库托管 → 战灵召唤】里看。
    /// </summary>
    public static string HellwarEarringDescription => Select(
        "消耗计数召唤战神和你并肩作战。计数会在战斗结束后补充回上限。可以在休息处使用【分裂精神】增加计数上限",
        "Spend charges to summon War Gods to fight beside you. Charges refill to "
        + "the cap after combat. Use [Split Spirit] at rest sites to raise the cap.");

    /// <summary>
    /// 遗物【地狱耳环】的风味文本（2026-10-09 用户指定，逐字取自《海虎》的旁白段）。
    /// 用户给了多段候选，选这一段是因为它**直接点题"地狱"**且读起来像遗物风味（其余候选更像台词，
    /// 更适合留给后续的战斗内召唤 UI）。
    /// </summary>
    public static string HellwarEarringFlavor => Select(
        "达摩经记载，当战纹现于强者面上，便是人成神的时候。但若战纹现于狂者的额上又如何？……可能这就是地狱开始的时候了。",
        "The Damo Sutra says: when battle-marks surface on a strong man's face, that is the hour a man becomes a god. But what if those marks surface on a madman's brow? …Perhaps that is when hell begins.");

    /// <summary>【分裂精神】休息区选项名（注入 rest_site_ui 表 <c>OPTION_LMC_SPLIT_SPIRIT.name</c>）。</summary>
    public static string SplitSpiritOptionName => Select("分裂精神", "Split Spirit");

    /// <summary>
    /// 状态【战灵守卫】（R10，挂在绑主身上、**不可见**）的名称。
    /// 注入 <c>powers</c> 表用：BaseLib 启动时会扫全部 Power 模型取 <c>.title</c>，
    /// 缺键它就 WARN 并返回 `powers.<key>` 垃圾串（2026-10-27 r322 局 1 条）。
    /// 本状态 <c>IsVisibleInternal = false</c> ⇒ 战斗中不渲染，这里纯粹是把键补齐。
    /// </summary>
    public static string HellwarWarGodGuardPowerTitle => Select("战灵守卫", "War God Guard");

    /// <summary>状态【战灵守卫】的描述（同上，不可见状态，仅补键）。</summary>
    public static string HellwarWarGodGuardPowerDescription => Select(
        "你的战神替你承受攻击伤害的一半（另一半直接无效）；战神出场的那一回合不生效。",
        "Your war god absorbs half of the incoming attack damage (the other half is negated); "
        + "it does not apply on the turn the war god was summoned.");

    /// <summary>
    /// 【分裂精神】休息区选项描述（注入 rest_site_ui 表 <c>OPTION_LMC_SPLIT_SPIRIT.description</c>）。
    /// <c>{Hp}</c> / <c>{Ratio}</c> 是游戏 LocString 的占位符，由 <see cref="HellwarSplitSpiritOption"/>
    /// 用 <c>Add(...)</c> 填充 —— 所以这里**必须是普通字符串字面量**，不能写成 C# 插值。
    /// </summary>
    public static string SplitSpiritOptionDescription => Select(
        "消耗 {Hp} 点生命（当前血量的 {Ratio}），为【地狱耳环】增加 1 个计数。",
        "Spend {Hp} HP ({Ratio} of your current HP) to add 1 charge to the Hell Earring.");

    // ───────────────────────── 「四权之神」（2026-12-04） ─────────────────────────

    /// <summary>
    /// 遗物【至今犹存的四权之神】名称（注入 <c>relics</c> 表）。
    /// 2026-12-05 用户改名：中文全名「至今犹存的四权之神」，英文 `Four Elements The Great Enemy`
    /// （出自 FGO 某个角色的宝具名，用户指定逐字照用）。
    /// 代码 / 日志里的简写仍是 `[四权之神]`（锚点稳定，别跟着改）。
    /// </summary>
    public static string FourElementsRelicTitle => Select("至今犹存的四权之神", "Four Elements The Great Enemy");

    /// <summary>
    /// 遗物【四权之神】描述（2026-12-05 用户要求**缩短**：四色 buff 明细 / 代价 / 计数上限等
    /// 完整规则在设置页【瓦库托管 → 四权之神】里看；遗物描述不支持 Markdown，别用 `**`）。
    /// </summary>
    public static string FourElementsRelicDescription => Select(
        "被打死后消耗1计数恢复20%血、获得1无实体、爆4个遗分体，但是要选1个代价。也可以不消耗计数点【血量召唤】消耗50%血直接召唤。战斗结束时遗分体还你1/4的血。",
        "When killed, spend 1 charge to heal to 20% HP, gain 1 Intangible and split "
        + "into 4 clones, but you must pay one of three prices. You can also press "
        + "[Summon (HP)] to split by paying 50% of your current HP without spending "
        + "a charge. At combat end, surviving clones return a quarter of their HP "
        + "to you.");

    /// <summary>状态【分身守卫】（挂在本体身上、**不可见**）的名称（注入 powers 表，补键用）。</summary>
    public static string FourElementsCloneGuardPowerTitle => Select("分身守卫", "Clone Guard");

    /// <summary>状态【分身守卫】的描述（不可见状态，仅补键）。</summary>
    public static string FourElementsCloneGuardPowerDescription => Select(
        "你的分身替你承受攻击伤害的一半（另一半直接无效）；没有活着的分身或战神守卫已生效时不生效。",
        "Your clones absorb half of the incoming attack damage (the other half is negated); "
        + "it does nothing when no clone is alive or when the War God Guard is already active.");

    /// <summary>
    /// 遗物【至今犹存的四权之神】风味文本（2026-12-05 用户指定，逐字照用；
    /// 与英文宝具名 `Four Elements The Great Enemy` 同一出处）。
    /// </summary>
    public static string FourElementsRelicFlavor => Select(
        "无论是工作还是游玩，都不要过于逼迫总统比较好哦。",
        "Whether at work or at play, it's best not to push the President too hard, okay?");

    /// <summary>遗物【总统令】名称（2026-12-17 用户追加：四权之神属性份数升满时发放的纯说明遗物）。</summary>
    public static string FourElementsDecreeRelicTitle => Select("总统令", "Presidential Decree");

    /// <summary>遗物【总统令】描述（纯说明：告诉玩家属性已升满，可以额外召唤一个遗分体）。</summary>
    public static string FourElementsDecreeRelicDescription => Select(
        "【至今犹存的四权之神】属性份数已升满：之后召唤遗分体时，可以额外多召唤1只无buff的遗分体"
        + "（标记【昔想】，同样由瓦库托管、替你承伤并参与战后回馈）。",
        "Attribute shares of【Four Elements The Great Enemy】are maxed: summoning clones now summons "
        + "1 extra buff-less clone (marked【Bygone Wish】; also played by Vakuu, guards you and counts "
        + "for the post-combat refund).");

    /// <summary>遗物【总统令】风味文本（2026-12-17；2026-12-18 用户从候选里选定「向神明叩拜吧！」）。</summary>
    public static string FourElementsDecreeRelicFlavor => Select(
        "向神明叩拜吧！",
        "Bow before the gods!");

    public static string FourElementsJoyPowerTitle => Select("四权·喜", "Four Elements: Joy");

    public static string FourElementsJoyPowerDescription => Select(
        "每个回合开始时，往这个分身的手牌里塞一张【喜悦】。",
        "At the start of each turn, add a【Joy】to this clone's hand.");

    public static string FourElementsWrathPowerTitle => Select("四权·怒", "Four Elements: Wrath");

    public static string FourElementsWrathPowerDescription => Select(
        "这个分身造成与承受的伤害都翻倍。",
        "This clone deals and takes double damage.");

    public static string FourElementsSorrowPowerTitle => Select("四权·哀", "Four Elements: Sorrow");

    public static string FourElementsSorrowPowerDescription => Select(
        "每个回合结束时，把手牌里的一张变成【悲伤】。",
        "At the end of each turn, transform one card in hand into【Sadness】.");

    /// <summary>状态【四权·乐】（2026-12-16 用户追加：无效果的标记状态，避免只剩原版再生图标看不出是乐）。</summary>
    public static string FourElementsMusicPowerTitle => Select("四权·乐", "Four Elements: Music");

    public static string FourElementsMusicPowerDescription => Select(
        "被召唤时获得4层【再生】。这个状态本身没有额外效果（只用于标记这是【乐】遗分体）。",
        "Gains 4 Regen when summoned. This status itself has no extra effect (it only marks this clone as Music).");

    /// <summary>状态【昔想】（2026-12-16 用户追加：满档额外赠送的无 buff 白板遗分体的标记状态）。</summary>
    public static string FourElementsBonusClonePowerTitle => Select("昔想", "Bygone Wish");

    public static string FourElementsBonusClonePowerDescription => Select(
        "属性份数升满后额外赠送的遗分体。这个状态本身没有额外效果（只用于标记它是满档赠送的第 5 只遗分体）。",
        "An extra clone granted after attribute shares are maxed. This status itself has no extra effect "
        + "(it only marks this clone as the bonus fifth clone).");

    /// <summary>
    /// 【哀】遗分体专属的失语台词（2026-12-15 用户追加：带【哀】的分身只会「…」，不说战神的「唔」）。
    /// 注入 <c>relics</c> 表（键见 <see cref="LocalWakuuFourElementsLocalization.SorrowLineKey"/>），
    /// 由 <see cref="LocalWakuuRelicRuntime"/> 按席位分流取用。
    /// </summary>
    public static string FourElementsSorrowLine => Select("…", "...");

    /// <summary>休息处选项【逆光】名称（2026-12-05 用户改名，原名【四权裂生】）。</summary>
    public static string FourElementsRestOptionName => Select("逆光", "Backlight");

    /// <summary>休息处选项【逆光】描述（<c>{Charges}</c> / <c>{Max}</c> 由选项用 <c>Add</c> 填充）。</summary>
    public static string FourElementsRestOptionDescription => Select(
        "为【至今犹存的四权之神】+1 次死亡触发（当前 {Charges} / 上限 {Max}）。用掉这次休息。",
        "Add 1 death-trigger charge to【Four Elements The Great Enemy】(now {Charges} / max {Max}). Uses up this rest.");

    /// <summary>
    /// 休息处选项【听元首演讲】名称（2026-12-09：火堆给分身加属性，本体共享池。
    /// 风味取自遗物风味里的"总统"梗）。
    /// </summary>
    public static string FourElementsAttributeRestOptionName => Select("听元首演讲", "Hear the President");

    /// <summary>
    /// 休息处选项【听元首演讲】描述（<c>{Shares}</c> / <c>{MaxShares}</c> 由选项用 <c>Add</c> 填充）。
    /// </summary>
    public static string FourElementsAttributeRestOptionDescription => Select(
        "让【至今犹存的四权之神】的分身更强：分身生命上限提升一档（当前 {Shares} / {MaxShares} 份；"
        + "1/6 → 1/3 → 1/2 → 2/3）。用掉这次休息。",
        "Strengthen the clones of【Four Elements The Great Enemy】: raise clone max HP by one step "
        + "(now {Shares} / {MaxShares}; 1/6 → 1/3 → 1/2 → 2/3). Uses up this rest.");


    /// <summary>
    /// 战斗界面「血量召唤」按钮文案（方案 3，2026-12-12）：主动扣当前血 50% 召唤分身。
    /// 按钮宽度有限（140px），文案要短。
    /// </summary>
    public static string FourElementsSummonButtonName => Select("血量召唤", "Summon (HP)");

    /// <summary>【分裂精神】扣血档位按钮文案（不扣血 / 10% / 15% / 20%）。</summary>
    public static string HellwarSplitHpRatioLabel(string ratioKey)
    {
        return ratioKey switch
        {
            HellwarSummonPolicy.SplitHpRatioNone => Select("不扣血（0%）", "No cost (0%)"),
            HellwarSummonPolicy.SplitHpRatio10 => Select("10%", "10%"),
            HellwarSummonPolicy.SplitHpRatio20 => Select("20%", "20%"),
            _ => Select("15%", "15%"),
        };
    }

    /// <summary>「每幕自动获得计数」数量档位的按钮文案（1 / 2 / 3）。</summary>
    public static string HellwarActGainLabel(string amountKey)
    {
        return amountKey switch
        {
            "1" => Select("1 个", "1"),
            "3" => Select("3 个", "3"),
            _ => Select("2 个", "2"),
        };
    }

    // ---- 战灵召唤 · Phase 2：回合开始的召唤选择 UI ----

    /// <summary>回合开始「召唤选择」弹层的标题（<see cref="LocalWakuuChoiceOverlay"/>）。</summary>
    public static string HellwarSummonPickTitle => Select(
        "召唤战神（消耗计数）",
        "Summon a War God (spends charges)");

    /// <summary>战神档位的显示名（D7：普通 / 罕见 / 稀有 / 先古）。</summary>
    public static string HellwarTierName(HellwarWarGodTier tier)
    {
        return tier switch
        {
            HellwarWarGodTier.Rare => Select("罕见", "Rare"),
            HellwarWarGodTier.Epic => Select("稀有", "Epic"),
            HellwarWarGodTier.Ancient => Select("先古", "Ancient"),
            _ => Select("普通", "Common"),
        };
    }

    /// <summary>召唤选择里"某一档"的选项文案（例：召唤【普通】战神（消耗 1 计数））。</summary>
    public static string HellwarSummonOptionLabel(string tierName, int cost)
    {
        return Select(
            $"召唤【{tierName}】战神（消耗 {cost} 计数）",
            $"Summon a 【{tierName}】 war god (costs {cost})");
    }

    /// <summary>
    /// R9（Phase 4）**复活**选项文案（例：复活【罕见】战神（消耗 2 计数））。
    /// <paramref name="seatId"/> 非 0 时附上席位号 —— **同一席位有多个战神死亡**时才需要（否则点错人）。
    /// </summary>
    public static string HellwarReviveOptionLabel(string tierName, int cost, ulong seatId = 0UL)
    {
        string suffix = seatId == 0UL ? string.Empty : Select($"［席位 {seatId}］", $" [seat {seatId}]");
        return Select(
            $"复活【{tierName}】战神{suffix}（消耗 {cost} 计数）",
            $"Revive a 【{tierName}】 war god{suffix} (costs {cost})");
    }

    // ---- 战灵召唤 · Phase 2b：两个"大招"（R16【无尽战神】/ R17【终极九连环】）----

    /// <summary>
    /// 【无尽战神】选项文案（D18：**必须显示实际会召唤几个** —— 会被剩余栏位截断）。
    /// </summary>
    public static string HellwarEndlessOptionLabel(int count, int cost)
    {
        return Select(
            $"【无尽战神】把空位补满：实际召唤 {count} 个随机战神（消耗 {cost} 计数·本场战斗限 1 次）",
            $"【Endless War Gods】 fill every free slot: summons {count} random war gods (costs {cost} · once per combat)");
    }

    /// <summary>
    /// 【终极九连环】选项文案（**永久扣计数上限**是这条的关键信息，必须写明）。
    /// ⚠ 自绘选项 UI **不支持 Markdown** ⇒ 文案里不要写 `**`（2026-12-05 用户要求去掉）。
    /// </summary>
    public static string HellwarNineChainOptionLabel(int count, int cost)
    {
        return Select(
            $"【终极九连环】召唤 {count} 个先古战神（永久消耗 {cost} 点计数上限·本场战斗限 1 次）",
            $"【Ultimate Nine-Chain】 summons {count} ancient war gods (permanently spends {cost} charges from your cap · once per combat)");
    }

    // ---- 战灵召唤 · 预设战神 v2（Phase B）：第二层「选角色预设」----

    /// <summary>第二层「选角色预设」弹层的标题。</summary>
    public static string HellwarPresetPickTitle =>
        Select("选择战神角色预设（第 2 步）", "Choose a war god preset (step 2)");

    /// <summary>
    /// 给「某个玩家正在做选择」的弹层标题补上**这是谁的界面**（2026-10-22 用户口径：
    /// 两个玩家都召唤战神时，弹出第一层 / 第二层都看不出现在弹的是谁的）。
    /// </summary>
    /// <param name="title">原标题（<see cref="HellwarSummonPickTitle"/> / <see cref="HellwarPresetPickTitle"/>）。</param>
    /// <param name="slotLabel">席位标签（<c>LocalSelfCoopContext.GetSlotLabel</c> 的结果）。</param>
    public static string ForRole(string title, string slotLabel)
    {
        return Select($"{title} —— 角色{slotLabel}", $"{title} — Player {slotLabel}");
    }

    /// <summary>第二层里「自动」行的文案（后面跟该档默认预设的简称）。</summary>
    public static string HellwarPresetAutoLabel(string defaultName)
    {
        return Select(
            $"自动（默认：{defaultName}）",
            $"Auto (default: {defaultName})");
    }

    /// <summary>第二层里「随机」行的文案（从本档全部候选人里随机取一个）。</summary>
    public static string HellwarPresetRandomLabel =>
        Select("随机（从本档全部预设里随机）", "Random (pick any preset of this tier)");

    /// <summary>内置默认预设的简称（没有显示名时用它）。</summary>
    public static string HellwarPresetBuiltinLabel(string tierName)
    {
        return Select($"{tierName} · 内置默认", $"{tierName} · built-in");
    }

    // ---- 战灵召唤 · Phase 3：战神托管出牌（R11）----

    /// <summary>
    /// 战神（临时席位）出牌收尾台词（R11 用户口径：「战神台词改『唔』」）。
    /// 注入 <c>relics</c> 表（键见 <see cref="LocalWakuuHellwarLocalization.WarGodLineKey"/>），
    /// 由 <see cref="LocalWakuuRelicRuntime"/> 按席位分流取用。
    /// </summary>
    public static string HellwarWarGodLine => Select("唔", "Mmm.");

    /// <summary>「休息处选项滚动条」的开关说明用标题（设置页）。</summary>
    public static string RestSiteOptionScrollTitle => Select(
        "休息处选项横向滚动条（默认开）",
        "Rest-Site Option Scrollbar (default ON)");

    // ---- 瓦库四功能 · ④「瓦库的爹」（遗物 + 我挡/你攻/合体 三张牌）----
    // 2026-10-07 从「卡池注册验证」转正为功能首版，r228 实装三张牌的效果。命名口径（2026-10-06 用户拍板）：
    // 地狱战神 = 临时玩家召唤（2026-12-05 起用回这个中文名，曾用名「战灵召唤」）；本条叫「瓦库的爹」。

    /// <summary>遗物【瓦库的爹】的名称（占位名，正式名字用户另有安排）。</summary>
    public static string DaddyRelicTitle => Select("瓦库的爹", "Vakuu's Daddy");

    /// <summary>遗物【瓦库的爹】的描述：战斗开始时给三张牌。</summary>
    public static string DaddyRelicDescription => Select(
        "战斗开始时，获得【我挡】【你攻】【合体】各一张。",
        "At the start of combat, gain one 【I Block】, 【You Attack】 and 【Merge】.");

    /// <summary>遗物【瓦库的爹】的风味文本（2026-12-07 用户指定）。</summary>
    public static string DaddyRelicFlavor => Select("老霸道了", "whosyourdaddy");

    /// <summary>牌【我挡】的名称。</summary>
    public static string DaddyShieldCardTitle => Select("我挡", "I Block");

    /// <summary>牌【我挡】的描述（照提案 §5.1；r228 实装后去掉"未实现"脚注）。</summary>
    public static string DaddyShieldCardDescription => Select(
        "选择一个队友：本回合它受到的攻击伤害改由你承受，但你只承受一半。抽 1 张牌。",
        "Choose an ally: attack damage it takes this turn is redirected to you, but only half of it. Draw 1 card.");

    /// <summary>牌【你攻】的名称。</summary>
    public static string DaddyFocusCardTitle => Select("你攻", "You Attack");

    /// <summary>牌【你攻】的描述（照提案 §5.1）。</summary>
    public static string DaddyFocusCardDescription => Select(
        "选择一个敌人：本回合所有瓦库优先攻击它。抽 1 张牌。",
        "Choose an enemy: every Vakuu prioritizes attacking it this turn. Draw 1 card.");

    /// <summary>牌【合体】的名称。</summary>
    public static string DaddyMergeCardTitle => Select("合体", "Merge");

    /// <summary>牌【合体】的描述（照提案 §5.1）。</summary>
    public static string DaddyMergeCardDescription => Select(
        "选择一个瓦库队友：它的手牌与能量都归你，本回合你抽牌时随机从双方抽牌堆取、弃牌时随机进其中一方的弃牌堆。抽 1 张牌。",
        "Choose a Vakuu ally: its hand and energy become yours; this turn your draws come from either draw pile at random, and your discards go to either discard pile at random. Draw 1 card.");

    /// <summary>状态（【我挡】挂在被挡队友身上）的名称。</summary>
    public static string DaddyShieldPowerTitle => Select("我挡（承伤转移）", "I Block (redirected)");

    /// <summary>状态（【我挡】）的描述：回合结束时消失，说明白只对攻击伤害与"一半"。</summary>
    public static string DaddyShieldPowerDescription => Select(
        "本回合受到的攻击伤害改由施加者承受，且只有一半。敌方回合结束时消失。",
        "Attack damage taken this turn is borne by the applier instead, and only half of it. Removed at the end of the enemy turn.");

    public static string GlobalWakuuLabel => Select("全瓦库", "All Vakuu");

    /// <summary>勾选/取消瓦库托管时的提示。<paramref name="seatLabel"/> 由 <see cref="LocalSeatLabels.Describe"/> 给。</summary>
    public static string VakuuControlsPlayer(string seatLabel)
    {
        return Select($"瓦库将接管 {seatLabel} 的操作", $"Vakuu will control {seatLabel}");
    }

    /// <summary>同上（取消勾选时）。</summary>
    public static string VakuuReleasedPlayer(string seatLabel)
    {
        return Select($"瓦库已停止接管 {seatLabel} 的操作", $"Vakuu stopped controlling {seatLabel}");
    }

    public static string VakuuControlsAllPlayers()
    {
        return Select("瓦库将接管所有角色的操作", "Vakuu will control all characters");
    }

    public static string VakuuReleasedAllPlayers()
    {
        return Select("瓦库已停止接管所有角色的操作", "Vakuu stopped controlling all characters");
    }
}
