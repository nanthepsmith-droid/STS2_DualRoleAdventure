# TODO（下一步做什么）

> **口径**（`AGENTS.md` §8.1）：本文件**只写「接下来做什么」**（待办 / 待拍板 / 未定根因）。
> 已关单的项**不留正文**：玩法可见的变化看 `CHANGELOG.md`；做法与教训进 skill 侧 `references/`；
> 逐轮验收流水进 `D:\Download\pain\开发进度记录.md`；
> **2026-09-08 ~ 2026-10-06 的已关单 bug / 功能流水**（含根因、复测契约、实机结论）已切到
> `maintenance-docs\decision-records\archive\TODO-归档（已完成 bug 与功能流水·r96~r226）.md`（**仓库外、不进 GitHub**）。
> **现状**（分支 / marker / 未推送提交数 / 版本 / 部署位）只看
> `D:\Download\pain\开发进度记录.md` 顶部最新「🔚 本轮收工」块，本文件不复制。

> 更新：**2026-11-29**（**2253 → 691 行**：全部已关单段落切归档 —— 顶部更新流水只留最近 3 段；
> §候选加法 / §用户点名 / §④ 瓦库的爹 / §战灵召唤 的已关单正文、维护性 backlog 的 ①③④、
> 已关闭的「ActionExecutor Canceled」、已迁出的「Progress parse 过滤」全部切出；原位只留索引与仍然活着的条目）。
>
> **2026-11-28（r411~r413，用户点名六条里做完五条）**：
> ① **删牌三刀**：同档优先未附魔 → 已附魔的打击/防御降一档 → **基础卡必须稀有度 = Basic**
>   （`POMMEL_STRIKE` / `SETUP_STRIKE` 这类名字带 STRIKE 的普通牌不再被当基础打击；
>   r413 实机确认 `picked=DEFEND_IRONCLAD`）；
> ② **全瓦库收口扩到「真人都结束回合之后」**；③ **修 8s 兜底误杀战神回合**（实机 r410 一局 34 次误杀、
>   r411 归零，锚点 `战神卡死计时已让开`）；④ **战神立绘压暗**；⑤ **战神补跑开战遗物钩子**
>   （【破损核心】/【金刚杵】/【灯笼】生效，实机 r411 补跑 120 次全绿）。
> 详见 `开发进度记录.md` 第一百八十八段。
>
> **2026-11-28（r414，第六条收口）**：建筑师共享事件**严格搬去第四幕协调器**（a4c24，反射读
> `LocalSelfCoopContext.IsEnabled`）—— 主 mod 删补丁 / 登记 / 基线一行；协调器在场与缺席两条路都已实机
> 验证（`shared: True` 补票 2/2 / `shared: False` 瓦库自答 + 真人 PROCEED，均 win）。详见第一百八十九段。
>
> **2026-11-29（r415~r416，收口日志可查 + 愚者三档预设重搓 + 一个 compat 补丁）**：
> ① **r415 只加日志**：`ExecuteAllWakuuAutoEnd` 的 4 条静默 return 补 `reason`（env-off / switch-off /
>   phase-left / combat-swapped，每战斗每种一条）—— 实机 r415 一测：56 次进窗 / 56 次全收口、早退 0，
>   r414 那个"进窗却不收口"没复现（属场景相关，不是死路）；
> ② **r416 重搓愚者三档战神预设**：`RAPID_SHOT` 在 0.114 已改名 `TWIN_SHOT`
>   （`SerializableRunV21ToV22`）⇒ 「愚者（瞄准爆发）」整条被跳过、稀有档候选独缺愚者（实机 r415 证据）。
>   三套都按 0.114 卡池重排（各 21 张、全升级），实机 r416：Epic 候选 7 套含愚者、召唤后 21 张全升级 +
>   4 件预设遗物 + 【歌之弓】开战钩子全绿、托管正常出牌（`UPROOT`/`EXPLOSIVE_ARROWS`/`DIVINE_SHOT`）；
> ③ **新增 compat 补丁 `BaseLibEmptyTipsFix`**：BaseLib 的 `ModSourceTooltip.Fold` 对空提示列表仍取 `list[0]`
>   ⇒ 隐形 mod 状态（【战灵守卫】/【我挡】）被悬停就抛 `ArgumentOutOfRangeException`，整块提示不出。
>   补丁只在空列表时跳过原实现；实机 r416：异常 5 次 → 0 次，锚点 `已拦截空提示列表 … model=…`。
>   详见第一百九十段。

> 📦 **更早的更新流水**（2026-11-10 ~ 2026-11-28，r337~r410 共 18 段）已切出 →
> 同上归档文件末尾「归档（2026-11-29·第一百九十一段）：§顶部更新流水（r337~r410）」。
> 逐轮细节一律看 `D:\Download\pain\开发进度记录.md`（按轮次区间选归档文件）。

---

> 📦 **§排期 1~7**（2026-11-13 拍板的七条排期，全部关单）已于 2026-11-23 切出 →
> `maintenance-docs\decision-records\archive\TODO-归档（已完成 bug 与功能流水·r96~r226）.md`
> 末尾「归档（2026-11-23·第一百八十三段）：§排期 1~7」。
> **本文件不再有排期表**（当前没有排期项）—— 下一步只看下方 §候选加法（有空考虑）/ §待讨论 / §待办。

---

## 🧩 候选加法（2026-11-28 对照上游 v1.34 登记）—— ✅ 全部关单或明确不做

> 加法-1「前台角色脚下光环」✅ r410（开关 `activeSeatAura`）/ 加法-2「背景角色 HP·格挡条常显」
> ✅ r410 + r418（含 Osty 宠物，开关 `alwaysShowPartyStatus`）/「切人箭头默认隐藏」= **不跟上游**
> （默认显示，r417 起给开关 `switchArrows`）/「跨角色额外卡组·幽灵手」= 已有 /
> 「幽灵手节点池 ⇒ 必须 `UpdateVisuals`」= r418 已核实并修好。
> 正文（上游做法 / 我们的现状 / 待拍口径）已切出 → 同上归档文件末尾「归档（2026-11-29·第一百九十一段）：§候选加法」。

---

## 🛠 用户点名（2026-11-28）—— ✅ 六条全部关单（r411~r414）

> 删牌三刀（同档优先未附魔 / 已附魔的打击·防御降一档 / 基础卡必须 `Rarity=Basic`）、全瓦库收口扩到
> 「真人都结束回合之后」、修 8s 兜底误杀战神回合、战神立绘压暗、战神补跑开战遗物钩子、
> 建筑师共享事件移交第四幕协调器。
> 逐条现象 / 根因 / 验收锚点已切出 → 同上归档文件末尾「归档（2026-11-29·第一百九十一段）：§用户点名（r411~r414）」。

---

## 🧭 待讨论（2026-11-16 用户登记 —— **讨论定口径后才开工**，不进排期）

> 这几条是用户明确要求"进一步讨论分析后才开工"的，本段只记需求、**已核过的现状证据**与待拍口径；
> 口径定完再各自开分支动手。

> 📦 **§讨论-1（抓牌优化）/ §讨论-2（商店删牌优先级）** 均已关单，正文已于 2026-11-23 切出 →
> 同上归档文件末尾「归档（2026-11-23·第一百八十三段）：§讨论-1 / §讨论-2」。

---

### 讨论-3 瓦库**战斗内出牌**要改进 —— 2026-11-18 用户登记，**怎么改后面再讨论**

> 用户原话（2026-11-18）：「以及瓦库战斗内出牌需要改进，怎么改进后面再讨论」。

- 本段**只登记需求，不预设方案**：先谈口径、定完再单开分支；不要在讨论前动 `WakuuBrain`。
- 现状（供讨论时直接引用）：
  - 决策 = `Scripts\Runtime\WakuuBrain\`（`vakuuBrain` 两档：`heuristic` 取最左可打牌 / `scored` 卡面数值粗估，
    都不做**跨回合**规划）；每回合上限 `cap=60`；
  - 出牌路径 = 队列档 / 并发档（`vakuuPlayQueue` / `vakuuPlayOverlap`）+「打光所有手牌」（`playAllCards`）；
  - 与它相邻的两条新机制：**「强行结束回合」按钮**（r364）与**全瓦库自动收口**（r370，`allVakuuAutoEndTurn`）——
    讨论"出牌要打到什么程度"时必须一起考虑（收口判据依赖 `HasHostedPlayableCards`）。
- 待讨论（用户提到哪条就记哪条，**不要**自行补需求）：目标偏向（更像人 / 更稳 / 更快 / 少误操作）、
  是否引入整回合规划、是否保留"最左可预期"档作为对照、评分要不要补 易伤/虚弱 等额外修正。

---

## ⏰ 更新日（游戏本体更新）—— 上次已适配（0.113 → r350；0.114 → r402~r403）

> 口径（2026-11-10 拍板）：**更新前不开新功能线**，只做零风险保险 + 演练。顺序与判据见 `AGENTS.md` §5；
> 工具 `Scripts/Tools/game_update_prep.ps1`（`-Snapshot` / `-Verify`）+ `regenerate_src.ps1`；
> 基线 `Scripts/Tools/baselines/game-version-baseline.json`；旧 dll 与存档在 `D:\Download\pain\game-archives\`。
>
> **更新日当天实机只判 4 项**（顺序别乱）：
> 1. `INIT_OK` + `PATCH_RESULT critical=…/… optional=…/…`（不齐 → 先 `LMC_INIT_STRICT=0` 保命，再逐个补丁修）；
> 2. 我们的入口能进（锚点 `单人多角色…入口：改走本地回环开局` / `每日挑战大厅本地人数已同步`）；
> 3. **官方 标准 / 每日 / 自定义 三入口保持原版**（S9 只是静态门禁，必须手点一次）；
> 4. **新模式两个入口各点一次**：看 `联机菜单卡片已重排: count=?`（数量变了 ⇒ 官方加/减了卡，确认我们那张卡没跑飞）
>    + 期望"栈顶为本项目的 `NullReferenceException`" = 0。
>
> ⚠ **可能被动摇的地基**：`StartRunLobby` / 回环 `NetService` / 伪席位（整套本地多控的前提）；
> 大厅页类型白名单（`TryGetLobbyScreen` 写死三个屏）；存档 `current_run_mp.save`。
> 若官方「单人模式」能吃 AI 队友 / 多角色，"单人多角色"的定位需要重新评估（**待拍板**）。
> 旧版正文（更新前 3 件准备与演练结论）已切出 → 同上归档文件末尾「归档（2026-11-29·第一百九十一段）：§更新日 0.113 准备」。

> 📦 **§逃跑 / 离场与建筑师**（r346~r349）第 1~4 条均已关单 / 明确不做，正文已于 2026-11-23 切出 →
> 同上归档文件末尾「归档（2026-11-23·第一百八十三段）：§逃跑 / 离场与建筑师」。

**残余观察（未关）**：建筑师共享后"选项下标跨席位一致"目前只靠 Act4Coordinator 注入顺序相同，未加断言。

---

## 瓦库托管：诅咒/状态牌处置（2026-11-10 r343~r345）—— ✅ 已关单，未覆盖场景待观察

> 实现与实机判读见 `开发进度记录.md` 第一百六十五段；玩法可见的变化见 `CHANGELOG.md` `[Unreleased]`。
> 判据只认游戏机制级信号 `CardModel.HasTurnEndInHandEffect`（走 `OnTurnEndInHand` 的卡必然带它，
> 因为 `CombatManager` 只在它为真时才调 `OnTurnEndInHandWrapper`），不硬编码第三方卡名。

1. **用自建 Power / Hook 实现"不打出就去世"的 mod 诅咒**识别不到（不走 `OnTurnEndInHand`）。
   遇到漏网的把卡名/出处给出来，再补名单或另找判据。
2. **兜底档目前等于"有剩余能量才打"**：实测这类牌多是"打不出"（如【我不能走啊！】99 费）或
   "打了没收益"（【污秽】）；若日后希望"沙坑计数够多时一张都不打"，再给狂乱逃离的兜底档加硬条件。
3. **保命档打不动时（能量不足）没有补救**：要不要"先打能加能量的牌"——待拍板。

---

## 瓦库托管增强（2026-11-10 r337~r342）—— ✅ 已关单，仅剩未覆盖场景待观察

> 实现与实机判读见 `开发进度记录.md` 第一百六十四段；行为说明见 `CHANGELOG.md` `[Unreleased]`。
> 剩余**只登记不排期**（都是"要真玩到才验得到"的分支）：

1. **无实体**在**默认（heuristic）档**的表现（已验的是 scored 档：锚点 + `:intangible` + 实际没打攻击牌）；
2. **`AllyCharacter` 类药水**的腾栏目标（扩容 / 黑暗精华 / 星星 / 王之勇气 / 骨头酿 / 尸鬼瓮 / 士兵炖汤）——
   已验的是 `HumanFirst`（复制药水，r342 `target=…326` 真人）；
   ✅ **2026-11-14 r357 补了一半**：愚者三瓶专属药水（精密/瓶装歌曲/幸福结晶）走的就是 `AllyCharacter`，
   实机 `target=…326`（真愚者席位）已验；同轮把该策略改成**真人优先**并新增严格模式
   （队伍里没有该职业 ⇒ 不喝、保留）。**仍未验**：`AllyCharacter` 在**腾栏**路径上的目标
   （那批非愚者的角色专属药水，要白兽雕像/娇嫩蕨草在场才走得到）；
3. **`卡组≥40 + 有诅咒`** 两个商店规则叠加时的取值（当前按"诅咒优先"取，`Removal` 排第一）；
4. **`NMerchantInventory.GetClosestStockedSlot` NRE**：买东西后原版导航偶发 NRE（纯日志、购买成功），
   12 席/连续自动购买时更容易撞上；要不要加 compat 级兜底**待拍板**。

### 观察项 附魔两条规则（涡旋 / 余烬）—— **被动验证**

- 用户口径（2026-10-11）：这两条附魔在局里**很难主动凑到**，**不列主动测试项**，玩到了再把日志发来判读
  （锚点在 `LocalWakuuEnchantPicker`：涡旋 = 费用最高且 ≥2 > 能力牌 > 打击/防御（后两者同档随机）；
  余烬 = 费用最高 > 打击）。**每轮收工保留一条"附魔两规则仍待被动验证"的尾巴即可**。
- 顺带仍未观察：`DASH[TEZCATARAS_EMBER]`（**改费用**的附魔）会不会让**托管大脑**判断分裂
  （大脑读 `EnergyCost.Canonical` / `DynamicVars.BaseValue`，附魔后可见值是 `EnchantedValue`）；
  `SHARP` 那次已证明"附魔不影响托管出牌链"，**改费用那条等一次自然遇到**。

> 📦 **§瓦库托管：变化牌处置** 已于 2026-11-23 **全部关单**（r387「变掉哪张」+ r398~r399「变成什么」），
> 正文切出 → 同上归档文件末尾「归档（2026-11-23·第一百八十三段）：§瓦库托管：变化牌处置」。

**残余观察（未关）**：过渡牌档目前**按角色切片**才有数据（LEX_NINJA2 命中、其它角色全"未命中"）——
要不要"先按角色、不够退回全角色聚合"**待拍板**（`WakuuTransitionCardTier.ScoreOf` 加一层回退即可）。

---

## 性能线：待拍板的两条（2026-10-31 收工后登记）

> ⛔ **2026-10-31 用户拍板：性能线暂停（先不搞）**。决定性证据（`godot__20261031-183349__r332.log`）：
> `ThirdPartyHotPathFix` v1.3.0 接管生效（三家整场战斗跳过 612,486 次、零异常、零玩法变化），
> **但同一时间窗 fps 仍 4~8** ⇒ 三家 Filter 链（约占主线程 20~25%）**不是体感主因**，摘掉无感。
> 下面三条挂起；**再开的前提 = 先采一份 `-Allocation`**（fps 4 窗口分配 160~270MB/s、GC 占 8~16%，
> 大概率主因在分配洪水/引擎侧，而不是更多 hook 手术）。
> 现状（三条病已摘、剩下的账）看 `D:\Download\pain\开发进度记录.md` 顶部第一百五十九段；
> 这两条不建提案文档，就挂在这里等用户拍板。

- **YUI `Wrap` 按持有者细化**：现在只要 12 席里有 1 件实现 YUI 接口的遗物，整局所有席位的**所有**遗物
  每次分发都要写两次 `AsyncLocal`（实测主线程 10.7%）。细化后只给真正需要的遗物建 scope，预计再省 8~10%。
  ⚠ 代价：必须**重写 `Wrap`**，而重写依赖它内部的小方法 `MarkFlashed`（会被 tiered JIT 内联绕过 ⇒
  绕过时 YUI 遗物的"触发复读/通知"会**静默失效**）。要做就带 `HOT_PATH_FIX` 开关 + 开机自检 + 实机验收复读。
- **listener 列表缓存**：`IterateHookListeners` 每次分发重建 600~1200 项列表（主线程 12%），且存在**重入分发**
  （handler 里再问关键词/能量 ⇒ 又走一遍全场）。缓存预计 -10~15%，但需要**精确失效键**（能力版本 / 卡堆 / 遗物 /
  药水 / 球 / 回合 / 玩家活跃位），**漏一个失效点 = 静默丢 hook**（玩法 bug 而非性能问题）。
- **旁证**：同一局把席位从 12 降到 8 打一场，可以量化"每减一席省多少 ms"——还没做过，是决定"要不要冒险缓存"的最便宜依据。

## 决策记录跟踪表（提案生命周期 · 唯一事实源）

> 提案的**清单与定位**以 `maintenance-docs\decision-records\README.md` 为准（冲突时以那份索引为准）；
> 本表只记**工作项状态**（谁做、做到哪、下一步）。登记纪律见 `AGENTS.md` §8.1：
> 新 proposal 落地当天 → 索引加一行 + 本表挂一行（或明写「仅调研，不排期」）；**登记 ≠ 排期、≠ 承诺动工**。
> 「索引 #N」= `decision-records\README.md` §一 的编号（`maintenance-docs\` 无 git，不进 GitHub）。
> 📦 **2026-10-19**：`#5` / `#9` / `#10` / `#11` / `#18` / `#20` 六份已收口提案已归档到 `decision-records\archive\`；
> §一 **编号不重排**（保留空号），下表里的「索引 #N」照旧可读，归档条目见索引 §二「2026-10-19 归档」子表。
> 🔒 **非主 mod 的事项已拆出**（2026-10-24）：第四幕协调器（索引 #22）/ `PrimeVakuu` 桥接（#19）/ 开发环境与工具链（#12 / #8）——
> 见仓库外 `D:\Download\pain\TODO-项目.md`（本文件随仓库公开，只放主 mod 自身的事）。

| 提案 / 工作项 | 现状 | 下一步 | 落在哪 |
|---|---|---|---|
| `瓦库托管优化可行性分析.md`（Phase 1~5 主线活文档） | 部分落地（r3~r139）；§18.2 评分大脑已随 r142 落地 | §21.3.4 求解器适配器 / 逐卡评级**搁置（2026-10-01）**，不排期 | 索引 #1（再评估条件见索引 §五） |
| `瓦库托管最终阶段-实施草案.md`（M1~M4） | **搁置（2026-10-01 拍板，不排期）**；M1 知识层已落地（r153）并随 v1.43.0 发布 | M2~M4 不再排期 | 索引 #3、§五 |
| `STS2…AI总规范_Final_v2.md` | 规范稿（无落地） | 只作 M1~M4 的设计约束，不单独动工 | 索引 #2 |
| `瓦库托管基础收口草案-最终阶段前置G0.md` | G0.1 已被商店自动化吃掉（r137/r139）；G0.2-B5（实机回归清单）✅ 2026-10-05 | 只剩 **B4（恋降级逃生门）** 待拍板（依赖第三方识别、场景仅古明地恋一例） | 索引 #4 + `references\实机回归清单.md` |
| `多瓦库并行托管可行性与方案.md` | 已实机确认（Phase 0 r107~r110 / Phase 1 r113 / 方案 D r121~r134）；**队列 + 并发两档已于 2026-09-26 转正为默认开（r152）** | 无（加速档 `fastVakuuPlay` 默认关，用户自选） | 索引 #5 + 该方案正文 |
| 改进-2 出牌加速二期（`CardModel.OnPlayWrapper` 前缀省固定等待） | ✅ **已落地为实验档（r132/r133）**：键 `fastVakuuPlay`，默认关；r133 修了「卡面滞留在出牌区」 | 无（用户想常年开时自己在设置页开） | 该方案 §12.14 + 归档（逐轮 ⑲⑳） |
| `runtime架构分层重构评估.md`（#18） | ✅ **R0~R5 全部收口**（2026-10-04 实机验收完） | 无 | 索引 #18 + 该提案 §十 |
| `长期方向L1-L3规划.md` | 部分落地：L1 接口层（r31）/ L3 离线静态层 CI（2026-09-16）；L2 已扩为 #18（已收口） | L1 剩「反射面收敛」—— 2026-10-05 侦察后判定**不值得单开一轮** | 索引 #6 + 该规划 §L1 |
| `键盘手柄双输入本地双控可行性分析.md` | **待拍板**（结论已出：L1 轮流操作可行 / L2·L3 真正同时不可行）；未实现 | 待拍板（备选线索：`LocalDeviceSplitRouter` + `NControllerManager` 模式抢占 + 秒切防抖） | 索引 #7 |
| `本地多角色扩展到Daily模式可行性分析.md` | ✅ 已落地 + 联网/断网各一局实机通过（r161），随 v1.43.0 发布 | 可选增强（>4 席 / 1p 榜上传 / 每日页 UI 精修 / `NDailyRunLoadScreen` 适配）—— 用户「先不做」 | 索引 #9 + 归档（Daily 记录） |
| `瓦库四功能-可行性核验报告.md`（#10）+ `瓦库炼化净化联合地狱战神…提案`（#11） | **①②③④ 全部 ✅ 关单**（净化 r212 / 我们联合 r214 / 炼化 r223 / **④「瓦库的爹」= 遗物 + 三张牌 r227~r231**；均已合回 master、随 **v1.45.0** 发版） | 无（④ 效果线已收口：我挡 ✓ / 你攻 ✓ / 合体 ✓ + 退局复位 ✓，r231 三局复测全绿）；可选只剩**数值平衡调整** —— 见下方 §④ | 索引 #10/#11 §7 拍板附录 + 归档（①②③ 记录） |
| `Co-op_Bots联机队友兼容可行性分析.md` | 部分落地：r144~r148 兼容层已落地并实机通过；**POC 接管路径 2026-09-26 实机后决定不做**（冻结为能力保留，`coopBotsSeats` 默认空） | 未做（非排期）：12 席三态 UI/持久化、Phase 3 补丁面回归、被接管本地席位的奖励分流 | 索引 #13 + 下方 §BUG-17 |
| `局内加人与战斗临时玩家-可行性分析.md` | 未动工（调研结论稿：A 局内加正式玩家风险高 / B 战斗临时玩家可行且有抓手） | 是否排期待拍板（与 ④ 战灵召唤需求同源） | 索引 #16 |
| `原版药水一览表.md` / `原版附魔一览表.md` | 参考数据表（非提案）；药水表 r136 已校正 | 改规则表时同步；附魔侧「优先选哪类牌」待用户填期望 | 索引 #14 / #15 |
| `第三方补丁目标交叉分析-CoopBots.md`（#17） | 参考表（脚本产物，只读勿手改） | 无 | 索引 #17 |
| `补丁mod收进主仓库compat-mods.md`（#20） | ✅ 已落地（2026-10-05 迁 1 个 + 2026-10-07 再迁 2 个 ⇒ 后续 r333/r334 又加 2 个、r416 加 `BaseLibEmptyTipsFix` ⇒ `compat-mods/` 现有 **7 个**；范围仍为「主 mod ↔ 第三方交互」补丁） | 无（push 已完成；**分发口径 = 主 Release 的独立附件 `compat-mods-v<major>.<minor>.zip`**，已挂 v1.45、`release_build.ps1` 支持自动打与 `-CompatOnly`） | 索引 #20 |
| **战灵召唤（原 ④「地狱战神」）**（#21） | **R1~R13 + Phase 0~5 全部实机关单**（r239~r258）；r259~r303 的修复/增强（肉盾顺延、合体覆盖战神、战后清理、临时席位 choiceId·动作队列·选牌作答）亦全部关单；预设 v2（档位 × 角色预设）Phase A~C 关单，内置预设 **21 套**（r279 + r357 愚者三档） | 只剩 **① 战神平衡（「太强」，削法待用户给口径）** 与 **② 猪猪【我全都要】限张数待拍板** —— 见 §战灵召唤 | 索引 #21 + 该提案 §7.1 拍板附录 |


---

## 玩家上报待修（2026-11-04）—— ✅ 全部收口（r334~r336，实机通过 / 未复现）

> 本节收工时已切到 `maintenance-docs\decision-records\archive\TODO-归档（玩家上报 BUG-34~42 · r334~r336）.md`
> （**仓库外、不进 GitHub**；含每条的现象 / 日志证据 / 根因 / 修法 / 验收锚点）。
> 结论：**35 占卜切人软锁 / 39 回合视角漂移 / 41 沙坑计数错人 / 42 立绘左右对调 + QOL-3 污染·沙坑徽标
> = 已修并实机通过；40 = 第三方 `HoldYourTurn` 冲突，新 compat 补丁修好并实机通过；
> 34 / 36 / 37 / 38 = 实机未复现；QOL-1 / QOL-2 = 用户确认不做。**
> 现状（分支 / marker / 部署位）看 `D:\Download\pain\开发进度记录.md` 顶部收工块。

---

## 待办（未定根因 / 待观察 / 暂不修）

> 下列都是「能用但别扭」或「偶发自愈」的问题，**用户已拍板先记录不修** —— 复现 / 想修时按各条自己的
> 判据与备选路线走（逐条已写好现象、日志锚点、根因分析与修法备选）。
> ⚠ 原「BUG-14 已排期」的例外已随 §BUG-14 关单切到归档（2026-10-21，见文末索引）。
> 同类既有备案：`maintenance-docs\decision-records\瓦库托管优化可行性分析.md` §16.2。

### 待查-15 换牌视觉「前台托管席位走原版」尚未被实机命中；sunuo「卡牌变化中心」动画会被托管快速出牌打断（2026-11-15 r360~r362 登记；**缺节点那一支 r390 已关**，换牌视觉那一支仍在观察）

- **背景**：r360 让**前台托管席位**（全瓦库）的 `CardCmd.Transform` 改走原版视觉，锚点
  `[手牌同步修复] 前台托管席位的变换照原版播视觉（全瓦库：手牌 UI 就是它这份）`；并给状态机加 finalizer
  精确吞 `Couldn't get hand node …`（数据层早已生效，只丢一次动画）。
- **未命中**：`r360` / `r361` 两局全文只有开机挂载行（`已改写变换视觉门 1 处`），**没有一次真实的
  `CardCmd.Transform`** ⇒ 这条主修至今没有实机证据（既没证明好，也没证明坏）。
- **为什么难复现**：会变换手牌的是 sunuo 的 `SUNUO_CARD_SHI_YING_DA_SHE` / `..._HEI_YU_QUAN`，它的实现是
  「**先播「卡牌变化中心」动画、再变换**」；托管连续出牌会在动画期间就入队执行下一张 ⇒ 动画 CTS 被取消，
  日志 `[sunuo] sunuo: 卡牌变化中心动画异常（已清理）-> A task was canceled.`（r361 局 3 次；
  r359/r360 局 0 次）⇒ 变换从未进入数据阶段。
- **验证路径**：只打一次 `拾影·打蛇`、手牌留 1~2 张、期间别让它连续出别的牌，让动画跑完；
  期望命中上面那条锚点，且 `card holder passed is null` 维持 0。
- **若真复现成不同步的备选**：先看有没有 `[手牌同步修复] 换牌视觉找不到原牌节点（前台托管席位），
  已吞掉该视觉异常` —— 有 ⇒ `HasPendingOriginalHandNode` 判定没过（改成更严的差集判据）；
  都没有却仍不同步 ⇒ 别回到"整表重建/清多余节点"（r112 实机回归过，会打断出牌链），
  优先补"变换完成后按缺/多余补节点"。
- **第三方那半边不修**：`卡牌变化中心` 是 sunuo 自己的"先动画后变换"，被打断属于它的实现 + 托管节奏；
  想缓解只能拉长出牌间隔，成本与收益都不划算（2026-11-15 判读后登记）。
- **2026-11-16 实机观察（4 席全瓦库局 `godot.log`，r362 构建）—— 按本节原先写的判据，答案已经出来了**：
  - 主锚点 `前台托管席位的变换照原版播视觉` 仍然 **0 条**；但**备选判据那一条命中了 2 次**：
    `[手牌同步修复] 前台托管席位的变换原牌节点缺失，跳过原版视觉（防抛异常卡屏）`
    （`FOXFIRE_BOLT` / `DUNZHAN_BARRAGE`）⇒ `HasPendingOriginalHandNode` 判定没过、
    **视觉被安全跳过**（不抛异常、也不卡屏，但牌面不跟着变）。另有 42 条
    `托管席位（瓦库）的变换一律跳过原版视觉`（后台席位，按设计）。
  - 同一局 `手牌UI与数据存在差异但未处理（仅记录）` **209 条**（当前日志目录另 4 份是 1 / 5 / 4 / 0 条；
    行数密度 0.14% vs 0.02~0.03%，约 5~8 倍 —— 席位/时长不同，**不是严格 A/B**，只能说数量级上升）：
    **全部是「多余=[] / 缺失=[…]」**（UI 少节点、数据有牌，不是画错牌），73 种卡，
    174 条在席位 …326、35 条在 …329，来源一律 `combat-tick`，且都**持续 ≥1.5s 没自愈**。
  - 缺失卡集中在第三方"塞进手牌"的牌：酒狐 `STS2_WINE_FOX_CARD_*`（约 2/3）、`SNAKEBITE`（17 次）、
    `TRICK_MAGIC_CARD`、`WISH`、`YUWANCARD-BULLY_BIG_PIG` 等。
  - **⚠ 这两条其实是同一根因（同局已对上号，不是两个问题）**：本局唯一 1 条
    `[ERROR] A local card was played, but the card holder passed is null` 的栈**穿过了我们**：
    `LocalWakuuRelicRuntime.TryPlayCardViaActionQueueAsync` → `ActionQueueSynchronizer.RequestEnqueue` →
    原版 `EnqueueWithoutSynchronizing`，而当时出的那张牌正是 `STS2_WINE_FOX_CARD_MANA_REGULATION`
    —— 它同时也在本局「缺失」清单里（6 次）。⇒ **"数据有牌、UI 无节点"会让托管出牌时原版找不到 holder，
    然后凭空造一张视觉牌进播放队列**（r360 注释里描述的那条）。所以本条不只是"纯视觉"，优先级要往上抬。
  - **下一步（先量后猜）**：把这些缺失的时刻与 `[手牌同步修复] … netId=… -> null` / 托管出牌窗口对时间轴
    （±2s）。若成立 ⇒ 属于**"塞牌"向量**（效果往手牌加牌时那个席位不是 `IsMe` ⇒ 原版不建节点），
    与 r360 修的**"换牌"向量**不是同一条 ⇒ 需要另一处"变换/新增完成后按缺补节点"的兜底；
    ⚠ **不要**回到整表重建（r111 实机回归过，会打断出牌链）。
- **✅ 2026-11-23 部分关单（r389~r390，缺节点那一支）**：上面「按缺补节点」的兜底已落地 ——
  `TryRepairMissingHandNodes`（`NCard.Create` → `Ui` → `UpdateVisuals(Hand)` → `NPlayerHand.Add`，**只加不删**）+
  纯逻辑闸门 `HandUiNodeRepairPolicy`（手牌空闲 + 差异持续 1.5s + 5s 冷却）。
  ⚠ 第一版闸门多要求一条 `SelectorScopeInFlight()==0` ⇒ r389 局 153 次差异 / **补建 0 次**（缺节点恰好只发生在
  别人出牌窗口里）；r390 去掉该条件后 r391 局 **18 次补建 / 0 失败**（差异 20 次）。
  仍留观察：**换牌视觉那半边**（主锚点 `前台托管席位的变换照原版播视觉` 仍 0 命中）与 sunuo 动画被打断那一支，
  判据与备选路线保持本文上半部分不变。

### 待查-16 战神/临时席位打出「要选牌的牌」⇒ 兜底空结果 ⇒ 牌照打、效果空转（2026-11-28 r409 实机登记）

> ✅ **r410（2026-11-28）已按修法备选 1 的前半段实现，⭐ 待实机**：把「作用域外自动作答」的席位判据
> 从「后台托管瓦库」扩到**临时席位（战神）**（`WakuuSelfDrawnChoicePolicy.IsAutoAnswerSeat`，+1 单测），
> 于是 `From*` 那一族入口会先用 `LocalWakuuStrategySelector` 作答（按 `cardPickMode`），不再落到空结果；
> 第三方自绘/未适配入口仍走 `PlayerChoiceSynchronizerRemoteChoiceFallbackPatch` 的空结果防软锁兜底。
> 复测锚点：`瓦库作用域外…自动作答: player=…, seat=临时席位（战神）` 出现、`临时席位（战神）远端选择无人作答` 归零。

- **现象**：托管的战神（临时席位 4097）连打两张【降神 SEANCE】（从消耗堆选牌），每次都是
  `临时席位（战神）远端选择无人作答，已按空结果放行 … 调用方=CardSelectCmd.FromCombatPile` +
  `Player 4097 chose cards []`，紧接着 `瓦库出牌完成（就地）: card=SEANCE, 执行=853ms` ——
  牌**算打成功了**（计数、能量、牌位都照扣），但选牌拿到空结果 ⇒ 这张牌的效果等于没发生。
- **判据/锚点**：`临时席位（战神）远端选择无人作答` 的行数；同一张牌名在该行前后成对出现即可确认是"白打"。
  本次 r409 局（2026-11-28 11:27 会话）SEANCE ×2，其余 4096/4097 出牌正常。
- **根因**：临时席位不在 `runState.Players` 里、也没有任何人会回答它的 `PlayerChoice`；现有的
  `PlayerChoiceSynchronizerRemoteChoiceFallbackPatch` 只做**防软锁**（放行空结果），属 BUG-23 已知族。
  它与"托管的瓦库（真席位）自动作答"不是一回事：那条链只在真席位上有作答器。
- **修法备选**（按代价排序，需先定口径）：
  1. **兜底给最小规则答案**：在放行前按调用方给结果 —— `FromCombatPile` / `FromSimpleGrid` 取最左或最高费、
     `FromHand` 取最左；只对"明确需要非空结果"的方法名给，其余仍空（保守，但会改变"空选合法"的语义，要逐入口确认）；
  2. **不让托管选这类牌**：打分阶段就跳过"需要选牌且我们没有作答器的牌"（与 r262「托管打不了就记黑名单」同族，
     代价是少打一张，但不会白扔）；
  3. 维持现状（只防软锁），把它当已知限制写进玩家说明。
- **验收**：同场景下 `临时席位（战神）远端选择无人作答` 归零（或该牌不再被托管选中），且 `turn loop died` 保持 0。

### 待查-14 上下文被「让开」成空的窗口里，**别的**原版 UI 查 `GetMe` 仍可能 NRE（2026-11-14 r356 登记）

- **背景**：r356 修掉了已知的那个崩点（`NEndTurnButton.OnTurnStarted` 里 `me.PlayerCombatState` NRE ⇒
  `turn loop died`）。根因是 `CardTransformNetIdPinPatch` 为躲原版换牌视觉，会把**全局**
  `LocalContext.NetId` 让成 `null`，还原挂在"await 换牌 Task 之后"——只要那条 Task 被堵（例如动作停在
  `waiting for player choice`），`null` 就会跨过回合边界。
- **已覆盖**：回合开始刷新结束回合按钮那一刻（新补丁只在**这一次调用期间**钉住，返回即还原，
  命中打锚点 `[上下文兜底] …`）。
- **未覆盖**：同一窗口里其它原版/第三方 UI 若也查 `LocalContext.GetMe(...)`，`GetMe` 在 `NetId` 为空时
  **返回 null 而不抛** ⇒ 后续 `.Xxx` 同样会 NRE。**只在真出现时才扩**（按 `[上下文兜底]` 前后 + 崩溃栈顶
  找入口，套用同一个"临时钉住 + 立刻还原"模板），别提前铺开。
- **触发概率下降**：r356 已让"要选牌的牌"在托管席位能正常完成（不再永久 paused），"堵住的 Task"这一
  上游来源基本没了。**判据**：崩溃栈顶在 `NEndTurnButton.OnTurnStarted` 之外、且紧邻日志有
  `[手牌同步修复] … netId=… -> null`。

📦 已关单的 **待查-1/2/4/5/6/7/9/10/11/12/13** 段已于 2026-11-23 切出 → 同上归档文件末尾「归档（2026-11-23·第一百八十三段）：§待办 中已关单的 待查-N」。

### 待查-3 战神被打**没有音效**（用户 2026-10-10 口径；**先跑探针定性，别直接改**）

- **现象**：召唤出来的战神被敌人打时**听不到受击音效**（真人被打时有）。
- **已做的侦查（源码逐处核对，结论：原版玩家侧可能本来就没有"被打"音效）**：
  - `CreatureCmd.Damage`（`sts2src/src/Core/Commands/CreatureCmd.cs:342-390`）：受击只做
    `NHitSparkVfx`（**纯粒子，无音频**）+ `TriggerAnim("Hit")` + 屏幕抖动；
    **受击音效只给怪物**（`:348-351` `receiver.IsMonster && receiver.Monster.HasHurtSfx → SfxCmd.Play(...)`），
    **伤害音效只给敌方**（`:372-375` `originalTarget.Side == CombatSide.Enemy → SfxCmd.PlayDamage(...)`）。
  - `CharacterModel` 只有 `AttackSfx / CastSfx / DeathSfx / CharacterSelectSfx`，**没有 `HurtSfx`**（`:209-219`）。
  - `Nodes/Combat/NCreatureVisuals.cs` 全文件**无 `Sfx`/`Audio`**；`NHitSparkVfx` 只有 `GpuParticles2D`。
  - `NCombatRoom.CreateAllyNodes()` = `foreach { AddCreature(...) }`（`:277-285`）⇒ 与我们中途
    `NCombatRoom.AddCreature` **同一条路** ⇒ **不是"我们少配了节点/少了某步"**（与坑 AC/AD/AE 那类"漏抄步骤"不同）。
  - 原版确实存在：格挡 `event:/sfx/block_hit`、破防 `event:/sfx/block_break`、攻击方的攻击音效。
- **定性探针（一次实机定死）**：临时给 `NAudioManager.PlayOneShot(...)`（或 `SfxCmd.Play`）挂一个
  **只打日志的前缀补丁**（`[地狱战神探针] 音频: key=…, 调用栈=…`），在**同一场战斗**里分别让
  「真人被打一次」与「战神被打一次」，对比音频调用：
  - 真人那次**也没有额外调用** ⇒ 确认原版没有玩家受击音效 ⇒ **关掉本项**（不是缺陷）；
  - 真人那次**有我们没有的调用** ⇒ 定位调用点并同款补上（大概率是"只给本地/前台席位"的 UI 反馈路径，
    ⚠ 与 `LocalContext.IsMe` 同源 —— 而我们**故意**让战神 `IsMe=False`，所以这类反馈需要**单独补**）。
- **优先级**：低（纯表现，不影响玩法/结算）。

### BUG-17 事件末页效果是「牌组选牌」时，非共享事件房间推不动（2026-09-25 第一幕实机发现，**r147 只加了诊断，未定死根因**）

- **现象（用户原话）**：「事件获得卡牌奖励 …… 导致屏幕变暗且无法继续（可退出重进恢复）」。
  日志里两种形态都能看到：
  - 卡死形态：事件末页选完后界面停在 `optionCount=1`，点角色按钮反复重建
    （`非共享事件房间已按当前角色重建` ↔ `optionCount=1`）也不动，用户按 ESC 退出重进；
  - 对比能过的那次：同一事件（`INTEGRATED_STRATEGY_EVENTS_EVENT_DESPERATE_CHOICE_EVENT`）
    多出一行 `打开奖励界面: player=…326, count=1`，领完即正常推进。
- **日志证据（marker r146 那局，已归档 `logs-archive/godot__20260925-…`）**：
  - 卡死的两次（L15535 起 / L15955 起）末页都选了 `BANSHEE.options.HOME_GIFT`（＝牌组变形选牌），
    只有 `本地多控下强制牌组选牌弹出背包: source=FromDeckForTransformation` /
    `NDeckCardSelectScreen`，**没有** `打开奖励界面`；
  - 能过的那次（L16423 起）末页选 `CYCLOPS.options.ALLIES_GIFT`（＝卡牌奖励），有 `打开奖励界面`。
  - ⚠ 其中一次（L15619）所在的那局内**没有任何** `Parent node is busy … add_child() failed`，
    所以**不能**全归给 r147 已修的幽灵弹层（那是另一条，见 CHANGELOG r147）。
- **假设（待下一局日志判定）**：非共享事件的末页效果走 `NDeckCardSelectScreen` 牌组选牌时，
  `EventRoom` 的"完成 → 推进"没被触发（或我们的"按角色重建"把某个已完成的视图重建成了半死状态）。
- **r147 已加的诊断（下一局按这三条锚点定性）**：
  1. `事件流程已完成，等待奖励/选择弹窗关闭后自动切换角色。 overlay=screenCount=N, top=Type[inTree=…]`
  2. `事件已完成，等待弹窗关闭后自动切换到下一位: … overlay=…`
  3. `非共享事件房间已按当前角色重建: player=…, event=…, isFinished=…, overlay=…`
     —— `inTree=False` ⇒ 仍是幽灵弹层（回到 r147 那条）；`screenCount=0` ⇒ 事件状态机自身问题。
- **下一步**：复现一局 → 用上面三条锚点分流 → 再决定是补 `NEventRoom` 的推进兜底，还是回到
  `EventRoom` + `NDeckCardSelectScreen` 的完成链。
- 📌 **2026-09-25 归档日志复盘（不需要实机，纯读 `logs-archive/godot__20260925-151258__r146.log`）**
  —— 三条**订正**（原先的描述有三处不准确，按证据改口径）：
  1. **末页效果不是「牌组变形选牌」**：两个卡死窗口里，窗口 3 的末页效果实证是**从牌组移除一张牌**
     （`L16064 Player …326 chose cards [WATCHER-DEFEND_WATCHER]` +
     `L16065 个人记录-删牌钩子命中: prompt=TO_REMOVE, 选中=1, 记录`）；窗口 2 则**没有任何**真人选牌日志
     （无 `chose cards`）。全文 3 次 `本地多控下强制牌组选牌弹出背包`（L15576 / L15978 / L16464）
     **全部是 CB Bot 自己的 deck edit**（紧跟 `CoopBots build: edit purpose=FromDeckForTransformation bot=…`），
     与真人末页无关 ⇒ 「末页是牌组变形」这个定性作废。
  2. **`optionCount=1` 不能当「已 SetEventFinished」的证据**：那是第三方事件（IntegratedStrategyEvents）
     自己布局里的选项计数，可能只是"下一页只剩一个继续选项"；同理
     `记录事件自动切换请求` 只证明"本地玩家刚选了一个选项"（`ChooseLocalOption` 后缀触发），
     不证明事件已完成。**这两条都不能再用来判断 `IsFinished`。**
  3. **幽灵弹层与本次卡死无关**（原先怀疑的那条链不成立）：L14946 那条 `add_child() failed` 属于**上一个房间**的
     卡牌奖励（紧接着 `Player 127167579810… selected card reward`，事件房 L15057 才开始），
     两个卡死窗口所在的房间访问内**一条 `add_child() failed` 都没有**。
- ✅ **本轮新增的两条硬事实（这才是下次复现时的抓手）**：
  - **卡死在"事件房 → 地图"这一段，不是事件内部**：两次卡死访问里
    `地图自动跟投` / `MoveToMapCoordAction` **0 条**（整局只在**第 4 次**访问成功时出现
    `L16573 地图自动跟投: vote=MapVote (gen: 1 coord: (6, 5)), filled=3/3` → L16579 触发推进 → L16644 换节点）
    ⇒ 用户当时**根本没走到地图**（Proceed 没被点成 / 没出现），最后靠 ESC「重启房间」重开（11 次）。
  - **不是我方的 Proceed 守卫**：全文 `检测到另一名角色尚未完成事件，拦截 Proceed` **0 条**；
    同窗口那 4 次来回切人日志写的是 `source=hotkey:Tab/]/R` = **用户自己按热键自救**，不是我方自动乒乓。
- **结论（2026-09-25）**：r147 起 3 份日志（41 MB r147 + 2 份 r148）**零复现**，
  且 `非共享事件房间已按当前角色重建` 的 `isFinished=True, overlay=screenCount=0` 全部干净
  ⇒ **本轮不为它写修复代码**。若再次出现，按下面顺序取证（比原来的三条锚点更准）：
  ① 先看这一段的 `弹层栈快照`（`overlay=screenCount=N, top=Type[inTree=…]`）——
  若 `top=NDeckCardSelectScreen` / `NCardRewardSelectionScreen` 仍在栈里 ⇒ 是选牌屏没关；
  ② 再看有没有 `地图自动跟投` —— 0 条说明卡在"点 Proceed 之前"；
  ③ 若前两条都干净 ⇒ 才需要补「事件选项处理任务结束后采样 `IsFinished`」的新诊断
  （挂 `EventSynchronizer` 的 `_pendingOptionTasks`，注意必须在 Godot 主线程上采样）。
- **2026-09-26 第三份负样本（marker r148，第一幕整局）**：r148 埋点**首次命中 2 条**，
  但 reason 都是良性的 `combat-not-in-progress`（`PRECISE_CUT` L37800 / `DEADLY_POISON` L43663，
  两张都在**战斗刚结束那一刻**被点，原版本来就不会打出）；`手牌点击已受理但出不了牌` 6 条
  也全部正常（5 条 `GUILTY` 诅咒牌 `HasUnplayableKeyword` + 1 条 `EnergyCostTooHigh`）。
  ⇒ 「瓦库出牌期间真人点不动」**连续三局未复现**；埋点零副作用、继续保留。
  相关观察（既有设计，不是新问题）：`瓦库自动出牌已熔断跳过 … reason=hand-in-card-play` **33 次**、
  `hand-in-card-selection` 11 次、`combat-not-in-progress` 4 次 —— 瓦库自动出牌会在"手牌正在出牌/正在选牌"时
  主动收手，也说明 InCardPlay 这个状态在局内出现得很频繁（若将来 BUG-18 复现，这是第一个要看的方向）。

---

### BUG-18 瓦库出牌期间真人「点了牌没反应 / 无法插队」（2026-09-25 r147 实机反馈，**r148 已加诊断，根因未定**）

- **现象（用户原话）**：「战斗中 bot 死后瓦库出牌我无法插队，只能等瓦库打完才能打」。
- **实机量化（marker r147 那局，43 MB / 305133 行；`EnqueueManualPlay` ↔ `playing card` 对齐统计）**：
  - 机器人死亡（L262323）**之前**：真人 338 次点牌里有 **40 次**要排队等别的牌先结算
    （等待 1~15 张，最长一次 `WWWWWBBBBBBBBBW` = 15 张），其余 298 次立即结算；
    `让真人插队`（撤掉瓦库尚未执行的入队动作）命中 **89 次**，**全部在死亡之前**；
  - 死亡**之后**：41 次点牌**全部立即结算**（0 张插队），`让真人插队` **0 次**；
  - 但死亡后有一段 **12 秒**（L263362 真人出完 ERUPTION → L265792 才出下张）期间，
    瓦库连出 4 张（THRASH / POMMEL_STRIKE / INFERNO / ECLIPSE），而**真人一次 `EnqueueManualPlay` 都没有**
    —— 也就是说这段时间里真人的点击**被静默吃掉了**，日志里没有任何痕迹（既无我方日志，也无游戏提示）。
- **已排除**：幽灵弹层（本局 `幽灵弹层已自愈` = 0、`Parent node is busy` = 0）、
  弹层遮挡（同窗口看门狗拒绝原因是 `watchdog-in-flight` 而非 `overlay-open`）、
  玩家动作被禁用（`actionsDisabled=True` 的 37 次都不在该窗口）、额外回合（只在 L255348 及之前出现过，且都是真人自己）。
- **r148 已加诊断（`NPlayerHandClickDiagnosticPatch`，只记录不干预）**，下一局按这两个锚点分流：
  - `手牌点击被忽略: reason=…` —— `hand-in-card-play` / `overlay(screenCount=…, top=…)` /
    `hand-mode-none` / `player-actions-disabled` / `extra-turn-other` / `no-card-node` …
    （`hand-in-card-play` 说明手牌节点卡在"正在出牌"状态 → 方向是给 `RefreshCombatUiForControlledPlayer`
    补一条"长时间 InCardPlay 强制收口"）
  - `手牌点击已受理但出不了牌: card=…, reason=<UnplayableReason>, preventer=…` —— 说明点中了但
    `CanPlay` 不通过（能量不足 / 无合法目标等），原版只会把牌拖回去，属"预期行为"，不算 bug。
- **r148 实机首测（2026-09-25 17:30，marker r148，已归档 `logs-archive/godot__20260925-173038__r148.log`）：未复现**。
  - 新一局（floor 0，3 席）：真人 **点牌 9 次 / 开打 9 次（1:1，全成功）**，`让真人插队` 0 次（本次不需要）；
    时间线正常：瓦库在飞的那张结算完（L9724 `瓦库出牌走动作队列完成 … BASH`）→ 真人 L9740 立刻开打。
  - 埋点自证有效：`手牌点击被忽略` **0 条**（= 没有任何一次点击被闸门吃掉）；
    唯一命中 `手牌点击已受理但出不了牌: card=SURVIVOR, reason=EnergyCostTooHigh` ⇒ **正常行为**
    （费用不够，原版只把牌拖回手牌）—— 说明这个埋点能把"真·被吞"和"本来就出不了"分开。
  - ⚠ 测试强度：本次只打了 **1 场战斗（3 个回合）** 就退出；r147 那次现象出现在"打到中段、机器人被打死之后"
    ⇒ "未复现"是**弱信号**。埋点零副作用（只在真被忽略/真出不了时才打，10 秒节流），建议**保留**观察。
- **r148 强化复测（2026-09-25 22:33，marker r148，已归档 `logs-archive/godot__20260925-223324__r148.log`）：仍未复现**。
  - Bot 本局触发死亡处理 **3 次**（L9081 / L12643 / L15771），覆盖了「Bot 死亡后继续战斗」场景；
    `让真人插队` **5 次**（L9303 / L14201 / L14442 / L14520 / L15548），其中 **4 次在第二次死亡处理之后**。
  - `手牌点击被忽略` **0 条**；仅 2 条 `手牌点击已受理但出不了牌`，均为正常的 `EnergyCostTooHigh`
    （L10415 `DEFEND_SILENT` / L15021 `STRIKE_SILENT`）。本局 `Parent node is busy` / `幽灵弹层已自愈` 也均为 0。
  - 同局商店 R1 顺利通过（Bot 完成删牌服务与药水购买、ACK 旁路两次命中、最终 `done=1` 并正常离店）。
- **结论 / 下一步**：两次测试（首测 + 本次强化复测）都未复现，且本次插队链有实际成功证据；作为**更强负样本**
  记录，但不据此宣称根因已消失。保留 r148 零副作用诊断，等自然复现时读取 `手牌点击被忽略: reason=…`；
  若长期 0 命中，再评估降级为 `-` 或设置页开关。

### BUG-15 事件页自动切换后残留 1 个策略选择器（自恢复已清理，**无功能影响，待观察**）

- **现象（2026-09-17 r136 局首次出现在日志里）**：
  ```
  L8437 [INFO] 瓦库选择器栈探针: source=apply-control-before-rewards-offer, selectorStackCount=1,
        selectorStackTop=LocalWakuuStrategySelector, allVakuu=True, inFlight=0
  L8438 [WARN] 检测到瓦库选择器栈残留，已执行自恢复清理: source=apply-control-before-rewards-offer,
        clearedCount=1, selectorStackTop=LocalWakuuStrategySelector
  ```
  清理后 L8441/L8442 探针 `selectorStackCount=0`，后续流程正常。
- **上下文（同一局 L8415~L8438）**：`apply-control-after-event-finished-next-player`（栈 0）→
  `个人记录-事件选择 event=NEOW page=2 chosen=YUWANCARD-SEVEN_CURSES_SKIP` →
  `记录事件自动切换请求` → `event=NEOW page=3 chosen=LOST_COFFER` →
  发奖励前的自检点发现栈里有 1 个 `LocalWakuuStrategySelector` ⇒ 判定为**事件页自动切换路径上压了选择器
  而该步没有走到摘除**（`allVakuu=True` 说明压入时上下文还钉在瓦库身上）。
- **归因（为什么说与本轮 r136 无关）**：
  ① r136 只加了 3 条**药水规则表条目**，未触碰选择器栈的压/摘代码；且本局的 3 次自动用药发生在
  **L9734 / L9779 / L9825**（战斗 round=1），**晚于**这条残留（L8437），时间上不可能由它引起；
  ② 这条路径（多页事件自动切换 + 宇万卡扩展事件）在**此前 8 份归档日志里从未被走过**
  （`记录事件自动切换请求` / `YUWANCARD-SEVEN_CURSES` / `非共享事件房间…重建` 全为 0 命中，
  连 `瓦库自动用药` 也是 0）⇒ 旧日志**不是有效的对照基线**，"首次出现"更可能是**首次覆盖到这条路径**；
  ③ 守卫按设计自愈：清理后栈归零、无异常计数、无软锁。
- **影响**：无（自恢复）。**决策：先不动**，等下次复现（或再遇到多页事件）时看是否稳定复现，
  复现再顺 `WakuuSelectorRegistry.Open` 在"事件页自动切换"这条链上的配对 `Pop`。
  ⚠ 若日后要查：`log_scan.py --rules <含"检测到瓦库选择器栈残留"的规则文件> --file godot.log --show`
  （中文关键字**不能走命令行**，必须走规则文件）。

---

### BUG-3 事件选项角标把「投票角色头像」挤到很右边（新增，2026-09-10，不影响游玩，先记录不修）

- **现象**：多人（本地多控）事件里选了某个选项后，该选项按钮上会出现**投票玩家的角色头像**
  （原版 `NEventOptionButton.PlayerVoteContainer` / `NMultiplayerVoteContainer`，头像= `player.Character.IconTexture`）；
  开着统计角标（`statBadge`）时，这些头像被「顶」到选项按钮很靠右的位置。
- **已核对的底层事实**（sts2src）：
  - 按钮场景 `scenes/events/event_option_button.tscn`：根 Control `custom_minimum_size = (800,100)`，
    `PlayerVoteContainer` 是**普通子节点**（`layout_mode = 0`，offset `532,75 → 781,105`，宽 249 高 30，`alignment = 2`=END 右对齐）。
  - `NMultiplayerVoteContainer.RefreshPlayerVotes` 给每个投票玩家 `AddChildSafely` 一个
    `ui/multiplayer_vote_icon`（`TextureRect`），由父容器排布；`alignment=END` → 图标从右往左排。
  - 我们的角标（`LocalStatBadgeUi.StatBadgeOverlay`）是**树根顶层 overlay，不是按钮子节点**，
    理论上不该参与按钮内部排布 —— 所以「顶开头像」的机理还不清楚，待复现确认。
- **待复现时收集**：① 角标位置档位 `statBadgeCorner`（默认左下；若当时在**右下**，角标矩形
  x≈728~792 / y≈75~95 与投票容器 x 532~781 / y 75~105 **正好重叠**，最可能就是这个）；
  ② 头像数量（玩家数越多、END 对齐越容易整体偏右溢出）；
  ③ 关掉 `statBadge` 后头像位置是否回正（用于确认因果，而不是「多人本来就这样」）。
- **修法备选**：① 角标档位落在右下时，对事件按钮目标做「避让投票容器」的横向偏移（纯函数
  `WakuuStatBadgeLayout.Resolve` 增参数，可单测）；② 事件角标改用按钮矩形**左侧**固定偏移，
  彻底避开右下投票区；③ 若确认是 overlay 每帧写 `Size/Position` 触发了按钮重排，则改为
  只画不写（CanvasItem `_Draw` 自绘）。

### BUG-8 瓦库自动出牌作用域被游戏侧 `OrbQueue is full` 打断（2026-09-11 实机日志发现；**暂不修，已记录**）

- **日志（marker r110，L9954 / L9957）**：
  ```
  [WARN] 瓦库选择器作用域异常退出: player=…327, round=2, error=OrbQueue is full
  [WARN] 瓦库看门狗重启失败:        player=…327, source=combat-watchdog, error=OrbQueue is full
  ```
- **根因：不是我们抛的，是游戏原生异常**。`sts2src/src/Core/Entities/Orbs/OrbQueue.cs:57-59`
  → `if (Orbs.Count >= Capacity) throw new InvalidOperationException("OrbQueue is full");`
  而 `OrbCmd.Channel`（`sts2src/src/Core/Commands/OrbCmd.cs:80-84`）的流程是「队列满了先 `await EvokeNext()`
  挤出一个腾位置，再 `TryEnqueue`」——**第二步仍会抛**，这就是那个窗口。
- **归因：由真人自己触发**。异常前约 20 行实锤：
  `9886 Enqueueing …CARD.IGNITION (38153845) … from owner …326`（**真人**在打一张充能 orb 的牌）、
  `9937 Asset not cached: res://scenes/orbs/orb_visuals/plasma_orb.tscn`
  → 异常冒泡到瓦库的自动出牌作用域，被我们的 catch 记下。
- **影响**：本次自动出牌 pass 中断；但 L9962 起看门狗已 `重新进入全量出牌模式 round=2` ——
  **自愈、未软锁**，整局 3 个回合仅 1 次。
- **决策（2026-09-11 用户拍板「先不管它」）**：**暂不改代码、也不降级日志**，避免掩盖真实的中场中断。
- **将来若要处理，可选路线**：① 归类为「必定自愈的可恢复游戏侧异常」→ 降到 INFO + 干净重启，
  但**保留计数**不丢信息；② 深挖上下文漂移：同局另有 **3 次**
  `检测到手动出牌上下文漂移，已强制校正: 327 -> 326, source=card-enqueue-manual-play`，
  怀疑 orb 归属可能受「上下文短暂钉在瓦库身上」影响 → 顺 `OrbCmd.Channel` 的 `player` 参数来源追。
- **优先级**：低（偶发、自愈、不影响数据）。

> 📦 **§已知项「被取消的动作仍跑完」**（r404 改降噪 ⇒ 关闭）与 **§待做「Progress parse 噪音过滤」**
> （r410 实现 → **r419 整套迁成仓库外私有 mod**）已切出 →
> 同上归档文件末尾「归档（2026-11-29·第一百九十一段）：§动作取消降噪 / §Progress parse 过滤」。
> 现状一句话：前者由 `GameActionCanceledNoiseFilterPatch` 降为 INFO（已关闭）；后者**不在本仓库**，
> 维护去 `D:\Download\pain\ProgressParseNoiseFilter\`（`PPN_DISABLE=1` 关掉，日志前缀 `[ProgressParseNoiseFilter]`）。

---

### 待查-8 第三方「圣主历险记（ShengZhuSts2Mod 1.0.13）」**每次结束回合必抛 NRE ⇒ `turn loop died`**（2026-10-16 判读；**不是我方**，⭐ 待用户复测确认）

- **现象（用户原话）**：「点击结束回合后不会进入敌方回合」（游戏里能看到内置预设是另一回事，见 §r279）。
- **日志**（`logs-archive/godot__20261016-090151__r279.log`）：`Combat #1 / #2 / #4 turn loop died while its combat is in progress … System.NullReferenceException`，
  栈顶固定是 `ShengZhuSts2Mod.…Patches.RabbitTurnEndHookPatch.RestorePlayerHooksAfter(Task, RabbitHookSuppressionState, string)`
  → `RestorePlayerHooksAndClearContextAfter` → `STS2RitsuLib.Utils.HarmonyIl.HarmonyAsyncTaskBridge.After` → `CombatManager.EndPlayerTurnPhaseTwoInternal`。
  **我方帧一个都没有**。
- **排除我们的三条依据**：① 同机 08:55 那份日志（marker r278、59 个 mod）`turn loop died` = **0**；
  09:01 这份多了 3 个 mod —— **圣主历险记 / Ascendants / SilentFX**，`turn loop died` = **3**（每次结束回合一条）；
  ② 第一次死亡在 **Combat #1**，而本局第一次召唤战神在行 15686 之后 ⇒ **没有战神时照样死**；
  ③ 我们仓里**没有**任何补丁挂在全局 `Hook.AfterSideTurnEnd` / `BeforeSideTurnEnd` 上（只有 LexNinja2 那个按它自己模型方法的守卫）。
- **反编译定位**（`ilspycmd` 该 mod 的 dll）：`RestorePlayerHooksAfter` 第一句就是 `state.DeactivatedPlayers.Count`
  ⇒ **`state == null` 时必 NRE**；而整局**一条【卯兔】日志都没有**（它的前缀里会打「临时停用…」）
  ⇒ 即 **它的 Prefix 没跑、只有 Postfix 跑了**（Harmony 经典成因 = 更早注册的某个 prefix 返回 `false` 跳过原方法；
  该修复版 README 自己写着"尚未逐项验证…其他 mod 组合与多人联机场景"）。
- **为什么不进 `compat-mods/`**：这是**它自己**的健壮性缺口（`state` 可能为 null 没防），不是「主 mod ↔ 它」的交互；
  且我们**没法**从外部给它补 `__state`（Harmony 的 `ref` 参数要求类型精确匹配，而它是个私有嵌套类型）。
- **下一步（用户 1 分钟可验）**：游戏内**关掉「圣主历险记」**再打一场 ⇒ 若不再 `turn loop died` = 确认是它（要留这个 mod 就带栈反馈给作者）；
  若关掉后仍复现 ⇒ 回来找我们，按判读流程重跑（先看"我方锚点在不在" + 跨会话对比）。

## 维护性改进 backlog（门禁体系 2026-09-08 之后的那批）

已落地（明细见 `AGENTS.md` §9 门禁表 + `Scripts/Tools/`）：源码隔离 Guard、单元测试门禁、
CLR/PE/Assembly 三层兼容检查、Critical/Optional 补丁分级、`INIT_OK`/`INIT_FAILED` 终态收口 + 统一错误码、
`dll_check` false-green 修复、marker 缺失 FAIL、`log_parser --init-status`、Harmony owner 冲突检查（r88）、
BuildIdentity 增强（r89）、部署槽唯一性检查（r93）、标准化回归验证契约（AGENTS §10）、
`ExpectedPatchTargets` 完整签名（r92）、发布包构建元数据（2026-09-19）、S8 源码编码卫生、
格式存量收口（2026-10-05，口径 = 不把 `dotnet format --verify-no-changes` 加进强制门禁链）。

> 条目状态：① **版本 lane + 根 loader ✅ 已落地（r363）**；② EOL 卫生**未做**；
> ③ 补丁 mod 退场自检 **✅ 关单 2026-10-23（r308~r310）**；④ 启动耗时分段定位 **✅ 定位完成（r312/r313）**。
> ①③④ 的正文（判据 / 逐条核查表 / 逐 mod 耗时表）已切出 →
> 同上归档文件末尾「归档（2026-11-29·第一百九十一段）：§维护性 backlog 的 ①③④」。

1. **版本 lane + 根 loader —— ✅ 已落地（r363）**：现形态 = 仓库根**薄 loader** + `lib\0.111.0|0.114.0\<id>.Payload.dll`
   （仿 HextechRunes / Koishi）；工具 `build_dual.ps1`。⚠ 别用 `#if` 把 0.113 掰回 0.111（r363 弯路，已回滚）。

2. **源码换行符（EOL）卫生检查（2026-10-11 登记）**：`.gitattributes` 声明 `*.cs … working-tree-encoding=UTF-8 eol=lf`，
   且 index 里存的确实是 LF，但**写文件工具默认产 CRLF** ⇒ 工作区跨轮累积（2026-10-11 一次清掉 19 个 `.cs`，
   连同 `tests` / `compat-mods` / `release` 共 67 个文本文件规范化成 LF）。
   根治 = 给 `Scripts/Tools/static_checks.py`（S8 源码编码卫生）加一条"`Scripts/**/*.cs` 等不得含 CRLF"的检查，
   或者**每轮收工顺手规范化一次**。⚠ 两个坑：① 规范化对**提交内容零影响**（`git hash-object --path=<f>` == `HEAD:<f>`），
   但 `git status` 会多列一批 ` M`（stat 缓存噪声，**以 `git diff --name-only` 为准**）；
   ② 规范化会改变 **dll 字节**（本仓库构建不逐字节可复现）⇒ **必须排在最后一次构建之前**，否则要重跑 build + deploy 并订正 sha。

3. **补丁 mod 的「本体已修 ⇒ 退场自检」+ 加载项精简 —— ✅ 关单（r308~r310）**：
   结论表 = `maintenance-docs\补丁mod退场核查.md`；已退场 2 个槽位（`YuWanCardWhiteScarfFix` /
   `OddmeltGaugeCardRenderFix`），仍需保留 8 个；巡检复跑 `python D:\Download\pain\tools\scan_compat_need.py`。
   判据红线不变：**目标消失 ≠ 已修**（改名也会消失）；`HextechBurnVisualFix` 走 `HBV_DISABLE=1` 退场；
   **补丁不挂 ≠ 省加载**（真正省时间只有「禁用/删槽位」与「合并 dll」两件事）。
   剩两件（都不阻塞）：registry 摘两条 obsolete 登记（cosmetic）；真玩 Act4 时再做 P3
   （`EventModel.GameInfoOptions` 走 `LocTable.Keys` 直接枚举、绕过补丁入口 ⇒ 复合 Entry 下会抛 `LocException`）。

4. **启动耗时分段定位 —— ✅ 定位完成（r312 打点 / r313 心跳；2026-10-23 判读），不动代码**：
   112.5 s 里 **我们 773~832 ms（0.7~0.8%）**、init 前 21.4 s、后续 mod 12.2 s、余下 78.1 s
   ⇒ 大头全在第三方与引擎；最大单块 = `Sts2TouhouSakuya` 的 power 图标缺失探测 **25 s**；
   预加载自报仅 7.5 s（"预加载是大头"的先验被数据否掉）。
   复查：`python D:\Download\pain\tools\startup_profile.py --stages`；
   可选尾巴（想省才做）：游戏内禁用 `Sts2TouhouSakuya` 跑 3 次验证能否省 ~25 s；内容 mod 退订是唯一能减注册段的手段。

## ④「瓦库的爹」（遗物 + 三张牌）—— ✅ 全部实机关单（r227~r231，2026-10-07），已随 **v1.45.0** 发版

> 遗物【瓦库的爹】+ 三张 0 费技能牌（【我挡】/【你攻】/【合体】），每场战斗开始发给持牌真人；
> 开关 `vakuuDaddy` **默认关**。逐条机制 / r228~r231 三轮实机结果已切出 →
> 同上归档文件末尾「归档（2026-11-29·第一百九十一段）：§④ 瓦库的爹」。
>
> 🔑 **仍要记住的三条**（改动前必读）：① mod 自定卡一律进 `EventCardPool`（**绝不放无色池**）、
> 入池登记必须**早于游戏初始化**、本地化/自检挂 `LocManager.Initialize` / `ModelDb.Preload` 后置；
> ② 搬牌顺序 = **先 `RemoveFromCurrentPile` → 再 `GiveToAnotherPlayer` → 再 `Add`**
> （`CardModel.Pile` 按 Owner 反查，顺序写反 = 一张牌挂两个牌堆 ⇒ 卡死 + 节点泄漏）；
> ③ 本回合登记（集火 + 合体链接）除回合结束/战斗结束外，还要在**退局枢纽** `OnRunCleanup` 复位一次。
> 详见 skill `references/local-multicontrol-pitfalls.md`（坑 AA 一族）。

---

## 战灵召唤（原 ④「地狱战神」）—— ✅ R1~R13 + Phase 0~5 全部关单（r239~r303），只剩两条待拍板

> 设计口径（D1~D13 拍板附录）在 `maintenance-docs\decision-records\地狱战神-战灵召唤设计方案与可行性分析.md`（#21）§7.1；
> 逐轮落地与实机判读（r239~r303）已切出 → 同上归档文件末尾「归档（2026-11-29·第一百九十一段）：§战灵召唤」。
> **预设战神 v2（档位 × 角色预设）已全部关单**：Phase A（r269）/ B-1·B-2（r273~r274）/ B-3 游戏内导出（r275~r276）/
> 内置预设 **21 套**（r279 十八套 + r357 愚者三档）；构筑器在 `D:\Download\pain\WarGodForge\`，**图片（C-4）用户拍板不做**。
>
> **三条硬约束（改动前必读）**：① 战神只能进 `CombatState`、**不进 `runState.Players`**；
> ② 必须引入"临时席位"名单，否则瓦库不托管、回合不推进（卡死）；③ 战斗 UI 不会自动生成 ——
> 走 `CreatureCmd.Add` 就有立绘/血条，战神全程走 AI 故不需要手牌/能量 UI。

### 待拍板-1 战神平衡：削法待用户给口径（2026-10-31 口径反转）

- 早前"偏脆（接近一次性消耗品）"的说法**已撤回** —— 用户完整测过后口径反转为 **「太强」** ⇒ 要议的是**削弱**方向。
- 可选调法（留档，均未动）：① R10 转移量调小（1/3 或封顶）② 复活更贵/更难 ③ 计数消耗更狠 ④ 召唤整包价上调（先古档）。
- 状态：**本轮不动任何阈值**，等用户给口径。

### 待拍板-2 猪猪（`YuWanCard`）①【我全都要】：限张数待拍板

- 兼容补丁本身已关单（2026-10-24；②【队友帮付】实机通过）。①【我全都要】静态判定**安全**：
  原版 `CardReward.OnSelect` 是 `while(!endSelection)` 循环，我们的自动领取在同一次 `SelectUnsynchronized()`
  里逐轮作答到 `_cards` 取空 ⇒ `GetSelectedCardReward` 返回 `card=null` ⇒ 循环正常收口，**不会卡在等屏**。
- 唯一行为差异 = 瓦库会把这一屏**抓到空**（多选语义本身允许）⇒ **要不要限制张数**待拍板。

### 观察项 海克斯符文补丁：升档 reroll 尚未实机命中

- v1.8.0 起选择顺序 = **稀有度更高者优先**（棱彩 > 金 > 银）→ 同档按抓率 → 并列取最左；
  「升档机会」判据也已补（某槽 reroll 后可达档位高于本屏最高档就 roll 它）。
- **仍未命中**：混合档位下的稀有度优先、金色 reroll / 保底首抽槽的升档 roll。
  用户口径 = **等后面玩的时候测到**，不加强制调试开关。
- 命中时看：`瓦库符文选项有升档机会，自主 reroll: … 当前档=…, 可达档=…` + 作答行 `档位=[…]`；
  一直不出现就先看启动的 `符文稀有度反射面: … 金色reroll=可读`。
- 逐版历史（v1.3.0 抓率统计 / v1.4.x 与 Co-op Bots 并存 + 掉帧 / v1.6.0 自主 roll / v1.7.0 角标）已切出 →
  同上归档文件末尾「归档（2026-11-29·第一百九十一段）：§海克斯符文补丁逐版」。

### 🕐 退场动作（上游自修后，不是现在做）

- 海克斯若自己在 `HextechBurnVisual` 修好骨骼校验 ⇒ 仓库外私有补丁 `D:\Download\pain\HextechBurnVisualFix\`
  设 `HBV_DISABLE=1`（或删槽位）；代码在仓库外，无需改本仓库。

### 残余观察

- **`RemoveSlotAnim`（`BULK_UP` 类"减球槽"）**仍留着 r288 的兜底 —— 战神有球槽后本应正常执行，**待踩到再验**。
- 「发奖前的战后清理」这条路径**仍未走到**（几局都以"退出 run"结束）—— 不是缺陷，退局复位按 r231 口径兜住。

---

## 已关单与归档索引

2026-09-08 ~ 2026-10-06 的全部**已关单段落**（原作者遗留 4 项 Known Issues、已关单的 BUG、
改进项、G0.2-B5、Daily、维护 r160/r162、R3~R5 重构线、瓦库四功能 ①②③、立绘站位对调、
就地复核与过期待办订正）已从本文件切出，统一放在（**仓库外、不进 GitHub**）：

`maintenance-docs\decision-records\archive\TODO-归档（已完成 bug 与功能流水·r96~r226）.md`
（含逐条现象 / 日志实证 / 根因 / 修法 / 门禁 / 验证契约 / 实机结论）

下面这张表**只为让别处的引用仍能按旧 §编号找到落点**（代码注释、`CHANGELOG.md`、
skill 侧 `references/`、各提案里都有 `TODO.md §xxx` 的写法；这些 § 在本文件已不存在）：

- **bug 类**：§BUG-1 / §BUG-2 / §BUG-4~§BUG-7 / §BUG-9~§BUG-13 / §BUG-19 /
  §BUG-20（**两处**：特殊卡牌奖励、结算页结束按钮）/ §BUG-14 / §BUG-21 / §BUG-22 / §BUG-23 / §BUG-27 / §BUG-29~§BUG-33
- **改进类**：§改进-1~§改进-7（§改进-2 含 ⑭~⑳ 逐轮；§改进-7 = BUG-16）/
  §维护性改进 backlog / §决策表缺口 / §另记：逐卡评级草表
- **功能 / 重构类**：§瓦库四功能（§① 净化 / §② 我们联合 / §③ 炼化）/ §立绘站位对调 / §R3 / §R4 / §R5 / §Daily 本地多控
- **其它已定性 / 已收口**：§原作者遗留 4 项 Known Issues（勿重开）/ §r149 /
  §维护：经验固化（r160）/ §维护：防回归门禁（r162）/ §Co-op Bots 4 人上限 / §大厅席位卡按钮 /
  §重瞳 / §就地复核结论 / §过期待办状态订正
- **2026-11-23 切出（第一百八十三段）**：§排期 1~7（七条全部关单）/ §讨论-1（抓牌三档）/
  §讨论-2（商店删牌优先级）/ §逃跑·离场与建筑师（r346~r349）/ §瓦库托管：变化牌处置（r398~r399 收口）/
  §待办 的 `待查-1`·`2`·`4`·`5`·`6`·`7`·`9`·`10`·`11`·`12`·`13`
- **2026-11-29 切出（第一百九十一段 · TODO 大清理）**：§顶部更新流水（r337~r410 共 18 段）/ §候选加法（对照上游 v1.34）/
  §用户点名（r411~r414 六条）/ §更新日 0.113 准备与演练 / §已知项「ActionExecutor Canceled」（r404 降噪关闭）/
  §待做「Progress parse 噪音过滤」（r419 迁成仓库外私有 mod）/ §维护性 backlog 的 ①③④ /
  §④ 瓦库的爹（r227~r231）/ §战灵召唤（r239~r303 逐轮）/ §决策记录跟踪表 #21 的旧长状态行

配套去处：玩家可见的变化 → `CHANGELOG.md`；做法与教训 → skill 侧 `references/`；
逐轮验收流水 → `D:\Download\pain\开发进度记录.md`；R3~R5 逐轮 → `archive\TODO-归档（重构线 R3~R5 逐轮记录·r177~r205）.md`。