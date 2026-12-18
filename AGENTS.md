# AGENTS.md — LocalMultiControl Collaboration Rules

Rules for automated coding agents (and humans) working in this repository. Goal: changes that are stable, verifiable, and easy to roll back.

## 1. Scope & hard constraints

Allowed to modify (everything else needs an explicit ask):

```
Scripts/            mod 源码
tests/              单元测试（可以新增 regression test；修 bug 优先补测试）
*.csproj            项目文件（含依赖与源码隔离规则）
*.json              mod 元数据（DualRoleAdventure.json / mod_manifest.json）
docs/, workshop/    文档与创意工坊素材
AGENTS.md, CHANGELOG.md, README*.md, PLAYER_GUIDE*.md, TODO.md
```

- Decompiled game source is **read-only reference, never compiled, never committed**:
  `src/`（仓库内，若存在）与 `sts2src/`（仓库外，`D:\Download\pain\sts2src\src`）。
  二者都被 `LocalMultiControl.csproj` 的 `<Compile Remove="..."/>` 排除；
  改 csproj 时**不得**删掉这些排除项，新增反编译目录必须同步加排除（见 §9 源码隔离门禁）。
- No destructive git operations (`reset --hard`, force-push, `checkout --` over user changes). Never push to `upstream` (GuyGinat's fork) or the original author's repo; pushes go to `origin` (nanthepsmith-droid's repo). `lanternx` is a read-only reference remote.
- **Do not commit or push unless the user explicitly asks.** Default = leave changes in the working tree.
  When the user does ask, commit per logical change with a clear Chinese message.
- **Work on a dedicated branch, created *before* touching code** (`feat/<topic>`, branched off `master`;
  如 `feat/wakuu-scored-brain`)。一轮改动做完、门禁全绿后再合回 `master` —— **合回前需用户确认**。
  （2026-09-20 维护者要求：「先新建分支再干活」。此前 `feat/personal-recorder`、
  `feat/decision-interface`、`feat/osty-hp-badge` 都是这么走的。）
- 🔁 **动手前先查沉淀的坑（防重复踩坑）**：遇到报 bug / 改公共流程 / 动 UI 或归属之前，先按**症状或模块关键词**
  grep `<home>\.codebuddy\skills\dualroleadventure-development\references\坑索引（症状→坑）.md`，
  没命中再 grep 该目录 `references\*.md` 的 `## 坑` 标题；命中就**先读对应条目**再改。
  改完 / 关单时把新坑写回 `references/`（或本文件）并**在该索引补一行**（见 §8.2 第 5 件）。
- ⚠ **`git status` 在本仓库会误报**（`.gitattributes` 里的 `working-tree-encoding=UTF-8` + `eol=lf`
  造成的 stat 缓存噪声）：一次检查里它列出了 19 个**内容与 HEAD 完全一致**的文件（`git diff` 为空、
  `git update-index --really-refresh` 也不清）。**判断"到底改了什么"请用
  `git diff HEAD --stat`**（或 `git hash-object -- <file>` 与 `git rev-parse HEAD:<file>` 对比），
  不要只看 `git status`，否则会以为有人在并行改代码。
- 🚫 **Never hijack the game's official multiplayer entries** (Standard / Daily / Custom). The mod may only add
  **its own** entries (injected cards/buttons + dedicated `Entry` methods) and must keep vanilla behaviour intact;
  it must also **clean its session state up when leaving a lobby page** (otherwise mod UI leaks into official
  lobby screens and the official host can inherit a rebound `LocalContext.NetId` / stale loopback net service).
  规则模板、症状表、验证锚点见 `maintenance-docs/references/official-entry-coexistence.md`；
  离线防回归门禁 = `Scripts/Tools/static_checks.py` 的 **S9 官方入口劫持检查**。
- 🚫 **大厅访问点必须判空**：每日 / 自定义页的大厅（`NDailyRunScreen._lobby` / `NCustomRunScreen.Lobby`）在
  「未建厅 / 已被清理 / **还在异步建**（每日页先 `await` 时间服务器）」时**就是 null**，而这些访问点大多挂在
  `_Process` 上每帧跑 —— 裸访问 = 每帧 `NullReferenceException`（日志被淹、真异常看不见）。
  一律写 `screen.Lobby?.NetService`（或先用 `is not StartRunLobby x` 把 null 过滤掉），本地变量声明成
  `StartRunLobby? x`；会话守卫的「页面判据」必须是 `IsInsideTree() **&& Visible**`（`NSubmenuStack.Pop` 只隐藏不出树）。
  症状、模板与同族坑见 `maintenance-docs/references/local-multicontrol-pitfalls.md` 坑 I；
  离线防回归门禁 = **S10 大厅访问点判空检查**。
- 🧱 **架构边界四条硬规则**（2026-09-27 起；背景与证据见
  `maintenance-docs/decision-records/archive/runtime架构分层重构评估.md`，R0~R5 已全部收口、2026-10-19 归档）：
  目的是**停止"加护栏"式维护**，改为"收敛入口 + 结构约束"：
  1. **身份只能问 Seat**：谁在操作 / 某座位是谁 / 某玩家是不是我们的 —— 一律走身份入口
     （现有 `TryGetForegroundPlayer()`，R3 落的 `SeatRegistry` 收编）；**新代码禁止裸写 `NetId ==` / `NetId !=`**
     （现存 40 处 / 30 文件，R3 逐批收编）。
  2. **`PureLogic/` 只放纯逻辑**：不得引用 Godot 与游戏运行时类型（当前 0 个 `using Godot`，保持住）。
  3. **Patch 只做「翻译 + 转发」**：把游戏回调转成领域调用，**判定不写在补丁里**（判定进 `PureLogic` 或 Seat）。
  4. **新护栏优先"唯一入口 + 编译器"，扫描器只做棘轮**：不再用新增 S 项承担架构职责；
     S 项只在「编译器管不到 + 真的会出事故」时补，且必须写明失效判据。
- Language: **Chinese** for all new code comments, commits, logs, and documentation. Original Chinese documents are preserved under `docs/archive/`.

## 2. Build, format, deploy

> 本机环境：Windows + **PowerShell 7（pwsh）为默认 shell**（opencode 标注 `Shell: pwsh`），另装有 git bash，
> 但仓库内脚本与命令一律以 **pwsh** 为准（`.ps1` 用 pwsh 跑，内嵌 shell 命令按 pwsh 语法写）。
> `bash`/`git bash` 仅当你明确要求时才用，不用于构建/部署链。

Run from the repo root:

```bash
dotnet restore LocalMultiControl.csproj
dotnet build LocalMultiControl.csproj -c Debug     # or -c Release for shipping
dotnet format LocalMultiControl.csproj --verify-no-changes
```

Then the gates that must pass before any deploy (see §9 for the full list):

```bash
python Scripts/Tools/static_checks.py --repo .                             # 离线静态 10 项（不需要游戏安装）
python Scripts/Tools/clr_compat_check.py --mod-dll DualRoleAdventure.dll   # PE/CLR/ABI 结构校验
dotnet test tests/LocalMultiControl.Tests/LocalMultiControl.Tests.csproj   # 纯逻辑 + 程序集 ABI
```

**所有门禁脚本都随仓库走**（`Scripts/Tools/`）：2026-09-16 把 `dll_check.py`（门禁 6）与
`log_parser.py`（门禁 9）从仓库外的 `..\tools\` 迁入，因此 `git clone` 后门禁链是自包含的。
只有「不随仓库」的交互式/LLM 工具才留在仓库外的 `..\tools\`（见 §9 Notes）。

`Scripts/Tools/thirdparty_patch_overlap.py` 是**按需工具、不在门禁链**（它要读仓库外的第三方源码目录，
自包含性不成立）：按「双方 Harmony 声明的目标」交叉出与某个第三方 mod 的**同方法补丁叠加点**，
用于 Co-op Bots 这类版本锁定依赖的回归与更新对账（用法与逐条判据见
`maintenance-docs/decision-records/Co-op_Bots联机队友兼容可行性分析.md` §R2）。

`Scripts/Tools/scan_slot_index_consumers.py`（r264）扫 `sts2src` 里**所有**按
`IPlayerCollection.GetPlayerSlotIndex` 消费的调用点（它对我们**不在 `runState.Players`** 的临时席位恒返回
`-1` ⇒ 凡是不判 -1 就直接索引的原版代码都会越界；2026-10-11 就是这么把 `turn loop` 打死的，见
references AE-24）。分类 `INDEXED/GUARDED/REVIEW` + 可达性（战斗内/战斗外）+ 与仓库内基线
`Scripts/Tools/baselines/slot_index_consumers.baseline.txt` 比对 ⇒ 也是**按需/半自动**工具（要读
`sts2src`，缺则 SKIP），但已挂进 `preflight` 的 **G2b**（基线外新增"当索引用 + 战神可能在场"⇒ FAIL）。
基线刷新：`python Scripts/Tools/scan_slot_index_consumers.py --repo . --update-baseline`（先人审新增明细）。

`Scripts/Tools/clean_unknown_model_entries.py`（r407）是**按需维护工具、不在门禁链**：游戏 0.114 起
`ProgressSaveManager.LoadProgress` 会对存档里"当前认不出的 ModelId"逐条打 `Progress parse: ValidationError`
（一局实测 7009 条，来源是已卸载 mod 留下的 `discovered_*` / `*_stats` 残留）。工具**按日志里游戏自己报的
Unknown ModelId** 清理 `progress.save` —— 默认只打印计划，`--apply` 才写且**写前自动备份**（`progress.save.bak-<时间戳>`）。
用法见脚本头部；跨 profile 默认扫 `%APPDATA%\SlayTheSpire2\steam\*\*\saves\progress.save`。

`Scripts/Tools/build_all_mods.ps1` runs build → tests → clr_compat_check → deploy → SHA256 in one shot.
**One command for the whole gate chain**: `.\Scripts\Tools\preflight.ps1 [-Build] [-Deploy] [-WithLogs] [-Lint]`
（静态层默认秒级；`-Deploy` 才碰游戏槽位）。
**Deployment scripts must never bypass the gates** — do not hand-roll a copy step to "save time".

The mod set is **dynamic** — never hand-maintain a repo list in the script:

- 默认**自动发现**：`D:\Download\pain` 下任何含 `*.csproj` 的目录就是一个 mod 仓库，
  **外加本仓库内 `compat-mods\<ModName>\`**（2026-10-05 起：独立补丁 mod 收进主仓库托管，同仓托管但独立
  csproj / dll / 槽位；2026-10-07 已迁入 3 个：`HextechRunesLocalCoopFix` / `NinjaSlayerBossGreetingFix` /
  `PreloadStallGuard`；决策、名单判据与分发口径见 `maintenance-docs/decision-records/archive/补丁mod收进主仓库compat-mods.md`），
  产物名取 csproj 的 `<AssemblyName>`，槽位默认同名。**新增 mod 只需建仓库/建目录，不用改脚本。**
- ⚠ `compat-mods/**` 在 `LocalMultiControl.csproj` 里有**显式 `<Compile Remove>`**：Godot SDK 默认 `**/*.cs`
  通配，不加排除会把补丁 mod 的源码编进主 dll（源码隔离 Guard 的正则只拦 `src|sts2src|decompiled`）。
  改 csproj 时不要删这两行（校验法：构建日志里「参与编译的 .cs 数量」不变 + 主 dll 里 grep 不到补丁 mod 的类型名）。
- 例外写在 `Scripts/Tools/mod_registry.json`：`enabled=false` 停用已废弃的 mod（官方已修复的那种）、
  `slot`/`dll` 覆盖槽位名、`note` 备注。
- 常用：`-List` 看全部 mod 的启用/部署/一致状态；`-Only <name>` 只处理指定 mod。
- 注意：**「禁用」有两套含义，别混**。`mod_registry.json` 的 `enabled` 只表示**要不要构建/部署**；
  **游戏是否加载某个槽位**由**游戏内** mod 列表决定（`settings.save` 的 `mod_settings.mod_list[].is_enabled`）。
  实测（2026-10-05，r207 日志：58 个 `Finished mod initialization for …` 与游戏内开关集合**完全对应**）：
  禁用的槽位**不会**被加载，槽位里残留的 dll 只是垃圾 ⇒ 确认不需要后删掉它，让 `mods\` 保持「一槽一版本」。
  ⚠ 反过来也要小心：**`mods\` 下可能有本仓库没有源码的槽位**（实测 `dualroleadventureold` = 我们的旧版产物，
  没有 csproj ⇒ 自动发现看不见它）。清理前先用上面的日志法确认它到底加不加载。
  新 mod 槽位缺 `*.json` 也会 WARN（游戏不会把它识别为 mod）。
- 脚本每次运行（含 `-List` / `-CheckOnly`）都会扫 `mods\` 并 WARN「**本仓库不认识的槽位**」= **孤儿槽位**：
  目录里有 dll，但本仓库没有对应源码/仓库（自动发现与 `-Only` 都碰不到它）。`-Only` 过滤**之前**扫描，
  所以不会把没选中的已知槽位误判成孤儿。2026-10-05 就是靠这条口径发现 `dualroleadventureold` 的。

- The build copies the DLL to the repo root: `DualRoleAdventure.dll`. **Always deploy/ship the root artifact**, not `.godot/mono/temp/...`.
- Deploy = copy **only** `DualRoleAdventure.dll` into the slot folder (`<game>\mods\<slot>\`); the dll filename
  must equal the slot's json `id`（见 §9 门禁 10）。**不要把仓库根的 `DualRoleAdventure.json` 一起拷进已有槽位** ——
  本机槽位用的是改名后的 `DualRoleAdventurefixed.json`（id `DualRoleAdventurefixed`），拷进去会让同一目录出现
  两个不同 id 的 json ⇒ 游戏重复加载同一个 mod。维护者一键路径：`Scripts/Tools/build_all_mods.ps1`
  （构建 → 单测 → CLR 兼容 → 部署 → 字节校验）；只部署用 `..\tools\deploy_dll.ps1`。
  No pck export — this is a dll-only mod.（旧的 `copy_pck_to_game.ps1` 已删除，它会连带拷 json，见上。）
- If the copy fails with *permission denied*, the game is running and holds the DLL lock; retry after it closes.

### Dual-version packaging（正式版 0.111.x / beta 0.115.x，2026-11-17 起；0.115.0 自 2026-12-11 r460 起）

- 形态 = **薄 loader + 每个分支一份完整载荷**（与生态里内容 mod 一致：HextechRunes / Koishi 都是 `lib\<版本>\` 多份 dll）：
  ```
  <slot>\<id>.dll                        ← loader（工程 `Loader\`，唯一被游戏加载的程序集）
  <slot>\lib\0.111.0\<id>.Payload.dll    ← 由 `stable/0.111` 代码线构建（git 1824cb5，支持 0.111 的最后代码点）
  <slot>\lib\0.115.0\<id>.Payload.dll    ← 由 master（beta 线）构建（2026-12-11 起，此前是 0.114.0）
  ```
- 主工程（= beta 载荷）**必须对着 beta 程序集编**（切到正式版后默认 `Sts2Dir` 是 0.111 ⇒ 编不过）：
  `build_all_mods.ps1` 自动设 `$env:STS2_DIR=<MainBetaGameDir>`；手动构建时自己设。
- **不要再把载荷直接盖成槽位 dll**（那会覆盖 loader）。日常部署走 `Scripts/Tools/build_dual.ps1 -Deploy`
  （`build_all_mods` 的主 mod 部署段已接过去）。
  ⚠ **发版出包后例外**：`release_build.ps1` 之后**不要**再跑 `build_dual -Deploy`（它会清空 dist 并重编 stable 载荷，
  构建不逐字节可复现）⇒ 从 `dist\DualRoleAdventure\` 手工复制到槽位、删旧版本 `lib\`，再跑
  `dll_check.py --deployed --marker <beta> --marker <stable> --expect-deployed`。
- 0.111 那份**从 `stable/0.111` 长出来**，不要用 `#if` 把 beta 代码掰回去（踩过，见
  `pain\maintenance-docs\双版本兼容差异表（0.111↔0.113）.md` §4）。
- loader 只允许用两版共有 API（`Log` / `ModManager.AssociateAssemblyWithMod` / `ReleaseInfoManager` / `ModInitializerAttribute`）。
- compat-mods 仍是单份 dll：对着 beta 编、运行期差异用反射桥接（例 `MerchantPurchaseBridge`）。

## 3. Runtime verification

- Log file: `%APPDATA%\SlayTheSpire2\logs\godot.log`.
- Log via `Log.Info` with the unified prefix `[LocalMultiControl]` (`Log.Debug` is invisible by default). Add logs for anything you fix.
- Startup logs a machine-readable anchor sequence (human-readable Chinese lines are kept alongside):

  ```
  [LocalMultiControl] INIT_BEGIN
  [LocalMultiControl] BUILD_ID   ...      # BuildMarker
  [LocalMultiControl] BUILD_IDENTITY ...  # commit=<git> state=clean|dirty built=<UTC>
  [LocalMultiControl] GAME_ID    ...      # 游戏版本 + 进程架构
  [LocalMultiControl] COMPAT_RESULT PASS|WARN|FAIL ...
  [LocalMultiControl] PATCH_RESULT <n>/<n> critical=... optional_missing=...
  [LocalMultiControl] INIT_OK            # 只有成功才会出现
  [LocalMultiControl] INIT_FAILED        # 只有失败才会出现，随后 mod 抛异常（游戏侧标记 MOD_ERROR.ASSEMBLY_LOAD）
  ```

  **Never grep `Mod 初始化完成` to decide health**: on failure that line is *not* printed.
  `INIT_OK` 与 `INIT_FAILED` 互斥，是唯一终态判据（`Scripts/Tools/log_parser.py --init-status` 会直接给出）。
- Harmony 异常只会被 catch 并计入致命清单，不会中断流程；真正决定是否失败的是上面的终态行。
- Automated unit tests exist for pure logic & metadata: `tests/LocalMultiControl.Tests/` (NUnit,
  net9.0; covers the PureLogic layer, picking strategies, potion rule tables, patch-domain grouping).
  Run them with `dotnet test tests/LocalMultiControl.Tests/LocalMultiControl.Tests.csproj`
  (also enforced as a deploy gate by `build_all_mods.ps1`). **Build / test / CLR-ABI / deploy cannot run in
  hosted CI** — they need the game's `sts2.dll`, `0Harmony.dll`, `Steamworks.NET.dll`, `GodotSharp.dll`
  from the local install (proprietary, never uploaded). The only CI is the offline static tier
  (`Scripts/Tools/static_checks.py` via `.github/workflows/static-checks.yml`); everything else stays local.
  They reference the game assemblies but do **not** exercise live Godot/Harmony behavior.
- Everything tests cannot cover (Harmony patches in the running game: combat UI, reward attribution,
  event flows, foreground switching) is still verified by the maintainer playtesting. Provide focused,
  step-by-step test scripts and read the log after each round.

## 4. Harmony & domain conventions

- Prefer `Postfix` for added behavior, `Prefix` for guards; keep hot-path patches lightweight (no heavy reflection or allocation per frame).
- Control-switch and choice-submission paths must be **idempotent** — repeated triggers must not corrupt ordering or state.
- Never let local mirror/UI state pollute the authoritative game state (run state, piles, synchronizers).
- Patch naming: `PrefixXxx` / `PostfixXxx`; file per game type/scene under `Scripts/Patch/`.

## 5. Game-patch adaptation playbook

**更新日顺序（一条命令当台账，别跳步）**：

```
# 0) 更新**前**（越早越好）：记基线 + 归档旧 sts2.dll/0Harmony/GodotSharp + 备份存档 zip
.\Scripts\Tools\game_update_prep.ps1 -Snapshot

# 1) 更新后立刻对账（版本/哈希/Harmony/GodotSharp 是否变、补丁目标是否还在、字符串目标 STALE 数）
.\Scripts\Tools\game_update_prep.ps1 -Verify        # 此时 sts2src 还是旧版，脚本会标注"仅供参考"
.\Scripts\Tools\regenerate_src.ps1                  # 2) 重生成反编译源（几分钟）
.\Scripts\Tools\game_update_prep.ps1 -Verify        # 3) 再跑一次，字符串核对才准
dotnet build LocalMultiControl.csproj -c Release    # 4) 编译错误 = 成员改名/被删
.\Scripts\Tools\preflight.ps1 -Deploy                # 5) 全套门禁 + 部署 + 字节校验
```

- 为什么先 `-Snapshot`：没有基线时，"目标消失"到底是游戏改的还是我们上一轮改坏的**无法归因**；
  `Scripts/Tools/baselines/game-version-baseline.json` 要**随提交进 git**（更新前那笔）。
- 旧 dll 归档在 `D:\Download\pain\game-archives\<version>\`（仓库外、不进 git）：需要 diff 新旧反编译树时
  拿它再跑一次 ilspycmd 即可。存档 zip 也在同目录（历史上更新/关内容 mod 曾把存档改名成 `*.VAL.corrupt`）。
  手工归档时**必须**照游戏布局再放一份 `data_sts2_windows_x86_64\sts2.dll`（`-Snapshot` 现已自动做）——
  只拷根目录会让 `build_dual.ps1` 报 5383 个 CS0246（2026-12-11 踩过）。
- 版本号**只认 `<game>\release_info.json`**（`sts2.dll` 的 AssemblyVersion 恒为 `0.1.0.0`）。
- 本机 ilspycmd 现为 **11.0.0.9375**（脚本 `-InstallIlspy` 的默认版本是 9.1.0.7988）；反编译失败时先换版本试。
- 第三方 / `compat-mods` 侧：更新后开局跑一局，用
  `python Scripts\Tools\log_parser.py <godot.log> --init-status` 确认主 mod 与各 compat 都是 `INIT_OK`
  （第三方自身不适配 0.112 **不在我们修复范围内**；我们只需要确认"我们的补丁没被上游改动搞失效"）。

When the game updates and the mod breaks:

1. Regenerate the decompiled reference source in one command
   (`Scripts/Tools/regenerate_src.ps1`: prints `<game>\release_info.json`, decompiles `sts2.dll`
   with ilspycmd, overwrites `sts2src\src`, and prints a before/after diff):
   ```
   # PowerShell, from the repo root
   .\Scripts\Tools\regenerate_src.ps1                # -CheckOnly to skip decompile; -InstallIlspy to auto-install
   ```
   Manual equivalent (only if ilspycmd must be run by hand):
   ```bash
   dotnet tool install -g ilspycmd --version 9.1.0.7988   # newer majors may fail to install
   ilspycmd -p --nested-directories -o ~/sts2-src "<game>/data_sts2_windows_x86_64/sts2.dll"
   cp -r ~/sts2-src/MegaCrit/Sts2/. src/
   ```
2. Build; fix compile errors using the decompiled source as ground truth (compile errors = renamed/removed members).
3. Validate every **string-based** target with `Scripts/Tools/check_string_targets.py` — Harmony
   `[HarmonyPatch(typeof(X), "str")]`, `AccessTools.*`, and reflection `GetMethod("...")` all fail at
   runtime, not compile time. The tool exits non-zero when a target went stale:
   ```
   python Scripts\Tools\check_string_targets.py --repo .   # --json for CI; exit 1 = stale
   ```
   Legacy fallbacks (new-name-first with old-name reflection fallback) are reported as
   `LEGACY-FALLBACK` and do not fail the run — keep that pattern when fixing breakages (see
   `InvokeBeginRunIfAllPlayersReady` in `Scripts/Patch/LoadRunLobbyPatch.cs`).
4. Fix pattern: call the **new** member name first, with a reflection fallback to the old name.
5. Record every fixed breakage in `CHANGELOG.md`.

## 6. Code style

- `using` order: system → third-party → project namespaces; remove unused.
- File-scoped namespaces: `namespace LocalMultiControl.Scripts.Patch;`
- Types/methods/properties `PascalCase`; locals/params `camelCase`; private fields `_camelCase`.
- Explicit types over `var`; `<Nullable>enable</Nullable>` — handle null branches.
- Custom Godot node subclasses must be `partial` (source generators).

## 7. Release flow

> 2026-08-21：当前维护者**不计划上传创意工坊**，发布以 GitHub Releases 为准；第 3–4 步仅作参考保留。

1. Bump the version: `DualRoleAdventure.json` (`x.y.z` semver — the game warns on non-semver), `mod_manifest.json`, Workshop title `Vx.xx`, `Entry.cs` build marker.
2. Update `CHANGELOG.md` (cut a dated release section) and `PLAYER_GUIDE.md` if player-facing behavior changed.
3. `dotnet build -c Release`; copy `DualRoleAdventure.dll` + `DualRoleAdventure.json` into `workshop/content/`.
4. Update `workshop/steamcmd_item_fork.vdf` (`changenote`; `publishedfileid` stays once assigned). The **maintainer** runs the SteamCMD upload — it needs their Steam login.
5. Commit, push to `origin`, optionally create a GitHub release —— 一条命令搞定（版本三处同步 + marker +
   构建门禁 + zip + SHA + tag + gh release）：`.\Scripts\Tools\release_build.ps1 -Version x.y.z -PublishGitHub -PushGit`
   （原 `BuildRelease.ps1` 已于 2026-09-16 并入本脚本，不再单独存在）。
   发布 zip 内附 **`build-info.json`**（源码 commit + 依赖锁定：toolchain 与 `sts2.dll` /
   `0Harmony.dll` / `Steamworks.NET.dll` / `GodotSharp.dll` 的版本与 SHA256），2026-09-19 起生效。
6. Never touch the original author's Workshop item (3747538947).

## 8. Documentation map

- `README.md` — project front door; `PLAYER_GUIDE.md` — player-facing usage; `CHANGELOG.md` — history; `TODO.md` — open issues.
- `docs/architecture.md`, `docs/console-commands.md`, `docs/design/*` — developer docs.
- `docs/archive/*.zh.md` — original Chinese documents, preserved verbatim; do not edit them.
- **`PLAYER_GUIDE.md` / `PLAYER_GUIDE.zh-CN.md` 只写"当前版本怎么用"**（2026-10-24 起）：**不标版本号、
  不写「vX 新增 / vX 修复」**，也不留"哪个版本修了什么"的段落 —— 玩家想知道版本变化会去看 `CHANGELOG.md`。
  内容**按功能分节**，同一功能的新旧说明合并成一段现状描述；修复类流水只进 `CHANGELOG.md`。

### 8.1 文档职责与单一事实源（2026-09-25 起）

| 层 | 文档 | 只管什么 |
|---|---|---|
| 操作规矩 | `AGENTS.md`（本文件） | 硬规矩 / 门禁 / 提交纪律 |
| 经验集 | `<home>\.codebuddy\skills\dualroleadventure-development\SKILL.md` + `references/` | 稳定做法与坑、场景路由（**不写日期戳现状**）；**动手前先查** `references/坑索引（症状→坑）.md` |
| 工作项 | 仓库 `TODO.md`（含 §「决策记录跟踪表」） | 待做 → 做到哪 → 关单；**工作项状态的唯一事实源**。⚠ **只放主 mod 自身的事**（`Scripts/` / `compat-mods/` / 门禁 / 发布）——本文件随仓库公开 |
| 工作项（私有/本机） | `D:\Download\pain\TODO-项目.md`（**仓库外**） | 第四幕协调器（私有实现）、本地私有补丁、开发环境与工具链、不公开的提案（2026-10-24 拆分；理由 = 公开仓库里混入私有事项让人摸不着头脑） |
| 提案索引 | `D:\Download\pain\maintenance-docs\decision-records\README.md` | 全部提案/方案的清单、定位与状态（**状态类事实的单一来源**）；提案正文里的旧「待拍板/未动工」字样不再作为判据 |
| **现状** | `D:\Download\pain\开发进度记录.md`（**顶部最新「🔚 本轮收工」块**） | 分支 / marker / 未推送提交数 / 版本 / 部署位 —— **现状唯一事实源**；历史收工块与逐轮记录已归档到 `decision-records/archive/`。**别在别处再写一份现状**（2026-10-04 收敛） |
| 盘点 | `D:\Download\pain\maintenance-docs\维护现状分析.md` | 结构性全貌（工具链 / mod 集合 / 游戏侧资料 / 缺口），**不定期刷新、不记现状**（会漂移，**不作判据**） |

**同步纪律**（新提案当天就要做，别攒）：

1. 新 proposal 落进 `maintenance-docs\decision-records\`（`maintenance-docs\` 无 git，不进仓库）
   → 当天在 `decision-records\README.md` **登记一行**（定位 / 登记日期 / 状态）；
2. 同时在 `TODO.md` §「决策记录跟踪表」**挂条目**（或明确写「仅调研，不排期」）—— **登记 ≠ 排期、≠ 承诺动工**；
   **私有 / 不公开的提案**（如第四幕协调器）改挂仓库外 `D:\Download\pain\TODO-项目.md`，**不进仓库 `TODO.md`**；
3. 状态变化（拍板 / 动工 / 关单 / 不做）**只改上面两处的那一行**，不要往提案正文追加状态；
4. `SKILL.md` 只在「做法 / 坑」本身变化时才改；**日期戳现状（分支、部署位 marker、未推送提交数、单测条数）
   只进 `D:\Download\pain\开发进度记录.md` 顶部最新「🔚 本轮收工」块**（现状唯一事实源），
   **不进 SKILL.md、也不进 `维护现状分析.md`**（后者只在版本发布 / 维护里程碑做结构性盘点）。
5. **经验 / 根因链 / 日志实证 / 复测契约 → `references/`（或 SKILL 的坑），不进 `TODO.md`**：
   `TODO.md` 是**面向外的"接下来做什么"**（待做 → 做到哪 → 关单），不写全案复盘长块、不贴日志证据链。
   关单后的 bug 记录去处 = `CHANGELOG.md`（玩家可见）＋ `references/` 对应坑（做法/教训）＋
   `D:\Download\pain\开发进度记录.md`（逐轮记录）；**已收口的重构线逐轮流水**（含当时验证契约）另挪到
   `maintenance-docs\decision-records\archive\`，`TODO.md` 原位只留摘要 + 归档指针。
   **已关单的 bug / 功能段落**走同一处置（2026-10-07 起）：切到
   `maintenance-docs\decision-records\archive\TODO-归档（已完成 bug 与功能流水·r96~r226）.md`，
   `TODO.md` 原位只留「已关单与归档索引」（保留旧 §编号 → 归档的映射，让代码注释 / CHANGELOG / references
   里的 `TODO.md §xxx` 引用仍能按编号找到落点）。
6. **现状只写一次（2026-10-04 收敛）**：分支 / marker / 未推送数 / 版本只在上面第 4 条那一处写；
   其他文档（`维护现状分析.md`、memory、`TODO.md` 段首）要提就**指向它**，不复制第二份 ——
   此前四处各写一份，每轮收工要写 4 遍，且必然漂移。

### 8.2 用户说「收工」时做什么（五件套，2026-10-24 起；2026-11-10 补上 CHANGELOG）

**循环期间不做**（改代码 → 构建 → 回报，别顺手写文档，否则卡活且结论反复时要回改）；
**用户说「收工」时一次性做完五件**：

1. `D:\Download\pain\开发进度记录.md` 顶部**新收工块**（现状唯一事实源）；
2. 把**最旧那段**收工块切到 `maintenance-docs\decision-records\archive\`，原位留一行 📦 索引
   （本文件只留最近 3 段）；
3. **`CHANGELOG.md` 的 `[Unreleased]` 补这一轮的玩家可见变化**（按功能分组、写清锚点/开关/影响面）——
   **别攒到发版前补**（2026-11-10 用户明确要求：那时要回翻十几轮提交才能想起玩家看到的是什么）；
   纯内部改动（工具 / 门禁 / 基线 / 重构）**不写**，在收工块里注明"零玩法改动"即可；
4. `TODO.md` 状态回写（做完的打勾压行、未覆盖场景留一行、已关单段落按 §8.1 第 5 条切归档）；
5. skill `references/` / `AGENTS.md` 沉淀 + memory（坑、教训、口径变化）；
   新增坑 / 教训同时**在 `references\坑索引（症状→坑）.md` 登记一行**（症状关键词 → 坑编号）。

例外：**诊断锚点 / 代码注释 / 补丁自身 README** 属于代码，照常随时写。

## 9. Hard gates (run before every deploy)

The goal is a single verdict, not a pile of logs. Every gate below must report PASS;
WARN is tolerated only where marked.

| # | 门禁 | 命令 | 失败后果 |
|---|---|---|---|
| 1 | 构建（0 警告 0 错误） | `dotnet build LocalMultiControl.csproj -c Release` | 禁止部署 |
| 2 | 源码隔离 | `LocalMultiControl.csproj` 的 `<Compile Remove="src/**" />` / `sts2src/**`；构建日志不得出现反编译游戏源码 | 禁止部署（体积膨胀 / 类型冲突） |
| 3 | 单元测试 | `dotnet test tests/.../LocalMultiControl.Tests.csproj` | 禁止部署（由 `build_all_mods.ps1` 强制） |
| 4 | CLR/PE 结构 | `python Scripts/Tools/clr_compat_check.py --mod-dll DualRoleAdventure.dll` | 禁止部署（截断 DLL / 非托管 DLL / 架构不符 / 运行时版本不符） |
| 5 | Assembly ABI | 同上（对比 mod 引用的 sts2 与游戏目录实际 sts2 的名称+版本+PublicKeyToken） | 禁止部署（版本漂移） |
| 6 | 部署字节校验 | `python Scripts/Tools/dll_check.py --deployed --marker <marker> --expect-deployed` | 退出码非 0 即失败；**缺文件 = FAIL，不允许“跳过即绿”** |
| 7 | marker 身份 | `deploy_dll.ps1` 解析 marker，缺失/畸形 = FAIL | 无法证明产物身份 |
| 8 | Critical 补丁 | 运行期 `PATCH_RESULT`：Critical 缺失 → `INIT_FAILED` + 抛异常 | mod 在主菜单报红 |
| 9 | 初始化终态 | `python Scripts/Tools/log_parser.py <log> --init-status` → `INIT_STATUS=OK` | `FAILED` 即为不可用构建 |
| 10 | 部署槽位身份 | `build_all_mods.ps1`（`-List` / 部署 / `-CheckOnly` 都会跑 `Test-SlotIdentity`） | 禁止部署（槽位 json id 与部署 dll 不同名 = 加载不到/加载错 dll） |

Notes:

- Gate 4/5 的期望值（TargetFramework、游戏目录）来自**单一来源**：`--game-dir` 参数 → 环境变量
  `STS2_DIR` → csproj `<Sts2Dir>` → 默认路径；期望 TFM 由 `--expect-tfm` 给出，默认 `net9.0`。
  不要在多个文件里各写一份 `net9.0` / `D:\SteamLibrary\...`。
- Gate 8 的 Critical 清单在 `Scripts/Entry.cs`（`CriticalPatchTargets`）；可选目标缺失只报 WARN。
  清单必须写**完整类型名**（`Namespace.Type.Method`，重载写 `.../参数个数`），
  由 `tests/.../ExpectedPatchTargetsTests.cs` 拿 sts2.dll 元数据逐条核对——**改清单前先跑单测**，
  写错会在实机误报 Critical 缺失并让 mod 报红。
- 从 dll 里抠字符串（marker 等）的脚本必须扫 **UTF-16 的两种字节对齐**（#US 堆起始偏移可能为奇数），
  否则会假阴性；`dll_check.py` 与 `deploy_dll.ps1` 都已按此实现（r92 修复）。
- 可选第三方依赖（Koishi / SkadaHelper 等）加载失败**永远只是 WARN**，不得判为致命。
- **离线静态层（唯一能在托管 CI 上跑的门禁）**：`python Scripts/Tools/static_checks.py --repo .`
  —— 产物/反编译源码入库、`.ps1` 编码（含中文必须 UTF-8 BOM）、三处元数据 `version` 一致、
  补丁类级 `[HarmonyPatch]`（`patch_coverage` 口径，方法级-only 必须为 0）、csproj 源码隔离、
  `Entry.cs` `BuildMarker`、**运行期目标基线比对**、**源码编码/换行卫生（S8：非法 UTF-8 / GBK 误解码乱码 /
  `.gitattributes` 声明 `eol=lf` 的文件不得有 CRLF）**。
  S8 判 FAIL 时跑 `python Scripts/Tools/normalize_eol.py --repo .` 一键规范化（`--dry-run` 只看不改）；
  ⚠ 换行变化会改变 dll 字节 ⇒ 规范化要排在**最后一次构建之前**。
  由 `.github/workflows/static-checks.yml` 在 push / PR 上执行。
  **门禁 1~5/7/10 需要本机游戏安装，不要指望 CI 跑它们。**
- **改动过运行期目标（补丁类 / 字符串与反射目标）后**：静态层会打 WARN 并列出"新增/消失"明细 ——
  人审确认无误再 `python Scripts/Tools/static_checks.py --repo . --update-baseline` 刷新基线
  （`Scripts/Tools/baselines/targets.baseline.txt`）并随改动一起提交；**基线缺失 = FAIL**。
  这条是"游戏更新把某目标改没了 / 不小心改了目标字符串"在**没有游戏安装的 CI 上**唯一的暴露点。

## 10. Fix verification contract

> 每次修 bug 或加功能，交付必须带一份「验证契约」，格式固定、字段齐全。
> 目标是让复现/验证可机械执行，而不是「帮我试试看还坏不坏」。

```
BUG / 改动:
EXPECTED:           期望行为（一句话，能用日志锚点表达的写锚点）
SETUP:              前置（存档/角色/进第几幕/开不开什么 mod）
ACTION:             操作步骤（1. 2. 3.）
OBSERVE:            执行后看什么（游戏画面 + 日志位置）
PASS CONDITION:     通过 = 什么现象 + 什么日志锚点
FAIL CONDITION:      失败 = 什么现象 + 什么日志锚点
LOG ANCHORS:        相关固定 token（INIT_OK / PATCH_RESULT / SELECT_OWNER 等）
```

Example（炉心融解选牌卡死）:

```
BUG: 双角色同时选牌死锁
EXPECTED: 两个请求串行完成，各自进选牌
SETUP: 双人 run，瓦库在火堆/遗物触发选牌
ACTION: 1.进战斗 2.让 P1 选牌的同时 P2 触发选牌
OBSERVE: 看 P2 是否卡在“等待选择”
PASS CONDITION: 两笔选择先后落定，回合正常推进；日志出 SELECT_COMPLETE x2
FAIL CONDITION: P2 永久等待；日志停在 SELECT_QUEUE 无后续
LOG ANCHORS: SELECT_ENTER / SELECT_QUEUE / SELECT_OWNER / SELECT_COMPLETE / TURN_RESUME
```

交付时本契约写进 commit message 或随改动的说明里；验证靠固定 token 的可直接放进 `log_parser.py --kw`。
