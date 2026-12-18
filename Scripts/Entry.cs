using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Models.CardPools;
using MegaCrit.Sts2.Core.Models.RelicPools;
using LocalMultiControl.Scripts.Models.Cards;
using LocalMultiControl.Scripts.Models.Relics;
using LocalMultiControl.Scripts.Patch;
using LocalMultiControl.Scripts.Runtime;

namespace LocalMultiControl.Scripts.Scripts;

[ModInitializer(nameof(Init))]
public partial class Entry
{
    // r205：会话级可变状态收进 SelfCoopSessionState（R5-3）——「进 / 出大厅、进 / 退局、读档窗口」
    //       三条时序共用同一关闭出口（LeaveSession），复位矩阵可单测；对外调用点零改动
    //       （转发成员的名字与可见性保持原样）。
    // r206：手牌 UI 加入守卫扩到「非选牌期间」—— 共享手牌 UI 只显示受控席位的手牌，
    //       拦住瓦库（后台托管席位）的牌节点经取消出牌 / 回手牌路径漏进真人手牌（幽灵牌）。
    // r207：同一条守卫的两条分支都补"淡出回收"—— 只拦不回收会让卡面停在屏幕中间不动
    //       （实机：瓦库打【群情激愤】时真人那侧正在选牌，选牌分支把节点拦下却没人收）。
    // r208：瓦库四功能开工（第一件「净化」，默认关）—— 休息处给真人席位注入「净化」选项，
    //       先弹新造的局内「选玩家」选择器选目标瓦库，再走原版删牌界面删其最多 5 张牌；
    //       顺带把选择器守卫从"类型白名单"改成"按 WakuuSelectorRegistry 登记身份判"。
    // r209：r208 实机两个缺陷 —— ① 缺图标被 AssetCache 记 failed ⇒ RestSiteOption.Icon 抛异常，
    //       NRestSiteButton.Reload 在"设图标"处中断 ⇒ 按钮连名字都没设上（实机显示占位文字"Dig"）；
    //       改为 AssetPaths 返空 + 借用原版【烹饪】图标注册到本路径。
    //       ② 瓦库「作用域外牌组选牌自动作答」把净化选牌替真人答了（真人看不到删牌界面）⇒ 新增
    //       CardSelectWakuuTurnStartAutoAnswerPatch.SuppressForHumanChoice 作用域，净化流程内压制。
    // r210：r209 的图标修法不彻底 —— 借原版图标拿到的实例是 AssetCache 的「missed cache 资产」，
    //       进房时 UnloadMissedCacheAssets 会 Dispose 它，缓存里的别名随即悬空 ⇒ Icon 返 null ⇒
    //       NThoughtBubbleVfx.SetTexture(null) 抛 NotImplementedException 冒穿 ChooseOption，
    //       整次「点选项」被中断（实机：净化要点两下）。改为在 LocalRestSiteOptionIcon 里
    //       用 GetImage() + ImageTexture.CreateFromImage 造**自持**纹理副本（抽成四功能共用工具）。
    // r211：r210 仍"没变化" —— 根因是 PreloadManager.LoadAssetSets 用「已缓存 − 本房间需求集」的**差集**
    //       决定卸载谁：r210 把 AssetPaths 覆写成空 ⇒ 我们的 icon 路径不在需求集里 ⇒ 注册好 5 行后就被
    //       卸载并 Dispose，Icon 又变 null。修法 = **不覆写 AssetPaths**（路径留在需求集里）+ 预加载前登记
    //       自持纹理（needLoaded 因已缓存而跳过它）⇒ 既不被卸、也不加载不存在的文件。
    // r212：再加一道兜底 —— 选项 IsEnabled 求值（建按钮时）时补一次图标注册，防时序意外。
    // r213：瓦库四功能第二件「我们联合」（默认关）—— 战斗界面加一个「我们联合」按钮（每场一次）：
    //       ① 从自己卡组**复制** 1 张 → 指定瓦库战斗手牌；② 从指定瓦库卡组**复制** 1 张 → 自己手牌
    //       （双向复制、主卡组不动）。建卡走 CombatState.CreateCard、塞手牌走 CardPileCmd.Add(PileType.Hand)，
    //       选牌走 CardSelectCmd.FromDeckGeneric + 两道防护（PushChoiceOwner / SuppressForHumanChoice）。
    // r213b：② 我们联合首测报「复制了没效果」—— 日志 `我们联合执行失败: Mutable model of type X used in incorrect place.`：
    //       建卡用 CombatState.CreateCard(卡组牌, 目标) 是错的（它要**规范模型**，内部 ToMutable() → AssertCanonical()
    //       会抛 MutableModelException），而喂 canonical 又会丢升级/附魔。改走
    //       CombatState.CloneCard(可变实例)（保留当前状态）+ CardModel.GiveToAnotherPlayer(目标) 改归属。
    // r215：用户报「打一半我和瓦库的立绘左右站位对调了」（不影响战斗）—— 原版站位只在
    //       NCombatRoom.CreateAllyNodes 里按 LocalContext.IsMe 排一次，本地多控下"谁是『我』"会漂。
    //       本轮只加**诊断**（不改行为）：入战站位快照 + 逐帧位移探针（LocalCreaturePositionProbe），
    //       等下一局复现时定位是"一开始就摆反"还是"中途被谁挪的"。
    // r216：瓦库四功能第三件「炼化」（默认关）—— 休息处给真人席位注入「炼化」选项：
    //       选目标瓦库 → 收编卡牌（档位 不限/20/5，至少 1 张）→ 选收编 1 件遗物（排除耳环/形态）
    //       → 按比例收编血量与血上限（GainMaxHp）→ 炼掉目标（SetMaxHpInternal(0) + Kill(force:true)）。
    //       席位不摘名单、不缩队、不做存档标记（用户拍板「炼化了≠死透了」）。
    //       同时把选玩家/选遗物弹层抽成共用基建 LocalWakuuChoiceOverlay（行为不变，日志锚点不变）。
    // r217：用户实机小测（r216）反馈 ——
    //  ① **战斗中两人立绘又换位**：r215 的位移探针这次采到了（快照反而一行没打：`NCombatRoom._Ready`
    //     那一刻 `CombatManager.IsInProgress` 还是 false ⇒ 旧实现静默 return）。实锤换位是
    //     **第三方 NinjaSlayer 的 `YamotoKokiAllyLayoutPatch`** 重排站位（它给自己的同伴排布局，
    //     先按 `LocalContext.IsMe` 给 `PositionPlayersAndPets` 的入参排序）；
    //     而原版落位是 `foreach(node) if (IsMe(node)) list.Insert(0, node)` —— 我们的 IsMe 放行口子
    //     让"瓦库也算 me"⇒ **两个 me 被 Insert(0) 反转相对次序** ⇒ 每次它重排就把两人对调。
    //     修法 = 把该调用方加进放行黑名单（维持原判 ⇒ 全场只有一个 me，排序确定、重排不再对调）；
    //     同时把入战快照判定放宽 + 首次采样兜底 + 跳过原因日志，防下次又"一片空白"。
    //  ② **炼化选遗物一页放不下** ⇒ 选玩家/选遗物/选药水共用的弹层加滚动（列表封顶 520px）。
    //  ③ 炼化加两个开关：`refineTakeVakuuAssets`（默认开；关掉则不吃瓦库的牌与遗物，
    //     给"日后把瓦库复活"留活路）、`refineTakeVakuuPotions`（默认开；自选 1 瓶药水后
    //     移除瓦库全部药水；真人药水栏满则整步跳过、不动它的药水）。
    // r218：用户小测 r217 的两条 ——
    //  ① **修 BUG**：药水"跳过"分支照样把瓦库药水删了（实机 10742 `炼化跳过药水收编: … 真人空位=False`
    //     紧接 10744 `移除瓦库药水=4`）。修法 = 把"拿走"与"移除"解耦：只有**真的拿走了 ≥1 瓶**
    //     才移除瓦库其余药水；跳过 / 一瓶不拿都**不动**它的药水。
    //  ② **药水改多选**（用户口径「瓦库都死了，我不是想拿几瓶就拿几瓶」）：共用弹层加**多选模式**
    //     （行可反复勾选、标题下显示 `已选 x/N`、确认按钮显示件数），选药水走
    //     `LocalWakuuPotionPicker.PickManyAsync(…, maxSelect)`，上限 = 真人药水栏**空位数**
    //     （与"战斗奖励拿药水"同口径），确认后没拿的也一并移除。
    // r219：用户两条口径 ——
    //  ① 「遗物要玩家拿走了瓦库就没有了；要防的是**无限强力遗物**；重复件本身是正常玩法」：
    //     遗物收编本来就是"先 RelicCmd.Remove 再授新实例"（真·拿走，不是复制），但**一旦移除被第三方前缀
    //     拦下**，继续授副本就等于白送一件 ⇒ 反复炼化同一件强力遗物可无限复制。故本轮加两道
    //     "先确认拿走、再给新的"守卫 + 证据日志：遗物 = Remove 后校验目标身上已无该遗物（未生效就放弃收编）；
    //     药水 = 改成**先全部移除（逐瓶校验）再授**，且只授"确实已移除"的那些。
    //     **不**做"玩家已有同件就过滤"（重复件是用户认可的正常玩法）。
    //  ② 「遗物也要能拿多件，且有多档（1/3/5/任意），不然最多拿 1 件收益太低、不如让瓦库活着」：
    //     新增档位 `refineRelicLimit`（**默认 any=不限**，循环 不限→5→3→1），选遗物改**多选弹层**
    //     （复用 r218 给药水做的多选模式 `PickIndexesAsync`），上限 = 档位与候选数取小；
    //     选项描述加 `{Relics}` 占位符。
    // r220：用户小测 r219 后两条 ——
    //  ① **炼化时"不能一张牌都不要"妨碍玩小卡组** ⇒ 卡组选牌界面 `Min` 1 → **0**（可一张不选）。
    //     代价：`Min=0` 后"确认 0 张"与"取消/关闭"都返回空表、无法区分 ⇒ 该步不再有"取消 = 中止"，
    //     空返回一律按"不拿牌、继续炼化"处理；想中止整次炼化请用选目标 / 选遗物 / 选药水三步的取消。
    //     选牌提示文案也写明"可以一张都不选，直接确认"。
    //  ② **两条日志措辞**（r219 实测时一度被误读）：`炼化未拿走任何药水（已确认「不拿」）` 现在只在
    //     "弹层里确认了 0 瓶"时打（整步跳过另有日志）；`RestSitePatch` 的 `休息区选项执行失败`
    //     改为 `休息区选项返回 false，不触发自动切人（我方自定义选项的取消属正常）`。
    // r221：r220 那局"炼化时一张牌都不选 ⇒ 直接退出炼化"的**根因 = 我自己漏删的一段代码**：
    //   `SelectCardsAsync` 里还留着 r219 时代的 `if (selected.Count == 0) return null;`，
    //   而 r220 已把签名改成非空、调用点直接读 `.Count` ⇒ 0 张时抛 NRE 冒穿 OnSelect
    //   （实机日志：`Player … chose cards []` 紧接 `NullReferenceException at RefineWakuuRestSiteOption.OnSelect()`）。
    //   修法 = 删掉那段（空表就是"不拿牌"）+ 给 OnSelect 包一层 try/catch 兜底（打异常全文 + 返回 false 不消费选项），
    //   并把炼化那一组新文件统一加 `#nullable enable`（项目级没开可空检查 ⇒ 这类"声明非空却返回 null"
    //   以前编译器不会提醒；开了之后构建门禁的 0 警告要求就是一道闸）。
    //   同轮确认：**站位修复实机通过**（快照 `source=first-tick` 只有一个 `IsMe=True`，
    //   位移探针全程只有等量抖动、再没出现"节点索引 1→0 / 0→1"的对调）。
    // r222：用户实机「炼化瓦库后**结束回合、敌方回合不会开始**」的根因定位与修复 ——
    //   `Combat #2 turn loop died … KeyNotFoundException: The given key 'Player' was not present in the dictionary`
    //   ← 第三方 **LexNinja2 的 `LexKelaSingleton.AfterSideTurnEnd`**：它按 `CurrentCombatState.Players`
    //   直接索引两个 `Dictionary<Player,bool>`（`_isActive`/`_usedLexKela`），而这两个键**只在
    //   该玩家"开始过回合"时写入** ⇒ 被炼化的瓦库**死在战斗外**、下一场战斗里一直在 Players 里却
    //   永不开始回合 ⇒ 键缺失 ⇒ 首次侧回合结束就抛 ⇒ 回合循环死掉。
    //   修法 = 新增 `LexNinja2KelaTurnEndGuardPatch`（延迟补丁：在它的 `AfterSideTurnEnd` 前把
    //   本场所有玩家在两个字典里补齐缺失键，补 false），只在本地多控会话生效、未装该 mod 只记日志；
    //   挂载点 = Entry 阶段 3 / 每次进局 / 战斗房间就绪（它的程序集常晚于本 mod 的 PatchAll）。
    //   另：入战快照新增 `已死席位=[…]`（这类"死在战斗外的席位"是第三方按回合登记状态的通用前提缺口）。
    // r223：r222 那局的两条 ERROR 定性（一条是我方副作用，已修；一条是游戏自身分支，记档）——
    //  ① **我方副作用（修）**：宝箱手势层 `NHandImageCollectionUpdateVisibilityPatch` 用
    //     `PeerInputSynchronizer.GetScreenType(playerId)` 探测屏幕类型，而它的实现是
    //     `GetOrCreateStateForPlayer(playerId).netScreenType` ⇒ **不存在就创建**；创建触发它自己的
    //     `StateAdded` ⇒ `NHandImageCollection.OnInputStateAdded` ⇒ `AddHand(playerId)`，而宝箱界面
    //     `Initialize` 已加过手势 ⇒ 游戏打 `[ERROR] Tried to add hand for player … twice!`
    //     （实机：炼化过的死席位 …327 没有输入状态，我们这次探测把它"造"了出来）。
    //     修法 = 改走**私有只读** `GetStateForPlayer(ulong)`（反射只解析一次）：拿不到状态就按"无屏幕类型"
    //     处理（调用方既有回退：用本机屏幕类型推断），**绝不产生副作用**；反射解析失败只 WARN 一次、
    //     退化为"不显示手势"（纯观感），换来不再触发那条游戏 ERROR。
    //  ② **游戏自身分支（记档，不改）**：进事件房间时游戏对每个玩家跑 `EventModel.BeginEvent`，
    //     碰到死席位会自己走 `if (player.Creature.IsDead) { Log.Error("The generic event death message
    //     should not appear!"); SetEventFinished(GENERIC.youAreDead.description); }` ⇒ 属"死者滞留"设计的
    //     **预期噪声**（vanilla 多人里"上一场死掉的队友"同类；游戏自己已把该席位的事件收尾），
    //     已记为复测契约"期望 0"的例外。
    //  同轮实证：LexKela 守卫**补键生效**（补键处数=2）且**回合循环正常**（两场战斗均能"结束回合 →
    //  自动补齐敌方回合就绪 → 敌方回合"）；整场站位**0 对调**；快照 `已死席位=[角色2]` 锚点生效。
    // r224~r226：④ 的前置功课 —— 验证「mod 自定卡如何挂进卡池」这条链路（当时叫「地狱战神验证」）。
    //  ① 一张占位卡 `Rarity=Event` 进 `EventCardPool`（该池全游戏**零获取入口**，不污染奖励/商店/战斗生成）；
    //     本项目**没有 PCK** ⇒ 覆写 PortraitPath 借原版卡立绘（同遗物借原版图标）。
    //  ② `ModHelper.AddModelToPool<EventCardPool, …>()` **必须早于游戏初始化**（卡池首次访问即冻结，
    //     再登记抛 `InvalidOperationException`）；卡类型本身由 `ModelDb.Init()` 经
    //     `GetSubtypesInMods<AbstractModel>` 自动扫到，**不用手动注册**。
    //  ③ 本地化运行期注入 `cards` 表（缺键会让 LocString 抛 LocException 冒穿渲染），
    //     自检锚点挂在**初始化早期**（r225 教训：挂"每次进局"的话，用户在主菜单开卡牌库就永远看不到锚点；
    //     r226 改为 `LocManager.Initialize()` 后置注入 + `ModelDb.Preload()` 后置自检，两个目标都进
    //     `OptionalPatchTargets`，缺了只 WARN）。
    // r227（2026-10-07）：**转正为功能首版「瓦库的爹」（遗物 + 三张占位牌）**。
    //  命名口径（2026-12-05 用户改回）：本功能中文名 = **地狱战神**（港漫招式名）；「战灵召唤」为曾用名，
    //  代码标识 / 配置键（hellwarGod / Hellwar*）不变；英文名仍用 War God Summon。
    //  （原 2026-10-06 口径「地狱战神这个名字留给战灵召唤」已作废。）
    //  本条（遗物 + 我挡/你攻/合体 三张占位牌）叫**瓦库的爹** ⇒ 代码里 `HellGod*` 一律改名 `Daddy*`
    //  （占位卡已"转正"成三张牌之一，于是旧验证卡删除）。
    //  ① 三张占位牌 `LocalWakuuDaddy{Shield,Focus,Merge}Card`：0 费技能、`Rarity=Event`、**效果留空**
    //     （打出去只消耗 0 费）；目标类型照提案 §5.1（我挡/合体 = AnyAlly，你攻 = AnyEnemy）；
    //     升级 = 加「保留」（`OnUpgrade → AddKeyword(Retain)`，原版 Anointed 同款）。
    //  ② 遗物 `LocalWakuuDaddyRelic` 进 `EventRelicPool`；效果 = **战斗开始时给这 3 张牌**
    //     （`AfterSideTurnStart` + `TurnNumber == 1`，原版 BigHat 同款写法）。
    //  ③ 发放：配置开关 `vakuuDaddy`（**默认关**）开时，开局给**真人席位**发一件（判据是纯逻辑
    //     `WakuuDaddyPolicy.ShouldGrantRelic`，瓦库席位不发 —— 它们已有托管遗物）。
    //  ④ 自检锚点改名 `[瓦库的爹验证]`（内容 = 三张牌 + 遗物 的 入池/本地化/立绘 四项）。
    // r228（2026-10-07）：**三张牌的效果实装**（r227 只做了框架）。
    //  ① 【我挡】= 给队友挂 `LocalWakuuDaddyShieldPower`：`ModifyUnblockedDamageTarget` 把攻击伤害转给施牌者
    //     （照原版 `DieForYouPower`，那是原版唯一的伤害重定向）+ `ModifyDamageMultiplicative` 返回 0.5
    //     （照 `GuardedPower`）⇒ "转移 + 只担一半"；敌方回合结束自删（照 `CoveredPower`）。
    //     该状态**故意不可见 + 关 VFX**：mod 没有 PCK ⇒ 图标固定取 power_atlas 里不存在的资源，
    //     可见状态下 `NPower.Reload` 会直接 ResourceLoader.Load 它 ⇒ 每次施加都留一条引擎 ERROR（见类注释）。
    //  ② 【你攻】= `WakuuDaddyCombatState.SetFocus` 登记集火目标，两个瓦库大脑解析 `AnyEnemy` 时优先取它
    //     （原版侧"敌人/玩家选目标"没有任何钩子可用，而瓦库的目标选择本来就在我们手里）。
    //  ③ 【合体】= 瓦库手牌改归属进施牌者手牌（`CardPileCmd.GiveToAnotherPlayer`）+ 能量搬运
    //     （`PlayerCmd.LoseEnergy`/`GainEnergy`）+ 本回合混抽/混弃（`WakuuDaddyMergePilePatch`：
    //     Draw 前缀把随机来源的牌搬进自己抽牌堆顶部后放行原版流程；DiscardAndDraw 前缀只改归属，
    //     让原版自己按 owner 落堆）。
    //  ④ 三张牌都补「抽 1 张牌」；「本回合」登记统一在**玩家侧回合结束**清空（`LocalWakuuDaddyRelic`），
    //     战斗结束再兜一次。
    // r229（2026-10-07，r228 首测后的两处修复）：
    //  ① 【我挡】"转过来的伤害不能格挡" ⇒ 重定向发生在被挡者格挡结算**之后**，承伤者天然是直接掉血；
    //     在 `ModifyHpLostAfterOsty`（重定向之后那条钩子）里用原版同一个 `Creature.DamageBlockInternal`
    //     补一次承伤者自己的格挡（`_redirectPending` 一次性标记确保只对该笔重定向生效，不会把直接挨打的
    //     那笔算两遍 —— `CreatureCmd.Damage:290→291` 之间没有 await，可安全用实例字段）。
    //     ⚠ 已知副作用：被挡者自己的格挡仍会先吃掉一部分（无法从钩子里绕过）。
    //  ② 【合体】"牌进手牌不显示、切人才出来" ⇒ `CardPileCmd.GiveToAnotherPlayer` 依赖"桌上已有的卡节点"，
    //     而瓦库的手牌节点不在共享手牌 UI 里 ⇒ 取不到节点就整个 return，什么都不画。改成
    //     `CardModel.GiveToAnotherPlayer`（改归属）+ `CardPileCmd.Add(牌, Hand)`（正常流程会建节点并挂进手牌）。
    // r230（2026-10-07，r229 首测后的关键修复）：
    //  🔴 **`CardModel.Pile` 是按 Owner 反查的**（`Pile => _owner?.Piles.FirstOrDefault(p => p.Cards.Contains(this))`）
    //     ⇒ 「跨玩家搬牌」的顺序是**铁律**：**先 `RemoveFromCurrentPile`（此时 Owner 还是原主、Pile 正确）→ 再
    //     `GiveToAnotherPlayer` 改归属 → 再 `CardPileCmd.Add`**。r229 我为了修"牌不显示"把顺序写成"先改归属再 Add"，
    //     结果改完归属 `Pile` 立刻变 null、`Add` 以为"牌不在任何牌堆里"而**跳过摘除** ⇒ 同一张牌同时挂在
    //     原主手牌 + 新主手牌上（一个实例两个牌堆）⇒ 瓦库把这张"自己的牌"每回合重打 60 次（撞护栏上限）、
    //     卡牌节点暴涨（实机泄漏 6.1 万 CanvasItem）= 严重卡顿（用户口径「超级卡」）。已按铁律修好。
    //  ① `LocalWakuuDaddyMergeCard` 手牌收编：先摘 → 改归属 → `CardPileCmd.Add(牌, Hand)`（顺序铁律 + 正常视觉路径）。
    //  ② 「合体混弃」：不要再"弃牌前改归属让原版按新 owner 落堆"（同一个坑）⇒ 改成 `DiscardAndDraw` **后置**：
    //     原版正常弃完，再把牌搬去掷硬币选中的那一方弃牌堆（先摘 → 改归属 → AddInternal，全同步内部方法）。
    //  ③ 兜底：瓦库自动出牌的手牌读数过滤掉"不属于它的牌"（`ResolveAutoplayHand`），命中打一条限流 WARN
    //     —— 即使将来再出现"牌没搬干净"，最坏也只是它不碰那张牌，而不会变成无限重打。
    // r231（2026-10-07，r230 实机日志判读后的小补）：
    //  ① **退局复位枢纽补登**：`WakuuDaddyCombatState.ResetForRun("run-cleanup")`（挂进 `OnRunCleanup`，与
    //     我们联合同款）—— 本登记处是进程级静态，而"战斗中途退出"既不走玩家侧回合结束、也不走战斗结束
    //     ⇒ 残留链接会在**下一局**同 NetId 的席位对上复活（判读 r230 那局日志时发现：那局中途退出，
    //     全程没有 `本回合登记已清空`）。
    //  ② `合体混抽` / `合体混弃` 两条日志补 `round=` —— r230 判读时正是"没写回合号"导致要额外反推
    //     那两次混抽属于哪一回合（是不是跨回合残留）。纯日志，无行为变化。
    // r240（2026-10-09）**战灵召唤 Phase 1**（原 ④「地狱战神」，design doc #21 §8）—— 只做"计数"这条线，
    // 战斗内召唤留到 Phase 2：
    //  ① 新遗物【地狱耳环】`Scripts/Models/Relics/LocalWakuuHellwarEarring.cs`：计数用原版原生三件套
    //     （`ShowCounter` + `DisplayAmount` + `[SavedProperty] int SpiritCount` ⇒ 存档往返与格子数字都白得）；
    //     兼 D5 档位落点（覆写 `ShouldDisableRemainingRestSiteOptions`，照原版 `MiniatureTent`）。
    //  ② 休息处新选项【分裂精神】`HellwarSplitSpiritOption`（注入点在 `RestSitePatch`，只给真人席位）：
    //     **先扣当前血量的档位百分比（默认 15%，向下取整，clamp ≥1 不扣死）→ 再给耳环 +1 计数**；
    //     扣血走 `CreatureCmd.SetCurrentHp`（非战斗环境安全，避开 `SetMaxHp(0)` 的 Log.Error 老坑）。
    //  ③ 纯逻辑 `HellwarSummonPolicy`（强度→成本 D7 / 可召唤判据 R6 / 扣血档位 D13）+ 单测；
    //     配置三项 `hellwarGod` / `hellwarSplitHpRatio`(10/15/20) / `hellwarSplitFree`（设置页三行）。
    //  ④ 内容挂点 `HellwarContentPatch`（LocManager 就绪后注入本地化 + ModelDb.Preload 后打"已就绪"锚点），
    //     与「瓦库的爹」同款；本轮**不新增目标方法**但新增补丁类 ⇒ 已登记 `PatchDomainMap` 与 targets 基线。
    // r241（2026-10-09，Phase 1 实机关单后的用户追加）：
    //  ① 🔴 **休息处选项横向滚动条**（用户：「选项太多了，导致有时候根本放不下」）——
    //     原版 `%ChoicesContainer` 是写死 799px 宽的居中 HBoxContainer，按钮 247px + 间隔 100px
    //     ⇒ **5 个选项就开始溢出**（实机 7 个时两端按钮被挤出屏幕、点不到）。做法：**只在真的溢出时**
    //     把它包进横向 `ScrollContainer`（`ScrollMode.Auto` ⇒ 不溢出时与原版逐像素一致；溢出时给可拖动 / 可滚轮
    //     的滚动条 + `FollowFocus` 让手柄也够得到）。两条硬要求（见 RestSiteOptionScrollRuntime 类注释）：
    //     **必须给 HBox 设 `CustomMinimumSize.X`**（否则超出的按钮会被 ScrollContainer 裁掉、永远够不到）、
    //     **包装层要向下加高**给滚动条留一行（否则按钮底部被切）。开关 `restSiteOptionScroll`（默认开）——
    //     用户口径「可能与其它 mod 功能重合，需要加个开关」。
    //  ② 「每进入新的一幕自动获得计数」（用户担心攒不出大招的量）：开关 `hellwarActGain`（默认关）+
    //     数量档位 `hellwarActGainAmount`（1 / **2（默认）** / 3）。落点 = **遗物自己的原版钩子 `AfterActEntered`**
    //     （零新增 Harmony 目标）+ 发放点补一次；**幂等靠存档字段 `LastRewardedActIndex`**（进局与进第 1 幕会
    //     两次经过同一条路、读档还会重进当前幕 ⇒ 没这条水位就会重复发）。
    //  ③ 【分裂精神】扣血档位**加「不扣血（0%）」**（用户追加），四档循环 0% → 10% → 15%（默认）→ 20%。
    //  ④ 【地狱耳环】风味文本按用户给的候选换掉（取"达摩经…战纹…地狱开始的时候"那段：直接点题且像遗物风味）。
    // r242（2026-10-09，r241 首测的三条症状全部由**同一个根因**造成）：
    //  用户：「滚动条起始处有问题，移到最左边什么选项都没有，移到 1/3 的位置才出现第一个选项，并且看不全选项文字，点不了选项」。
    //  🔴 **根因**：日志 `需要宽=7183, 可用宽=799, **buttons=21**` —— 游戏 `UpdateRestSiteOptions` 换选项时用
    //     `QueueFree` 销毁旧按钮，**那一帧旧按钮还在子节点列表里** ⇒ 我按 `GetChildCount()` 算宽度把 3 代 ×7 个
    //     全算了 ⇒ HBox 被撑到 7183 宽，而它 `alignment = Center` ⇒ **左侧多出约 2427px 空白**
    //     （"滚到最左什么都没有、1/3 处才见到第一个选项"），可见内容被夹在 `clip_contents` 边缘 ⇒ **文字看不全、
    //     且裁剪区外的部分不收鼠标 ⇒ 点不到**。
    //  ✅ 修法三条：① `ResolveRequiredWidth` **只数活着的选项按钮**（`IsQueuedForDeletion()` 过滤 + 只认 `NRestSiteButton`）；
    //     ② **自愈**：挂 `ChildEnteredTree` / `ChildExitingTree`（旧按钮**真的**退出树才触发）⇒ 下一帧重算内容宽，
    //     游戏自己调 `UpdateRestSiteOptions`（选完选项后的重排）也能跟上；
    //     ③ 溢出判据从"超过原版容器 799px"改成"**超过屏幕可用宽**（视口宽 − 2×24）"——
    //     原版 3~5 个选项本来就摆得下（3 个 = 941、5 个 = 1635，都在 1920 屏幕内）⇒ 不再无谓改变原版观感；
    //     真要滚时窗口宽取 `min(内容宽+12, 屏幕可用)`（能一屏看多少看多少）。
    // r243（2026-10-09，r242 复测后剩下的两条症状：**点不了** + **文字不完整**）——
    //  日志佐证：r242 局 `需要宽=2328, buttons=7`（算术已对）但**「休息区选择完成」0 条**（一个选项都没点成）。
    //  ① 🔴 **点不了 = Reparent 打断了按钮的 `AnimateIn`**：`rest_site_button.tscn` 里按钮是
    //     `mouse_filter = 2 (Ignore)`，唯一把它翻成 `Stop` 的是 `NRestSiteButton.AnimateIn()` 里
    //     `await tween.AwaitFinished(_cts.Token)` **之后**那行；而 `Reparent` 必然走一次 exit/enter tree
    //     ⇒ 按钮 `_ExitTree()` 先 `_cts.Cancel()` ⇒ 那行不执行 ⇒ 收不到 `MouseEntered` ⇒
    //     `NClickableControl` 的按下/松开都要求 `IsFocused`（由 hover 驱动）⇒ **整个按钮点不动**
    //     （r241 只有"没被包层的那个休息处"能点，正是这个原因）。修法 = 包完自己补 `MouseFilter = Stop`
    //     （`RepairButtonClickability`，并把"修了几个"打进日志）。
    //  ② **文字不完整 = 选项名字挂在按钮下方**：`%Label` 是 `offset_top = offset_bottom = 165`（在按钮外的
    //     下方、靠"无人裁剪"才看得见），而包装层 `clip_contents = true` 把下半截裁掉、滚动条还正好压在文字上
    //     （挡字又挡点击）。修法 = 包装层向下**先留名字带（按主题字号+描边算）再留滚动条那一行**
    //     ⇒ 滚动条落在文字下面（`ResolveLabelBand`）。
    // r244（2026-10-09）**战灵召唤 Phase 2 —— 召唤闭环**（R3/R4/R7，design doc #21 §8）：
    //  ① 把 Phase 0 POC 的生成 / 接入 / 清理链抽成 `HellwarWarGodFactory`（POC 与正式召唤共用同一实现，
    //     免得两条链各写一份、日后只修一处）：`Player.CreateForNewRun`（= D7「普通档」：召唤者角色自身的
    //     初始遗物 + 初始卡组，运行期读 ⇒ 自动兼容 mod 角色）→ `AttachToRun`（RunState/种子/**卡组 Owner**/
    //     run 卡牌表）→ `state.AddPlayer` → `ResetCombatState` + `PopulateCombatState`（**战斗态**）→
    //     `CombatManager.AddCreature` + `NCombatRoom.AddCreature`（**立绘/血条**）→ `AfterCreatureAdded` 收尾；
    //     席位号从 `0x1000` 起取**第一个空闲**（Phase 2b 一次召唤多个会有空洞，不能再拿"当前个数"当索引）。
    //  ② 新 `HellwarSummonCombatRuntime`：真人席位**回合开始**弹召唤选择（复用 `LocalWakuuChoiceOverlay`，
    //     并压制瓦库自动作答 + 钉住归属者两道）⇒ **消耗计数** ⇒ 生成完整战神。挂点仍在既有补丁
    //     `CombatManagerSetupPlayerTurnForegroundPatch`/`CombatRoomOfferRoomEndRewardsPatch` ⇒ **不新增 Harmony 目标**。
    //  ③ **R3 口径 A（计数是"每场战斗的预算"）落地**：遗物【地狱耳环】的 `SpiritCount` = 累计**上限**（存档），
    //     新增**不存档**的 `CombatSpentSpirit`（本场已花）；遗物格子显示 / 判据一律用 `AvailableSpirit = 上限 − 已花`；
    //     召唤**先扣后生成、生成失败退回**；战后（发奖之前）把战神摘出战斗 + 已花清零 = **自动补满**（日志 `计数已自动补满`）。
    //  ④ 判据全部走纯逻辑 `HellwarSummonPolicy`（`ResolveAvailableSpirit`/`CanSpendSpirit`/`ShouldOfferSummon`）+ 单测
    //     （把"每回合最多 1 个（D6）""满 12 不弹（R6）""买不起就不弹空弹层"钉住）。
    //  ⚠ 本阶段战神仍**不出牌**（托管出牌是 Phase 3），它的回合由 `TryRequestWarGodTurnEnd` 自动收口（同 POC）。
    // r245（2026-10-09，r244 实机首测翻车）**"召唤战神后不能结束回合"**：
    //  🔴 根因 = 「结束回合」的完成判据是 `PlayersReadyToEndTurn.Count == State.Players.Count`
    //     （`CombatManager.cs:1063`；本仓不是 `NetGameType.Singleplayer`，拿不到 `:1073` 的 SP 旁路），
    //     而这个集合是 `StartTurn` 在**回合开始那一帧**把"不在 `playersStartingTurn` 里"的玩家逐个预填的
    //     （`CombatManager.cs:802-813`）；Phase 2 的战神要**等真人点完召唤选择**才加进 `State.Players`
    //     ⇒ 早过了那一圈 ⇒ 战神永远不进集合 ⇒ 分母永远多一个 ⇒ 卡死。
    //     （Phase 0 POC 是"回合开始 +1 帧"就生成，落在那圈**之前**，所以从没踩到。）
    //  ✅ 修法 = 加完人**立刻** `SetReadyToEndTurn(warGod, canBackOut:false)`（幂等），
    //     收在 `HellwarWarGodFactory.MarkReadyToEndTurnIfMidPlayerTurn`，日志锚点 `③b 战神已补登「本回合已结束回合」`。
    //  ⚠ 这是**第二道**就绪门：gate ① `PlayersReadyToEndTurn`（结束回合）/ gate ②
    //     `PlayersReadyToBeginEnemyTurn`（进入敌方回合，r238 踩过、由 `CombatManagerReadyEnemyTurnPatch` 认临时席位）——
    //     **两道都要认临时席位**。通用教训 → references 坑 **AE-3**。
    // r246（2026-10-09，r245 实机判读：用户「其他没问题，但是**我召唤的第二个战神不会被打**」）—— 两个根因：
    //  ① 🔴 **两个战神拿到同一个 NetId**（日志铁证 `…自动补齐敌方回合就绪: mirrored=…,4096,4096`）：
    //     `NextSeatId` 拿 `LocalSelfCoopContext.IsTemporarySeat` 当"这个号被占了吗"用 ——
    //     而它是**范围谓词**（整个 `0x1000..0x1FFF` 都返回 true）⇒ 逐个试号全判成"已占用" ⇒ 循环走到底
    //     兜底返回段起点 ⇒ **永远 0x1000**。修法 = 纯逻辑 `HellwarPocPolicy.ResolveFreeSeatId(确切占用集合)`
    //     （占用集合 = 已登记临时席位 ∪ 在册战神 ∪ 战斗内现有玩家）+ 单测钉住"三个战神必须三号"。
    //  ② 🔴 **战神「不会被打」的真因**：`CreatureCmd.Damage` 的**受击结算**会
    //     `CurrentMapPointHistoryEntry.GetEntry(受击者.NetId)` 记 `DamageTaken`，而这张表是按
    //     `runState.Players` 建的（战神不在其中）⇒ `GetEntry` **抛** `InvalidOperationException
    //     ("Player with ID 4096 not found in player stats for this run history!")`
    //     ⇒ 那次攻击整体失败（第三方兜一句 `怪物招式 STRONG_PUNCH_MOVE 执行失败（已兜住）`）
    //     ⇒ 敌方根本打不到战神。修法 = 照抄 `RunState.AddPlayerDebug` 那一步
    //     `CurrentMapPointHistoryEntry?.PlayerStats.Add(new PlayerMapPointHistoryEntry { PlayerId = … })`，
    //     清理时按 `PlayerId` 摘掉（**不进 `runState.Players`** 这条 H1 不变）。通用教训 → references 坑 **AE-4**。
    // r247（2026-10-09）**战灵召唤 Phase 2b —— 两个"大招" + D7 预设档**（doc §7.3 / §7.3.1 / §8 Phase 2b）：
    //  ① **D7 预设档表**（`PureLogic/HellwarWarGodPresets`）：普通 = 召唤者自身角色（自动兼容 mod 角色，不变）；
    //     罕见 / 稀有 / 先古 = 预设表里指定的**原版角色皮**（静默猎手 / 铁甲战士 / 摄政王）+ **卡组全升级**
    //     （先古额外 +25 血上限）。⚠ 刻意**不硬编码任何卡牌 id**：`ModelDb.Character<T>()` + `StartingDeck`
    //     是编译期可校验的引用；强度差由"卡组是否全升级"表达（首版不挂额外遗物 —— 战神是中途加人的，
    //     `Akabeko` / `Anchor` / `Lantern` 那类"开战时机"遗物根本不会触发）。四档因此**都可单点召唤**（1/2/3/4）。
    //  ② 【无尽战神】R16（整包 **8**，扣**本场预算**，战后补满）：**每个补位各掷一次**随机取「普通/罕见/稀有」
    //     三档之一（**先古不进随机池** D17），**补满到 12 席**、超员截断（D18）；**每场限 1 次**（D15）。
    //  ③ 【终极九连环】R17（整包 **12**，**永久扣计数上限** `SpiritCount`，2026-10-09 用户二轮修订 ——
    //     "开出来就赢" ⇒ 用"永久消耗上限"定价，玩家自然留到最后一场）：召唤先古战神；不足 12 时**部分成功**
    //     （每 3 点永久消耗换 1 个先古、至少 1 个、门槛 3 点）；按剩余栏位截断；**每场限 1 次**。
    //  ④ 两个大招都进**同一个召唤选择 UI**（D14）——文案里带"实际会召唤几个"（D18）与"永久消耗"（R17）；
    //     买不起 / 本场已用则**不出现**（不弹空弹层）。批量生成之间**错开 ~0.1s**（一次建 N 个立绘节点会掉帧）。
    //  ⑤ 扣费纪律沿用 AE-2：**先扣后生成、一个都没生成就全额退回**（大招连"本场次数"一起退还）。
    //  ⚠ 本阶段战神仍**不出牌**（托管出牌是 Phase 3）⇒ 档位强度的"体感"要等 Phase 3；
    //     现在先古档已生效的部分 = 更肉（+25 血）+ 更占敌人攻击次数。
    // r248（2026-10-09，r247 实机「一切都好正常」后用户对【终极九连环】的预期修正）：
    //  用户口径：「我的预期是**固定召唤 9 个，除非到栏位上限**。也就是说想要用这招，**计数至少能召唤 9 个**，
    //  然后再**根据实际召唤的数量**计算消耗的量」⇒ 取消原来"每 3 点 1 个"的部分成功，改成：
    //  ① **门槛 = 整包价 12**（= "至少够召唤 9 个"，`NineChainMinSpirit` 由 3 改成 12）；
    //  ② **固定召唤 9 个**，只有剩余栏位不足才截断（`ResolveNineChainSummonCount(freeSlots)`）；
    //  ③ **消耗按实际召唤数折算整包价**：`round(12 × 实际 / 9)`（9 个 = 12；被截断到 k 个就只扣 `round(12k/9)`）；
    //  ④ 少生了几个（生成失败 / 中途满员）⇒ **按实际数量退差价**（差额 `RefundPermanentSpirit`）。
    //  单测把 9 个 = 12 点的自洽性与各 k 的折算值都钉住了。
    // r249（2026-10-10）**战灵召唤 Phase 3 —— 战神进瓦库托管名单 + 台词「唔」**（设计文档 §8 Phase 3 / R11）：
    //  ① **"名单"落法 = 显式认临时席位，不塞遗物**：`LocalWakuuRelicRuntime.IsAutoplayHosted(player)`
    //     = 持接管遗物 **或** `LocalSelfCoopContext.IsTemporarySeat`（纯逻辑 `WakuuAutoplaySeatPolicy`，有单测）。
    //     看门狗候选处（`TryAutoEndTurnForRelicControlledPlayer`）改用它；`TryScheduleWatchdog` 对临时席位
    //     不再因 `no-wakuu-relic` 早退。
    //  ② **出牌链去遗物依赖**：`RunWatchdogAsync` / `ExecuteBeforePlayPhaseStartAsync` 的 `relic` 改**可空**，
    //     内部一律 `Player owner = relic?.Owner ?? player`；`relic.Flash()` → `relic?.Flash()`。
    //     🔴 临时席位的 choiceContext 必须走**显式 owner** 重载：原来那个重载在 `source == null` 时会把 Owner
    //     **静默**解析成"战斗里第一个玩家"（`HookPlayerChoiceContext.cs:97-106`）⇒ 选牌永不本地入队（挂死），
    //     而 `HookPlayerChoiceContextLocalPatch` 对临时席位不生效、救不回来（references 坑 AE-6）。
    //  ③ **出牌上限**：战神与瓦库形态同款"**全量出牌**"（`UsesFullPlayLimit`，护栏 60；玩家关掉「打光所有手牌」
    //     时回落 13）—— 否则先古那一大把牌打不完，Phase 2b 的档位强度无从体现。
    //  ④ **回合生命周期**：战神回合开始**不再立即收口**（`HellwarSummonCombatRuntime.OnPlayerTurnStart` 只
    //     返回 true = 别切前台），改由 `HellwarWarGodFactory.TryEndIdleWarGodTurns`（每帧 tick，挂在
    //     `TryAutoEndTurnForRelicControlledPlayer`）= "活着 + 未 ready + 手牌无可出牌 ⇒ EndTurn"，
    //     并包裹 `WakuuTurnEndOrigin.BeginModIssuedEnd()`（收口后又拿到新牌会被放行继续打）。
    //     ⚠ 当回合**不进托管**（召唤当回合手牌为空，且 ③b `MarkReadyToEndTurnIfMidPlayerTurn` 保留）⇒
    //       r244「不能结束回合」不回归；下一回合 `StartTurn` 会把战神纳入 `playersStartingTurn` ⇒ 正常抽牌 + 托管。
    //  ⑤ **台词「唔」**：`relics` 表注入 `LMC_HELLWAR_WARGOD.line`（`LocalWakuuHellwarLocalization.WarGodLineKey`
    //     + `LocalModText.HellwarWarGodLine`），`ResolveAutoplayLine` 按席位分流 + `LocString.Exists` 兜底。
    //  ⑥ 顺带：`EnsureWakuuPerspective` 对临时席位早退（原来会白打一条"切换视角 → 0x1000"的错日志）。
    // r250（2026-10-10，r249 实机首测修复）**战神出牌必抛 + 【无尽战神】先古开关**：
    //  ① 🔴 **r249 实机真因**：战神**不进 `runState.Players`**（H1），而出牌路径上大量 UI / 状态刷新会调
    //     `LocalContext.GetMe(runState)`（`IPlayerCollection` 重载，原实现 `?? throw`）⇒ 每次出牌必抛
    //     `Local player not found in player collection.`（日志铁证：`瓦库评分出牌: player=4096, card=…`
    //     紧接 `瓦库选择器作用域异常退出` / `瓦库看门狗重启失败: … error=Local player not found in player collection.`）
    //     ⇒ 牌一张打不出去 + 战神永不 ready ⇒ **真人无法结束回合**（r249 用户实机现象）。
    //     修法 = 新补丁 `LocalContextTemporarySeatGetMePatch`：`NetId` 是临时席位、且在册、且原集合
    //     查不到时返回在册战神（`HellwarWarGodFactory.FindSpawnedWarGod`）；三条收窄 ⇒ 原版/真人/瓦库语义不动。
    //  ② 【无尽战神】新增开关 `hellwarEndlessAncient`（默认关，用户 2026-10-10 追加）：开启后随机池
    //     加入【先古】（原为【九连环】专属）；池口径收进 `HellwarWarGodPresets.ResolveRandomPool(bool)`。
    // r251（2026-10-10，r250 实机反馈）**战神出牌不再锁死真人**：
    //  用户「战神出牌导致我不能出牌」。根因 = 战神（临时席位）在 `IsVakuuFormMode` 上为 false
    //  ⇒ `WakuuPlayQueuePolicy.DecidePath` 把它判成 **inline 路径** ⇒ ① 抢全局 1 槽 `SelectorScopeGate`、
    //  ② `RunWatchdogAsync` 把 **`LocalContext.NetId` 钉成战神**；而战神是"全量出牌"（打到没牌为止，
    //  多张 × 每张约 1s）⇒ 那几秒里原版把"本机玩家"当成战神 ⇒ 真人手牌被当成别人的牌、点不出牌。
    //  修法 = 新判据 `LocalWakuuRelicRuntime.UsesHostedPlayPath(player)`（= 瓦库形态 **或** 临时席位；
    //  纯逻辑 `WakuuAutoplaySeatPolicy.UsesHostedPlayPath`，有单测）替换**出牌路径决策**那 4 处对
    //  `IsVakuuFormMode` 的使用（3 处 `DecidePath` + 1 处 `ShouldSkipCardPileVisuals`）
    //  ⟹ 战神改走**队列 + 并发档**：不抢闸门、不钉上下文（出牌由游戏全局动作泵执行、归属走选择器注册表）。
    //  `CardPlayVisualsSkipPatch` 同步改用同一判据（战神队列出牌也跳过卡牌堆演出）。
    //  ⚠ 刻意**不动** `IsVakuuFormMode` 本身（它被选牌/奖励/事件等一大批自动作答入口复用，扩大它会误开那些口子）。
    // r252（2026-10-10，r251 实机反馈）**战神补登记网络卡牌 id（队列路径才走通）**：
    //  用户「战神不出牌，我也不能结束回合」。r251 日志铁证：`瓦库评分出牌: player=4096, card=…YI_CUT`
    //  紧接 `瓦库看门狗重启失败: … error=Card CARD.LEX_NINJA2_CARD_YI_CUT (48902160) could not be found
    //  in combat ID database!`（每 2 秒 7 次、0 条 `战神已自动结束回合`）。
    //  真因 = `NetCombatCardDb.StartCombat(players)` **只在开战时按 `state.Players` 登记一次**
    //  （登记 + 订阅牌堆 `ContentsChanged`），而战神是**途中**加进来的、且刻意不进 `runState.Players`
    //  ⇒ 它的牌从未登记 ⇒ 队列路径 `NetCombatCard.FromCard(card)` → `GetCardId` 抛
    //  ⇒ 牌一张都入不了队 ⇒ 战神永不 ready ⇒ 「结束回合」分母多一个（r251/r252 同族：**"不进集合"
    //  的实体要把按 id 查它的公共设施补齐**，与坑 AE-7 同根因家族）。
    //  修法 = `LocalWakuuRelicRuntime.RegisterNetworkCardId`：入队前用官方公开的
    //  `NetCombatCardDb.Instance.IdCardForTesting(card)` 补登记这一张（幂等；失败只记一次 WARN）。
    // r253（2026-10-10，r252 实机反馈）**战神回归 inline（不钉上下文）+ 召唤保命【无实体】**：
    //  ① r252 实机铁证 `瓦库出牌入队执行异常: player=4096, card=NEUTRALIZE,
    //     error=Tried to get local action queue for nonexistent player with ID 4096!` ——
    //     队列档对战神**根本走不通**（动作队列按正式玩家建；上一轮的 `NetCombatCardDb` 未登记是同一层）
    //     ⇒ 战神只能走 **inline**。而 inline 原本必须钉 `LocalContext`（r250 实机因此锁死真人）。
    //     合订口径 ⇒ **战神 = inline + 不钉上下文**：`RunWatchdogAsync` 的钉扎条件对临时席位短路
    //     （选牌那一刻的短钉扎由 `PlayerChoiceSynchronizerPatch` 自己负责，窗口是毫秒级，不锁真人）；
    //     三处 `DecidePath` 恢复 `IsVakuuFormMode`（战神 ⇒ InlineAutoPlay）。
    //  ② 用户要求「要么战神一来就能打牌、要么召唤时先给它一层无实体，不然高压环境还没打牌直接死」
    //     ⇒ 实装 **召唤时给战神 1 层 `IntangiblePower`（无实体）**
    //     （`HellwarWarGodFactory.ApplySummonProtectionAsync`）：它把 HP 损失压到 1（**立即生效**）、
    //     层数在**敌方回合结束**递减 ⇒ 保住"召唤当回合 + 接着那个敌方回合"。
    //     （"当回合就能打牌"要中途补抽起手牌 + 去掉落地立即 ready，会重新引入回合卡住风险 ⇒ 本轮先走保命方案。）
    // r254（2026-10-10，用户「继续干活」= 第七十八段 ④ 的下一步 ①）**手工预设卡组（配置文件可自定义）**：
    //  战神卡组不再"原版角色初始卡组 + 全升级"，改成**手工挑的列表**（用户口径："手工 id 列表 + 开放到配置文件"）。
    //  ① **内置默认**（`HellwarWarGodDecks`）：罕见/稀有/先古各 14 张，用 `ModelDb.Card<T>()` **类型引用**写死
    //     （编译期可校验；**不用字符串 id** —— 拼错会静默召不出东西，与 D7 首版"零硬编码"取舍一致）；
    //     挑卡口径 = 只挑**托管 AI 好驾驭的线性牌**（罕见=毒+格挡+敏捷 / 稀有=易伤+力量+大格挡 /
    //     先古=攒星+花星里"有星就纯赚"的那半）；**普通档不替换**（仍用召唤者自身角色初始卡组 ⇒ 兼容 mod 角色）。
    //  ② **配置覆盖**（`hellwarDeckCommon/Rare/Epic/Ancient`，默认空 = 内置默认）：逗号/空白分隔的
    //     `ModelId.Entry`（`CARD.` 前缀可省、大小写不敏感），末尾 `+` = 这一张单独升级，写几遍就是几张；
    //     认不出的 id 跳过 + WARN、一条都没认出来则回落角色初始卡组。解析层 = 纯逻辑 `HellwarWarGodDeckPlan`。
    //  ③ **落点** `HellwarWarGodFactory.ApplyPresetDeck`：必须在 `AttachToRun` / `PopulateCombatState` **之前**
    //     替换卡组（那两步分别补 `Owner`+登记 run 卡牌表、把卡组克隆进抽牌堆）；做法照抄 `PopulateStartingDeck`
    //     的原语（`ToMutable()` → `Deck.AddInternal(..., silent: true)`），Owner/登记仍交给 `AttachToRun`。
    //  ④ 锚点：启动自检 `[地狱战神] 预设卡组已就绪: 档位=…, 内容=…`（同时是给玩家的配置模板）+
    //     召唤时 `①a 预设卡组已替换: … 来源=内置默认/配置文件`。
    // r255（2026-10-10，用户「继续」= 第七十八段 ④ 的下一步 ②）**预设遗物（A 方案）**：
    //  用户拍板："只挑**不依赖开战时机**的遗物"（战神是战斗中途中加进来的，原版 `BeforeCombatStart` /
    //  `AfterRoomEntered(CombatRoom)` / `TurnNumber<=1` 那批钩子**早就跑完了** ⇒ 补挂只显示不动，坑 AE-5b）。
    //  ① 内容表 `HellwarWarGodRelics`（typed `ModelDb.Relic<T>()`）：罕见 1 件（`Orichalcum` 回合末无格挡给 6 格挡）/
    //     稀有 2 件（`MiniatureCannon` **已升级攻击牌 +3**（与我们"预设卡组全升级"强协同）+ `SelfFormingClay`
    //     受未格挡伤害⇒下回合 +3 格挡）/ 先古 3 件（`PenNib` 每 10 张攻击下一击翻倍 + `Shuriken` 每回合 3 张攻击 +1 力量
    //     + `TungstenRod` 每次生命损失 −1）；**普通档 0 件**；刻意排除有副作用的（如 `Brimstone` 同时给敌人 +1 力量）。
    //  ② 件数阶梯 = **成本 − 1**（`HellwarSummonPolicy.ResolvePresetRelicCount` 是单一事实源，启动自检与内容表对账）。
    //  ③ 发放口径（照抄 `GrantWakuuRelicsAsync`）：**必须 `player.AddRelicInternal`，绝不用 `RelicCmd.Obtain`**
    //     （后者会写 `MapPointHistoryEntry.GetEntry(NetId)` ⇒ 不进 `runState.Players` 的战神直接抛）；
    //     时机 = **`AttachToRun` 之后**（`RunState.TotalFloor` 才可读）；"获得时"钩子 `AfterObtained()`
    //     由生成收尾阶段 `RunAfterObtainedAsync` 补调（`AddRelicInternal` 不替我们调）。
    //  ④ 预期现象：**战神的遗物不显示在 UI 上**（遗物槽只画 `LocalContext.IsMe` 那一席）—— 效果不看 UI，属正常。
    //  ⑤ 锚点：启动自检 `[地狱战神] 预设遗物已就绪: 档位=…, N 件: …` + 召唤时 `①c 预设遗物已发放: … 本次=N 件[…]`。
    // r256（2026-10-10，用户「来」= 设计文档 §8 Phase 4 生存规则）**R8 绑主死亡联动 + R9 死后复活**：
    //  ① **R8**：绑主一死 ⇒ 立刻收掉它的战神。做法 = **每帧 tick**（`HellwarWarGodFactory.EnforceSummonerBond`，
    //     由 `LocalMultiControlRuntime.TryAutoEndTurnForRelicControlledPlayer` 调、**刻意放在"玩家侧/出牌相位"
    //     两道门之前** ⇒ 主人死在敌方回合也收）。`CreatureCmd.Kill(force: true)`；登记项打一次性标记防重入。
    //     ⚠ **订正文档 §4 R8 的理由**：判负看的是 `runState.Players`（`CreatureCmd.cs:476`）而不是
    //     `CombatState.Players`，战神刻意不进前者 ⇒ R8 **不是**"防挂机"的必需保障；它的价值是**一致性**：
    //     绑主都死了，它的战神不该继续替它挨打/输出（否则死掉那位的战神成了队友白嫖的肉盾）。
    //  ② **R9 死后留场 = 原生行为，不用做**：Player 类型的 creature 死亡时**不会被摘出战斗**
    //     （`CreatureCmd.cs:556` 的摘除只针对 `IsMonster`），而且 `CombatManager.cs:804` 会**自动替死玩家 ready**
    //     ⇒ D9「留场 + 自动就绪」白送。
    //  ③ **R9 复活**：入口 = **回合开始的召唤选择 UI 里多一项**「复活【X档】战神（消耗 N 计数）」；
    //     成本 = 该战神**原档位**的召唤成本（`HellwarSummonPolicy.ResolveReviveCost`，纯逻辑 + 单测）；
    //     纪律 = 先扣后做、失败退回（同 AE-2）。复活动作 = `HellwarWarGodFactory.ReviveWarGodAsync`：
    //     `CreatureCmd.Heal(creature, MaxHp)`（**"复活"就是治到 > 0** —— `IsDead` 是派生量，`HealInternal`
    //     会自动 `ActivateHooks` + 抛 `Revived`；⚠ 第三参是 `playAnim` 不是 isReviving）
    //     + `ResetCombatState()/PopulateCombatState()` **必须重填**（主人死亡时原版把该席 5 个牌堆的牌全
    //     `RemoveFromCombat` 了，不填就是"空手复活"）+ `MarkReadyToEndTurnIfMidPlayerTurn`（复活在回合开始
    //     之后，不补登会让「结束回合」分母多一个 ⇒ r244 那类卡死，坑 AE-3）+ 再给一层【无实体】保命。
    //  ④ 登记表升级：`_warGods` 由裸 `Player` 改存 `Registration`（绑主 NetId + 档位）—— 这两个信息事后反推不出来。
    // r257（2026-10-10，Phase 4 第二批）**R10 挡伤 1/2（D4 = 玩家零伤害 + 战神吃一半）** + 补"战神已死亡"锚点：
    //  ① **新 Power** `Models/Powers/HellwarWarGodGuardPower`（挂在**绑主**身上，不可见 + 无 VFX，照 `LocalWakuuDaddyShieldPower`
    //     的日志卫生取舍）：两条钩子**共用同一判据**（`HellwarSummonPolicy.ShouldGuardIncomingDamage`，纯逻辑 + 单测）——
    //     `ModifyHpLostBeforeOsty` 返回 `amount / 2`（**绑主格挡结算之后**减半 ⇒ 格挡照常生效）
    //     + `ModifyUnblockedDamageTarget` 返回战神（`LoseHpInternal` 只在战神身上结算 ⇒ 绑主掉 0、战神掉一半）。
    //     ⚠ **刻意不做**"战神用自己的格挡"（D4/§4 R10 原样口径 —— 重定向后不吃承伤者格挡，与 Osty 同款）；
    //     要加得再挂一条 `ModifyHpLostAfterOsty` + 一次性标记（抄【我挡】r229 的写法），那是另一套语义。
    //  ② **判据三条件**：攻击伤害（`IsPoweredAttack`；中毒等不拦）+ 打的就是绑主 + **绑主名下还有活着的战神**
    //     （没有 ⇒ 一点都不改 —— 否则"减半了却没人承接"= 绑主白赚减伤，这是最容易写错的一处）。
    //  ③ **挂载点** = `HellwarWarGodFactory.EnsureGuardPowerAsync`（召唤成功后挂，幂等：同场同绑主只挂一次；
    //     Power **不保存**"是哪个战神"，每个钩子当场 `FindGuardCreature(绑主 NetId)` 查 ⇒ 战神换人 / 死而复生 / 全死光
    //     都不用重挂或摘除；战斗结束时 Power 自摘 + 我们的去重账在 `CleanupCombat`/`ResetRun` 清空）。
    //  ④ **已知边界**（别当 bug 修）：`DieForYouPower`（Osty）是另一个重定向源，两源在
    //     `Hook.ModifyUnblockedDamageTarget` 里链式；谁先跑取决于监听器顺序 —— 若 Osty 先跑，本守卫看到
    //     `target != Owner` 直接放行（退回原版 Osty 行为，无害）。见 design doc §4 R10 的 ⚠ 与 §8 记录。
    //  ⑤ **补锚点**：`LogWarGodDeaths`（每帧 tick）打 `战神已死亡（尸体留场…）` —— r256 判读时"被敌人打死"
    //     原本没有任何锚点（只能从 `已复活战神（R9）` 反推）；复活成功复位标记 ⇒"死→复活→再死"各打一条。
    //  ✅ r257 实机判读（2026-10-10，用户「测了一下；看看日志」）—— **R10 生效**（一组"自然 A/B"）：
    //   受击分布（第三方 `[Oddmelt] [RichtenDmg] target=`）：绑主 326 = **0 次** / 另一位真人 327
    //   （**没挂守卫**，天然对照组）= **19 次** / 三个战神合计 = **53 次** ⇒ 玩家零伤害、战神吃伤害，口径成立。
    //   守卫挂载 ×3（3 场战斗各一次 ⇒ 幂等正确）；战神托管链正常（出牌 62 / 收口 15）；异常族全 0。
    //   新锚点 `战神已死亡` ×3（都死在最后一场、主人 `可用=0` ⇒ 复活选项"买不起不出现"，不是 bug）。
    //   ⚠ 同场**首现 3 条表现层 ERROR**（2× 原版 VFX `PlaySequence` 空引用 + 1× 节点池 `back to pool`，
    //   历史 12 份归档各 0 次）：归属待定性 ⇒ `TODO.md §待查-6`（关掉 R10 打同样一场来分流）。
    // r258（2026-10-10，Phase 5 收尾）**R12 战神无战斗奖励 + R13 我挡/你攻覆盖战神**：
    //  ① **R12**：把"战神不参与战斗奖励"从"靠它不在 `runState.Players` 里"（= 上游清理的副作用）改成
    //     **显式闸门**：纯策略 `CombatRewardMergePolicy.ShouldExcludeFromRewards(isTemporarySeat)` 喂给
    //     三个入口 —— `ShouldIncludeInMergedSet` / `ShouldOfferBackToVanilla`（`CombatRoomOfferRoomEndRewardsPatch`）
    //     + `LocalRewardMirror.IsMirrorableSource` / `SelectTargets`；另给两条**兜底路径**加同款闸门
    //     （`RewardsSetPatch` / `RewardsCmdPatch` 的 Prefix：临时席位的奖励集/奖励请求**直接丢弃** + WARN）。
    //     ⚠ 为什么必须显式：`IsLocalSeat(4096)==false` ⇒ 它一旦进候选集就会被当成**第三方席位**走
    //     "交回原版"分支 ⇒ 真人界面上出现「[未知角色]」的奖励（2026-09-25 那次实机的同款现象）。
    //     正常情况三条路本来就关死 ⇒ 真会响的是配套异常锚点（`R12 战后奖励遇到临时席位并已排除`）。
    //  ② **R13**【你攻】：战神在瓦库名单里（H2）⇒ 用同一个大脑 ⇒ 集火天然覆盖它；本轮补**自证锚点**
    //     （`WakuuDaddyCombatState.TryGetFocus` 新增 consumer 参数，临时席位消费集火时打
    //     `你攻生效: player=409x(战神)`，每回合每人一条，避免刷屏）。
    //  ③ **R13**【我挡】：`TargetType.AnyAlly` 的池子 = `CombatState.PlayerCreatures`（含临时席位）
    //     ⇒ 战神天然可选、无需改判定；日志打出席位种类（`(战神)`）+ 链式重定向边界说明。
    //  ④ ⚠ **边界登记（待用户拍板）**：**【合体】不覆盖战神** —— 战神不在 `IsWakuuEnabled` 名单里
    //     （它只是托管席位）⇒ 点在战神身上**效果不发动**（只抽 1 张）；本轮只把这条日志写清楚，
    //     要不要让合体也吃战神 = 用户口径（设计文档 §8 Phase 5 / TODO.md）。
    // r259（2026-10-10，用户三条口径）**R10 修订（肉盾资格自下一回合起）+ R13b（【合体】覆盖战神）+ 当回合打牌不做**：
    //  ① **R10 修订**（用户：「战神刚出来有 1 回合无实体保护，同时可以替代本体玩家承受伤害，
    //     作为肉盾疑似有点太强了，考虑以后肉盾效果在战神出场的下一个回合再挂上去」）：
    //     判据 = 纯逻辑 `HellwarSummonPolicy.IsGuardEligible(spawnRound, currentRound)`（`currentRound > spawnRound`）。
    //     为什么用 round 比较而不另加状态机：`CombatState.RoundNumber` 本来就是**按"玩家回合 + 敌方回合"一整个
    //     round 递增**（敌方回合结束、切回玩家侧时 +1，`CombatManager.cs:1878`）⇒ 天然等于"下一个玩家回合起生效"，
    //     而且**每个战神各算各的**（死了再召一个新的同样要等一回合，不需要额外复位逻辑）。
    //     登记项 `Registration` 新增 `SpawnRound`（**召唤 + 复活两条路径都刷新** —— 复活同样补一层【无实体】）；
    //     资格过滤落在 `FindGuardCreature(绑主, 当前 round)` ⇒ **Power 的两个钩子判据一行没改**
    //     （`hasAliveGuard` 自动升级成"有**已满一个回合**的活战神"），Power 照旧在召唤时挂（幂等、每场一次）。
    //     ⚠ "挂上 ≠ 在挡" ⇒ 新增锚点 `战灵守卫已生效（自本次受击起战神替绑主承伤）`（真正开始挡的那一刻，每场一次）+
    //     挂载日志改成 `round=…, 在册杀手=seat…(可承伤 / 出场回合 N，下一回合起可承伤)`。
    //  ② **R13b**（用户：「【合体】覆盖战神」）：战神是**托管席位**但**不在** `IsWakuuEnabled` 那张玩家指定名单里
    //     ⇒ `LocalWakuuDaddyMergeCard.OnPlay` 的席位判据改取**并集**（瓦库名单 ∪ 临时席位）；
    //     并且 `WakuuDaddyCombatState.TryGetMergedWakuu` 补**在册战神**兜底查询（它刻意不在 `runState.Players`
    //     ⇒ 老循环永远查不到它；"结构外成员"家族老坑，见 references AE-15/AE-16）⇒ 本回合混抽/混弃对战神也成立；
    //     手牌 / 能量转移本来就按 `Player` 实例走，不需要改。
    //  ③ 「战神当回合就能打牌」= 用户明确**不强求、难做就不做** ⇒ 本轮不做，登记为"不做"。
    //  ④ 「R10 平衡（战神是否太脆）」= 用户要先**完整测几局**再看 ⇒ 本轮不改阈值，结论挂起。
    // r260（2026-10-10，r259 实机判读 + 用户反馈）**战后清理逐项容错 + 合体「空气牌」自检探针 + 合体日志补混抽可用性**：
    //  ① 🔴 **战后清理逐项容错**（真因来自 r259 日志）：`CleanupCombat` 原本一个 catch 包整圈，而
    //     `RemoveWarGodFromCombat` 链上会调 `NCombatRoom.RemoveCreatureNode` —— **第三方 NinjaSlayer 的
    //     `YamotoKokiAllyLayoutPatch`（`PositionPlayersAndPets` 后置）在那条链上抛
    //     `InvalidOperationException: Sequence contains no matching element`** ⇒ 循环整体中断 ⇒
    //     只摘掉 4096、**4097 留在战斗里**（一路留到发奖时刻）。修法 = 逐项 try/catch（谁炸谁记，继续摘剩下的）。
    //     ⭐ 同场 **R12 的排除闸门立功**：`R12 战后奖励遇到临时席位并已排除（正常不该出现，请查上游清理）:
    //     入口=combat-still-has-temporary-seat, player=4097` ⇒ 残留战神没拿到奖励、也没被交回原版
    //     （这正是 r258 加那道闸门的价值：上游一漏，闸门兜住）。
    //  ② 🔍 **合体「空气牌」自检探针**（用户 2026-10-10 反馈：「与战神合体有时候会出现空气牌，这张牌没有样子
    //     但确实占了位置，切人刷新才显示出这张牌的样子」）：合体搬完牌**下一帧**核对每张搬运牌的
    //     `holder / 在容器 / 节点在树 / 可见 / 缩放` + 手牌堆 vs 手牌 UI 张数；缺 holder ⇒ WARN、否则 INFO。
    //     两种成因必须分开：(a) 手牌 UI 少建了节点（要在合体链路里补）vs (b) holder 与节点都在、只是卡面
    //     没渲染（补节点毫无作用，得走"重刷视觉 / 第三方美术链"）⇒ **先探针、只观测不自动修**
    //     （出牌途中整表重建会打断出牌链 = r111 实测教训，见 `LocalMultiControlRuntime` 手牌对账注释）。
    //     已排除的两条"现成嫌疑"：我们的两条手牌节点守卫本场**一次都没拦**（`手牌视觉守卫` / `选牌守卫` = 0 条）、
    //     手牌 UI 与数据对账也没报差异 ⇒ 更偏向"节点在、卡面没渲染"那一层（本环境有第三方 `SayaArtApi/SayaApiBridge`
    //     在介入卡面解析）。等下一局探针落证据。
    //  ③ 合体日志补 `（混抽可用性：瓦库抽牌堆=N 张, 我方=M 张）`：混抽/混弃的日志只在"真的搬了牌"时才打 ⇒
    //     没有这一行会把"瓦库抽牌堆本来就空"误读成"混抽没生效"（r259 那局 `合体混抽` / `合体混弃` 各 0 条就是这个坑）。
    // r261（2026-10-11，用户实机）**两个坑：① 托管打了"需要目标却没目标"的牌 ⇒ 卡面卡屏幕中间（根因 = 第三方自定义 TargetType）
    //   ② 战后摘战神改成"数据先摘、视觉节点后收"**：
    //  ① 🔴 **根因（日志铁证）**：猪猪 mod 的「抱猪」`YUWANCARD-PIG_HUG` 用的是 **第三方自定义 `TargetType`**
    //     （日志里 BaseLib 给该枚举生成 KeyGenerator：`starting value 10`），而大脑目标解析 `ResolveTarget`
    //     的 `_ => null` 覆盖不到它 ⇒ `瓦库评分出牌: player=4096, card=…PIG_HUG, target=无`
    //     ⇒ 原实现把 `target=null` 直接交给 `CardCmd.AutoPlay`（战神走 inline 路径）⇒
    //     **出牌流程卡住、卡面停在屏幕中间**（用户实机："这张牌卡在屏幕中间…需要选择一个目标盟友"）。
    //     后续【合体】把这牌的数据搬进真人手牌时，它的节点还留在 Play 区 ⇒ 手牌里**没 holder**
    //     （合体自检实测：`PIG_HUG[holder=无, 在容器=否, 节点在树=否]`，另 4 张齐全）= 用户说的"空气牌"
    //     ⇒ **两个现象同一个根因**。
    //     修法 = 纯函数 `WakuuPlayQueuePolicy.ShouldAbstainForMissingTarget(目标为空, 目标类型需要目标)`
    //     + 运行时白名单 `RequiresTarget`（`Self/None/AllEnemies/AllAllies` 之外**一律**按"需要目标"，
    //     关键在"之外都算" ⇒ **第三方自定义 TargetType 也落进来**）：需要目标却没目标 ⇒
    //     **放弃这一张**（牌留在手牌、真人可自己打）+ 去重 WARN，并记入"本回合不再考虑"名单
    //     （否则大脑每轮又选中它 ⇒ 空转出牌配额）。
    //  ② **战后摘战神：数据先摘、视觉节点后收**（r259/r261 实机根因见 r260 那条：第三方 NinjaSlayer 布局补丁
    //     在 `NCombatRoom.RemoveCreatureNode` 链上抛 `Sequence contains no matching element`）。
    //     原来"先摘节点"的写法会让**数据摘除一起中断** ⇒ 战神留在 `CombatState.Players` 直到发奖时刻
    //     （r260 的逐项容错只保证"不中断别的战神"，这一个自己还是没摘干净；实战靠 R12 闸门兜住）。
    //     现在：① 数据（必须成功、不包 try；节点引用**提前抓**）② 会话/登记/战斗态（各自 try）
    //     ③ 视觉节点（best-effort，失败只 WARN —— 数据已干净，最多画面残留）。
    // r262（2026-10-11，r261 实机判读 + 用户口径）**① 【无尽战神】整包价 8 → 12 ② 托管出牌抛异常的牌记入
    //   「本局别让托管打」名单（第三方卡：沙耶 mod「色素细胞」）③ 战神视觉节点「先藏再摘」**：
    //  ① 【无尽战神】整包价 8 → **12**（用户拍板：原话「无尽战神强完了，需要上调消耗的计数」）：
    //     依据 = 它一次把空位**补满到 12 席**（实测 ≈ 10 个战神），而本场预算通常只有 7~11 ⇒ 12 点意味着
    //     "前期开不出、后期才开"，与【终极九连环】（12 点换 9 个先古）同价。口径差别仍在：
    //     九连环扣**计数上限本身**（永久、不随战斗补满），无尽只扣**本场预算**（每场都还有机会）。
    //  ② 🔴 **托管出牌抛异常 ⇒ 本局别让托管打这张牌**（用户报"依旧会出现空气牌 + 后台打的色素细胞卡在屏幕中间"）：
    //     r261 实机铁证：`瓦库评分出牌: player=4100, round=2, card=CARD.FIGURE_SAYA-PIGMENT_CELL_CARD`
    //     紧接 `瓦库选择器作用域异常退出 … error=Index was out of range`（第三方卡效果内部抛）
    //     ⇒ 出牌链半途断掉 ⇒ **卡面残留在出牌区正中央**；牌数据还留在手牌 ⇒ 之后统计/合体按数据搬走它时
    //     手牌里就出现**没 holder 的"空气牌"**（本局合体自检实测 `手牌堆=10 / UI holder=9` 就是它）。
    //     修法 = 循环里记 `attemptedCard` + 外层 catch 里 `MarkCardUnplayableByHosted`
    //     （按 `card.Id` 记名单 + WARN，**本局只报一次**）⇒ `ResolveAutoplayHand` 从大脑候选集剔除
    //     ⇒ 不再重试、不再产生残留卡面；**真人不受影响**（牌留在手牌，可自己打）；名单按局清
    //     （`ResetTakeoverFallbackState`）。
    //     ⚠ 这条与 r261 的"需要目标却没目标"是**两类**：r261 是目标解析不到（第三方自定义 TargetType），
    //     这条是**牌自己的效果抛异常**（目标类型正常）—— 所以 r261 的守卫这次一条都没触发，现象却仍在。
    //  ③ **战神视觉节点「先藏再摘」**：`RemoveCreatureNode` 在第三方布局补丁那链上抛（r261 实机 19 次/局）
    //     ⇒ 原来紧随其后的 `Visible=false` 永远执行不到 ⇒ 画面留一个"还站着的空位"。
    //     改成先把节点设为不可交互 + 隐藏，再调 `RemoveCreatureNode`（失败只 WARN；数据层早已摘干净）。
    // r263（2026-10-11，r262 实机判读）**① 回合死锁（r261 放弃名单的单槽键）+ ②「不死之烟」残影（黑名单不收残骸）**：
    //  ① 🔴 **名单 / 熔断类状态必须按席位分槽 + "谁有牌可打"全链一个口径**（用户现象："回合不能结束，2 个战神一直「唔」"）：
    //     r262 日志铁证：两个战神交替进托管，`瓦库放弃「需要目标但解析不到目标」…` **765 次**、`round` 卡在 3、
    //     `玩家主动结束回合时检测到仍有可出牌角色` **16 次**（真人「结束回合」被挡）。两个缺陷叠加：
    //     (a) 名字单是**单槽键** `(席位, round)` ⇒ 后一个战神进来**清空**前一个的记录 ⇒ 互相清空 + 无限重选；
    //     (b) "可出牌"**两套口径** —— 喂给大脑的候选集已过滤，而看门狗调度/战神空闲收口/真人结束回合门用裸 `CanPlay()`。
    //     修法 = ① `Dictionary<ulong, MissingTargetSkipSlot>` 按席位分槽；② 唯一判据
    //     `LocalWakuuRelicRuntime.HasHostedPlayableCards(player, round)`（可打 **且** 不在"本局不让托管打"名单
    //     **且** 不在该席位本回合"不打"名单）被 6 处消费点共用（回合开始 hook / 看门狗调度 / 看门狗进作用域 /
    //     `TryEndIdleWarGodTurns` / 真人结束回合门 / 自动切人）；③ 循环闸
    //     `WakuuPlayQueuePolicy.ShouldContinuePlayLoopAfterMissingTargetAbstain`（同一张牌被重复选中 ⇒ 收手）。
    //  ② **出牌异常后的出牌区残影收尾**：r262 的黑名单只保证"不再重试"、**不收拾第一次留下的那个卡面**
    //     （用户仍看到「不死之烟」停在屏幕中间）。修法 = `CleanupStuckPlayAreaNode`（PlayContainer / PlayQueue
    //     找残影 ⇒ 淡出回收，共用 `CardNodeVisualCleanup.FadeOutAndFree`）+ 仅当牌属于**受控席位**时延后一次
    //     手牌 UI 重建（复用 `ScheduleDeferredCombatUiRefresh`，满足 r111"别在出牌途中整表重建"）。
    //  ③ 收尾台词闸门改 `playsSucceeded`（真打出去的张数）—— 原来用 `cardsPlayed`（循环迭代数），
    //     会把"放弃一张无目标牌"的空转算进去 ⇒ 战神什么都没打也会「唔」（用户现象的另一半）。
    // r264（2026-10-11 实机判读：「打一半不能出牌不能切人不能结束回合 + 瓦库和战神也不出牌」）
    //   **战神（临时席位）的 choiceId 记账改道 + 远端选择兜底并入临时席位**（坑见 references AE-24）：
    //   真凶 = 原版 `PlayerChoiceSynchronizer.ReserveChoiceId` 按**玩家槽位索引**记账
    //   （`_choiceIds[runState.GetPlayerSlotIndex(player)]`），而战神刻意不进 `runState.Players`（AE-1/AE-3）
    //   ⇒ `GetPlayerSlotIndex` 返回 **-1**（接口注释原文 "or -1 if the player is not in Players"）
    //   ⇒ `_choiceIds[-1]` 抛 `ArgumentOutOfRangeException`。实机爆点：第三方 GensokyoSpire 的抽牌前钩子
    //   （Watcher「先见之明」→ BaseLib `ScryCmd` → `CardSelectCmd.FromSimpleGrid`）在**战神回合**调它
    //   ⇒ 异常冒穿 `CombatManager.StartTurn` ⇒ 原版打 `turn loop died … the combat is stuck until the
    //   room is restarted` ⇒ **整场战斗冻结**（不能出牌/切人/结束回合，瓦库与战神全停）。
    //   修法 = ① 新补丁 `PlayerChoiceSynchronizerTemporarySeatChoiceIdPatch`（`ReserveChoiceId` + `GetChoiceId`
    //   两处同进同退，改走 `TemporarySeatChoiceIds` 独立序列）② `PlayerChoiceSynchronizerRemoteChoiceFallbackPatch`
    //   的闸门并入临时席位（否则修完 -1 只是把"抛异常"换成 `WaitForRemoteChoice` 死等）③ 交付配套扫描工具
    //   `Scripts/Tools/scan_slot_index_consumers.py`（+ 基线，挂 preflight G2b）—— 扫所有按 `GetPlayerSlotIndex`
    //   消费的原版调用点，基线外新增"当索引用 + 战神可能在场"直接 FAIL（同族坑的一次性预防）。
    // r265（2026-10-11，用户拍板"先加防护我再测，以防万一"）：**同一族的下一个雷点补护栏** ——
    //   `HoveredModelTracker`（`OnPlayerStateChanged` / `OnPlayerStateRemoved` / `GetHoveredModel`）也用
    //   `_hoveredModels[runState.GetPlayerSlotIndex(player)]` 记账 ⇒ 结构外成员 -1 越界（前两个直接抛、
    //   第一个先 NRE）。实机**从未触发**（`InputSynchronizer.StateChanged` 只对有输入通道的 peer 触发），
    //   属"防万一"：新补丁 `HoveredModelTrackerForeignSeatGuardPatch` 直接跳过（判据
    //   `ForeignSeatGuardPolicy`，纯逻辑 + 单测）；跳过是安全的（悬停是纯表现层，没有"计数必填项"语义）。
    //   ⚠ `EventCombatSynchronizer.ReadyToEnterCombat` **刻意不加**：它的 `_states[slot]` 是"全员就位才
    //   进战斗"的计数，跳过会让 `_states.All(...)` 永远不满足 ⇒ 反而卡住事件（已登记不可达）。
    // r266（2026-10-11，r265 实机判读露出的下一层）：**给临时席位补一条本地动作队列**
    //   （`LocalActionQueueSetBridge`；坑见 references AE-24）。
    //   实机铁证（r265 局 L16701）：战神打「不死之烟」时原版要为它入队 `GenericHookGameAction`
    //   （日志 `Enqueueing HOOK action with id 0` / `owner 4098`），而 `ActionQueueSet` 的队列是**开局**
    //   按 `runState.Players` 建的、之后按 `ownerId` 查（`GetQueue`）⇒ 战神不在那张表里 ⇒ 抛
    //   `Tried to get local action queue for nonexistent player with ID 4098!`（冒穿托管出牌链，靠 r262 的
    //   黑名单兜住 = 那张牌本局托管不打；**不卡死**但效果被降级）。
    //   修法 = **改道**（AE-24 口径：改道 > 跳过 > 不管）：用反射在 `_actionQueues` 里给它补一条队列
    //   （`ActionQueue` 是 private 嵌套类 ⇒ `Activator.CreateInstance(nonPublic: true)` + 反射设 `ownerId`），
    //   ⚠ **必须照抄现存队列的状态位**（`isPaused` / `isCancellingCombatActions` / …）——
    //   `isCancellingCombatActions` 的字段初始值是 `true`（取消一切战斗动作），直接 new 出来塞进去会让
    //   该席位刚入队的 hook 被**静默取消**。摘战神时 best-effort `CancelNonExecutingActionsForPlayer`，
    //   队列本体交给原版 `ActionQueueSet.Reset()` 清。启动自检 `动作队列反射面已就绪…`（挂在
    //   `RuntimeCompatibilityCheck`）—— 反射目标改名后会表现为"静默不做"，所以要在启动就能看见。
    // r267（2026-10-11，用户实机报的一批）**三件**：
    //  ①【海克斯符文兼容补丁 v1.2.2】"修「瓦库买了随机属性锻造器后不自动选符文」"：
    //     当时判根因 = 补丁 ③b 里"登记归属（`_seatForNextScreen`）"与"改标题"耦合 —— 守卫写成
    //     `if (owner == null || titleOverride != null || !IsLocalCoopRun()) return;`，
    //     于是**自带标题**的屏被提前 return ⇒ 连席位都没登记 ⇒ ⑤ 不代答。
    //     解耦本身保留（判"该不该管"只看 owner/会话/本地席位，归属一律登记，只在
    //     `titleOverride == null` 时才改标题），⚠ **但它修不到这个 bug** ——
    //     商店买的【随机属性锻造器】走的是**另一个协调器** `HextechForgeSelectionCoordinator`
    //     （自带标题 + 自己的建屏方法，**根本不经 ③a/③b**）⇒ 归属始终是 0、⑤ 无从代答。
    //     用户 2026-10-11 复测「还是不会自动选」后按反编译定位，r268 用 ⑧ 补上（见下）。
    //  ②【同上】**删掉"按稀有度挑符文"**（用户实测：海克斯每次给的 3 个选项**稀有度一致** ⇒ 没有区分度）：
    //     `WakuuRuneAutoAnswer.PickIndex/RarityRank/RarityName/EnsureRarityResolver` 一节整体删除，
    //     改为**取最左**。
    //  ③【附魔选牌规则表】**两条附魔改"考虑 mod 卡池"的口径**（原版只考虑原版卡池）：
    //     涡旋 Spiral = **费用最高且 ≥2 的牌 > 能力牌 > 打击/防御**（其中**打击与防御优先级相当**
    //     —— 用户当场澄清"后两者"指打击与防御 —— ⇒ 同档随机）；
    //     特兹卡塔拉的余烬 TezcatarasEmber = **费用最高的牌 > 打击**。
    //     引擎侧为此扩了两处：`WakuuEnchantPredicate.Keyword`（id 含 STRIKE/DEFEND 的关键词谓词，
    //     复用 `WakuuCardId`）+ `WakuuEnchantRuleEntry.RankGroup`（**同档分组**，默认 -1 = 独占一档，
    //     与旧行为逐字一致）+ `WakuuEnchantSort.Random`（纯逻辑确定性打乱、运行时传 `Random.Shared.Next()`
    //     ⇒ 可单测的真随机）。
    // r268（2026-10-11，用户复测①后定位）：**主 mod 没有改任何行为代码，只升 marker**（唯一目的 =
    //   让这一轮的实机日志 / 部署位可区分）；真改动在**海克斯符文兼容补丁 mod v1.2.3**：
    //   ⑧ 把【锻造器路径】纳入 ⑤ 自动作答 —— ⑧a `HextechForgeSelectionCoordinator.SelectLocalForge`
    //   前缀记下归属席位，⑧b `CreateForgeSelectionScreenAsync` 前缀登记 `_seatForNextScreen`
    //   ⇒ 商店【随机属性锻造器】/ 锻造奖励 / 随机锻造发放的屏，瓦库席位也会被代选。
    // r269（2026-10-11 开工，⭐ 待实机）：**预设战神 v2 的 mod 侧地基（Phase A）**——「档位 × 角色预设」二维：
    //  ① 新 `hellwar_presets.json`（%APPDATA%\SlayTheSpire2\）：每条 = id/显示名/挂载档位(一套可复用多档)/
    //     皮肤/卡组文本(与 hellwarDeck* 同格式)/遗物 id 列表/全升级/额外血/默认标记；
    //     **字段缺省(null) = 继承该档内置默认**，deck 显式空串 = 不替换，relics 空列表 = 一件不加；
    //  ② 纯逻辑 `HellwarPresetData`（DTO+归一+继承映射，15 条新单测）+ 运行时 `LocalHellwarPresetStore`
    //     （entry-init / run-launched / ModelDb.Preload 后三处幂等重读）；文件不存在 ⇒ 四档全内置默认（纯加法）；
    //  ③ 消费点：单点召唤改用「该档默认预设」（随机池 Phase B 再接）；`ResolveSkin` 支持**任意角色 id**
    //     （AllCharacters 按 Entry 大小写不敏感匹配，查不到回落召唤者+WARN；mod 角色注册机制待摸）；
    //     卡组预设文本优先于 hellwarDeck*；遗物按 id 查（AllRelics+EventRelicPool）+ **超阶梯只 INFO 不阻断**
    //     （用户拍板：允许破坏平衡）；启动自检把每档默认预设打一行 + 当场校验卡/遗物 id。
    // r270（2026-10-11 实机判读 + 修复，⭐ 待实机）：**满员（12/12）时复活选项不弹** ——
    //   R9 的尸体**留场**（仍在 `state.Players` 占名额）⇒ 无尽战神召满 12 后战神死一堆，
    //   `combatPlayers >= MaxLocalPlayerCount` 把整个召唤弹层（含复活选项）挡死（用户「有计数但没弹复活选项」）。
    //   修法 = 复活是把尸体回填、**不新增席位** ⇒ 满员时把弹层过滤成只剩复活项（四档/无尽/九连环会新增席位，
    //   满员时照旧挡）；`skipReason` 细分（party-full / party-full-but-revive / already-offered-this-turn）；
    //   延迟一帧弹层前重算满员并再过滤一次（同一口径）。
    // r271（2026-10-11 实机判读 + 修复，⭐ 待实机）：**进战斗没怪 / 不抽牌 / 不能换人 / 不能结束回合** ——
    //   turn loop died @ `VfxCmd.PlayOnCreatureCenter`：这局的怪是 ArknightsBoss mod 的怪、其场景 .tscn
    //   **加载失败**（敌列表留下 null 条目），海克斯【残暴】敌 hex 开战给怪 `GainBlock` → 播特效
    //   `PlayOnCreatureCenter(null…)` ⇒ NRE 冒穿 `Hook.BeforeCombatStart` ⇒ 回合循环被原版打死 ⇒ 卡 NotPlayPhase。
    //   修法 = 主 mod 通用护栏 `VfxCmdNullTargetGuardPatch`（Combat 域）：给 `VfxCmd` 四个特效播放入口挂
    //   finalizer **只吞 NRE**（特效是纯表现层，格挡/伤害等数值照常；其它异常照抛），命中去重 WARN。
    //   ⚠ 不修 ArknightsBoss 资源缺失本身（第三方自身问题），只保证"它坏时不拖死整场战斗"。
    // r272（2026-10-11 实机判读 + 修复，⭐ 待实机）：r271 护栏命中后开战链活了，但**同一只坏怪**
    //   （ArknightsBoss 场景加载失败 ⇒ 数据层在、`NCreature.Visuals` 为 null 的"隐形怪"）在**伤害数字**上
    //   又把 turn loop 打死：猪猪遗物「猪冲前进」扣它上限 → `CreatureCmd.Damage → NDamageNumVfx.Create →
    //   NCreature.VfxSpawnPosition` ⇒ `Visuals.VfxSpawnPosition.GlobalPosition` 对 null 链抛 NRE。
    //   修法 = `NCreatureVisualsGuardPatch`（Combat 域）：给 `NCreature` 的 **Vector2 getter**
    //   （VfxSpawnPosition / PowerAppliedVfxSpawnPosition）挂 finalizer 吞 NRE、落 `(0,0)` ——
    //   **刻意不兜引用类型返回**（Body 等），否则炸点转移到调用方。根因 = ArknightsBoss 资源缺失
    //   （建议用户更新/重装该 mod），护栏是逐点兜底。
    // r273（2026-10-11，预设战神 v2 **Phase B**，⭐ 待实机）：**召唤时「选档 → 选预设」两层 UI + 随机池接文件池**。
    //   ① 新纯逻辑 `PureLogic/HellwarPresetChoices.cs`（第二层行结构 [自动]/(候选>1)[随机]/各具体预设 + 随机池去重）+ 单测；
    //      新运行时目录 `HellwarPresetCatalog`：普通档候选 = **所有原版角色**（皮肤=角色、卡组=不替换⇒初始卡组、
    //      不加额外遗物⇒初始遗物），其余档 = 内置默认 + `hellwar_presets.json` 挂该档的预设；随机池 = 内置 ∪ 文件预设。
    //   ② `HellwarSummonCombatRuntime.PromptSummonAsync` 单点召唤选定档位后弹**第二层「选角色预设」**
    //      （候选 ≤1 条不弹；取消 ⇒ 不扣计数、整次不执行）；【无尽战神】/【九连环】随机池改接文件池
    //      （**没文件时与旧行为逐条一致** ⇒ 零回归）。
    //   ③ 订正 `HellwarWarGodFactory.ApplyPresetDeck`：预设 deck **显式空串 = 不替换**（原先会一路落到该档内置卡组，
    //      对"角色预设"就是错的 —— 会把别的角色的内置卡组套到所选角色身上）。
    // r274（2026-10-11，r273 实机判读修的两处 + 一处日志文案，⭐ 待实机）：
    //   ① `HellwarContentPatch` 的 ③ 预设表自检**不能 return** —— 没写预设文件（最常见）时它会提前返回，
    //      把下面 ④ 的「预设候选已就绪」自检整个跳过（r273 局该锚点 0 命中 ⇒ 判读时误以为链路没走到）。
    //   ② `HellwarPresetCatalog.CharacterPresets` 只收 **`IsPlayable` 的角色** —— 角色表里混着
    //      `Deprived` / `RandomCharacter` / `DeprecatedCharacter`（初始卡组是"各角色各一张"的拼凑牌）⇒ 剔除。
    //   ③ `③ 已建战斗内节点` 那条日志原文写死"普通档用召唤者的角色皮"，现在普通档可选任意角色 ⇒ 文案改成"取该预设的 skin"。
    // r275（2026-10-12，预设构筑器 **Phase B-3**，⭐ 待实机）：**游戏内导出 `content_catalog.json`**（编辑器的数据源）。
    //   ① 新纯逻辑 `PureLogic/ContentCatalogData.cs`：DTO（卡 / 遗物 / 角色，逐条带 **source** = 提供它的程序集简单名，
    //      `base` = 游戏本体 ⇒ 第三方 mod 内容能被编辑器分组）+ JSON 层（System.Text.Json / 缩进 / 大小写不敏感解析）
    //      + `ContentCatalogPolicy`（来源分类 / 条数汇总 / 卡图与遗物大图的**推定路径**）—— 全部纯函数，带单测。
    //   ② 新运行时 `LocalContentCatalogExporter`：枚举 `ModelDb.AllCards/AllRelics/AllCharacters`
    //      （并上 `Event*Pool` 防漏收 mod 内容、按 `ModelId` 去重、排序便于 diff），原子写
    //      `%APPDATA%\SlayTheSpire2\content_catalog.json`（与 `hellwar_presets.json` 同目录）。
    //      逐项容错（第三方卡缺本地化键 / 属性抛 ⇒ 该条回落或跳过，绝不让整次导出失败）。
    //   ③ **就绪时序**：`ModelDb.Preload()` 在 `OneTimeInitialization.ExecuteDeferred`（主菜单之后）里跑，
    //      在那之前读卡池会抛 ⇒ 导出器自持"就绪位"，由 `HellwarContentPatch` 的 `ModelDb.Preload` 后置补丁点亮；
    //      设置页提前点了 ⇒ 只**排队**，就绪那一刻自动补做（不新增补丁目标，复用既有挂点）。
    //   ④ 设置页（战灵召唤段）新增一行「导出内容目录（给预设构筑器用）」：本页唯一**一次性动作按钮**
    //      （不持久化状态），点一下导出、按钮文案显示 已导出/已排队/失败，锚点 `[内容目录]` 打条数与路径。
    // r276（2026-10-12，**首次实机导出后的判读修复**，⭐ 待实机复测）：用户跑了一局、点了导出 ⇒ 拿到
    //   第一份真数据（`卡=2964(其中 mod 2368) / 遗物=1555(其中 mod 1256) / 角色=23(其中 mod 18)`、
    //   `缺名或描述=0`、26 个来源 ⇒ 枚举与文本层全对），但判读暴露三处口径错：
    //   ① **卡图整图路径整批错**：我原先按 `Pool.Id.Entry`（`SILENT_CARD_POOL`）拼目录，而游戏用的是
    //      `CardPoolModel.Title.ToLowerInvariant()`（`silent`）⇒ 改成**从游戏自己给的 `PortraitPath` 上做
    //      路径换算**（含 `beta/` 子目录），并用 `ResourceLoader.Exists` 复核，不成立就留空（不给猜想）。
    //   ② **`gameVersion` 等于没用** = `Assembly.GetName().Version` 是 `0.1.0.0` ⇒ 改读游戏自己的
    //      `ReleaseInfoManager`（可执行文件旁的 `release_info.json`，实机值 `v0.113.0`），读不到才回落程序集版本。
    //   ③ **实机发现图片路径有三态**：`.tres`（图集条目，≈695）/ `.png`（mod 覆写，≈2064）/ `.jpg`（≈205）⇒
    //      `Portrait` 原样给（规范成 `/`），`PortraitPng` **只在能确定时给**；另外 **322 张 mod 卡的
    //      `Portrait` 可直读却 `HasPortrait=false`**（游戏那句判据只查它自己的规则路径）⇒ 字段注释写明
    //      "编辑器判有没有图要以 `Portrait` 为准"。遗物侧同理：`BigIcon` 只在文件存在时才给（1555 件仅命中 306）。
    //   ④ 卡新增 `PoolTitle`（= `CardPoolModel.Title`，显示名；`Pool` 仍是 `Id.Entry` 标识）。
    // r277（2026-10-12，用户问"预设能不能支持附魔"⇒ 拍板"随便你"）：**预设卡组支持逐张附魔**。
    //   ① 词法（纯逻辑 `HellwarWarGodDeckPlan`）：条目末尾加 `[附魔]` / `[附魔:数量]`（不写数量 = 1；
    //      `ENCHANTMENT.` / `ENCHANT.` 前缀可选）——`+`（升级）与 `[附魔]` 都从末尾剥、剥到剥不动为止
    //      ⇒ **两种顺序都能写**（`BASH+[SHARP]` ≡ `BASH[SHARP]+`）；括号不配对（`BASH[`）不按附魔切，
    //      整串当卡名留给运行时 WARN（不静默吃掉）。`Format` 同步输出附魔 ⇒ 日志模板可复制粘贴。
    //   ② 施加（`HellwarWarGodFactory.ApplyPresetEnchantment`，在 `Deck.AddInternal` **之前**）：
    //      此刻 `Pile == null` ⇒ `CardCmd.Enchant` 会跳过"往 `CurrentMapPointHistoryEntry` 记一笔"那段
    //      （战神此刻 `Owner` 还是 null，否则 NRE）——**这是临时席位线上最容易炸的地方，刻意绕开**。
    //      校验走游戏自己的 `EnchantmentModel.CanEnchant`；认不出 / 不能带 / 抛异常 ⇒ **只跳过那个附魔，卡照给**。
    //   ③ 附魔来源 = `ModelDb.DebugEnchantments`（全游戏唯一全量入口，注释 "including mock ones" ⇒ 按 `IsMock` 过滤；
    //      基于 `AllAbstractModelSubtypes` ⇒ mod 附魔也在内）；`HellwarWarGodDecks.LookupEnchantmentByEntry` 查表。
    //   ④ 内容目录加第四段 `Enchantments`（id / entry / 名 / 述 / 图标 / `ShowAmount` / `AllowedCardTypes`
    //      （逐个 CardType 问 `CanEnchantCardType`；全允许 = 空 = 无限制）/ 来源）—— 编辑器要能列附魔。
    //   ⑤ 新增日志锚点：启动 `附魔可选项: N 个[...]`；召唤时 `①d 预设附魔: 施加=N 跳过=M 明细=[...]`；
    //      预设表自检那行加 `带附魔=N 张`；预设里写错附魔 id ⇒ 启动就 WARN 点名。
    // r278（2026-10-12，用户问"预设里是 mod 角色/mod 卡时能不能跳过它去召别的"⇒ 拍板"随便你"）：
    //   **① 预设可以随 mod 分发；② 引用了本机没有内容的预设直接被跳过**（不再召出残缺战神）。
    //   ① 内置预设 = **嵌入资源** `Scripts/Data/hellwar_presets.json`（csproj `EmbeddedResource` + 固定 LogicalName）——
    //      为什么不用"文件放 dll 旁边"：部署/工坊上传脚本只拷 dll，外部文件必然有"忘了拷 ⇒ 静默失效"的坑；
    //      改这份 json 要重新构建。加载 = 玩家文件 ∪ 内置（同 id 玩家胜出、玩家在前 ⇒ 玩家的同档默认先生效），
    //      纯逻辑 `HellwarPresetMerge`；哪一份坏就只用另一份。
    //   ② 可用性（纯逻辑 `HellwarPresetAvailability` + 运行时 `HellwarPresetCompat`）：角色皮 / 卡组每张 / 遗物每件
    //      **任一在本机没有** ⇒ 该预设从「选角色预设」候选、【无尽战神】/【九连环】随机池、以及"自动默认"里剔除，
    //      打一条 `[地狱战神] 预设已跳过（引用了本机没有的内容，其余预设照常）…`（同条只报一次）。
    //      **附魔缺失不算**（只跳那一个附魔、卡照给）；**退化文本（全是分隔符）也不算**（交归一的 WARN 管）。
    //      ⚠ 探测器失败**按"全部可用"处理**（退回旧行为）——绝不能因为探测坏了把玩家预设全隐藏。
    //      启动自检那行改口径：`实际使用="…"(id=…)`（与召唤同一入口 ResolveDefault）+ 被跳过的会附一句 ⚠。
    // r279（2026-10-15，用户「预设我搓好了」）：**内置预设从空模板 → 18 套定稿**（罕见 5 / 稀有 5 / 先古 8）。
    //   **代码零改动** —— 只填嵌入资源 `Scripts/Data/hellwar_presets.json`（原文照搬玩家文件，逐字节一致）+
    //   补一条单测「内置预设数据归一后没有问题」（防后续手改坏：id 重复 / 档位名认不出 / 一条都没挂档位 /
    //   deck 全是分隔符，归一都会记 Problems ⇒ 直接 FAIL）。
    //   ⚠ 两处口径写进 `Scripts/Data/README.md`：① **没有任何一套写 default** ⇒ 各档「自动」回落成该档
    //   第一条文件预设（罕见 ironclad1 / 稀有 ironclad2 / 先古 watchera15）；② 其中 2 套用 `WATCHER-*`
    //   （Watcher mod）⇒ 没装那个 mod 的玩家会被 r278 的可用性判据整条跳过（其余照常）。
    //   ⚠ 本机（玩家那份与内置**同 id**）合并后仍是 18 套 ⇒ **本地行为零变化**；要验内置通道得先把
    //   `%APPDATA%\SlayTheSpire2\hellwar_presets.json` 临时改名，再启动看 `内置预设已读取: 条数=18`。
    // r289（2026-10-20，用户拍板）：**预设 `bonusHp` 负数 = 减少血上限**（最少留 1 点），不再归 0。
    //   ① 归一（`HellwarPresetPolicy.Normalize`）**不改值、不记问题** —— 原来会对负数打一条
    //      "为负数，已按 0 处理" 的 WARN，玩家每局启动都被刷一遍（r288 实机日志 3 条）；而且归一阶段
    //      拿不到"角色基础血量"（普通档可能是 mod 角色的皮），算不上下限。
    //   ② 施加（`HellwarWarGodFactory.ApplyPresetToInventory`）改走纯逻辑 `HellwarPresetHpPolicy`：
    //      `max(1, 基础 + bonusHp)`，正负一律先 SetMax 再 SetCurrent(新上限)；新增锚点
    //      `①e 预设额外血: seat=…, 基础=…, 调整=-39 => 上限=31`（被下限收住时带一句说明）。
    //   ③ 为什么下限是 1：原版 `Creature.SetMaxHpInternal` 对负数**直接抛**
    //      （`amount must be non-negative`），0 上限又会当场进死亡流程 ⇒ 1 最稳。
    //   ④ 编辑器侧（WarGodForge）同步：负数额外血从 Warning 降为 Info 提示 + 字段标题写明正负语义。
    // r290（2026-10-20，用户实机："故障机器人被召唤时不会显示充能球"）：**召唤时补球槽视觉节点**。
    //   ① 根因：`NOrbManager` 的球槽**视觉节点**只在 `CombatSetUp` 那一帧按 `OrbQueue.Capacity` 建
    //      （`OnCombatSetup → AddSlotAnim`）；战神是战斗中途加入的席位 ⇒ `_orbs` 永远 0 个节点，
    //      而数据层有槽（`PlayerCombatState` 构造里 `AddCapacity(BaseOrbSlotCount)`，故障机器人 = 3）
    //      ⇒ 充能/激发数值全对，**画面上一个球都没有**。r283 只把动画兜掉了（不再崩），这层一直没补。
    //   ② 修法：`WarGodOrbSlotBridge.SyncVisualSlots` —— 取 `NCreature.OrbManager`，把
    //      `Capacity - 视觉槽数` 的差额补成空槽（等价于原版开战那一刻做的事）；幂等、纯表现、失败只 WARN。
    //      调用两处：③ 建完节点立刻一次 + `FinishSpawnAsync` 收尾再同步一次（覆盖 deferred 建节点）。
    //   ③ 顺带把 `_orbs` 的反射读收进 `OrbSlotVisualProbe`（r283 的兜底补丁与本桥共用一份）。
    // r291（2026-10-21，用户报「局内经常没有背景音乐」）：**先装只读探针，不改行为**（TODO §待查-9）。
    //   覆盖原版链路：`NRunMusicController.UpdateMusic`（本幕曲目解析 + **bank 加载失败会记 `_failedTrack`
    //   且不再重试 ⇒ 本幕静默没 BGM**，这是最想抓的一条）/ `UpdateTrack`（房间→Progress 段）/
    //   `StopMusic` / `PlayCustomMusic` / `StopCustomMusic` / `UpdateCustomTrack`（**第三方改音乐走这条**）/
    //   `NAudioManager.PlayMusic|StopMusic`（菜单与 game_over；`_audioNode == null` 时调用被静默丢弃）。
    //   日志前缀 `[BGM探针]`，环境变量 `LMC_BGM_PROBE=0` 可关；两个补丁类登记在 `PatchDomainMap` 的 Ui 域。
    // r292（2026-10-21，**r291 线上事故的修复**）：BGM 探针把 `NRunMusicController.UpdateTrack`（**有同名重载**：
    //   `UpdateTrack()` / `UpdateTrack(string,float)`）只按方法名解析 ⇒ Harmony `AmbiguousMatchException`
    //   ⇒ **整个 Ui 补丁组被跳过**（切人按钮 / 手牌 UI / 结束回合按钮全没挂）⇒ 用户看到"瓦库不打牌、
    //   不能一键切人、瓦库的牌出现在真人手里"（`INIT_OK` 照样 OK，只有一行 ERROR 藏在启动段）。
    //   ① 两个探针补丁类的目标**全部显式给 `Type[]`**（无参也写 `new Type[0]`）—— 本项目新口径；
    //   ② `ApplyPatchGroup` 改**逐类隔离**：非 Core 组里坏一个类只跳过它并点名，同组其余继续（原来整组套一个
    //      try ⇒ 一个坏类 = 40 个类全丢）；Core 仍"失败即停"；
    //   ③ 新增单测 `HarmonyTargetAmbiguityTests`：只写方法名且目标有同名重载 ⇒ **构建期 FAIL**。
    // r293（2026-10-21，r292 局判读）：**瓦库突然不打牌 + 画面狂闪 = 出牌死循环** —— 大脑给的 AnyEnemy 目标
    //   **已阵亡** ⇒ `CanPlayTargeting` 为假 ⇒ 原实现只 `return false` ⇒ 看门狗下一轮又选同一张
    //   （实测 16ms 一圈、54 次）。修法 = 先**改道**到当前合法目标（`FindAlternativeTargetForHostedPlay`），
    //   换不到才把这张记入**本回合弃牌名单**（`MarkSkippedForMissingTarget`，下一轮大脑不再选它）+ 循环闸 WARN。
    // ⚠ 同一轮曾加过"第三方幕没音乐 ⇒ 用原版第一幕兜底"，2026-10-21 用户拍板**移除**（第三方缺内容，
    //   主 mod 不修、也不做兼容补丁）⇒ 只剩只读探针 `BgmProbeRunMusicPatch` 留着判读用（r294）。
    // r299（2026-10-21，§待查-11 定因）：自动用药抛「Nullable object must have a value」不是目标为空，
    //   而是**本局正在退出到主菜单**时开的药 —— 原版 OnUseWrapper 内 ~0.5s 投掷动画 await 跨过
    //   `RunManager.CleanUp`，`LocalContext.NetId` 已置空 ⇒ 构造 BranchingPlayerChoiceContext 时 `.Value` 抛；
    //   且异常路径不执行 PopModel ⇒ 药水模型留在 choice context 栈顶 ⇒ 同 hook 遗物 pop 错位（原版 ERROR）。
    //   修法 = ① 进入清理期就不再开新的用药（`IsRunTeardown` 闸门）② catch 里**只在自己是栈顶时**摘掉残留模型
    //   （`PotionUseAbortPolicy`，原版 PopModel 栈顶不符时只打 ERROR 不弹，不能当清栈工具）
    //   ③ 异常日志改「类型名 + 栈帧压成一行」（原来只打 Message，把"谁抛的"这条线索丢了）。
    // r300（2026-10-22，⑱ 用户点名）：**战神的血条并进「顶部玩家状态条旁边」的召唤物血条面板**
    //   （`LocalPlayerPetHpBadgeUi`，r86 的面板）。战神不是 pet（它是 CombatState 里的临时 Player，
    //   有自己的立绘 + 立绘上方血条）⇒ 原来面板里完全看不到。数据源改成
    //   「Pets ∪ 绑主=本人的在册战神」（`HellwarWarGodFactory.CollectWarGodsOfSummoner`），
    //   行规划走纯逻辑 `WarGodHpBadgePolicy`：召唤物在前（文案逐字不变）、战神在后（`战神·档位` 前缀）、
    //   超 8 行压成「还有 N 个（已折叠）」。**立绘上方的原血条保留不动**（用户拍板的 A 档）。
    // r301（2026-10-22，r300 实机判读 + 用户两条反馈）：
    //  ① **「招了 4 个只看到 3 个」** = 原版 `NCombatRoom.PositionPlayersAndPets` 只支持 ≤4 人
    //    （列数 `ceil(sqrt(n))`、列宽只按前几列算）：2 真人 + 4 战神时实测两个只隔 36px（几乎重叠）、
    //    一个被推到 x≈-150（屏幕外）⇒ 修法 = **按绑主自己归位**（`WarGodFormationPolicy`：
    //    站在绑主立绘上方、同绑主的战神排扇形、逐行往上、屏幕边界夹取），
    //    召唤/复活收尾各重排一次；顺带把原版对"第二排"的**置灰**恢复原色。
    //  ② **多玩家同时召唤时看不出弹层是谁的** ⇒ 两层选择弹层标题加 `—— 角色N`
    //    （`LocalModText.ForRole` + `LocalSelfCoopContext.GetSlotLabel`）。
    //  ③ 用户拍板 **B 档（隐藏战神立绘上方原血条）不需要**。
    // r302（2026-10-22，r301 实机判读）：战神站位重排只摆到了"前几只" —— **登记表写入晚于异步收尾**。
    //   `RunSafely(FinishSpawnAsync(...))` 可能同步跑到第一次 await 之后才返回，而收尾里的
    //   「按绑主重排站位」读的是 `_warGods` ⇒ **最新召唤的那个自己看不见**（实机：4099 停在原版给的
    //   x≈-66 屏幕边缘，前三只都在预期位置 650/742/421）。修法 = 登记**提前**到 `RunSafely` 之前。
    // r303（2026-10-22，r302 实机判读 + 用户三条反馈）：
    //  ① **用了【无尽战神】后两个真人突然贴在一起** = 原版站位在人数变多时把真人挤到一起 ⇒
    //    新增 `WarGodFormationPolicy.SpreadEvenly`：**只在间距不足时**以这组人的中点为准拉开到 232px
    //    （够宽就一个都不动，避免和第三方布局打架）。
    //  ② **计数用光仍弹【终极九连环】** = 判据 `CanOpenNineChain` 原来只看**上限**不看**可用** ⇒
    //    改为 `(上限够 12, 可用够这次花费, 花费按实际召唤数折算, 有空位, 本场没用过)`；
    //    `TrySpendPermanentSpirit` 同步要求可用够（否则扣上限会把"本场已花"顶成负数）。
    //  ③ **战神有时退回原版多人排布** = 逐只召唤时每次 `AddCreature` 都会触发一次重排，
    //    我们逐只归位会被后一次冲掉 ⇒ 新增 `SettleFormation`：**一批召唤结束后**统一收尾（真人+战神），
    //    并在**真人回合开始**再幂等兜一次（原版/第三方重排后能自己纠回来）。
    // r304（2026-10-22，r303 实机判读）：**真人间距只在"一批召唤结束后"拉开**，逐只召唤途中不碰真人。
    //   原因：r303 把 `Settle`（含真人拉开）也放进了逐只收尾 ⇒ 无尽战神期间每加一个战神就按当时的中点
    //   把两人挪 ±35px（实机 `位移=[760→795 | 598→563]` 刷了 15 次）= 用户看到的"真人一直在动"。
    //   另：实机确认**中途重排的触发者是"友方单位被加进战斗"**（奥斯提 `osty.tscn` 一出现，
    //   全队立绘立刻大跳变 Δ 最大 -446）—— 原版只在开战建节点时排一次（`CreateAllyNodes`），
    //   战斗中途的重排来自第三方布局补丁（NinjaSlayer 的 YamotoKoki reflow），非我方。
    // r305（2026-10-22，r304 实机"感觉好像什么都没有修"）：r304 只是"少动真人"，**被第三方重排之后
    //   仍然要等到下一回合才纠回**（实机：无尽战神批次结束时我们摆好 622/714/806/898，十秒后
    //   一次友方单位加入触发重排 ⇒ 又散成 603/527/373/203，直到战斗结束都没纠回）。
    //   ⇒ r305 = **站位纠偏**：战斗重活 tick 里每 400ms 按"期望落点"比对实际坐标，
    //   超 60px 就立刻重摆（真人间距被挤 < 216 同样算偏离），锚点
    //   `检测到站位被重排（…），自动纠回`。抖动/动画不会触发（容差内不动）。
    // r306（2026-10-22，用户否掉 r305 的 400ms 轮询「这种东西太多会影响游戏」）：
    //   **改为接管原版唯一的重排入口** —— `NCombatRoom.PositionPlayersAndPets` 是 `public static`，
    //   原版只在开战 `CreateAllyNodes` 调它，战斗中途调它的只有第三方布局补丁（任何友方单位加入/移除都会触发）。
    //   我们在它上面挂 **Postfix**：谁排完，我们立刻按"战神堆在绑主上方 + 两人拉开"再摆一次
    //   ⇒ **事件式、零常驻开销**（r305 的 `GuardFormationTick` 与偏差检测已整套删除）。
    //   无战神时第一行返回；只在有战神且战斗进行中才动；异常只 WARN。
    // r307（2026-10-22，用户否掉 r306 的"接管重排"）：「原版做重排肯定有它的理由，万一有其它 mod 需要重排呢」
    //   —— 顾虑成立：那次重排会**把宠物摆在主人脚边**、也带第三方的有意布局，我们在后面覆盖
    //   ⇒ 主人/战神被挪走而宠物留在旧坐标（宠物脱钩）。⇒ **撤掉 `PositionPlayersAndPets` 的 Postfix**，
    //   回到"只在自己的事件上自愈"（召唤批次结束 + 真人回合开始），并补上 `MoveWithPets`：
    //   挪立绘时**连带平移它名下的宠物**（否则奥斯提这类宠物会落单）。
    // r308~r321（2026-10-22 ~ 10-25，见 CHANGELOG [Unreleased]）：
    //   战神面板/站位、BUG-14/33、补丁目标重载事故、日志卫生三连、12 席符文代答与站位、胜利结算点名。
    // r322（2026-10-27，日志卫生）：**瓦库形态 / 永久低语耳环两件遗物的本地化提前注入**。
    //   ① 现象（2026-10-26 一局 17 条）：`[BaseLib] GetRawText: Key 'LOCAL_WAKUU_FORM_RELIC.title'
    //      not found in table 'relics'`，且 BaseLib 的 `LocTable.GetRawText` 前缀在缺键时**返回
    //      `relics.<key>` 这种垃圾串** ⇒ 主菜单「载入历史 / 遗物图鉴」里那两件遗物的名字是错的。
    //   ② 根因：这两件的注入只在 mod 初始器（`LocManager.Instance` 还是 null ⇒ 空转）与
    //      `OnRunLaunched`（**已进局**）两处 ⇒ 没进局的界面读不到（「瓦库的爹」/战灵召唤挂在
    //      `LocManager.Initialize` 后置，所以它们没有这类 WARN，这就是对照证据）。
    //   ③ 修法 = 新增 `WakuuRelicContentPatch`（同款早期挂点），零行为变化、只补本地化时序。
    // r323（2026-10-27，同一轮日志卫生）：**状态【战灵守卫】的 `powers` 表键补齐** —— BaseLib 启动扫描
    //   全部 Power 取 `.title`，我们那条 `HELLWAR_WAR_GOD_GUARD_POWER` 缺键（实机 1 条 WARN + 返回垃圾串）。
    //   该状态 `IsVisibleInternal = false`（不给它建节点、避免缺图标 ERROR）⇒ 玩家看不见，纯补键。
    // r372~r373（2026-11-18，§排期 5）：**小键盘 1~9 / / / * / - 快速切到第 1~12 号本地席位**。
    //   判定提成纯逻辑 `SeatHotkeyPolicy`（号位 = 与 Tab 循环相同的会话席位序），切人复用
    //   `Session.TrySetCurrentPlayer` + `ApplyControlContext`；守卫与循环键同源（占卜 / 假商人投掷 /
    //   战斗内出牌选牌中一律不切），战斗中额外要求目标席位在场且存活。开关 `seatHotkeySwitch`（默认开）。
    //   ⚠ r372 第一版用的是**大键盘**数字键 —— 实机当场撞车：原版把 1~0 绑成"选第 N 张手牌"
    //   （`MegaInput.selectCard1..10`）⇒ r373 改成小键盘（含 NumLock 关着时走 PhysicalKeycode）。
    // r374（2026-11-18，§排期 6）：**本地席位统一叫 bot1 / bot2 …（与语言无关）**。
    //   真凶 = 战斗内左侧玩家列表取的是 `PlatformUtil.GetPlayerNameRaw`，而我们此前只拦了 `GetPlayerName`
    //   （BBCode 版）⇒ 列表里一直是 Steam 昵称；且旧文案 `角色N` / `Player N` 是**调用时**按语言分支，
    //   而名牌是 `NMultiplayerPlayerState._Ready` 那一刻的快照 ⇒ 切语言后留着旧称呼。
    //   修法 = 补 `GetPlayerNameRaw` 前缀 + 统一走 `LocalSeatLabels`（只接管本机会话席位，
    //   其余 id 放行原版昵称）；N = 会话席位序 + 1（与 Tab / 小键盘切人同序），映射在
    //   `SeatDisplayNamePolicy`（纯逻辑 + 5 条单测）。
    // r375（2026-11-18，§排期 6 二轮）：① 真人席位不能也都叫 botN —— 本地多控所有席位共用同一个
    //   Steam 账号 ⇒ 原版名字全是同一串；按 `IsWakuuEnabled` 分成 **瓦库 = botN / 真人 = playerN**，
    //   两种称呼**共用同一套号位**（= 小键盘切人的号位）。② 加 `NMultiplayerPlayerStateNameplateProbePatch`
    //   探针（行下标 / 席位 id / 名牌实际文字），用于定性"侧边只显示第一个玩家的名字"到底是
    //   "解析退化成同一个"还是"文字对但排版叠在一起"。
    // r376（2026-11-18，§排期 6 三轮）：探针定性出来了 —— 名牌拿到的是「0 号行 = 我的 Steam 昵称、
    //   其余行 = 玩家 id 原串」⇒ **原版 `_Ready` 里那句 `GetPlayerNameRaw` 没走我们的前缀**（同一个 id、
    //   同一时刻从别处调却能拿到 botN）。典型"小访问器被 JIT 内联、拦不住"（同 BUG-29 的 IsMine 那类），
    //   所以改为**在名牌节点上直接重写文字**（`NMultiplayerPlayerStateNameplatePatch`，用原版同一个
    //   `SetTextAutoSize`，非本地席位一个字不动）。
    // r387（2026-11-20）：① 中卡组抓牌门槛每幕 -10 个点（20/30/40，常量 `WakuuCardPickPolicy.NormalActDownshift`；
    //   小卡组保持 30/40/50、大卡组不变）；② 战斗外变化牌接过渡牌次级档（打击 > 防御 > 过渡牌 > 其余，
    //   复用 `WakuuTransitionCardTier`）；③ 回放面板玩家名不再是 NetId 原串（`NRunHistoryDisplayRunPatch`
    //   在 `DisplayRun` 前缀登记该局席位表，会话不在时由 `RunHistorySeatLabels` 兜底解析成 Player N）。
    // r388（2026-11-21，r387 实机日志判读）：**`RandomEnemy` 被误判成"需要目标" ⇒ 瓦库整局不打随机目标牌**。
    //   证据 = 一局 12 条 `瓦库放弃「需要目标但解析不到目标」… targetType=RandomEnemy`（圣光小风暴 / 银之斩 /
    //   蛇之环），四席每人手里压着一张到终局（那场 act1 Boss 打了 7 分多钟才输）。原版 `NCardPlay` 只对
    //   `AnyEnemy` / `AnyAlly` 传目标、随机取敌由卡自己完成 ⇒ 它本就属于「免目标」白名单。
    //   修法 = 白名单抽成纯逻辑 `WakuuPlayQueuePolicy.TargetTypeRequiresTarget`（+ `RandomEnemy`，含单测），
    //   运行时按 `TargetType` 一次性缓存（不产生每张牌的 `ToString()` 开销）。
    // r389（2026-11-21，r388 实机日志判读）：① **手牌 UI 缺节点单点补建** —— `手牌UI与数据存在差异` 两局
    //   58/50 次、恒为"数据比 UI 多 1 张"，压在 1/4 号席（真人看不见也点不到那张牌）。成因 =
    //   `CardPileHandVisualOwnerGuardPatch` 在"归属者不是当时受控席位"时**故意跳过建节点**，
    //   正常由切人整表重建补回来，但那次抽牌若发生在出牌途中/临时切上下文窗口里、之后又没切人，就没人补。
    //   修法 = `TryRepairMissingHandNodes`（只**新增**缺失 holder，绝不删/重建）+ 闸门纯逻辑
    //   `HandUiNodeRepairPolicy`（手牌空闲 + 无出牌作用域在飞 + 差异持续 ≥1.5s + 5s 冷却）；多余节点仍不动（r112）。
    //   ② **两条日志如实化**（不改行为）：`FromHandForDiscard` 的"未适配"探针删掉（原版该入口整段就是
    //   `return FromHand(...)`，自动作答在 FromHand 里，探针却先说"不会自动作答"）；自定义奖励结算结果三态化
    //   （`WakuuRewardSettleOutcome`）—— 药水换栏"主动放弃"改 INFO，只有真失败才 WARN。
    // r390（2026-11-22，r389 实机判读）：**手牌缺节点补建的第一版闸门把唯一该修的时刻全挡掉了** ——
    //   那局 `手牌UI与数据存在差异` 153 次、`手牌UI缺节点已补建` **0 次**。真凶 = 旧闸门要求
    //   `SelectorScopeInFlight()==0`，而这种缺节点恰恰只发生在**别的席位正在出牌**的窗口里
    //   （抽到牌那一刻归属不是受控席位 ⇒ 守卫跳过建节点）；等出牌链结束，差异往往已被别的重建路径消掉。
    //   修法 = 只留「手牌自己不忙 + 差异持续 1.5s + 5s 冷却」，并新增 `手牌UI补建闸门: 暂不补, reason=…`
    //   锚点（同"原因+席位+缺失清单"只打一条）—— 上次就是因为没有原因日志，只能靠猜。
    // r391（2026-11-22，日志卫生）：**立绘位移探针节流到 1 秒**（原 250ms）。那局 85 分钟打了 17802 行
    //   `[立绘位移探针]`，是 22.5MB 日志的最大单一来源。同时纯 X 漂移要 **≥10px** 才打行（索引变化必报）——
    //   立绘呼吸动画在 1 秒窗口里本来就会漂 5~10px，不区分的话节流只省 1/4；实机换位那次的 Δ 是 -27.6px。
    // r392（2026-11-23，r391 实机判读）：① 补建**已生效**（`手牌UI缺节点已补建` 18 次 / 失败 0，差异 20 次）；
    //   ② 闸门日志里 189/192 是 `reason=PersistPending`（差异刚出现的 1.5 秒正常态）⇒ 不再记它，
    //   只留"手牌忙 / 冷却中"这两种真异常；③ 立绘探针行数 380/18min（原 17802/85min ≈ 209/min → 21/min）。
    // r393（2026-11-23 用户实机）：**牌组通用入口的删牌没走删除优先级表** —— 商店里一次 `TO_REMOVE` 选牌走的是
    //   `FromDeckGeneric`（不是 `FromDeckForRemoval`），`CardSelectWakuuTurnStartAutoAnswerPatch` 那条前缀
    //   按 `cardPickMode=last` **取了列表最后一张** ⇒ 先删掉一张**有附魔的能力牌**，而牌组里还有打击/防御。
    //   修法 = 该前缀也按 `prefs.Prompt` 的 loc key 判场景（只映射 `TO_REMOVE`，其余保持 Unknown = 行为不变），
    //   并把"选了哪几张"打成结果锚点（`瓦库作用域外牌组选牌结果 … 选中=[…]`）——
    //   这条链以前只有 options=N、没有结果，用户报"删错牌"时日志里根本看不出删的是哪张。
    // r394~r396（2026-11-23）：**极速模式（Blitz）商店自动购买**（判定表 `BlitzShopBuyPolicy` + 运行层
    //   `LocalWakuuBlitzShopAuto` + 开关 `blitzShopAutoBuy` 默认关）；r395 修「非前台席位自动买完切过去货物还在」
    //   （库存必须与 UI 绑定同一份按房缓存）；r396 补个人偏好记录排除。
    // r397：把 r393 那笔合回 master ⇒ 重建部署（行为 = r396 + 删牌优先级走牌组通用入口）。
    // r398（2026-11-23，§瓦库托管：变化牌处置 —— 「变成什么」那一半）：**变化成指定一张牌 ⇒ 出牌按消耗牌处理**。
    //   判据 = `CardTransformation.Replacement != null`（随机变化走 CardFactory.CreateRandomCardForTransform，
    //   候选过滤在 Common/Uncommon/Rare ⇒ 永不产 Token）；登记表按**结果牌实例**记（引用相等），
    //   出牌评分侧只 OR 上既有的 Exhaust 位（-5），不另造评分。落地 = `WakuuTransformReplacementRegistry`
    //   （+ 纯逻辑 `WakuuTransformReplacementSet`）+ `WakuuTransformReplacementRecordPatch`（`CardCmd.Transform`
    //   前缀登记结果实例；刻意不挂"最终实例"那条 API —— 0.113/0.111 名字不同，保双版本同一份源码）。
    // r399（2026-11-23 用户实机反馈）：**变化类的「变掉哪张」按结果形态分两刀** —— 结果是"指定的一张牌"时
    //   （如【离去】→【仆从打击】），变掉哪张与结果无关 ⇒ 该"把最烂的牌换掉"（诅咒 > 状态 > 打击 > 防御 > 其余）；
    //   随机变化仍先变打击/防御（变诅咒只会变成另一个诅咒 = 同池，白花一次变化）。判据
    //   `WakuuTransformTargetPolicy`（按 source 类型名登记：Begone/Charge/Seance = 固定、EntropyPower = 随机；
    //   未登记来源按随机处理 —— 选牌那一刻游戏不暴露"结果是不是固定牌"）。
    // r400（2026-11-24 用户口径）：删牌优先级小改 ——【愧疚】（`GUILTY`）在牌组里待满 5 场战斗后**自己移除**，
    //   删它等于白烧一次删除机会 ⇒ 单独归入 `WakuuCardKind.SelfRemovingCurse`，删除场景排到 打击/防御 之后
    //   （其它场景仍与普通诅咒同档）。判据 `WakuuCardId.IsSelfRemovingCurseId`。
    // r401（2026-11-24 用户口径 B）：**"有诅咒 ⇒ 先买删牌服务"只认可删的普通诅咒** ——
    //   ① 带【永恒】词条（Eternal）的不可删诅咒（进阶 5 起送的【进阶之灾】/ 诅咒之钟 / 厄运 …）
    //      删牌屏 `FromDeckForRemoval` 自己就过滤掉了，却会让 curseCount 永远 > 0（每店先花删牌钱）；
    //   ② 【愧疚】5 场战斗后自己离场。判据 `WakuuCardPickPolicy.IsRemovalWorthyCurse(kind, IsRemovable)`；
    //   "诅咒上限"那类判据（极速 `CanTakeCurse`）仍用全部诅咒数，不要混。
    // r402（2026-11-25）**游戏 0.114.0 适配**（反编译树已重生成到 v0.114.0）：
    //   ① 编译期零改动（0 错误 0 警告）、字符串/反射目标 STALE=0 ⇒ 无成员改名；
    //   ② 唯一行为变化 = **宝箱改成多轮**（`_rounds`/`_currentRound`，极速模式固定 2 轮）：
    //      原版每轮票齐后会再调一次 `VoteForDummyPlayers` 给"非本机玩家"随机写票（0.114 新增），
    //      本地多控里每席都是人在选 ⇒ 新增 `TreasureRoomRelicDummyVoteSuppressPatch` 在本地多控会话里整条跳过；
    //      否则极速宝箱第二轮除当前操控席位外全部被随机代投（0.113 只有一整轮，Begin 后置清票还能兜住）；
    //   ③ 极速「每人 2 件」开关在 0.114 变成**与原版等价**（原版已统一 2 轮 + 每人 2 件）⇒ 见 r403 删除。
    //   ④ `Creature.LoseHpInternal/DamageBlockInternal` 加 `dryRun`、`HpLossResult` 取代 `DamageResult`、
    //      `ArrowStatus.Destroyed`/`DestroyAfterImpaled` 删除、`CardModel.UpgradeInternal(silent)`/`DowngradeInternal(int)`
    //      —— 我们都没直接调用（0 编译错误即证）；
    //   ⑤ 存档三份迁移（Run V21→V22 / History V11→V12 / Progress V24→V25）只改了
    //      `CARD.RAPID_SHOT → CARD.TWIN_SHOT`（0.114 新增同名卡池内容，旧 id 仍存在）⇒ 我们的预设/硬编码 id 全部命中。
    //   ⑥ **编译期看不见的三处签名漂移**（首启实机日志：`补丁类应用失败 ⇒ HarmonyException`，且 `INIT_OK` 仍绿）：
    //      a. `NCharacterSelectScreen.PlayerChanged(player)` 少了第二参 ⇒ 我们的后缀声明 `bool isRandomCharacterResolution`
    //         报 `Parameter ... not found`（整个 `NCharacterSelectScreenPatch` 被跳过 ⇒ 大厅换角色通知断）；
    //      b. `VfxCmd.PlayOnCreature(Center)(Creature, string, bool forceIfDead = false)` 多了可选参 ⇒ `Type[]` 是
    //         **精确签名匹配**（可选参数不生成重载）⇒ `VfxCmdNullTargetGuardPatch` 整类解析不到；
    //      c. `CardSelectCmd.FromChooseABundleScreen(player, bundles, bool canSkip = false)` 同理 ⇒
    //         `CardSelectWakuuTurnStartAutoAnswerPatch` 整类被跳过（瓦库回合开始自动作答失效）。
    //      兜底 = 新增构建期哨兵 `tests/HarmonyTargetResolvableTests.cs`：逐条把 `[HarmonyPatch]` 的
    //      类型/方法名/Type[] 在**真实游戏程序集**里解析，并逐参数核对"补丁参数名 ∈ 目标参数名"。
    //   ⑦ 首启"启动不了"的真凶**不是我们**：第三方 `Loadout v0.6.2` 在 `AfterLocManagerInitialized` 里
    //      `Harmony.PatchAll` 抛 `Parameter "props" not found in Creature.LoseHpInternal(decimal, bool dryRun)`，
    //      冒穿 `NGame.GameStartup` ⇒ 原版弹启动错误框。按"第三方自身缺陷不兜底"的口径：让玩家禁用该 mod。
    // r403（2026-11-25 用户实机后的两条口径）：**删掉两处我们自己的重复实现 / 探针**。
    //   ① 极速宝箱「每人 2 件」整条移除：0.114 原版极速宝箱 = `_rounds = 2` + 遗物池「人数 × 2」
    //      ⇒ 官方已经是每人 2 件（实机日志 `极速宝箱沿用原版口径: 玩家=4, 遗物=8` 与 `玩家=12, 遗物=24` 均成立）。
    //      删 `BlitzTreasureDoublePickPatch` / `BlitzTreasurePoolTopUpPatch` / `BlitzTreasurePickPolicy` /
    //      `LocalModText.BlitzTreasureSecondPick` / 配置键 `blitzTreasureDoublePick` / 设置页那一行 / 对应单测；
    //      退局复位里那条 `BlitzTreasureDoublePickRuntime.Reset` 一并删。**宝箱格子补齐（12 席 = 24 格）保留**
    //      —— 原版布局制仍只到 6 件，那是 `TreasureRelicHoldersRuntime` 的活。
    //   ② 【探针】瓦库卡牌奖励不自动领整条移除（`WakuuCardRewardSkipProbePolicy` + `[瓦库抓牌探针]` 两条日志 +
    //      配置键 `vakuuSkipCardRewardProbe` + 设置页行 + 单测）。抓牌不抓现在只由「抓牌形态档位」
    //      （`WakuuCardPickPolicy`，r389 起）决定；旧 json 里残留这两个键会被序列化器忽略（未知键默认丢弃）。
    // r404（2026-11-25 用户口径「那个压掉」）：**出牌取消 ERROR 噪声降级为 INFO**
    //   （`GameActionCanceledNoiseFilterPatch`）。病灶 = 瓦库走动作队列入队前目标合法，**排队期间**那只敌人
    //   被别的席位打死 ⇒ 执行时 `GetCreatureAsync(TargetId)` 拿到 null ⇒ 原版自己 `Cancel()` ⇒
    //   `GameAction.Execute` 的 finally 打 `finished execution, but was in state Canceled` + Sentry 上报。
    //   行为本来就正确（牌留手牌、下一轮重选目标），这条只是"动作在暂停态被取消"的通用告警；实测一局 24 条、
    //   此前各会话 0 条，纯噪声。过滤范围**只**限「本地多控 + PlayCardAction + 该精确措辞」，
    //   其它动作类型（药水 / 回合结束…）原样保留；每次过滤由我们自己打一条 INFO（带牌名、去重）留证。
    // r405（2026-11-25 用户实机：**手牌自愈把正在打出的牌又补回手牌**）：
    //   症状 = 多席位并发出牌时，一张牌打出后因为别人的牌还在飞、节点停在屏幕中间，手牌自愈又给它
    //   补了一个手牌节点（"回到了手牌"）；若它是「变化手牌里其它牌」的效果，还能**选中它自己**。
    //   ① 补建前先查 `NCard.FindOnTable(card)`：桌上**已有这张牌的节点**（出牌队列 / 出牌区）⇒ 不补，
    //      只打 `手牌UI补建跳过: 该牌节点已在出牌区/出牌队列`，整批跳过时再打一条摘要；
    //   ② 选牌候选过滤 `LocalHandSelectionGuard`：正在打出的牌（三条判据 = 我们托管入队的在飞动作 /
    //      出牌队列节点 / 出牌区节点）从手牌候选里剔除，命中打 WARN 留证 —— 覆盖变化/消耗/丢弃/升级
    //      三条自动作答入口（`CardSelectHandScenarioPatch` / 作用域外选牌 / 事件选牌）；
    //      纯逻辑 = `WakuuMidPlayCardGuardPolicy`（有单测）。语义回到原版：正在打出的牌不属于手牌。
    // r406（同日 r405 实机复测后的判读）：**排队窗口不再算"手牌不同步"**。
    //   实机那局 13 次差异**全部**是"数据比 UI 多 1，缺的正是刚打出的那张"（`STRIKE_IRONCLAD` / `BASH` /
    //   `DEFEND_IRONCLAD` / `CRESCENT_SPEAR` / `HEGEMONY` / `STRIKE_REGENT`），随后全部命中 r405 的"补建跳过"，
    //   补建成功 0 次 ⇒ 视觉重复已消失。但原版时序里这本来就是正常窗口：节点先飞进出牌队列/出牌区，
    //   数据要等 `AddDuringManualCardPlay` 才搬走（12 席并发实测这个窗口能到 4 秒）。
    //   所以 r406 = 缺失**全部**是"正在打出"的牌时，既不记 `手牌UI与数据存在差异` WARN、也不补建，
    //   只打一条 `手牌缺的这一张正在打出（排队窗口，不补建也不记差异）`（按席位+清单每场去重）；
    //   只要有一张是真缺节点，仍走原来的差异诊断 + 补建闸门。
    // r407（收工）：**只加离线工具、不改行为代码** —— `Scripts/Tools/clean_unknown_model_entries.py`
    //   （按日志里的 `Unknown ModelId` 清 `progress.save` 残留；0.114 起一局实测 7000+ 条 `Progress parse` WARN 的根因；
    //   默认 dry-run，`--apply` 才写且自动备份）。本 marker 仅用于标识"这一版含该工具"。
    // r409（对照上游 v1.34 的 0.114 适配后补的三处）：① `CreatureCmdKillWinCheckPatch` 改钉**汇聚重载**
    //   `Kill(creatures, cardSource, force)`（旧的两参重载在 0.114 仍存在，只有走两参入口的击杀才登记兜底，
    //   直接走三参的毒/末日/沙坑全漏）；② 新增**探针** `HookPlayerChoiceContextBegunMismatchProbePatch`
    //   （hook 选牌的 `_localPlayerId` 与真实发起者不一致时只记日志，先量后猜）；③ Blitz 进阶上限按模式分开
    //   （标准 10 / Blitz 5；我们两个参数原来都塞 10 ⇒ 越界值）。
    // r410（2026-11-28，用户「一次性干多点」）：① **Progress parse 校验噪音过滤** ——
    //   ⚠ **r419 已拆成独立的本地 mod**（`D:\Download\pain\ProgressParseNoiseFilter\`，不进 git / 不发布，
    //   `PPN_DISABLE=1` 关掉）；本 mod 里这一条与它的配置键、设置页开关已全部删除；
    //   ② **前台角色脚下光环**（`LocalCombatVisualCompanion` 自绘，开关 `activeSeatAura` 默认开）；
    //   ③ **背景角色血条条件常显**（同节点 + `PartyStatusKeepVisiblePatch`，开关 `alwaysShowPartyStatus` 默认开）；
    //   ④ **临时席位（战神）选牌自动作答**（`WakuuSelfDrawnChoicePolicy.IsAutoAnswerSeat` 扩到临时席位，
    //   修 `TODO.md` §待查-16「SEANCE 选牌拿空结果 ⇒ 牌照打、效果空转」）。
    // r411（2026-11-28，用户点名的五条）：① 删牌**同档优先删未附魔**（`WakuuPriorityPicking` 新增 `enchantedFlags`，
    //   只作最低次级比较；选牌日志的 `picked=` 会给附魔牌加 `(附魔)` 后缀）；
    //   ② **全瓦库自动收口扩到"真人都已结束回合之后"**（`AllWakuuAutoEndPolicy` 新增 `AllHumanSeatsEndedTurn`）；
    //   ③ 修**战神回合被 8s 兜底提前结束**（`HasAnyPlayLoopInFlight`：有人正在跑出牌循环时不计"卡死"，
    //   锚点 `战神卡死计时已让开`）—— 实机 r410 一局 34 次误杀全是 `selector-scope-busy`；
    //   ④ **战神立绘压暗**（照抄原版后排 `Color(0.5,0.5,0.5)`，血条/名牌/前台光环不受影响）；
    //   ⑤ **战神补跑战斗开始遗物钩子**（`HellwarWarGodRelics.RunCombatStartHooksAsync`：
    //   `BeforeCombatStart`/`BeforeCombatStartLate`/`BeforeSideTurnStart`，修【破损核心】不给球的 §待查-17）。
    // r412（2026-11-28 实机 r411 后用户反馈）：删牌「附魔往后退」第二刀 —— 只做"同档优先未附魔"不够，
    //   用户实测「还有防御的情况下删了附魔过的打击」（防御 4 < 打击 5，永远轮不到同档比较）
    //   ⇒ 删除场景把**已附魔的打击/防御各降一档**（打 5→4、防 4→3），再按"未附魔优先"判；
    //   附魔比较移到「过渡牌」分值之前（别让落差把已附魔的牌顶到前面）。
    // r413（2026-11-28 实机 r412 后用户反馈）：**基础卡判定加稀有度门槛** —— 旧 `IsStrikeId` 是子串匹配，
    //   `POMMEL_STRIKE`（剑柄打击）/ `SETUP_STRIKE` 被当成基础打击（权重 5 &gt; 防御 4）⇒ 用户报
    //   「不删防御、把过渡牌删了」。现在 `ClassifyCard` 要求 id 带 STRIKE/DEFEND **且** 稀有度 = Basic；
    //   六个调用点（选牌 / 商店采购 / 极速商店）统一传 `(int)card.Rarity`；未知稀有度退回旧口径。
    // r414（2026-11-28）：**建筑师共享事件的归属迁到 Act4Coordinator**（用户口径：建筑师相关接管统一由
    //   第四幕协调器负责）—— 删除 `TheArchitectSharedEventPatch`（`EventModel.IsShared` getter postfix）+
    //   `PatchDomainMap` 登记 + 目标基线一行。协调器侧 a4c24 用反射读 `LocalSelfCoopContext.IsEnabled`
    //   做同款判定（仅本地多控 + `TheArchitect` + `Players ≥ 2`），锚点 `[shared] 建筑师事件已按【共享事件】处理`。
    //   用户已确认：协调器缺席/禁用时建筑师退回原版（各席位各答各的）可以接受。
    // r415（2026-11-29）：**只加日志** —— `ExecuteAllWakuuAutoEnd` 的 4 条静默 `return` 补「早退原因」
    //   （env-off / switch-off / phase-left / combat-swapped，本战斗内每种只打一条）。
    //   r414 判读时 15 次进入观察窗、0 次走到自动收口却没有取消日志 ⇒ 分不清"没触发"还是"被哪条挡回去"。
    // r416（2026-11-29）：**重搓「愚者」三档战神预设**（`Scripts/Data/hellwar_presets.json`）——
    //   ① `RAPID_SHOT` 在 0.114 已改名 `TWIN_SHOT`（`SerializableRunV21ToV22`: CARD.RAPID_SHOT → CARD.TWIN_SHOT）
    //      ⇒ 旧 id 让「愚者（瞄准爆发）」整条被跳过（实机 r415：稀有档候选里 4 个角色都有、独缺愚者）；
    //   ② 三套都按 0.114 卡池重排（箭矢循环=射击/松脱循环；瞄准爆发=瞄准叠层+磨砺/寂灭+重击；旋律交响=哇/啾/叽+终曲）。
    // r417（2026-11-29，用户：「那个箭头加个可以隐藏的开关」）：**顶栏切人箭头可隐藏**
    //   （`LocalWakuuAutopilotConfig.SwitchArrows` / 配置键 `switchArrows`，默认开 = 与旧行为一致）——
    //   关掉时 `LocalMultiplayerPlayerStateSwitchUi` 把「◀」按钮置为不可见并恢复原版玩家编号，
    //   右键该行 / Tab / 小键盘切人照旧，战斗数值（能量/星/牌数）刷新不受影响。
    //   同轮确认「背景角色血条/格挡条条件常显」已有开关（`alwaysShowPartyStatus`，r410），保持现状不改。
    // r418（2026-11-29，对照上游 v1.34 的剩余两条缺口 + 幽灵手卡面）：
    //   ① **金币计数器改绑**（`NTopBarGoldInitializeRebindPatch`）—— 原版 `NTopBarGold.Initialize` 只 `+=`
    //   不解绑，我们每次切人都调一次 ⇒ 处理器累积、旧席位也还挂着 ⇒ 后台加钱也弹窗、`UpdateGoldAnim` 被
    //   重复命中时把 `_additionalGold` 清零（弹窗只闪一下/显示 0）。改为 Initialize 之前先解绑旧 `_player`。
    //   ② **宠物（Osty）血条条件常显** —— 原版 `_isRemotePlayerOrPet` 对"主人不是本机"的宠物同样隐藏；
    //   `LocalCombatVisualCompanionNode` 的遍历从 Players 扩到「玩家本体 ∪ 其 `PlayerCombatState.Pets`」，
    //   判据 = `PartyStatusVisibilityPolicy.ShouldShowPetStatus`（+5 单测），`PartyStatusKeepVisiblePatch`
    //   同步放行宠物；显隐状态机改按**状态条节点实例 id** 记账（玩家与宠物共用）。
    //   ③ **幽灵手卡面**（上游 v1.34「wrong text and Broken Card in ghost hands」）—— `NCard.Create` 取的是
    //   节点池旧节点，只赋 `Model` 走 `Reload()` 不刷卡名/描述/费用 ⇒ 显式 `UpdateVisuals(Hand, Normal)`
    //   （必须在 `AddChild` 之后，全新实例要先跑过 `_Ready`）。
    // r419（2026-11-29，用户口径「读档校验单独提出来作为一个不上传 github 的 mod」）：
    //   **把「Progress parse 校验噪音过滤」整套迁出主 mod** ⇒ 新独立工程
    //   `D:\Download\pain\ProgressParseNoiseFilter\`（不进 git、不随 Release / compat-mods 分发；
    //   `PPN_DISABLE=1` 关掉，日志前缀 `[ProgressParseNoiseFilter]`）。
    //   主 mod 侧删除：`ProgressParseNoiseFilterPatch` / `ProgressParseNoisePolicy` / 对应单测 /
    //   `PatchDomainMap` 登记 / 配置键 `progressParseNoiseFilter`（含设置页那一行）。
    // r427（2026-12-01，顶栏与队友血条的两处小修）：
    //   ① **顶栏血量改绑前解绑**（`NTopBarHpInitializeRebindPatch`）—— 原版 `NTopBarHp.Initialize` 只 `+=`
    //   不解绑（与金币同一个坑，r418 只修了那一半）⇒ 我们每切一次前台就多挂两个处理器；
    //   数字不会错，但每次掉血都重复跑 N 遍"重算 + 自适应字号"。改成 Initialize 之前先解绑旧 `_player`。
    //   ② **常显血条不再重播淡入**（`PartyStatusKeepVisibleAnimateInPatch`）—— 原版 `NCreature.OnFocus`
    //   对非本地玩家无条件 `AnimateIn(FromHidden)`，而它第一步就是把 alpha 归零再 0.15s 淡回 ⇒
    //   我们既然拦了淡出，划过后台席位立绘时就会"闪一下"；判据 `PartyStatusVisibilityPolicy.ShouldSkipReplayAnimateIn`
    //   （纯逻辑 +1 单测），只拦「已整条可见」的那一次，入场动画与补显路径照旧。
    // r433（2026-12-03，瓦库出牌两小项，承接 TODO §候选加法 2026-12-02 的 A / C）：
    //   ① **愚者"没有箭"不打射击牌**（`WakuuShootArrowPolicy` + `WakuuCardValue.IsShootWithoutArrow`）——
    //   原版射击牌取不到箭就 return，牌与能量照扣、攻击和附带效果全不结算；判据同时喂
    //   `ResolveAutoplayHand`（两个大脑都覆盖）与 `HasHostedPlayableCards`（收口 / 结束回合门），
    //   每次取候选集现读（箭会在敌人被打中 3 次 / 死亡时回来），锚点 `托管口径跳过无箭射击牌`。
    //   ② **【主宰】优先选易伤层数最多的敌人**（`WakuuTargetPicking.PickMaxStacksIndex`，评分档）——
    //   原版先上 1 层易伤、再按目标当前易伤层数加力量；reason 尾标 `:dominate-vuln=N` 供实机验收。
    //   ③ **有被自己箭扎穿的敌人时，吃扎穿的牌优先并指向它**（`WakuuCardValue.KnownImpaleBenefitCards` +
    //   `WakuuTargetPicking.PickImpaledTargetIndex`，评分档）—— BowSmack / KiHop / Nail / Recall / Uproot /
    //   Wrest / EpicRetrieval / WahHammer；冲刺顺序按用户建议「能斩杀 > 扎穿」；reason 尾标 `:impale-target`。
    //   全部只改瓦库的"打哪张 / 打谁"，不碰任何原版结算。
    // r434（2026-12-03，防御侧对称排查）：**"基础打击/防御"必须稀有度 = Basic**。
    //   原 `WakuuCardId.IsBasicStrikeOrDefendId(id)` 只做子串匹配 ⇒ 原版 `ULTIMATE_DEFEND`（Uncommon，
    //   11 格挡的正常牌）被当成基础防御：赌徒特酿会把它当坏牌换掉、火堆锻造会跳过它、附魔（涡旋/余烬）
    //   关键词会把它排到垫底档。现在两处调用点都改走带 rarity 的重载（与 r413 删除场景同一口径）。
    //   ⚠ 本条**与游戏版本无关**（不涉及愚者/箭）⇒ 需同步回补 stable/0.111。
    // r437（2026-12-04，用户改「四权之神」平衡）：**复活变弱、分身变强、代价照知识恶魔**。
    //   ① 回血 50% → **20%**（"一个火堆换一次蜥蜴尾巴"太强）；② 每次复活**三选一付代价**
    //   （心灵腐化 / 懒惰 / 衰朽，复用原版知识恶魔的三张 Status 卡 + `IChoosable.OnChosen`；
    //   同一场战斗不能重复选，已选过的从弹窗里剔除）；③ **每场战斗只召唤一次分身**（再复活只回血），
    //   分身总数 ≤ **本 mod 的本地多控人数上限 12**（原版 4 已被 `LocalPlayerLimitNetworkPatch` 扩到 12）、
    //   只补剩余空位；④ 四色 buff 从"每个分身都带四种"改为
    //   **第 1~4 个分身各带一种**（喜 / 怒 / 哀 / 乐）；⑤ 分身替本体吃一半攻击伤害
    //   （新 `FourElementsCloneGuardPower`，与【战灵守卫】互斥，避免两条 Power 各减半变 1/4）。
    // r439（2026-12-04，四权之神第二轮口径）：**战斗中重复复活时，把已死的分身一并复活**。
    //   同一场第一次复活照旧召唤（≤4、只补空位）；之后每次复活若在册分身有死亡的，满血复活它们
    //   （照抄战神 R9：Heal → 重填战斗态 → 球槽对齐 → 就位 → 补回它那一种 buff），活着的分身不动。
    // r440（2026-12-05，用户口径）：**死亡触发时本体和分身都上一层【无实体】**。
    //   只回 20% 血的话，敌人一个多段攻击就能把刚回血的本体再打死、1/4 血的分身两下就成尸体 ⇒
    //   触发时本体当场 `PowerCmd.Apply<IntangiblePower>(1)`（`BlockingPlayerChoiceContext`，大概率在敌人回合的
    //   击杀栈里），分身则在召唤收尾 / 重复复活时各补 1 层（`HookPlayerChoiceContext`，与四色 buff 同一个上下文）。
    //   层数常量 `FourElementsPolicy.RescueIntangibleLayers`（=1）。
    //   ⚠ **口径（2026-12-05 用户当场拍板）**：`IntangiblePower` 在**每个敌方回合结束**扣 1 层是原版刻意设计
    //   ⇒ 敌方回合中途触发时这 1 层只覆盖"本回合剩下的攻击"，**不要**因为 r440 实机里"下个敌方回合被一枪打死"
    //   就补偿成 2 层（当天试过、被用户否掉）。
    // r442（2026-12-05，文案）：① 【地狱耳环】描述去掉 `**`（遗物描述不支持 Markdown，会原样显示）；
    //   ② 【地狱耳环】/【四权之神】遗物描述**缩短**（四档 / 四色 buff / 代价 / 计数上限等明细本来就在
    //   设置页【瓦库托管】里，描述末尾指过去）；③ 四权之神的休息处选项【四权裂生】改名【逆光】
    //   （日志同时带`原名【四权裂生】`，旧 grep 锚点仍可用）。
    // r443（2026-12-05，文案）：【终极九连环】召唤选项文案里的 `**永久**` 去掉（自绘选项 UI 是普通 Label，
    //   不解析 Markdown，`**` 会原样显示）。
    // r444（2026-12-05，文案）：遗物改名 + 换风味 —— 【四权之神】→【至今犹存的四权之神】，
    //   英文 `Four Elements The Great Enemy`（FGO 某角色的宝具名，用户指定逐字照用）；
    //   风味改成「无论是工作还是游玩，都不要过于逼迫总统比较好哦。」；设置页标题与休息处【逆光】描述同步。
    //   ⚠ 代码与日志里的简写仍保留 `[四权之神]`（锚点稳定），只有玩家可见的名称/风味改了。
    // r445（2026-12-05，日志噪音）：待查-18 —— 大脑判"斩杀收益"时改读卡面**原始**文本
    //   （`LocString.GetRawText()`），不再 `GetFormattedText()` ⇒ 不再触发 SmartFormat 的
    //   ERROR 级 `Localization formatting error!`（r435~r436 每局 7~35 条，全是我们自己刷的）。
    // r446（2026-12-05，用户口径 D）：**斩杀收益牌留到能斩杀再打** —— 狂宴 / 狩猎 / 贪婪之手
    //   （以及卡面带"斩杀"的第三方牌）斩不掉任何非爪牙敌人时留在手里；① 致死线（这回合会死）照打；
    //   ② 所有席位都留（不要求有冰淇淋/佩尔之泪）；③ 手牌只剩它也留（空过回合）。
    //   判据 `WakuuKillBonusHoldPolicy` + `WakuuCardValue.ShouldHoldKillBonusCard`，与
    //   `HasHostedPlayableCards` 同源（r261/r262 的排除模式，防 r422 那种空转）；锚点 `托管口径留牌等斩杀`。
    // r447（2026-12-05，用户小改）：**只有带【消耗】的牌才留**（④）—— 消耗牌这一下不交就永久少了，
    //   才值得等；不消耗的牌打掉还能抽回来，照旧能打就打（贪婪之手不受这条规则影响）。
    // r448（2026-12-05，口径澄清）：④ 读的是**卡面当前关键字**（`card.Keywords`），不是按卡名判断 ——
    //   附魔【灵魂之力】`SoulsPower.OnEnchant` 会 `RemoveKeyword(Exhaust)` ⇒ 被它去掉消耗的狂宴 / 狩猎
    //   按"不消耗"照打；这类牌每回合每席位打一条锚点 `托管口径未留斩杀牌（当前无【消耗】…）` 供实机验证。
    // r453（2026-12-06，方案 A1）：评分/选目标的伤害估值纳入**易伤 ×1.5 / 虚弱 ×0.75 / 脆弱 ×0.75**
    //   （`WakuuCombatModifiers` 纯函数，按原版"每段截断"口径）；每张牌先选目标再估伤害，
    //   锚点尾标 `:vuln` / `:weak` / `:frail` 供实机验收。
    // r454（2026-12-06 实机反馈）：
    //   ① 群怪时群攻牌按"额外目标吃到的伤害"加分（锚点 `瓦库群攻未选` 并排打印两边分数）；
    //   ② 活力按**每段**加成（原版 `VigorPower` 多段吃 N 份）、钢笔尖蓄满时攻击牌 ×2；
    //   ③ 零 X 攻击牌（没能量也没【X 化合物】）不喂给大脑（锚点 `托管口径跳过零 X 攻击牌`）；
    //   ④ 【虚空形态】这类卡牌强制结束回合后，`HasHostedPlayableCards` 必须认"这席已经结束回合"
    //      （否则全瓦库收口被永久挡住）；
    //   ⑤ 进火堆时若第一个玩家是瓦库，不再强制把视角切过去（锚点 `休息区进入不强制切到瓦库主玩家`）。
    // r455（2026-12-06 实机日志）：X 费**群攻**牌在群怪时不再被"X 费最后打"整条挡掉
    //   （日志实证 `群攻=[WHIRLWIND:107], 选中=[INFERNO:75]`，分数更高却没被选中）。
    // r456（2026-12-07）：
    //   ① 【瓦库的爹】风味文本改为「老霸道了」/「whosyourdaddy」；
    //   ② 新增「角色头顶号位标签」（`seatIndexLabel` 默认开，P3/B3，当前前台金色）；
    //   ③ 幽灵手牌 F8 开关并入 `NGameInputPatch` 并可改键（`ControlAction.ToggleGhostHands`）。
    // r457（2026-12-07）：四权之神的分身血量从"本体 1/4"改成"本体 2/3"（用户实机后改口径：
    //   1/4 血的分身被多段两下就没），遗物描述 / 设置页文案同步。
    // r458（2026-12-09，1.51 P1 四权闭环第一段）：
    //   ① **战后回馈**：发奖前按存活分身剩余血之和 × 50% 给本体回血（锚点 `战后回馈`，
    //      顺序必须在 `CleanupCombat` 之前，否则登记与剩余血量都没了）；
    //   ② **火堆共享属性池**：遗物新增 `[SavedProperty] AttributeShares`（0~4），
    //      分身血量 = 基础 2/3 + 每份补掉 1/4 的差距，满 4 份 = 本体血上限；
    //      休息处新增【听元首演讲】选项 +1 份（锚点 `休息处已注入【听元首演讲】`）。
    // r459（2026-12-10 实机调平衡）：
    //   ① 回馈 50% → **25%**（实机 `剩余血之和=264 ⇒ 回馈 132`，复活后直接满血）；
    //   ② 分身血量改成长曲线 **1/6 → 1/3 → 1/2 → 2/3**，份数上限 4 → **3**（满 3 份才回到 2/3）；
    //      锚点 `基础血=`（原 `2/3 血=`，基础值已不再是 2/3）。
    // r460（2026-12-11 适配 0.115.0）：
    //   · 编译期 3 处重写签名：`ModifyHpLostBeforeOsty` / `ModifyHpLostAfterOsty` 新增 `DamagePreviewTiming timing`
    //     （分身守卫 / 战灵守卫 / 我挡，语义不变）；
    //   · `ProgressState.NumberOfRuns` 删除 ⇒ 改 `GetTotalNumberOfRuns()`（新存档直连主机的路由补丁）；
    //   · `MelodyCmd.PlayedThisTurn` 删除 ⇒ 改 `HasMelody`（愚者 UI 可见性）；字符串/反射目标 STALE=0。
    // r461（2026-12-11 实机黑屏修复）：离开商店后选下一个节点 ⇒ 全屏黑（只有我方注入 UI 还在）。
    //   真因 = 0.115 `RunManager.ExitRoom` 新增 `await CurrentRoom.BeforeExit`，商店那条会
    //   `await MerchantSynchronizer.WaitForAllPlayersLeaving()`，而本地多控的假席位永远不会发
    //   `ExitingMerchantRoomMessage` ⇒ `MoveToMapCoordAction` 卡在 `began executing` ⇒ 停在转场黑幕。
    //   修法 = `MerchantSynchronizerLeaveWaitPatch`（本地多控跳过等待）；锚点 `[商店离店]`。
    // r469（2026-12-13，1.51 P2 可改键扩展）：战斗界面「强行结束回合」登记成可改键动作
    //   `ControlAction.ForceEndTurn`（与切人/幽灵手牌同一套 Store + 冲突检测），默认 **End**
    //   （F12 会撞 Steam 截图，实机反馈后改；End 原版未占用）；按下走 `RequestForceEndHostedTurns("hotkey:force-end-turn")`，
    //   出牌/选牌在飞时只弹提示不生效。设置页 → 其它设置 → 「快捷键：强行结束托管回合」。
    // r471（2026-12-13 实机反馈）：改键按钮文字一直停在「请按键…（Esc 取消）」——
    //   `LocalControlBindingsStore.Changed` 在捕获结束（成功 / Esc / 超时 / 冲突）与恢复默认时广播，
    //   设置页那一行据此把文字刷新回当前按键。
    // r472（2026-12-14，1.51 P2「托管少打选空堆的牌」）：【降灵】这类"从指定牌堆选牌"的牌在牌堆已空时
    //   打出去什么都不结算（r471 局实证：抽牌堆空仍按 `score=60` 打出 + `chose cards []`）。
    //   卡表（SEANCE / CHARGE / SECRET_TECHNIQUE / SECRET_WEAPON / WISH / LOCKED_IN / TUTOR / DREDGE，
    //   带伤害/格挡/洗牌兜底的牌一律不进）在纯逻辑 `WakuuPileSelectionPolicy`；
    //   判据与 `ResolveAutoplayHand`（候选集，两个大脑都覆盖）+ `HasHostedPlayableCards`（收口/结束回合门）
    //   同源，锚点 `托管口径跳过空堆选牌`。
    // r473（2026-12-14，1.51 P3 第一版）：**原地读档** ——「重开本房」不再绕主菜单：
    //   `FadeOut → RunManager.CleanUp() → 重建回环会话+LoadRunLobby → SetUpSavedMultiplayer → LoadRun`，
    //   结果与旧链路一致（回到最近存档点=本房入口），少一趟主菜单往返。
    //   前置判据 `InPlaceReloadPolicy`（会话开 / 进局 / State 非空 / 非客户端 / 环境变量可关）；
    //   拆局前先等写盘（`SaveManager.CurrentRunSaveTask`，上限 10s）并校验存档属于本队；
    //   失败 ⇒ 交回旧链路（回主菜单 + 快速读档），不停在半销毁状态。
    //   ⚠ `LMC_INPLACE_RELOAD=0` 可强制走旧链路。
    // r474（2026-12-14 原地读档实机两修）：
    //   ① 原地版首次实机就整条退回主菜单：`RunManager.Launch` 的 postfix 里 `ApplyControlContext`
    //      → `RefreshEventRoomForControlledPlayer` 用 `EventSynchronizer.GetEventForPlayer`（按 slot 索引
    //      `_playerEvents`）—— 新同步器的那个列表要等 `BeginEvent` 才填充，而此刻 `NEventRoom.Instance`
    //      还是**上一局的节点** ⇒ `ArgumentOutOfRangeException`。改为按 Owner 找本席位事件实例
    //      （`FindPlayerEvent`），找不到就不刷新；并把 run-launched 的上下文应用整段兜住（只 WARN）。
    //   ② 退回旧链路后**主菜单 BGM 一直压在本局上**：菜单音乐是 `NAudioManager` 独立播的，
    //      原版各"离开主菜单"入口都会 `StopMusic()`，我们直接建大厅读档绕过了它们 ⇒
    //      `EnterLoadedRunAsync` 在读档前统一 `NAudioManager.Instance?.StopMusic()`。
    // r475（2026-12-14，1.51 P3 第二版）：**读档期间严格吞输入** ——「重开本房 / 原地读档」整条链路
    //   （等写盘 ≤10s + 拆局 + 重建）画面可能还在、暂停菜单刚被关掉，手一抖就能点进房间 / 打出一张牌；
    //   r473~r474 只靠 `FadeOut` 黑幕兜着。现在三层闸门：
    //   ① 全屏 `LocalInputSwallowGuard`（挂在 `NGame` 最后一个子节点上，`_input` 倒序先拿到 →
    //     `SetInputAsHandled()`；`MouseFilter=Stop` 兜底；每帧挪回最后一个子节点，防 `LoadRun` 新节点插队；
    //     **60s 超时自动解除 + WARN**，绝不允许把玩家永久锁死）；
    //   ② 原版热键 `NHotkeyManager._UnhandledInput` 前缀闸门（手柄按键不走 GUI，只靠遮罩不确定）；
    //   ③ 我们自己的 `NInputManager`（控制器 / LT 组合）与 `NGame._Input`（切人 / 强行结束回合 / 幽灵手牌 /
    //     改键捕获）同一闸门跳过。
    //   同轮补 P1 回归锚点：拆局前 / 读档后各打一条 `现场快照`（四权之神 charges/shares、分身登记、临时席位）。
    // r476（2026-12-14，r475 局日志判读）：托管出牌熔断的「拆局类」原因（`run-not-in-progress` /
    //   `combat-not-in-progress` / `combat-over-or-ending`）不再记进流程阻塞台账（纯逻辑 `FlowBlockSignalPolicy`）——
    //   原地读档拆局后，旧局的瓦库出牌循环还会熔断一次，原来会往**刚清空**的台账写一条 ⇒
    //   下一秒「进局复位自检」假报 `残留: flow-block-signals=1, flow-block-dedupe=1, flow-block-window=set`。
    // r477（2026-12-15，待查-20）：全局选择器闸门改**可换代闸门盒**（纯逻辑 `SelectorScopeGateBox`）——
    //   战神出牌途中战斗结束 ⇒ 出牌循环 finally 永不执行 ⇒ 原静态 `SemaphoreSlim` 被死任务永久占住；
    //   换战斗 / 退局复位与租约账本**同源换代**作废旧闸门（等待者改排新闸门），等待带「疑似死等」探针与 60s 超时放行。
    // r478（2026-12-15，待查-19）：火堆房间就绪回调在**当前席位已答完**时不再调 TryRefresh（纯逻辑
    //   `RestSiteReadyRefreshPolicy`）—— 原版重建会先删光选项按钮，瓦库当场自动作答 / 读档前已答过时
    //   重建结果就是空列表 + 空转重试 7 次；检查日志补「前台 / 第一玩家 / 已答完席位」探针。
    // r479（2026-12-15，待查-19 收尾）：原地读档 `Launch` 的上下文刷新在休息区同步器还没 `BeginRestSite` 时
    //   先查 `GetLocalOptions()`，未就绪就静默跳过（消掉误报 WARN `刷新休息区UI失败: Index was out of range`）。
    // r480（2026-12-15，四权之神追加）：属性份数打满 3/3 时额外多爆 1 只**无 buff 白板**遗分体（空位不足先保
    //   4 只带 buff；血量照满档 2/3；重复复活照登记补回「无 buff」）；带【哀】buff 的分身**单独失语** ——
    //   出牌收尾台词从「唔」换成「…」（`relics` 表注入 `LMC_FOUR_ELEMENTS_SORROW.line`，其余席位不变）。
    // r481（2026-12-16，四权之神追加）：乐分身额外挂无效果标记状态【四权·乐】（实际再生仍由原版 RegenPower 提供）；
    //   满档白板分身挂无效果标记状态【昔想】—— 两个状态都只在 ArtPack 配了图后显示（避免无图 ERROR）。
    // r485（2026-12-18）：只改文案 ——【永久低语耳环】风味「瓦库一直玩」；【总统令】风味「向神明叩拜吧！」。
    private const string BuildMarker = "Revival v1.51.0 (game v0.115.0, marker=2026-12-18-r485)";

    private static Harmony? _harmony;

    /// <summary>
    /// 致命错误码（AGENTS.md §9）。日志 / 解析器 / issue 统一使用同一套 ID。
    /// </summary>
    private static class FatalCode
    {
        internal const string Config = "CONFIG001";      // 配置 / 记录器加载失败
        internal const string Model = "MODEL001";        // 遗物注册 / 本地化失败
        internal const string ClrRuntime = "CLR001";     // 进程架构 / 映像运行时版本不符
        internal const string ClrImage = "CLR002";       // 必需依赖 BadImageFormatException
        internal const string AsmAbi = "ASM002";         // 游戏程序集 ABI 版本漂移
        internal const string DepMissing = "DEP001";     // 必需依赖缺失
        internal const string DepLoad = "DEP002";        // 必需依赖加载失败
        internal const string PatchApply = "PATCH001";   // Harmony 应用中断
        internal const string PatchCritical = "PATCH002"; // Critical 补丁缺失
        internal const string PatchSelfTest = "PATCH003"; // 补丁自检无法执行
        internal const string Stage = "STG001";          // 阶段抛出未处理异常
    }

    /// <summary>
    /// 启动自检期望清单：这些目标必须被 Harmony 打上，否则说明被 PatchAll 静默跳过
    /// （本 mod 坑 1：类上缺类级 [HarmonyPatch] 时整个类被跳过且无任何报错）。
    ///
    /// 匹配口径（升级到完整名，消除同名类型 / 重载歧义）：
    ///   "Namespace.Type.Method"            完整类型名（清单标准写法，含命名空间）
    ///   "Namespace.Type.Method/2"          追加参数个数，用于区分重载（仅在确知补丁目标重载时写）
    /// 运行期会把「已打补丁方法」同时展开成 simple / full / simple+argc / full+argc 四种键，
    /// 所以写 full 一定能命中；写 full+argc 只在重载之间做精确区分。
    ///
    /// 门禁：tests/LocalMultiControl.Tests/ExpectedPatchTargetsTests.cs 会拿 sts2.dll 元数据
    /// 逐条核对（类型/方法存在、参数个数一致、格式合规）——写错在游戏更新或手误时**单测先红**，
    /// 不会等到实机才误报 Critical 缺失（那会 INIT_FAILED 让 mod 报红）。
    /// 维护口径：与 Scripts/Tools/patch_coverage.py 生成的 patch-coverage.md（pain/maintenance-docs/，无 git）一致。
    ///
    /// 【Critical】缺失 = 本地多控不可用 → 计入致命清单 → INIT_FAILED + 抛异常。
    /// </summary>
    internal static readonly string[] CriticalPatchTargets =
    {
        // ---- 选牌串行化 / 本地选牌判定（本地多控的核心，缺一个就会双角色同时选牌）----
        "MegaCrit.Sts2.Core.Nodes.Combat.NPlayerHand.SelectCards",
        "MegaCrit.Sts2.Core.Commands.CardSelectCmd.FromHand",
        "MegaCrit.Sts2.Core.Commands.CardSelectCmd.FromHandForDiscard",
        "MegaCrit.Sts2.Core.Commands.CardSelectCmd.FromHandForUpgrade",
        "MegaCrit.Sts2.Core.Commands.CardSelectCmd.FromSimpleGrid",
        "MegaCrit.Sts2.Core.Commands.CardSelectCmd.FromChooseACardScreen",
        // FromCombatPile 有两个重载（参数 4 / 5），本 mod 两个都打了补丁 → 分别钉死签名，
        // 任意一个没打上就是真的漏了（r91 实机日志实证两条都在）。
        "MegaCrit.Sts2.Core.Commands.CardSelectCmd.FromCombatPile/4",
        "MegaCrit.Sts2.Core.Commands.CardSelectCmd.FromCombatPile/5",
        "MegaCrit.Sts2.Core.Commands.CardSelectCmd.ShouldSelectLocalCard",
        // 0.113：选择器栈搬到 CardSelectorStack（按玩家分栈）。守卫在这里做两件事 ——
        // ① 结构外成员（战神临时席位）原本会被上游 throw，这里改成返回 null；② 按归属者分发。
        // 缺了 ⇒ 战神一触选牌就 turn loop died（r264 同型），因此按 Critical 钉死。
        "MegaCrit.Sts2.Core.CardSelection.CardSelectorStack.GetSelector",
        // ---- 回合流程 / 切前台 ----
        "MegaCrit.Sts2.Core.Combat.CombatManager.SetupPlayerTurn",
        "MegaCrit.Sts2.Core.Combat.CombatManager.DoTurnEnd",
        "MegaCrit.Sts2.Core.Combat.CombatManager.FlushPlayerHand",
        "MegaCrit.Sts2.Core.Combat.CombatManager.SetReadyToEndTurn",
        "MegaCrit.Sts2.Core.Combat.CombatManager.SetReadyToBeginEnemyTurn",
        // ---- 击杀结算 ----
        // 钉**汇聚重载**的参数个数：0.114 起 Kill 的所有重载都转发到 (creatures, cardSource, force)。
        // 只写方法名的话，钉在旧的两参重载上也会"绿"，但直接走三参的击杀（毒/末日/沙坑）就漏了兜底。
        "MegaCrit.Sts2.Core.Commands.CreatureCmd.Kill/3",
        // ---- 事件 ----
        "MegaCrit.Sts2.Core.Multiplayer.Game.EventSynchronizer.BeginEvent",
        "MegaCrit.Sts2.Core.Multiplayer.Game.EventSynchronizer.ChooseLocalOption",
        // ---- 奖励归属（错归属 = 奖励给错角色）----
        "MegaCrit.Sts2.Core.Rewards.RewardsSet.Offer",
        "MegaCrit.Sts2.Core.Commands.RewardsCmd.OfferCustom",
        "MegaCrit.Sts2.Core.Commands.RewardsCmd.OfferForRoomEnd",
        "MegaCrit.Sts2.Core.Rooms.CombatRoom.OfferRoomEndRewards",
        "MegaCrit.Sts2.Core.Multiplayer.Game.RewardsSetSynchronizer.SelectLocalReward",
        // ---- 药水 / 动作队列 / 手牌变换 NetId 钉住 ----
        // TryToProcure 有 1 / 3 参数两个重载，补丁钉的是 3 参数那个（PotionModel, Player, int）
        "MegaCrit.Sts2.Core.Commands.PotionCmd.TryToProcure/3",
        "MegaCrit.Sts2.Core.GameActions.Multiplayer.ActionQueueSet.CombatEnded",
        "MegaCrit.Sts2.Core.Commands.CardCmd.Transform",
    };

    /// <summary>
    /// 【Optional】缺失只 WARN、不阻断加载：第三方联动、纯 UI 表现、瓦库自动化、个人偏好记录器。
    /// </summary>
    internal static readonly string[] OptionalPatchTargets =
    {
        // 第三方遗物联动
        "MegaCrit.Sts2.Core.Models.Relics.WhisperingEarring.AfterAutoPrePlayPhaseEnteredLate",
        // 纯 UI：结束回合按钮重评
        "MegaCrit.Sts2.Core.Nodes.Combat.NEndTurnButton.CallReleaseLogic",
        // 联机菜单入口注入（0.113：卡片改 unique name、官方新增 Dread/Blitz ⇒ 靠 RefreshButtons 后重排一次）
        "MegaCrit.Sts2.Core.Nodes.Screens.MainMenu.NMultiplayerHostSubmenu.RefreshButtons",
        // 战斗胜利结算四段探针（0.113 战神局"敌人死了但不结算"定位；缺了只是少一份观测）
        // 注意：胜利实际走的是带参重载（参数类型 CombatTurnState 是 internal，按名字解析）。
        "MegaCrit.Sts2.Core.Combat.CombatManager.EndCombatInternal/0",
        "MegaCrit.Sts2.Core.Combat.CombatManager.EndCombatInternal/1",
        "MegaCrit.Sts2.Core.Entities.Players.Player.ReviveBeforeCombatEnd",
        "MegaCrit.Sts2.Core.Hooks.Hook.AfterCombatEnd",
        "MegaCrit.Sts2.Core.Rooms.CombatRoom.OnCombatEnded",
        // BUG-42（2026-11-04）：战斗中重排时把「谁是 me」钉回开局那一席
        // （缺了 → 第三方布局补丁每次 reflow 都会按当前 POV 重算 ⇒ 两人立绘左右对调）
        "MegaCrit.Sts2.Core.Nodes.Rooms.NCombatRoom.PositionPlayersAndPets",
        // 瓦库：事件附魔自动作答（FromDeckForEnchantment 有三个重载，补丁钉的是
        // (IReadOnlyList<CardModel>, EnchantmentModel, int, CardSelectorPrefs) 那个）
        "MegaCrit.Sts2.Core.Commands.CardSelectCmd.FromDeckForEnchantment/4",
        // 个人记录器：整局胜负归因
        "MegaCrit.Sts2.Core.Runs.RunManager.OnEnded",
        // 个人记录器：真人事件点选
        "MegaCrit.Sts2.Core.Nodes.Rooms.NEventRoom.OptionButtonClicked",
        // 个人记录器：真人卡牌奖励点选
        "MegaCrit.Sts2.Core.Rewards.CardReward.OnSelect",
        // 个人记录器：事件网格选 N 入卡组
        "MegaCrit.Sts2.Core.Models.EventModel.SelectCardsToAddToDeckFromGrid",
        // 个人记录器：商店购买记录（0.113：OnTryPurchaseWrapper 改名 OnTryPurchaseUnsynchronized）
        "MegaCrit.Sts2.Core.Entities.Merchant.MerchantEntry.OnTryPurchaseUnsynchronized",
        // 个人记录器：真人删牌统计
        "MegaCrit.Sts2.Core.Commands.CardSelectCmd.FromDeckForRemoval",
        // 改进-2 / 方案 D 队列路径出牌加速：瓦库队列出牌强制跳过卡牌堆演出（缺了只是少一份提速）
        "MegaCrit.Sts2.Core.Models.CardModel.OnPlayWrapper",
        // BUG-20（r155）：整局进度写入的本地玩家识别校正（缺了 → 进度不写入 + 结算页无按钮）
        "MegaCrit.Sts2.Core.Saves.Managers.ProgressSaveManager.UpdateWithRunData",
        // BUG-20（r155）：结算页徽章保存兜底（缺了 → 结算页无按钮卡死）
        "MegaCrit.Sts2.Core.Nodes.Screens.GameOverScreen.NGameOverScreen.SaveBadgesToProgress",
        // 每日挑战（r156）：本地多控每日局禁止上传排行榜分数
        "MegaCrit.Sts2.Core.Daily.DailyRunUtility.UploadScore",
        // 每日挑战（r156）：出征前强制校正席位/角色/sender
        "MegaCrit.Sts2.Core.Nodes.Screens.DailyRun.NDailyRunScreen.OnEmbarkPressed",
        // ④ 瓦库的爹（r226）：内容本地化必须在**主菜单卡牌库/遗物库**之前注入（缺了渲染抛 LocException）
        "MegaCrit.Sts2.Core.Localization.LocManager.Initialize",
        // ④ 瓦库的爹（r226）：卡池冻结那一刻校验自定内容入池（缺了锚点 `[瓦库的爹验证]` 不出现）
        "MegaCrit.Sts2.Core.Models.ModelDb.Preload",
        // ④ 瓦库的爹（r228）：【合体】混抽（Draw 的 4 参数重载；2 参数重载会转发到它）
        "MegaCrit.Sts2.Core.Commands.CardPileCmd.Draw/4",
        // ④ 瓦库的爹（r228）：【合体】混弃（缺了只是弃牌不混堆，不影响弃牌本身）
        "MegaCrit.Sts2.Core.Commands.CardCmd.DiscardAndDraw",
    };

    /// <summary>
    /// 严格模式：致命失败时向游戏上报（抛异常 → 主菜单显示 MOD_ERROR.ASSEMBLY_LOAD）。
    /// 置 LMC_INIT_STRICT=0/off/false 可临时降级为「只打 INIT_FAILED 不抛」，用于救急排查。
    /// </summary>
    private static readonly bool StrictMode = ResolveStrictMode();

    // r312：启动耗时分段打点 —— 只量"我们能控的部分"（本 mod 初始化各阶段 + 相对进程启动的位置），
    // 第三方 mod / 引擎预加载的耗时不由这里推断，靠 A/B 与 tools\startup_profile.py 记账。
    private static readonly List<KeyValuePair<string, double>> StageTimings = new();
    private static readonly Stopwatch InitStopwatch = new();

    public static void Init()
    {
        var fatalFailures = new List<string>();

        // r312：打点①——我们进入初始化时，进程已经跑了多久（前面那些 mod 的初始化都在这个数里）
        StageTimings.Clear();
        InitStopwatch.Restart();
        LogStartupProfilePosition("mod_init_begin");

        LocalMultiControlLogger.Info("INIT_BEGIN");
        LocalMultiControlLogger.Info($"BUILD_ID {BuildMarker}");
        LocalMultiControlLogger.Info($"BUILD_IDENTITY {DescribeBuildIdentity()}");
        LocalMultiControlLogger.Info("开始初始化 Harmony 补丁。");
        // 战灵召唤 Phase 0 POC：开机就把开关状态打出来（关着也打 ⇒ 实机能区分"没配变量"与"功能没生效"）。
        HellwarPocRuntime.LogSwitchStateAtStartup();

        // 阶段 1：运行期兼容性（PE/CLR/Assembly/依赖）
        RunStage(fatalFailures, "RUNTIME_COMPAT_CHECK",
            () => RuntimeCompatibilityCheck.Run(fatalFailures));

        // 阶段 2：配置与记录器
        RunStage(fatalFailures, "SERVICE_INIT", () =>
        {
            SafeAction(fatalFailures, FatalCode.Config, "配置重载", () => LocalWakuuAutopilotConfig.Reload("entry-init"));
            SafeAction(fatalFailures, FatalCode.Config, "个人记录器重载", () => LocalPersonalRecorder.Reload("entry-init"));
            // 预设战神 v2（r269）：hellwar_presets.json（档位 × 角色预设）。此时 ModelDb 还没建好，
            // 只做"加载 + 归一"；卡 / 遗物 id 校验在 HellwarContentPatch 的 ModelDb.Preload 后自检里做。
            SafeAction(fatalFailures, FatalCode.Config, "战神预设表重载", () => LocalHellwarPresetStore.Reload("entry-init"));
        });

        // 阶段 3：模型注册（遗物入池 / 本地化 / 可选第三方探测）
        RunStage(fatalFailures, "MODEL_REGISTRATION", () =>
        {
            RegisterWakuuRelicsToPool();
            RegisterWakuuDaddyContentToPool();
            RegisterWakuuHellwarContentToPool();
            RegisterFourElementsContentToPool();
            SafeAction(fatalFailures, FatalCode.Model, "瓦库遗物本地化", () => LocalWakuuRelicLocalization.Initialize());
            SafeAction(fatalFailures, FatalCode.Model, "瓦库的爹内容本地化", () => LocalWakuuDaddyLocalization.Initialize());
            SafeAction(fatalFailures, FatalCode.Model, "地狱战神内容本地化", () => LocalWakuuHellwarLocalization.Initialize());
            SafeAction(fatalFailures, FatalCode.Model, "四权之神内容本地化", () => LocalWakuuFourElementsLocalization.Initialize());
            SafeAction(fatalFailures, FatalCode.Model, "瓦库休息区选项本地化", () => LocalWakuuRestSiteLocalization.Initialize());
            SafeAction(fatalFailures, FatalCode.Model, "瓦库联合选牌提示本地化", () => LocalWakuuUniteLocalization.Initialize());
            SafeAction(fatalFailures, FatalCode.Model, "瓦库炼化本地化", () => LocalWakuuRefineLocalization.Initialize());
            // 社区统计（SkadaHelper）为可选第三方依赖：探测失败只打日志，永不阻断
            WakuuSkadaAdapter.Probe();
            // 联机 AI 队友（Co-op Bots）同为可选第三方依赖：只探测 + 登记配置里的席位，绝不接管（进局时才接管）
            CoopBotsAdapter.Probe();
            // 第三方交互守卫（LexNinja2 / 蕾忍）：炼化把席位"死在战斗外"后，它的 LexKelaSingleton 会在
            // 侧回合结束时 KeyNotFound 打断回合循环 ⇒ 补键守卫。晚加载属常态，进局与战斗就绪时会重试。
            LexNinja2KelaTurnEndGuardPatch.TryApplyLate();
            SafeAction(fatalFailures, FatalCode.Config, "联机机器人席位配置", () => CoopBotsSeatRuntime.LoadFromConfig("entry-init"));
        });

        // 阶段 4：应用 Harmony 补丁
        RunStage(fatalFailures, "PATCH_APPLY", () =>
        {
            _harmony = new Harmony("sts2.dualroleadventure");
            try
            {
                if (PatchDomainMap.UseGroupedPatchAll)
                {
                    ApplyAllPatchGroups();
                }
                else
                {
                    // 回滚预案（实施方案 2.3）：整体关闭分组容错，回到旧 PatchAll 直跑。
                    _harmony.PatchAll();
                }
            }
            catch (Exception patchException)
            {
                // r38 防御 + 2.3 分组：Core 组失败即停时会走到这里（后续补丁组未应用）。
                // 已应用的补丁保留；缺失会在下方启动自检中报出。
                LocalMultiControlLogger.Error($"Harmony 补丁初始化中断（请结合启动自检缺失清单定位具体补丁）: {patchException}");
                fatalFailures.Add($"[{FatalCode.PatchApply}] Harmony 补丁应用中断: {patchException.GetType().Name}");
            }
        });

        // 阶段 4b：启动耗时诊断——逐 mod 初始化计时 + 5s 心跳（r312/r313；手工挂、失败只 WARN，不进分组 PatchAll）
        RunStage(fatalFailures, "STARTUP_PROFILE_INSTALL", () =>
        {
            if (_harmony != null)
            {
                StartupProfilerPatch.Install(_harmony);
            }

            StartupHeartbeat.Start();
        });

        // 阶段 5：补丁自检（Critical 缺失 → 致命）
        RunStage(fatalFailures, "PATCH_SELF_TEST", () => ValidatePatches(fatalFailures));

        // 阶段 6：选牌入口归属路由自检（改进-2 / Phase 1；只记录/告警，不致命）
        RunStage(fatalFailures, "SELECTOR_ROUTE_AUDIT", WakuuSelectorRouteAudit.Run);

        // r312：打点③——汇总本 mod 初始化各阶段耗时（先记账再报终态，失败路径也不会丢这行）
        LogStartupProfileSummary();

        // 终态：INIT_OK / INIT_FAILED 二选一，互斥
        FinishInitialization(fatalFailures);
    }

    /// <summary>
    /// 启动自检：期望补丁清单 vs 实际已打补丁。
    /// Critical 缺失 → 致命（PATCH002）；Optional 缺失 → WARN。
    /// </summary>
    private static void ValidatePatches(ICollection<string> fatalFailures)
    {
        try
        {
            List<MethodBase> patchedList = _harmony!.GetPatchedMethods().ToList();
            LocalMultiControlLogger.Info($"Harmony 补丁统计: 已打补丁方法数={patchedList.Count}");

            // 同时构造简单名键与完整名键（含参数个数），清单可写 Type.Method 或 Namespace.Type.Method 或 Type.Method/argc
            var patchedKeys = new HashSet<string>(StringComparer.Ordinal);
            var signatureCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (MethodBase method in patchedList)
            {
                if (method.DeclaringType == null)
                {
                    continue;
                }

                string simple = $"{method.DeclaringType.Name}.{method.Name}";
                string full = $"{method.DeclaringType.FullName}.{method.Name}";
                int argCount = method.GetParameters().Length;
                patchedKeys.Add(simple);
                patchedKeys.Add(full);
                patchedKeys.Add($"{simple}/{argCount}");
                patchedKeys.Add($"{full}/{argCount}");

                // 同名方法被多个重载/同名类型命中 → 提示升级到签名级写法
                string signature = $"{full}/{argCount}";
                signatureCounts[signature] = signatureCounts.TryGetValue(signature, out int count) ? count + 1 : 1;

                if (method.Name.Contains("SelectCards") || method.Name.Contains("FromHand")
                    || method.Name.Contains("FromSimpleGrid") || method.Name.Contains("FromChooseACard")
                    || method.Name.Contains("FromCombatPile") || method.Name.Contains("ShouldSelectLocalCard"))
                {
                    LocalMultiControlLogger.Info($"  已打补丁: {method.DeclaringType.FullName}.{method.Name}/{argCount}");
                }
            }

            foreach (KeyValuePair<string, int> entry in signatureCounts.Where(pair => pair.Value > 1))
            {
                LocalMultiControlLogger.Warn($"启动自检: 同一签名被多次打补丁（第三方 mod 也可能是这里）: {entry.Key} x{entry.Value}");
            }

            List<string> missingCritical = CriticalPatchTargets.Where(target => !patchedKeys.Contains(target)).ToList();
            List<string> missingOptional = OptionalPatchTargets.Where(target => !patchedKeys.Contains(target)).ToList();

            foreach (string target in missingCritical)
            {
                LocalMultiControlLogger.Error($"[{FatalCode.PatchCritical}] Critical 补丁缺失(可能被 PatchAll 静默跳过): {target}");
                fatalFailures.Add($"[{FatalCode.PatchCritical}] Critical 补丁缺失: {target}");
            }

            foreach (string target in missingOptional)
            {
                LocalMultiControlLogger.Warn($"启动自检: Optional 补丁缺失（不影响可用性）: {target}");
            }

            int criticalOk = CriticalPatchTargets.Length - missingCritical.Count;
            int optionalOk = OptionalPatchTargets.Length - missingOptional.Count;
            LocalMultiControlLogger.Info(
                $"PATCH_RESULT critical={criticalOk}/{CriticalPatchTargets.Length} " +
                $"optional={optionalOk}/{OptionalPatchTargets.Length} total_patched={patchedList.Count}");

            if (missingCritical.Count == 0)
            {
                LocalMultiControlLogger.Info($"启动自检: {CriticalPatchTargets.Length} 个 Critical 补丁全部生效。");
            }
            else
            {
                LocalMultiControlLogger.Error(
                    $"启动自检: {missingCritical.Count}/{CriticalPatchTargets.Length} 个 Critical 补丁缺失，" +
                    "请用 Scripts/Tools/patch_coverage.py 重新生成覆盖清单核对。");
            }

            LogKeyPatchOwners(patchedList);
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Error($"启动自检执行失败: {exception}");
            fatalFailures.Add($"[{FatalCode.PatchSelfTest}] 补丁自检执行失败: {exception.GetType().Name}");
        }
    }

    /// <summary>
    /// Harmony owner 审计（backlog：第三方 Patch 冲突检查）。
    ///
    /// 对每个「命中 Critical/Optional 清单的关键方法」打印该方法上的全部补丁 owner 与种类，
    /// 一眼区分「我们的补丁没执行」与「第三方补丁也打在这个方法上」（Koishi 等 mod 冲突场景）。
    /// 仅输出到日志，不影响初始化成败。
    /// </summary>
    private static void LogKeyPatchOwners(List<MethodBase> patchedList)
    {
        try
        {
            var wanted = new HashSet<string>(StringComparer.Ordinal);
            foreach (string target in CriticalPatchTargets.Concat(OptionalPatchTargets))
            {
                wanted.Add(target);
                // 签名级写法（.../参数个数）同时登记去掉后缀的写法，owner 审计按「方法」匹配
                int slash = target.LastIndexOf('/');
                if (slash > 0)
                {
                    wanted.Add(target.Substring(0, slash));
                }
            }

            int logged = 0;
            foreach (MethodBase method in patchedList)
            {
                if (method.DeclaringType == null)
                {
                    continue;
                }

                string simple = $"{method.DeclaringType.Name}.{method.Name}";
                string full = $"{method.DeclaringType.FullName}.{method.Name}";
                if (!wanted.Contains(simple) && !wanted.Contains(full))
                {
                    continue;
                }

                HarmonyLib.Patches? info = Harmony.GetPatchInfo(method);
                if (info == null)
                {
                    continue;
                }

                var perOwner = new Dictionary<string, (int Prefix, int Postfix, int Transpiler, int Finalizer)>(StringComparer.Ordinal);
                void Count(IEnumerable<HarmonyLib.Patch> patches, string kind)
                {
                    foreach (HarmonyLib.Patch patch in patches)
                    {
                        string owner = string.IsNullOrEmpty(patch.owner) ? "(unknown)" : patch.owner;
                        if (!perOwner.TryGetValue(owner, out (int Prefix, int Postfix, int Transpiler, int Finalizer) tuple))
                        {
                            tuple = (0, 0, 0, 0);
                        }

                        switch (kind)
                        {
                            case "Prefix": tuple.Prefix++; break;
                            case "Postfix": tuple.Postfix++; break;
                            case "Transpiler": tuple.Transpiler++; break;
                            case "Finalizer": tuple.Finalizer++; break;
                        }
                        perOwner[owner] = tuple;
                    }
                }

                Count(info.Prefixes, "Prefix");
                Count(info.Postfixes, "Postfix");
                Count(info.Transpilers, "Transpiler");
                Count(info.Finalizers, "Finalizer");

                foreach (KeyValuePair<string, (int Prefix, int Postfix, int Transpiler, int Finalizer)> owner in perOwner)
                {
                    string counts =
                        $"P{owner.Value.Prefix}Po{owner.Value.Postfix}T{owner.Value.Transpiler}F{owner.Value.Finalizer}";
                    bool isSelf = owner.Key == "sts2.dualroleadventure";
                    if (isSelf)
                    {
                        LocalMultiControlLogger.Info($"  关键目标 {simple} — {owner.Key} [{counts}]");
                    }
                    else
                    {
                        LocalMultiControlLogger.Warn(
                            $"关键目标 {simple} 存在第三方补丁 owner「{owner.Key}」[{counts}]：若行为异常，" +
                            "先确认是不是它的补丁与我们冲突（Harmony 按优先级执行）。");
                    }
                }

                logged++;
            }

            if (logged > 0)
            {
                LocalMultiControlLogger.Info($"Harmony owner 审计完成: 关键目标 {logged} 个均已记录补丁归属。");
            }
        }
        catch (Exception exception)
        {
            // 审计是辅助诊断，绝不允许它反过来拖垮初始化
            LocalMultiControlLogger.Warn($"Harmony owner 审计失败（不影响加载）: {exception.Message}");
        }
    }

    /// <summary>
    /// 初始化终态收口：全绿 → INIT_OK；任一致命项 → INIT_FAILED，并在严格模式下抛异常上报游戏。
    /// 严格模式下抛出的异常会被 ModManager.CallModInitializer 捕获并写入 MOD_ERROR.ASSEMBLY_LOAD，
    /// 这是游戏侧唯一能表达「该 mod 加载失败」的机制（主菜单可见）。
    /// </summary>
    private static void FinishInitialization(List<string> fatalFailures)
    {
        if (fatalFailures.Count == 0)
        {
            LocalMultiControlLogger.Info("INIT_OK");
            LocalMultiControlLogger.Info("Mod 初始化完成（状态=OK）。");
            return;
        }

        LocalMultiControlLogger.Error($"INIT_FAILED fatal={fatalFailures.Count}");
        foreach (string failure in fatalFailures)
        {
            LocalMultiControlLogger.Error(failure);
        }

        LocalMultiControlLogger.Error(
            $"Mod 初始化失败（状态=FAILED）：{fatalFailures.Count} 项致命问题，本 mod 未处于可用状态。");

        if (!StrictMode)
        {
            LocalMultiControlLogger.Warn(
                "严格模式已关闭（LMC_INIT_STRICT=0）：仅记录 INIT_FAILED，未向游戏上报，mod 可能处于半损坏状态。");
            return;
        }

        throw new InvalidOperationException(
            $"LocalMultiControl 初始化失败（{fatalFailures.Count} 项致命问题）: {string.Join(" | ", fatalFailures)}");
    }

    private static void RunStage(ICollection<string> fatalFailures, string stage, Action action)
    {
        long startTicks = Stopwatch.GetTimestamp();
        try
        {
            action();
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Error($"初始化阶段[{stage}] 抛出未处理异常: {exception}");
            fatalFailures.Add($"[{FatalCode.Stage}] 阶段 {stage} 未处理异常: {exception.GetType().Name}");
        }
        finally
        {
            // r312：阶段耗时（异常也记，方便看出"卡在哪一段抛的"）
            double elapsedMs = (Stopwatch.GetTimestamp() - startTicks) * 1000.0 / Stopwatch.Frequency;
            StageTimings.Add(new KeyValuePair<string, double>(stage, elapsedMs));
            LocalMultiControlLogger.Info($"[StartupProf] stage={stage} ms={elapsedMs:F1}");
        }
    }

    /// <summary>
    /// r312：打点②——打一行"进程已运行多久"。用 StartTime 与当前时间作差（自身进程，不需要额外权限），
    /// 拿不到就记 -1（绝不因为诊断而影响初始化）。日志无时间戳，这个数是我们唯一能落地的"位置"。
    /// </summary>
    private static void LogStartupProfilePosition(string tag)
    {
        LocalMultiControlLogger.Info(
            $"[StartupProf] {tag} since_process_start_ms={StartupProfileProbe.SinceProcessStartMs():F0} " +
            $"since_init_begin_ms={InitStopwatch.Elapsed.TotalMilliseconds:F1}");
    }

    private static void LogStartupProfileSummary()
    {
        string stages = string.Join("|", StageTimings.Select(pair => $"{pair.Key}:{pair.Value:F1}"));
        LocalMultiControlLogger.Info(
            $"[StartupProf] mod_init_total ms={InitStopwatch.Elapsed.TotalMilliseconds:F1} " +
            $"since_process_start_ms={StartupProfileProbe.SinceProcessStartMs():F0} stages={stages}");
    }

    private static void SafeAction(ICollection<string> fatalFailures, string code, string what, Action action)
    {
        try
        {
            action();
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Error($"[{code}] {what}失败: {exception}");
            fatalFailures.Add($"[{code}] {what}失败: {exception.GetType().Name}");
        }
    }

    private static bool ResolveStrictMode()
    {
        string? raw = Environment.GetEnvironmentVariable("LMC_INIT_STRICT");
        if (string.IsNullOrWhiteSpace(raw))
        {
            return true;
        }

        return !raw.Equals("0", StringComparison.OrdinalIgnoreCase)
               && !raw.Equals("false", StringComparison.OrdinalIgnoreCase)
               && !raw.Equals("off", StringComparison.OrdinalIgnoreCase)
               && !raw.Equals("no", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 结构化构建身份（BuildIdentity）：构建时由 csproj 生成 BuildIdentity.g.cs 编译进来。
    /// 与 BuildMarker（人工维护、可读）互为补充——这个回答「从哪个 commit、何时构建、工作区是否干净」。
    /// </summary>
    private static string DescribeBuildIdentity()
    {
        return $"commit={BuildIdentity.GitCommit} state={BuildIdentity.GitDirty} built={BuildIdentity.BuildTimeUtc}";
    }

    /// <summary>
    /// 分组应用全部 Harmony 补丁（维护性改进 2.3：PatchAll 分组隔离）。
    ///
    /// 按 <see cref="PatchDomainMap"/> 将补丁类归入 7 个域并逐组 try-catch：
    ///   - Core（本地多控运行基座）失败即停：异常上抛由 Init 兜底记录，不再应用后续补丁组；
    ///   - 其余组失败打 Error 并跳过，继续下一组；
    ///   - 未登记分组的补丁类打 Warn 并按「隔离组」兜底应用（应补登记到 PatchDomainMap）。
    /// </summary>
    private static void ApplyAllPatchGroups()
    {
        Assembly assembly = typeof(Entry).Assembly;
        // 与 Harmony PatchAll 的收集口径一致：不排除 abstract（静态补丁类编译为 abstract+sealed）。
        List<Type> allPatchTypes = assembly.GetTypes()
            .Where(type => type.IsClass && type.GetCustomAttribute<HarmonyPatch>() != null)
            .ToList();

        var grouped = new Dictionary<PatchDomain, List<Type>>();
        var unregistered = new List<Type>();
        foreach (Type patchType in allPatchTypes)
        {
            PatchDomain? domain = PatchDomainMap.ResolveFor(patchType);
            if (domain == null)
            {
                unregistered.Add(patchType);
                continue;
            }

            if (!grouped.TryGetValue(domain.Value, out List<Type>? domainTypes))
            {
                domainTypes = new List<Type>();
                grouped[domain.Value] = domainTypes;
            }

            domainTypes.Add(patchType);
        }

        foreach (PatchDomain domain in PatchDomainMap.ApplyOrder)
        {
            if (grouped.TryGetValue(domain, out List<Type>? domainTypes))
            {
                ApplyPatchGroup(domain, domainTypes, failFast: domain == PatchDomain.Core);
            }
        }

        if (unregistered.Count > 0)
        {
            foreach (Type unregisteredType in unregistered)
            {
                LocalMultiControlLogger.Warn(
                    $"补丁类未登记分组（已按隔离组兜底应用，请登记到 PatchDomainMap）: {unregisteredType.FullName}");
            }

            ApplyPatchGroup(domain: null, unregistered, failFast: false);
        }
    }

    /// <summary>
    /// 应用单个补丁组（**逐类隔离**，r292 起）。组内某个类失败时：
    ///   failFast=true（Core）→ 打 Error 并上抛，后续补丁组不再应用（错误基线上继续更危险）；
    ///   failFast=false → **只跳过失败的那一个类**（打 Error 点名 + 组末 WARN 汇总），同组其余照常应用。
    /// ⚠ r291 事故：原来整组套一个 try ⇒ 一个坏类（同名重载只写方法名）让整个 Ui 组消失。
    /// </summary>
    private static void ApplyPatchGroup(PatchDomain? domain, IReadOnlyList<Type> patchTypes, bool failFast)
    {
        if (patchTypes.Count == 0)
        {
            return;
        }

        string groupName = domain?.ToString() ?? "Unregistered";
        int applied = 0;
        List<string> failed = new();

        // r292（线上事故）：**逐类隔离**。原来整组套一个 try ⇒ 一个补丁类解析失败（例：
        //   `NRunMusicController.UpdateTrack` 有同名重载，只写方法名 ⇒ `AmbiguousMatchException`）
        //   会把**同组其余 40 个类全丢掉**（r291 就是这么让整个 Ui 组消失的：切人按钮/手牌 UI/结束回合
        //   按钮全没挂，表现为"瓦库不打牌 + 不能一键切人 + 瓦库的牌出现在真人手里"）。
        //   口径：failFast（Core）保持"失败即停"；其余组**只跳过坏的那一个类**并点名，其余继续。
        foreach (Type patchType in patchTypes)
        {
            try
            {
                _harmony!.CreateClassProcessor(patchType).Patch();
                applied++;
            }
            catch (Exception exception)
            {
                if (failFast)
                {
                    LocalMultiControlLogger.Error(
                        $"补丁组[{groupName}] 应用失败（本组失败即停，后续补丁组不再应用）: "
                        + $"{patchType.Name} ⇒ {exception}");
                    throw;
                }

                failed.Add(patchType.Name);
                LocalMultiControlLogger.Error(
                    $"补丁类应用失败（**只跳过这一个类**，同组其余继续）: {groupName}/{patchType.Name} ⇒ "
                    + $"{exception.GetType().Name}: {exception.Message}");
            }
        }

        if (failed.Count == 0)
        {
            LocalMultiControlLogger.Info($"补丁组[{groupName}] 应用完成：{applied} 类");
            return;
        }

        LocalMultiControlLogger.Warn(
            $"补丁组[{groupName}] 应用完成但有失败：成功 {applied} 类 / 失败 {failed.Count} 类"
            + $"（{string.Join(", ", failed)}）—— 失败项的功能会缺失，按上面的 ERROR 行修目标解析");
    }

    /// <summary>
    /// 把瓦库托管遗物注册进事件遗物池（与原版低语耳环同池）。
    /// 不入池的遗物在 RelicModel.Pool 里会因 First() 找不到匹配而抛异常，
    /// 导致悬停/点开遗物描述时 UI 中断（表现为"未解锁"且无法退出描述页）。
    /// 事件遗物池没有任何随机奖励入口引用，注册后不会被随机抽到。
    /// </summary>
    private static void RegisterWakuuRelicsToPool()
    {
        try
        {
            ModHelper.AddModelToPool<EventRelicPool, LocalWakuuStarterRelic>();
            ModHelper.AddModelToPool<EventRelicPool, LocalWakuuFormRelic>();
            LocalMultiControlLogger.Info("已注册瓦库托管遗物到事件遗物池。");
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"注册瓦库遗物到遗物池失败（遗物描述页可能异常）: {exception.Message}");
        }
    }

    /// <summary>
    /// ④「瓦库的爹」：三张占位牌注册进**事件卡池**、遗物注册进**事件遗物池**
    /// （与原版事件牌 / 瓦库托管遗物同池）。
    ///
    /// **必须在游戏初始化前**登记 —— 调用点 = mod 初始器（<see cref="Init"/> 阶段 3），
    /// 此时 <c>ModelDb.Init()</c> / <c>ModelDb.Preload()</c> 都还没跑；
    /// 池一旦被首次访问（Preload 会读 <c>ModelDb.AllCards</c>）就**冻结**，
    /// 之后再 <c>AddModelToPool</c> 会抛 <c>InvalidOperationException</c>（"it's too late!"）。
    ///
    /// 类型本身无需手动注册：<c>ModelDb.Init()</c> 经
    /// <c>ReflectionHelper.GetSubtypesInMods&lt;AbstractModel&gt;</c> 自动扫到本 mod 程序集里的模型。
    /// 是否真的进了池由 <see cref="WakuuDaddyContentProbe"/> 在**卡池冻结那一刻**报出来（这里读不了池）。
    ///
    /// ⚠ **卡池只能是 <see cref="EventCardPool"/>，绝不要改成 <c>ColorlessCardPool</c>** ——
    /// 后者是一般方式可得的（商店 / 无色药水 / 工具箱等遗物 / 多个事件都直接引用它）。
    /// 完整口径与证据见 <see cref="LocalWakuuDaddyShieldCard"/> 的类注释。
    /// </summary>
    /// <summary>
    /// 战灵召唤（原 ④「地狱战神」，#21）：遗物【地狱耳环】注册进**事件遗物池**
    /// （与瓦库托管遗物 / 【瓦库的爹】同池）。
    ///
    /// 纪律与 <see cref="RegisterWakuuDaddyContentToPool"/> 完全相同：**必须在游戏初始化前**登记
    /// （池一旦被 <c>ModelDb.Preload</c> 首次访问即冻结）；类型本身无需手动注册（<c>ModelDb.Init</c> 反射扫本程序集）。
    /// 是否真的进了池由 <see cref="Patch.HellwarContentPatch"/> 在 <c>ModelDb.Preload</c> 后打锚点。
    /// </summary>
    private static void RegisterWakuuHellwarContentToPool()
    {
        try
        {
            ModHelper.AddModelToPool<EventRelicPool, LocalWakuuHellwarEarring>();
            LocalMultiControlLogger.Info("已登记地狱战神遗物【地狱耳环】到事件遗物池（就绪锚点在 ModelDb.Preload 之后）。");
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"登记地狱战神遗物到遗物池失败（遗物描述页可能异常）: {exception.Message}");
        }
    }

    /// <summary>
    /// 「四权之神」（2026-12-04）：遗物【四权之神】+【总统令】注册进**事件遗物池**（与瓦库托管遗物 / 地狱耳环 / 瓦库的爹同池）。
    /// 纪律与 <see cref="RegisterWakuuHellwarContentToPool"/> 完全相同：必须在游戏初始化前登记。
    /// ⚠ 【总统令】不入池时悬停/检视会因 `RelicModel.Pool` 的 `First()` 找不到匹配而抛异常，并显示「未解锁」
    /// （2026-12-17 实机日志修正）。
    /// 是否真的进了池由 <see cref="Patch.FourElementsContentPatch"/> 在 <c>ModelDb.Preload</c> 后打锚点。
    /// </summary>
    private static void RegisterFourElementsContentToPool()
    {
        try
        {
            ModHelper.AddModelToPool<EventRelicPool, Models.Relics.LocalWakuuFourElementsRelic>();
            ModHelper.AddModelToPool<EventRelicPool, Models.Relics.LocalWakuuPresidentialDecree>();
            LocalMultiControlLogger.Info(
                "已登记【四权之神】遗物与【总统令】到事件遗物池（就绪锚点在 ModelDb.Preload 之后）。");
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"登记【四权之神】遗物到遗物池失败（遗物描述页可能异常）: {exception.Message}");
        }
    }

    private static void RegisterWakuuDaddyContentToPool()
    {
        try
        {
            ModHelper.AddModelToPool<EventCardPool, LocalWakuuDaddyShieldCard>();
            ModHelper.AddModelToPool<EventCardPool, LocalWakuuDaddyFocusCard>();
            ModHelper.AddModelToPool<EventCardPool, LocalWakuuDaddyMergeCard>();
            ModHelper.AddModelToPool<EventRelicPool, LocalWakuuDaddyRelic>();
            LocalMultiControlLogger.Info("已登记瓦库的爹内容到事件卡池/事件遗物池（实际入池校验见 [瓦库的爹验证]）。");
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"登记瓦库的爹内容到卡池失败（卡牌库/遗物库/给牌可能异常）: {exception.Message}");
        }
    }
}
