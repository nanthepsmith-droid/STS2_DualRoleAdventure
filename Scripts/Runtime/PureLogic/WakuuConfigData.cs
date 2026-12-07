using System;
using System.Text.Json;

namespace LocalMultiControl.Scripts.Runtime;

/// <summary>
/// 瓦库托管配置的磁盘数据模型（纯数据，无 IO 无游戏依赖）。
/// 字段名即 json 字段名（camelCase），默认值 = **2026-12-06 用户的 vakuu_autopilot.json**（逐项见属性初始值）。
/// ⚠ 下方历史注释里若出现"默认关/开"等字样，与初始值不一致时**一律以属性初始值为准**。
/// </summary>
internal sealed class WakuuConfigData
{
    /// <summary>总开关（2026-12-06 起默认开 = 用户当前配置）。</summary>
    public bool useVakuuForm { get; set; } = true;

    public bool playAllCards { get; set; } = true;

    /// <summary>
    /// 全瓦库局「托管打光后自动结束回合」（r370，**默认开**，2026-11-18 用户要求加开关）。
    ///
    /// <para>开启后：一桌**所有活着的可行动席位都是托管席位**（瓦库形态 / 战神）时，托管把手牌打到
    /// 「托管口径下无牌可打」并稳定 <c>800ms</c> 之后，自动替它们结束回合 —— 全瓦库局没有真人会去点
    /// 「结束回合」按钮（实测上一局 99 次收口里 96 次是真人点的），不自动收就停在原地。</para>
    ///
    /// <para>关闭 = 完全回到旧行为（必须真人点「结束回合」推进）。判据与观察窗见
    /// <see cref="AllWakuuAutoEndPolicy"/>；有真人席位的局无论开关如何都一律不抢。</para>
    /// </summary>
    public bool allVakuuAutoEndTurn { get; set; } = true;

    /// <summary>
    /// **小键盘** <c>1</c>~<c>9</c> <c>/</c> <c>*</c> <c>-</c> 切到第 1~12 号本地席位
    /// （2026-11-18 §排期 5，**默认开**）。
    ///
    /// <para>只在**局内**生效（局外的大键盘 <c>-</c> / <c>=</c> 仍是"本地人数增减"热键，不受本开关影响），
    /// 且只在本地多角色开启的局里响应。判定见 <see cref="SeatHotkeyPolicy"/>。</para>
    ///
    /// <para>⚠ **不能用大键盘数字键**（2026-11-18 实机）：原版把大键盘 <c>1</c>~<c>0</c> 绑成
    /// "选第 N 张手牌"（<c>MegaInput.selectCard1..10</c>），第一版实机当场撞车。</para>
    /// </summary>
    public bool seatHotkeySwitch { get; set; } = true;

    public bool backgroundMode { get; set; } = true;

    public bool suppressVanillaEarring { get; set; } = true;

    /// <summary>
    /// 防止【瓦库形态】/【永久低语耳环】被第三方效果移除（r83，默认开）。
    /// 实证：TouhouAncients【无底之胃】"吞噬初始遗物与先古遗物以外的全部遗物"会把【瓦库形态】
    /// 一并吃掉，而托管判据只看"是否持有遗物"→ 瓦库彻底停摆。
    /// 开启时：拦截 Player.RemoveRelicInternal 保住托管遗物，且判据在遗物缺失时按瓦库名单兜底并补发。
    /// 关闭时：回到 r82 及以前的行为（遗物可被正常移除，移除后瓦库停止自动操作）。
    /// </summary>
    public bool keepVakuuFormRelic { get; set; } = true;

    public bool autoClaimCards { get; set; } = true;

    /// <summary>
    /// **瓦库抓牌形态档位**（用户 2026-11-19 口径，默认 <c>normal</c>）：
    /// <list type="bullet">
    /// <item><c>small</c> 小卡组：牌组到 30 张就抬门槛（比中卡组更早收紧）；</item>
    /// <item><c>normal</c> 中卡组：三张都烂不抓 + 卡组 ≥40 抬门槛 + 前三次卡牌奖励不许跳；</item>
    /// <item><c>big</c> 大卡组（原版大盘）：永不跳过卡牌奖励，删牌只删 诅咒/状态/打击/防御。</item>
    /// </list>
    /// 判定与阈值见 <see cref="WakuuCardPickPolicy"/>。
    /// </summary>
    public string vakuuCardPickTier { get; set; } = WakuuCardPickPolicy.NormalTier;

    public bool autoClaimGoldRelics { get; set; } = true;

    /// <summary>药水奖励自动领取（满栏按稀有度换药/先喝鲜血），默认开。</summary>
    public bool autoClaimPotions { get; set; } = true;

    public bool autoChooseEvents { get; set; } = true;

    public bool autoRestChoice { get; set; } = true;

    /// <summary>
    /// 瓦库四功能 · 净化（默认开；2026-12-06 起 = 用户当前配置）：休息处给**真人席位**注入一条
    /// 「净化」选项 —— 选中后先弹「选哪个瓦库」选择器，再对该瓦库的卡组弹原版删牌界面（每次最多 5 张）。
    /// 见 <see cref="PurifyWakuuRestSiteOption"/> / <see cref="PurifyWakuuRestSiteRuntime"/>。
    ///
    /// ⚠ 键名用官方拼写 <c>vakuu</c>（不是 Wakuu）—— 与 r140 的拼写统一一致，
    /// 由单测 `旧拼写配置键_自动迁移到新键` 的「序列化里不得出现 Wakuu」哨兵钉住。
    /// </summary>
    public bool purifyVakuu { get; set; } = true;

    /// <summary>
    /// 瓦库四功能 · 我们联合（默认关）：战斗界面给**真人**多一个「我们联合」按钮（每场战斗一次）——
    /// ① 从自己卡组**复制** 1 张牌进指定瓦库的战斗手牌；② 从指定瓦库卡组**复制** 1 张牌进真人战斗手牌。
    /// 两向都不改主卡组（2026-10-06 拍板：双向复制，零存档副作用）。见 <see cref="LocalWakuuUniteRuntime"/>。
    ///
    /// ⚠ 键名用官方拼写 <c>vakuu</c>（不是 Wakuu）—— 与 r140 的拼写统一一致，
    /// 由单测 `旧拼写配置键_自动迁移到新键` 的「序列化里不得出现 Wakuu」哨兵钉住。
    /// </summary>
    public bool uniteVakuu { get; set; }

    /// <summary>
    /// 瓦库四功能 · 炼化（默认关）：休息处给**真人席位**注入一条「炼化」选项 —— 选中后先选一个瓦库，
    /// 再依次选走它的牌与 1 件遗物、按比例收编它的血量与血上限，最后把它的血量/血上限清零
    /// （= 该瓦库"死者滞留"，不摘名单、不缩队）。见 <see cref="RefineWakuuRestSiteOption"/>。
    ///
    /// ⚠ 键名用官方拼写 <c>vakuu</c>（不是 Wakuu）—— 与 r140 的拼写统一一致，
    /// 由单测 `旧拼写配置键_自动迁移到新键` 的「序列化里不得出现 Wakuu」哨兵钉住。
    /// </summary>
    public bool refineVakuu { get; set; }

    /// <summary>
    /// 炼化 · 血量/血上限收编比例（默认 <see cref="WakuuRefinePolicy.HpRatioQuarter"/> = 四分之一）。
    /// 取值 all / half / quarter，非法值按 all 兜底（见 <see cref="WakuuRefinePolicy.NormalizeHpRatio"/>）。
    /// </summary>
    public string refineHpRatio { get; set; } = WakuuRefinePolicy.HpRatioQuarter;

    /// <summary>
    /// 炼化 · 卡组自选张数上限（默认 <see cref="WakuuRefinePolicy.CardLimit5"/> = 5 张）。
    /// 取值 any / 20 / 5，非法值按 any 兜底（见 <see cref="WakuuRefinePolicy.NormalizeCardLimit"/>）。
    /// </summary>
    public string refineCardLimit { get; set; } = WakuuRefinePolicy.CardLimit5;

    /// <summary>
    /// 炼化 · 遗物自选件数上限（默认 <see cref="WakuuRefinePolicy.RelicLimit3"/> = 3 件）。
    /// 取值 1 / 3 / 5 / any，非法值按 any 兜底（见 <see cref="WakuuRefinePolicy.NormalizeRelicLimit"/>）。
    /// 用户口径（2026-10-06）：只让拿 1 件则炼化收益太低，「完全不如让瓦库活着」。
    /// </summary>
    public string refineRelicLimit { get; set; } = WakuuRefinePolicy.RelicLimit3;

    /// <summary>
    /// 炼化时**是否收编瓦库的牌与遗物**（默认 **true** = 收编，即 r216 的行为）。
    /// 关掉后炼化只做"按比例收编血量 + 把它炼掉"，瓦库的卡组与遗物**原样留在它身上** ——
    /// 给"日后要把瓦库复活"的玩法留活路（不然核心牌/遗物被拿走，复活也白复活）。
    /// </summary>
    public bool refineTakeVakuuAssets { get; set; } = true;

    /// <summary>
    /// 炼化时**是否收编瓦库的药水**（默认 **true**）：流程里多一步"把瓦库药水全列出来任你挑几瓶拿"
    /// （多选，上限 = 真人药水栏空位数；一瓶拿不了就整步跳过、不动瓦库药水），
    /// 确认后**没拿的也一并移除**；若一瓶都没拿则**不动**它的药水。
    /// </summary>
    public bool refineTakeVakuuPotions { get; set; } = true;

    /// <summary>
    /// 瓦库四功能 · ④「瓦库的爹」（默认开；2026-12-06 起 = 用户当前配置）：开关开时**开局给真人席位发一件遗物【瓦库的爹】**，
    /// 效果 = 战斗开始时获得【我挡】【你攻】【合体】各一张（0 费技能，**三张牌的效果本版未实现**）。
    /// 瓦库席位不发（它们身上已有托管遗物）。判据见 <see cref="WakuuDaddyPolicy.ShouldGrantRelic"/>。
    ///
    /// ⚠ 键名用官方拼写 <c>vakuu</c>（不是 Wakuu）—— 与 r140 的拼写统一一致，
    /// 由单测 `旧拼写配置键_自动迁移到新键` 的「序列化里不得出现 Wakuu」哨兵钉住。
    /// </summary>
    public bool vakuuDaddy { get; set; } = true;

    /// <summary>
    /// 战灵召唤（原 ④「地狱战神」，#21）（默认关）：开关开时**开局给真人席位发一件遗物【地狱耳环】**，
    /// 休息处多出一条【分裂精神】选项（消耗当前血量的一个百分比换 1 个计数）。
    /// 瓦库席位不发（D8：首版瓦库不能玩地狱战神）。
    /// ⚠ 2026-10-16 订正：本注释曾写"Phase 1 只做遗物 + 计数来源，战斗内召唤见后续阶段" —— **那些阶段都已实装**
    /// （四档单点 +【无尽战神】/【终极九连环】+ 托管出牌 + 预设战神 v2），别再按旧口径读这句。
    ///
    /// ⚠ 键名用官方拼写 <c>vakuu</c> 的同类规则只约束含"瓦库"字样的键；本功能的键不含瓦库名，
    /// 由单测 `序列化必须包含新开关键` 钉住（不得出现 <c>Wakuu</c> 拼写）。
    /// </summary>
    public bool hellwarGod { get; set; }

    /// <summary>
    /// 「四权之神」（默认关，2026-12-04 用户拍板"只实装死亡触发"）：开局给真人席位发一件遗物【四权之神】；
    /// 被打死时消耗 1 次计数、回 20% 生命 + 从心灵腐化/懒惰/衰朽 三选一付代价，本场第一次复活爆出分身
    /// （最多 4 个、第 1~4 个各带喜/怒/哀/乐一种 buff，瓦库托管）；分身替本体承伤一半。
    /// 计数上限 3，休息处自定义选项可 +1。
    ///
    /// ⚠ 键名用官方拼写 <c>vakuu</c> 的同类规则只约束含"瓦库"字样的键；本功能的键不含瓦库名，
    /// 由单测 `序列化必须包含新开关键` 钉住（不得出现 <c>Wakuu</c> 拼写）。
    /// </summary>
    public bool fourElements { get; set; }

    /// <summary>
    /// 战灵召唤 · 休息处【分裂精神】的扣血档位（默认 <see cref="HellwarSummonPolicy.SplitHpRatio20"/> = 20%；2026-12-06 起 = 用户当前配置）。
    /// 取值 10 / 15 / 20（基数是**当前血量**、向下取整、结果 clamp ≥1 —— D13 拍板）；
    /// 非法值按默认档兜底（见 <see cref="HellwarSummonPolicy.NormalizeSplitHpRatio"/>）。
    /// </summary>
    public string hellwarSplitHpRatio { get; set; } = HellwarSummonPolicy.DefaultSplitHpRatio;

    /// <summary>
    /// 战灵召唤 · D5 档位（默认 **true** = 免费额外选项）：用完【分裂精神】后是否还能继续休息 / 锻造。
    /// true = 免费额外选项（走原版 <c>MiniatureTent</c> 同款钩子）；false = 占用整次休息（原版默认）。
    /// </summary>
    public bool hellwarSplitFree { get; set; } = true;

    /// <summary>
    /// 战灵召唤 · **每进入新的一幕自动获得计数**（默认开；2026-12-06 起 = 用户当前配置）。
    /// 用户动机：只靠休息处【分裂精神】攒不出大招的量（无尽战神 / 终极九连环）。
    /// 获得量见 <see cref="hellwarActGainAmount"/>（1~3）。幂等水位落在遗物的 <c>LastRewardedActIndex</c>（存档字段）。
    /// </summary>
    public bool hellwarActGain { get; set; } = true;

    /// <summary>
    /// 战灵召唤 · 每幕自动获得计数的**数量档位**（1 / 2 / 3，默认 3）。
    /// 非法值按默认档兜底（见 <see cref="HellwarSummonPolicy.NormalizeActGainAmount"/>）。
    /// </summary>
    public string hellwarActGainAmount { get; set; } = HellwarSummonPolicy.DefaultActGainAmount;

    /// <summary>
    /// 战灵召唤 · **【无尽战神】允许开出先古档**（默认关；2026-10-10 用户追加）。
    ///
    /// 开启后【无尽战神】的随机池 = 普通 / 罕见 / 稀有 / **先古**（先古原本是【终极九连环】的专属，D17）。
    /// 池见 <see cref="HellwarWarGodPresets.ResolveRandomPool"/>；只影响【无尽战神】，四档单点召唤与【九连环】不变。
    /// </summary>
    public bool hellwarEndlessAncient { get; set; }

    /// <summary>
    /// 战灵召唤 · **普通档预设卡组**（空 = 用内置默认 = 召唤者自身角色的初始卡组；2026-10-10 用户拍板"手工 id 列表 + 开放到配置文件"）。
    /// 格式：逗号 / 分号 / 空白分隔的卡牌 <c>ModelId.Entry</c>（前缀 <c>CARD.</c> 可有可无、大小写不敏感），
    /// 末尾加 <c>+</c> = 这张单独升级，写几遍就是几张。
    /// 例：<c>"STRIKE_IRONCLAD+, DEFEND_IRONCLAD, BASH+"</c>。
    /// ⚠ 普通档是唯一一档"内置默认不换卡组"的（自动兼容 mod 角色），这一项非空才会换成你写的牌。
    /// 解析细则见 <see cref="HellwarWarGodDeckPlan"/>；认不出的 entry 会被跳过并打 WARN。
    /// </summary>
    public string hellwarDeckCommon { get; set; } = string.Empty;

    /// <summary>战灵召唤 · **罕见档（静默猎手皮）预设卡组**；空 = 用内置默认（见 <c>HellwarWarGodDecks</c>）。格式同上。</summary>
    public string hellwarDeckRare { get; set; } = string.Empty;

    /// <summary>战灵召唤 · **稀有档（铁甲战士皮）预设卡组**；空 = 用内置默认。格式同 <see cref="hellwarDeckCommon"/>。</summary>
    public string hellwarDeckEpic { get; set; } = string.Empty;

    /// <summary>战灵召唤 · **先古档（摄政王皮）预设卡组**；空 = 用内置默认（【终极九连环】也是这一档）。格式同 <see cref="hellwarDeckCommon"/>。</summary>
    public string hellwarDeckAncient { get; set; } = string.Empty;

    /// <summary>
    /// 休息处选项**横向滚动条**（默认**开**，2026-10-09 用户追加）：
    /// 选项变多时（原版 2~3 条 + 我们注入的净化 / 炼化 / 分裂精神 + 其它 mod 的选项）会横向溢出屏幕
    /// （容器只有 799px 宽、每个按钮 247px、间隔 100px ⇒ **5 个以上就开始挤出屏幕**），
    /// 开启后把 `%ChoicesContainer` 包进一个可拖动 / 可滚轮的 `ScrollContainer`。
    ///
    /// 给玩家一个开关的理由（用户原话）：**可能与其它 mod 的功能重合**（别人也可能在改这块布局）。
    /// </summary>
    public bool restSiteOptionScroll { get; set; } = true;

    /// <summary>战斗中自动用药水：默认开（2026-12-06 起 = 用户当前配置；旧拍板是先观察）。</summary>
    public bool autoUsePotions { get; set; } = true;

    public bool neowAutoChoose { get; set; }

    /// <summary>
    /// 社区统计辅助：读 SkadaHelper（皮皮军师）的社区大数据为卡牌奖励与事件选项加权（可行性分析 §8.2）。
    /// 默认开（2026-12-06 起 = 用户当前配置；关 = 纯最左 / 事件沿用 eventChoiceMode）；开启后若未安装 SkadaHelper 或查表无数据，
    /// 一律静默回退到与关闭时完全一致的行为。
    /// </summary>
    public bool skadaAssist { get; set; } = true;

    /// <summary>
    /// 智能选牌优先级（可行性分析 §9.1/9.2）：开启后事件里的牌库删除/变化选牌按优先级表选取
    /// （删除优先 诅咒→状态→任务→打击→防御；变化优先变掉打击/防御并硬排除坏牌）。
    /// 默认开（2026-12-06 起 = 用户当前配置；关 = 纯 cardPickMode 策略）。
    /// </summary>
    public bool smartPick { get; set; } = true;

    /// <summary>
    /// 附魔智能选牌：开启后附魔选牌按「原版附魔一览表」用户填写的规则表挑牌
    /// （每种附魔各有优先级，如腐化挑伤害最高的攻击牌、注能挑能抽 3 张以上的技能牌）。
    /// 默认开（用户已按表填写，关 = 回到纯 cardPickMode 策略）。
    /// 关闭或该附魔填了"维持现状"时行为与既有完全一致。
    /// </summary>
    public bool smartEnchant { get; set; } = true;

    /// <summary>
    /// 跨角色卡组：每个角色战后奖励追加一组从「其他角色」卡池抽取的 3 选 1 卡牌奖励
    /// （原作者未完成的 v1.30 设计，上游 GuyGinat 69c7d99 实现，奖励直接以接收者身份生成）。
    /// 默认关。
    /// </summary>
    public bool extraCrossCharacterCardReward { get; set; }

    /// <summary>
    /// 个人偏好记录器（默认开）：记录真人点选的卡牌奖励批次与事件选项（只记真人决策，
    /// 瓦库自动领/自动选不记），供三级决策链第①级使用。写 %APPDATA%\SlayTheSpire2\personal_stats.json。
    /// </summary>
    public bool personalRecorder { get; set; } = true;

    /// <summary>
    /// 个人统计决策辅助（默认开；2026-12-06 起 = 用户当前配置）：开启后瓦库选牌/选事件优先参考本机个人统计
    /// （多人局优先多人切片），个人样本不足或无倾向时回退社区统计（skadaAssist）→ 最左/最上。
    /// </summary>
    public bool personalAssist { get; set; } = true;

    /// <summary>
    /// 个人统计偏好档位（Phase 1.5，默认 characterFirst，= v1 现状行为零变化）：
    /// characterFirst = 角色优先（①模式+角色→②模式→③角色→④全量，先保角色再放宽）；
    /// volumeFirst = 总量优先（跳过跨模式单角色档，样本集中在模式内与全量）；
    /// characterOnly = 只看角色（绝不用别的角色的数据兜底，适合角色专属牌）。
    /// 取值见 WakuuPersonalQuery.PersonalTier*（纯逻辑单一来源）。
    /// </summary>
    public string personalTier { get; set; } = WakuuPersonalQuery.PersonalTierCharacterFirst;

    /// <summary>
    /// 商店自动化（Phase 4，默认开；2026-12-06 起 = 用户当前配置）：瓦库角色商店界面打开时自动买卡——
    /// 卡牌按社区统计胜率 ≥ WakuuMerchantPicking.DefaultMinBuyWinRate（默认 0.2）
    /// 且支付后仍保留 ≥ DefaultGoldFloor（默认 50）金币才买。
    /// 子开关：shopAssistBuyRelics（v2 遗物）/ shopAssistBuyPotions（v2 药水）/
    /// shopAssistBuyRemoval（v3 删牌服务，自实现原版流程，不走 OneOffSynchronizer）。
    /// </summary>
    public bool shopAssist { get; set; } = true;

    /// <summary>
    /// 商店自动买卡的补充项（默认开；2026-12-06 起 = 用户当前配置）：开启后商店里
    /// 「查不到社区统计胜率」的卡（多为 mod 卡，SkadaHelper 未收录）也按
    /// 金币保底买入；关闭时无数据卡静默跳过（保持 r64 语义）。
    /// 仅 shopAssist 开启时生效。
    /// </summary>
    public bool shopAssistBuyNoData { get; set; } = true;

    /// <summary>
    /// 商店自动买遗物（Phase 4 增量，2026-09-18，默认开；2026-12-06 起 = 用户当前配置）：遗物没有社区评级可查，
    /// 只按「付完仍保留 ≥ WakuuMerchantPicking.DefaultGoldFloor（默认 50）金币」买入；
    /// 且仅在单机冒险模式下生效（遗物效果触发的选牌要由自动作答链路接管）。
    /// 仅 shopAssist 开启时生效。
    /// </summary>
    public bool shopAssistBuyRelics { get; set; } = true;

    /// <summary>
    /// 商店自动买药水（Phase 4 增量，2026-09-18，默认开；2026-12-06 起 = 用户当前配置）：与遗物同口径（价格 + 金币保底），
    /// 额外要求药水栏还有空位。仅 shopAssist 开启时生效。
    /// </summary>
    public bool shopAssistBuyPotions { get; set; } = true;

    /// <summary>
    /// 商店自动删牌（Phase 4 增量 v3，2026-09-18，默认开；2026-12-06 起 = 用户当前配置）：达到金币保底就替瓦库买一次删牌服务，
    /// 用 Remove 场景的选牌优先级挑一张删掉。**自实现**原版流程（原版入口会广播消息且读同步器
    /// 自己的 _localPlayerId，多控下不安全）。仅 shopAssist 开启时生效。
    /// </summary>
    public bool shopAssistBuyRemoval { get; set; } = true;

    /// <summary>
    /// 自有统计角标（默认开；2026-12-06 起 = 用户当前配置）：开启后在
    /// 「奖励选牌卡 / 商店卡 / 事件选项按钮」右下角显示个人记录器算出的总抓取率/总选择率（XX%），
    /// 鼠标悬停时在 hover tip 下方追加一块自绘弹窗（分幕首抓/重复抓取率或分幕选择率 + 整体胜率）。
    /// 只显示本地个人统计，与皮皮军师/SkadaHelper 社区统计 UI 完全分开；无社区数据参与。
    /// </summary>
    public bool statBadge { get; set; } = true;

    /// <summary>
    /// 自有统计角标在目标（卡/事件选项）内的位置：bottomRight / bottomLeft / topRight / topLeft。
    /// 默认 **bottomRight**（2026-12-06 起 = 用户当前配置）。旧默认 bottomLeft 的理由：皮皮军师（SkadaHelper）自己会把社区统计标签画在卡的右侧，
    /// 放右下会与它重叠并被我们的顶层 overlay 盖住。
    /// </summary>
    public string statBadgeCorner { get; set; } = WakuuStatBadgeCorner.Default;

    /// <summary>
    /// 统计角标的数据来源档位（默认 `personalThenCommunity` = 个人优先 + 社区兜底；2026-12-06 起 = 用户当前配置）：
    /// - `personalOnly`：只用自己打出来的个人统计；
    /// - `personalThenCommunity`：个人优先，该卡**没有个人记录**时才用社区抓取率补足；
    /// - `blended`：个人与社区按伪计数加权**融合成一个**抓取率（个人样本越多越主导）。
    /// 始终只显示一个百分比；社区数据来自皮皮军师（SkadaHelper）数据接口。
    /// </summary>
    public string statBadgeSource { get; set; } = WakuuStatBadgeSource.Default;

    /// <summary>
    /// 召唤物血量显示（r86，默认开）：本地多控顶部的「玩家状态条」上，给每个拥有召唤物的玩家
    /// 在 HP 条旁显示其全部宠物/召唤物血条（Osty、以及任何走原版 AddPet/pet 体系的 mod 召唤物，
    /// 如 TheQueen/女王的 minion）。判据是玩家自己 PlayerCombatState.Pets，不依赖角色职业
    /// （Osty 可由亡灵契约师为别人召唤、其它角色也能合法持有 Necrobinder 卡召唤）。
    /// 一只召唤物一行迷你血条 + 名字与 HP 数字；死亡（尸体保留可复活阶段）显示 0-X 置灰。
    /// </summary>
    public bool petHpBadge { get; set; } = true;

    /// <summary>
    /// 玩家状态角标（QOL-3，默认开）：本地多控顶部的「玩家状态条」上，除了召唤物血条，
    /// 再为每位玩家显示**按本人那份算**的关键计数：
    /// <list type="bullet">
    /// <item>污染（<c>TaintedPower</c>）—— 他身上的 debuff，层数 = 攻击加成；</item>
    /// <item>沙坑（<c>SandpitPower</c>）—— 无厌沙虫身上的 buff，但**每个玩家一份实例**；
    /// 原版只在 boss 血条下画其中一份，这里按 `Target == 该玩家` 取他自己那一份。</item>
    /// </list>
    /// 只做显示，不改变任何玩法判定；0 层不显示。
    /// </summary>
    public bool seatStatusBadge { get; set; } = true;

    /// <summary>
    /// **前台角色脚下光环**（r410，默认开）：战斗里给"当前前台/正在操作的那个角色"脚下画一个柔光金环，
    /// 12 席且立绘相近时一眼看出现在是谁在行动。纯视觉（`MouseFilter=Ignore`），不碰任何逻辑；
    /// 跟随切人、角色死亡自动隐藏，随生物节点一起释放（不退局残留）。
    /// 上游 v1.34 的 <c>showActiveCharacterMarker</c> 同款做法 —— 原版那条白色悬停描边在 Spine 场景的
    /// shader 里，C# 改不到，只能自绘。
    /// </summary>
    public bool activeSeatAura { get; set; } = true;

    /// <summary>
    /// **角色头顶号位标签**（2026-12-07，默认开）：本地多控时给每个本地席位的立绘头顶挂一个小徽标，
    /// 写 <c>P3</c>（真人席位）/ <c>B3</c>（瓦库席位），编号与顶部玩家条上的 <c>Player 3</c> / <c>Bot 3</c>
    /// 同源（<c>LocalSeatLabels</c> 的会话席位序，不是立绘左右顺序）。**当前前台那一席金色**，瓦库席位淡青、
    /// 其余真人白色；12 席且立绘相近时不用来回看顶部就知道谁是谁。只挂本地会话席位（战神/四权分身这类
    /// 临时席位不挂），角色死亡/逃跑当拍就摘。纯视觉、`MouseFilter=Ignore`，随生物节点一起释放。
    /// </summary>
    public bool seatIndexLabel { get; set; } = true;

    /// <summary>
    /// **顶部玩家状态条的切人箭头**（r417，默认开）：本地多控时每位玩家的状态条右侧会挂一个
    /// 「◀」箭头按钮（<c>LocalMultiplayerPlayerStateSwitchUi</c>），点一下切到该角色，并顶掉原来的玩家编号。
    /// 关掉 = **隐藏这些箭头**、状态条恢复显示原来的玩家编号；切人仍可用 Tab / 小键盘 / 右键点该行 /
    /// 队友面板里的「切到这个角色」按钮。
    /// </summary>
    public bool switchArrows { get; set; } = true;

    /// <summary>
    /// **背景角色血条/格挡条条件常显**（r410，默认关；2026-12-06 起 = 用户当前配置）：原版对"非本地玩家"的血条是**悬停才显示**，
    /// 所以队友挨打掉了多少血、有多少格挡基本看不见。开启后，只要该席「血量不满**或**格挡 &gt; 0」
    /// 就把它的原版状态条常显；满血无格挡时照旧隐藏（12 席不挤屏）。
    /// 判据见 <see cref="PartyStatusVisibilityPolicy"/>；关掉 = 完全回到原版悬停显示。
    /// </summary>
    public bool alwaysShowPartyStatus { get; set; } = false;

    // r419：「progressParseNoiseFilter」已随该功能拆到独立的本地 mod
    // （D:\Download\pain\ProgressParseNoiseFilter\，不进 git / 不发布）。
    // 这里刻意保留这个键的**说明**但不读取：旧 json 里残留的该键会被 JSON 反序列化直接忽略。

    /// <summary>
    /// **极速模式（Blitz）商店自动购买**（**默认开**；2026-12-06 起 = 用户当前配置）。
    ///
    /// <para>极速商店与原版不同：6 个格子（5 个非诅咒档 + 1 个诅咒档）、**每次进店 3 次购买机会**、
    /// 条目全部 <c>Cost = 0</c>（不花金币，代价只有诅咒 / 牌组被改动）。</para>
    ///
    /// <para>开启后进店即替**所有瓦库形态席位**按判定表买（<see cref="BlitzShopBuyPolicy"/>）：
    /// 保命回复 → 诅咒选择（补次数）→ 卡牌奖励类 → 遗物 → 升级稀有卡 → 删牌 → 升级/附魔/变化 → 药水；
    /// 次数用不完时允许用非诅咒档填满（用户原话「允许买非诅咒」）。</para>
    ///
    /// <para>⚠ 前置：奖励自动领取三个开关（<c>autoClaimCards</c> / <c>autoClaimGoldRelics</c> /
    /// <c>autoClaimPotions</c>）必须全开 —— 商店条目一半靠奖励界面结算，关着会弹屏等人点。</para>
    /// </summary>
    public bool blitzShopAutoBuy { get; set; } = true;

    /// <summary>
    /// 跳过「其他人」的回合开始抽牌演出（改进-1，默认开；2026-12-06 起 = 用户当前配置）。
    /// 本地多控下回合开始会依次把前台切到每个真人玩家、逐个播完自动抽牌动画再切下一个，
    /// 满员（10+ 玩家）时要等很久。开启后回合开始**只保留当前正在看的那位**的演出：
    /// 其他人的回合开始不再切前台 —— 原版对非本地玩家（<c>LocalContext.IsMe == false</c>）的
    /// Draw→Hand 本来就不建卡牌节点、不做补间（见 CardPileCmd.GetTweenForCardsChangingPiles），
    /// 所以这些人的抽牌瞬时生效、数据照常，之后切到该角色时按手牌区重建 UI 即可看到手牌。
    /// 默认关（关 = 与既有观感完全一致）。
    /// </summary>
    public bool skipTurnStartDrawAnim { get; set; } = true;

    /// <summary>
    /// 瓦库出牌加速（改进-2 / r117，**默认关**；2026-12-06 起 = 用户当前配置）：瓦库自动出牌时给 <c>CardCmd.AutoPlay</c> 传
    /// <c>skipCardPileVisuals: true</c>，跳过「牌飞向 Play 区 + 烟雾 VFX + 各牌堆补间」与两段固定等待
    /// （`CustomScaledWait(0.25~0.35)` / `(0.15~0.3)`，见 `CardModel.OnPlayWrapper`）。
    /// r116 埋点实测瓦库每张牌约 1.0~1.4s，多瓦库又是**串行**的（每张牌耗时直接相加成总时长），
    /// 所以这是收益最大的加速点；该参数是游戏官方给自动出牌场景（Havoc / 复制药水）用的，不改数据语义。
    /// 关闭 = 恢复完整出牌动画（观感与旧版一致）。
    ///
    /// 另：<see cref="vakuuPlayQueue"/> 的**队列路径**同样吃本开关（见 `CardPlayVisualsSkipPatch` /
    /// `WakuuPlaySpeedPolicy.ShouldSkipCardPileVisualsForQueuedPlay`）—— 队列出牌由 <c>PlayCardAction</c>
    /// 自己调 <c>OnPlayWrapper</c>，没有形参可传，只能靠前缀补丁强制置 true；它只能跳过收尾固定等待与
    /// 结算堆补间（约 0.15~0.3s/张），因为 <c>isAutoPlay: false</c> 分支本来就不走前段等待。
    /// </summary>
    public bool fastVakuuPlay { get; set; } = false;

    /// <summary>
    /// 瓦库出牌走原生动作队列（改进-2 / 方案 D，**默认开** —— 2026-09-26 由实验档转正）：
    /// 开启后瓦库出牌不再用 inline 的 <c>CardCmd.AutoPlay</c>，而是像真人/远端玩家一样
    /// <c>new PlayCardAction(card, target)</c> 入**该瓦库自己的**动作队列
    /// （<c>ActionQueueSynchronizer.RequestEnqueue</c> —— 原版 <c>CardModel.EnqueueManualPlay</c> 就是这一行）。
    /// 换来的是多人模式的真实语义（"某人等自己的选择时，别人照常出牌"）；代价是三条刻意的语义迁移
    /// （见 <see cref="WakuuPlayQueuePolicy"/> 与方案 §12.2）：
    /// ① <c>isAutoPlay</c> 由 true 变 false（`VoidFormPower` / `PaelsEye` / `UnceasingTop` 等牌对瓦库出牌的统计与触发会变）；
    /// ② `Any` 类目标必须由调用方**构造前**解析好，解析不到则牌留在手牌（比 AutoPlay 的"进堆"更严格）；
    /// ③ <c>SpendResources</c> 由动作自己调用，外层**绝不能再花一次**（否则双重扣费）。
    /// **转正依据**（方案 §12.15，14 份归档会话）：回归全 0（`收回滞留节点` / `幽灵弹层` / `add_child failed`）；
    /// 关掉本项即回到既有 inline 行为。
    /// </summary>
    public bool vakuuPlayQueue { get; set; } = true;

    /// <summary>
    /// 瓦库并发出牌（改进-2 / 方案 D 的最终目标，**默认开** —— 2026-09-26 由实验档转正，仅在
    /// <see cref="vakuuPlayQueue"/> 开启时生效）。
    ///
    /// 开启后，出牌循环**不再抢占全局 1 槽的 `SelectorScopeGate`**，看门狗调度也不再因
    /// 「已有作用域在飞」被挡 —— 多个瓦库真正重叠："某个瓦库在等自己的选牌时，其他瓦库与真人照常出牌"
    /// （原版 `ActionQueueSet.GetReadyAction` 会跳过等选择的队列，这是多人模式的真实语义）。
    /// 两种选择各归各的路由由 Phase 1（r113）的 `WakuuSelectorRegistry` 承担。
    ///
    /// 代价与前提（详见方案 §12.11）：必须走队列路径（`vakuuPlayQueue` 开），否则闸门照旧；
    /// 并发时不再把 `LocalContext.NetId` 钉在瓦库身上（出牌由游戏全局单泵执行、归属走注册表分发），
    /// 因此瓦库出牌的**前台视觉**会更接近"后台托管"的观感。
    /// **转正依据**（方案 §12.15）：1 真人 + 3 瓦库同回合的启动延迟增量为**中位 14ms**
    /// （inline 基线是秒级 494→6297→9724ms，第 3 个瓦库 9.7s → 95ms），8 个多瓦库回合无一达到秒级；14 会话零回归。
    /// 关掉本项即回到"抢全局闸门"的串行行为。
    /// </summary>
    public bool vakuuPlayOverlap { get; set; } = true;

    /// <summary>
    /// 瓦库托管视角策略（改进-2 / Phase 0，默认 `never` **不跟随**，2026-09-10 用户拍板）：
    /// - `never`：瓦库全程不抢视角；只保留两处防软锁兜底（作用域外真人交互选牌、安全网超时救援）；
    /// - `keyNodes`：仅关键节点跟随 —— 瓦库**回合开始**时切过去一次（看到轮到谁、抽了什么），日常出牌不跟随；
    /// - `always`：全程跟随（回合开始/结束、Hook 入队、出牌前都切），≈ 关闭「后台托管」的观感。
    /// 仅当 `backgroundMode` 为 true 时生效；后台托管关闭时一律按 `always`（向后兼容）。
    /// 取值见 WakuuViewModes（纯逻辑单一来源）。
    /// </summary>
    public string vakuuViewMode { get; set; } = WakuuViewModes.Default;

    public string eventChoiceMode { get; set; } = WakuuChoiceModes.Random;

    public string cardPickMode { get; set; } = WakuuChoiceModes.Last;

    /// <summary>
    /// 战斗中决策大脑：heuristic=启发式（默认，即"最左可打牌"的原逻辑，行为零变化）/
    /// scored=启发式评分（§18.2 轻量评分 + 目标选择升级）/ auto=自动探测可用求解器。
    /// </summary>
    public string vakuuBrain { get; set; } = WakuuBrainModes.Scored;

    /// <summary>
    /// **联机机器人（Co-op Bots）接管席位**（POC 临时入口，默认空 = 一个都不接管）：
    /// 逗号分隔的席位号（如 <c>"2"</c> / <c>"2,3"</c>；席位号 = 局内 netId，与瓦库勾选同一套编号）。
    /// 进局时本 mod 对这些席位调 <c>CoopBots.AutoPilot.Set(netId, true)</c>，由第三方 mod 代替其作答；
    /// 未安装 Co-op Bots 时这些席位只是回落真人/瓦库，不致命。
    /// 与瓦库名单**互斥**（同时勾选时以联机机器人优先并打 WARN，见《Co-op_Bots联机队友兼容可行性分析》§4.3）。
    /// Phase 1 会把它换成选人屏三态钮 + 存档标记，届时本键保留兼容读。
    /// </summary>
    public string coopBotsSeats { get; set; } = string.Empty;
}

/// <summary>瓦库大脑模式取值常量（单一来源）。</summary>
internal static class WakuuBrainModes
{
    public const string Heuristic = "heuristic";

    /// <summary>启发式评分大脑（§18.2，2026-09-20 新增）：按卡牌评分排序出牌 + 目标选择升级。</summary>
    public const string Scored = "scored";

    public const string Auto = "auto";
}

/// <summary>
/// 配置的 JSON 解析/序列化纯函数（无 IO）。解析失败抛 JsonException，由调用方决定兜底策略。
/// </summary>
internal static class WakuuConfigJson
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>解析配置 json；输入 null 返回 null（沿用当前生效值的语义由调用方处理）。</summary>
    public static WakuuConfigData? Parse(string json)
    {
        WakuuConfigData? data = JsonSerializer.Deserialize<WakuuConfigData>(json, JsonOptions);
        if (data != null)
        {
            MigrateLegacyKeys(json, data);
        }

        return data;
    }

    /// <summary>
    /// **旧键兼容迁移**（r140，Vakuu 拼写统一）：游戏里这个角色官方拼写是 <c>Vakuu</c>，
    /// 而模组早期的配置键写成了 <c>Wakuu</c>。键名统一后，玩家盘上那份旧 json 里的旧键
    /// 若没人管，升级一次设置就会被打回默认值 —— 所以在这里把旧值搬到新字段。
    ///
    /// 旧 → 新：`fastWakuuPlay` → `fastVakuuPlay`、`wakuuPlayQueue` → `vakuuPlayQueue`、
    /// `wakuuPlayOverlap` → `vakuuPlayOverlap`、`wakuuViewMode` → `vakuuViewMode`、
    /// `wakuuBrain` → `vakuuBrain`、`keepWakuuFormRelic` → `keepVakuuFormRelic`。
    ///
    /// 规则：
    /// <list type="bullet">
    /// <item>**新键已存在时以新键为准**（玩家若已手工改用新键，旧键不再覆盖它）；</item>
    /// <item>写盘只输出新键 ⇒ 旧键自然淘汰，不需要额外的"删除旧字段"逻辑；</item>
    /// <item>迁移是**尽力而为**：注释 / 尾逗号由解析选项容忍，任何异常一律吞掉 ——
    /// 绝不能让"迁移"把"本来能读的配置"变成"读不了"。</item>
    /// </list>
    /// </summary>
    private static void MigrateLegacyKeys(string json, WakuuConfigData data)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });

            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            if (!HasKey(root, nameof(WakuuConfigData.keepVakuuFormRelic))
                && TryReadBool(root, "keepWakuuFormRelic", out bool keepForm))
            {
                data.keepVakuuFormRelic = keepForm;
            }

            if (!HasKey(root, nameof(WakuuConfigData.fastVakuuPlay))
                && TryReadBool(root, "fastWakuuPlay", out bool fastPlay))
            {
                data.fastVakuuPlay = fastPlay;
            }

            if (!HasKey(root, nameof(WakuuConfigData.vakuuPlayQueue))
                && TryReadBool(root, "wakuuPlayQueue", out bool playQueue))
            {
                data.vakuuPlayQueue = playQueue;
            }

            if (!HasKey(root, nameof(WakuuConfigData.vakuuPlayOverlap))
                && TryReadBool(root, "wakuuPlayOverlap", out bool playOverlap))
            {
                data.vakuuPlayOverlap = playOverlap;
            }

            if (!HasKey(root, nameof(WakuuConfigData.vakuuViewMode))
                && TryReadString(root, "wakuuViewMode", out string viewMode))
            {
                data.vakuuViewMode = viewMode;
            }

            if (!HasKey(root, nameof(WakuuConfigData.vakuuBrain))
                && TryReadString(root, "wakuuBrain", out string brain))
            {
                data.vakuuBrain = brain;
            }
        }
        catch (Exception)
        {
            // 迁移失败不影响已反序列化出的配置：旧键按"未设置"处理（等同默认值）。
        }
    }

    /// <summary>json 里是否存在该键（不区分大小写，与反序列化口径一致）。</summary>
    private static bool HasKey(JsonElement root, string name)
    {
        foreach (JsonProperty property in root.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryReadBool(JsonElement root, string key, out bool value)
    {
        value = false;
        if (!root.TryGetProperty(key, out JsonElement element)
            || (element.ValueKind != JsonValueKind.True && element.ValueKind != JsonValueKind.False))
        {
            return false;
        }

        value = element.GetBoolean();
        return true;
    }

    private static bool TryReadString(JsonElement root, string key, out string value)
    {
        value = string.Empty;
        if (!root.TryGetProperty(key, out JsonElement element) || element.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        string? text = element.GetString();
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        value = text;
        return true;
    }

    /// <summary>序列化为缩进 json 文本。</summary>
    public static string Serialize(WakuuConfigData data)
    {
        return JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true });
    }
}
