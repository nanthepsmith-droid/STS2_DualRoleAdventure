# DualRoleArtPack

主 mod **DualRoleAdventure** 的**素材补丁 mod**：给主 mod 新建的卡面 / 遗物图标 / 火堆选项图标换上你自己画的图，
不再借原版贴图。独立 dll，**需要与主 mod 同时启用**；没放素材时它什么都不做（完全回退原版）。

## 为什么需要单独一个 mod

主 mod 是 dll-only、**没有 pck**，运行期不能往 `res://` 里塞文件，所以它的自定义卡 / 遗物只能"借"原版贴图：

| 主 mod 的东西 | 借的原版素材 |
|---|---|
| 【我挡】/【你攻】/【合体】卡面 | Ironclad【防御】/【打击】/ Defect【堆栈 Stack】的卡面 |
| 5 个瓦库遗物图标 | 【呢喃耳环 whispering_earring】 |
| 【总统令】（四权升满说明遗物，可选槽位） | 【皇家印章 RoyalStamp】 |
| 5 个火堆选项图标 | 主 mod 自己在 `res://images/ui/rest_site/option_lmc_*.png` 上注册的借来图标 |
| 8 个能力（buff/状态）图标 | 原版没有对应图（主 mod 故意 `IsVisibleInternal => false` 不可见；含四权四色 + 昔想 + 3 个守卫） |

本 mod 把 png **嵌进 dll**（csproj 的 `EmbeddedResource`），启动时解成 `ImageTexture`，然后：

1. **按模型 id** 覆写 `CardModel.Portrait` / `CardModel.BigPortrait` / `RelicModel.BigIcon` 的返回值
   —— 只命中我们自己的模型，原版【防御】卡面和原版【呢喃耳环】**不受影响**；
2. 遗物小图标走 **`RelicModel.PackedIconPath`**（`virtual`，JIT 内联不了）：把路径改指到
   **虚拟资源路径** `res://dualrole_artpack/relic/<id>.lmcart` —— 磁盘上不存在，由本 mod 注册的
   `ResourceFormatLoader` 直接返回内存里的贴图（导出模板没带 png 格式加载器，`user://` 落盘那条路走不通）；
   再用 `NRelic.Reload` 兜住顶栏 / 图鉴这类显示节点；
3. **按完整 `res://` 路径**短路 `AssetCache.GetAsset`，并在主 mod 注册火堆图标之后把缓存值换成自备素材
   —— 只用于主 mod 自己硬拼的火堆选项路径；
4. **能力（Power / buff）图标**：主 mod 的自定义状态原本因没有图标而**故意不可见**。某条能力在清单里配了
   `powers` 素材后，本 mod ① 给该主 mod Power 类的 `IsVisibleInternal` 挂后缀放行成 true；
   ② 在 `AtlasResourceLoader._Load/_Exists` 上按 `res://images/atlases/power_atlas.sprites/<entry>.tres`
   路径短路，返回内存贴图 —— 覆盖 `NPower.Reload` / hover 提示等所有走 `ResourceLoader` 的取图点，
   原版能力的同名路径不受影响。**没配图的能力保持不可见**（不建节点、不读缺失资源，不会留引擎 ERROR）。

> ⚠ **为什么不是直接给 `RelicModel.Icon` / `AssetCache.GetTexture2D` 打补丁**（2026-12-07 实机踩到）：
> 它们都是「单行 getter」（`=> ResourceLoader.Load(...)` / `=> (Texture2D)GetAsset(path)`），会被 RyuJIT
> **内联**进调用方（`NRelic.Reload` / `RestSiteOption.Icon`），内联后的调用点没有方法入口，Harmony 补丁体
> 永远不执行 —— 症状就是「卡面好了、遗物只有点开检视才是新图、火堆还是原版」。上面 2/3 两条都改在
> **不会被内联的接缝**上（`virtual` 属性 / 缓存数据），所以能生效。`Icon` / `IconOutline` 的后缀补丁仍然保留，
> 只为覆盖「没被内联」的调用点，不是主路径。
>
> ⚠ **为什么遗物不落盘到 `user://`**：游戏的导出模板**没带图片格式加载器**，实机日志
> `No loader found for resource: user://…png`，`ResourceLoader` 根本不认 —— 所以改成注册自定义
> `ResourceFormatLoader` 接管 `.lmcart` 虚拟路径（启动时会用 `ResourceLoader` 自检一次，失败就整条策略关闭，
> 回退 `Icon` / `NRelic` 补丁，绝不让图标变空白）。
>
> ⚠ **`AssetCache.GetAsset` 有重载歧义**：`private Resource GetAsset(string)` 与
> `public TS GetAsset<TS>(string)` 同时存在，`AccessTools.Method(type, name, new[]{typeof(string)})` 会抛
> `AmbiguousMatchException`，把**后面所有补丁一起带走**（实机症状：火堆图标始终原版）。本 mod 用
> `FindMethod` 显式排除泛型方法。

刻意没做的：不打 `GetCompressedTexture2D`（我们的贴图是 `ImageTexture`，强转 `CompressedTexture2D`
会抛 `InvalidCastException`）。

## 贴图生命周期口径（2026-12-07 定稿，⭐ 待实机复测）

之前交给 UI 的是登记表里的**长生命周期共享 `ImageTexture`**，进局后被游戏回收 ⇒
`NRelic.Reload` → `TextureRect.SetTexture` 抛
`ObjectDisposedException: Cannot access a disposed object. Object name: 'Godot.ImageTexture'`（一局 30 次刷屏）。

- **根因**：原版遗物图标是 `AtlasTexture`，`AssetCache` **永不 Dispose 它**（`AssetCache.cs:94-103`）；
  普通 `ImageTexture` 没有这层豁免。
- **现在的口径**：遗物母版只留 **`Image` 像素**（绝不交给引擎）；`RelicIcon` / `RelicOutline` /
  虚拟资源加载器 `_Load` / `CreateFreshPathTexture` **每次交付都现造独立 `ImageTexture`**；
  `AssetCache.GetAsset` 短路也改成现造，不再把共享实例塞进缓存。
- **兜底**：`NRelic.Reload` 后缀赋值前判 `GodotObject.IsInstanceValid`，整段包 `catch`，
  失效只 WARN 一次（锚点 `遗物贴图已失效，已跳过本次替换`），不刷屏、不抛给原版 UI。
- **复测契约**：进局后日志 `ObjectDisposedException` 计数 **0**；顶栏 / 背包 / 图鉴 / 角色选择 /
  事件遗物的图标都是自备素材。
- 若仍被回收：再给 `AssetCache.UnloadAssets` 加「我们的贴图不 Dispose」守卫
  （判 `ImageTexture` + 路径前缀 `res://dualrole_artpack/`）。

## 作者工作流（三步）

```
1. 裁图：Scripts/Tools/asset_crop/index.html   ← 浏览器打开，拖图进来裁
2. 放图：compat-mods/DualRoleArtPack/assets/    ← 工具可直接写这个目录（需 Chrome/Edge 的目录授权）
3. 构建：dotnet build compat-mods/DualRoleArtPack/DualRoleArtPack.csproj -c Release
```

裁图工具会：
- 按槽位长宽比锁定取景框（不会裁歪），导出**严格目标尺寸**；
- 卡牌一次导两张（卡面 250×190 + 检视大图 1000×760，同一取景）；
- 遗物自动额外生成**轮廓图**（把图标涂黑并外扩一圈 —— 游戏里 Outline 是黑 50% 的投影层，
  外扩才能看到边，原版正是 85×85 的略大剪影）；
- 能力图标（buff/状态）按 256×256 导出，一张同时给小图标与大图标用。

所有文件名 / 目标尺寸都写在 `manifest.json` 里，工具和运行期共用同一份。

## 目标尺寸

| 类别 | 尺寸 | 说明 |
|---|---|---|
| 卡面（卡牌内显示） | **250×190** | 卡框等比填充，比例不对会被裁边 |
| 卡面·检视大图 | **1000×760** | 可选；缺省时检视页用卡面放大 |
| 遗物图标 | **256×256** | 小图标按 60×60 等比显示，大图标直接用 256 |
| 遗物轮廓 | **256×256** | 可选；缺省时运行期用图标本身（= 看不到投影） |
| 能力图标（buff） | **256×256** | 状态栏显示 40×40、hover / 大图用同张；**配了图才会让该状态可见** |
| 火堆选项图标 | **256×169** | 按钮区域等比填充 |

## manifest.json

```jsonc
{
  "cards":  [ { "id": "local_wakuu_daddy_shield_card",   // ModelId.Entry（不区分大小写）
                "file": "cards/wakuu_daddy_shield.png",  // 相对 assets/
                "width": 250, "height": 190,
                "bigFile": "cards/wakuu_daddy_shield_big.png", "bigWidth": 1000, "bigHeight": 760 } ],
  "relics": [ { "id": "local_wakuu_starter_relic",
                "file": "relics/wakuu_starter.png", "width": 256, "height": 256,
                "outlineFile": "relics/wakuu_starter_outline.png" } ],
  "powers": [ { "id": "four_elements_joy_power",             // 自定义 Power 的 ModelId.Entry
                "file": "powers/four_elements_joy.png", "width": 256, "height": 256,
                "optional": true } ],                        // 预留位：没放 png 只打 INFO，保持主 mod 原状
  "paths":  [ { "path": "res://images/ui/rest_site/option_lmc_purify.png",  // 完整 res:// 路径，大小写敏感
                "file": "rest/option_lmc_purify.png", "width": 256, "height": 169 } ]
}
```

- `id` 是 `ModelId.Entry`（类名 Slugify 成大写蛇形，例如 `LocalWakuuDaddyShieldCard` →
  `LOCAL_WAKUU_DADDY_SHIELD_CARD`），比对**不区分大小写**。
- 字段缺省 / 文件缺失 ⇒ 该槽位打 WARN 并**回退原版贴图**（不会白图、不会崩）；
  标了 `"optional": true` 的预留槽位缺失时只打一条 INFO，保持主 mod 原状（例如没配图的能力仍不可见）。
- 想加新槽位：`assets/` 放 png + 这里加一条 + 重新 build。
- 改完记得同步裁剪工具里的内置副本（`Scripts/Tools/asset_crop/index.html` 的 `FALLBACK_MANIFEST`）
  —— 双击 `index.html` 时浏览器禁用 `fetch`，用的是那份内置副本。

## 日志锚点

启动后 grep `[DualRoleArtPack]`：

```
[DualRoleArtPack] 已注册虚拟资源加载器: res://dualrole_artpack/*.lmcart
[DualRoleArtPack] 素材清单加载完成: 卡面=3, 检视大图=3, 遗物=5, 能力=0, 按路径=5, 贴图总数=25
[DualRoleArtPack] 可选素材尚未提供，跳过该槽位: powers/four_elements_joy.png（能力 four_elements_joy_power（四权·喜））
[DualRoleArtPack] 遗物虚拟资源路径已就绪（5 组，自检 256×256），PackedIconPath 走 res://dualrole_artpack/relic/*.lmcart
[DualRoleArtPack] 补丁已挂: CardModel.Portrait
...（每个目标一行）
[DualRoleArtPack] INIT_OK: patched=19, failed=0, textures=25, cards=3, relics=5, powers=0, paths=5, mode=replace
[DualRoleArtPack] 休息处选项图标已换成自备素材: LMC_PURIFY -> res://images/ui/rest_site/option_lmc_purify.png
```

| 行 | 含义 |
|---|---|
| `mode=replace` | 至少有一条素材生效 |
| `mode=vanilla-fallback` + `素材为空` WARN | 一个 png 都没放，本 mod 不替换任何贴图（正常状态） |
| `可选素材尚未提供，跳过该槽位` | 预留槽位（`optional:true`）还没放图，属正常状态；配图后该槽位才生效 |
| `能力=N`（INIT_OK 里） | 已登记的能力图标数；`N>0` 时对应主 mod 状态会显示出来 |
| `遗物虚拟资源路径已就绪（… 自检 …）` | 遗物走「改 `PackedIconPath`」策略成功（顶栏 / 图鉴 / 角色选择都会生效） |
| `虚拟资源加载器自检失败 → 放弃 …` | 自定义 `ResourceFormatLoader` 没被引擎采用；遗物回退 `Icon` / `NRelic` 补丁 |
| `注册虚拟资源加载器失败` | 同上，通常是游戏大版本改了 API |
| `休息处选项图标已换成自备素材` | 火堆选项图标替换成功 |
| `缺少素材文件 X（Y）→ 该槽位回退原版贴图` | 必填槽位登记了但文件没编进去 |
| `尺寸 W×H 与清单标注 … 不一致` | 比例多半不对，用裁剪工具重导 |
| `挂补丁失败: <目标>` | 游戏更新改名，需要跟着改（不影响其它目标） |
| `INIT_ERROR` | 初始化异常；**不会抛**，不影响游戏与主 mod |

## 验证契约

```
BUG / 改动: 素材补丁 mod 替换主 mod 借用的原版贴图 + 显示自定义 buff/状态图标
EXPECTED:   放素材后，主 mod 的 3 张卡面 / 6 个遗物图标（总统令为可选槽位）/ 5 个火堆选项图标 / 已配图的能力图标变成自己的图；
            原版同名素材与未配图的能力不变
SETUP:      主 mod 与 DualRoleArtPack 同时启用；assets/ 里按 manifest 放好 png 并重新 build
ACTION:     1. 进一局带瓦库的队伍  2. 看手牌里的【我挡】/【你攻】/【合体】
            3. 打开遗物栏看 5 个瓦库遗物  4. 走到火堆看 5 个自定义选项
            5. 战斗里触发四权之神分身 / 我挡 / 战灵守卫，看状态栏是否出现自备能力的图标
OBSERVE:    卡面 / 图标是不是自己的图；再确认原版 Ironclad【防御】卡面与【呢喃耳环】图标仍是原版
PASS:       自定义模型显示新图 + 原版模型不变 + 日志 `[DualRoleArtPack] INIT_OK: ... powers=N mode=replace`
            + 日志 `ObjectDisposedException` 计数 0
FAIL:       自定义模型仍是原版图（看 `缺少素材文件` / `尺寸` WARN）或原版模型被一起改掉
LOG ANCHORS: [DualRoleArtPack] 素材清单加载完成 / INIT_OK / INIT_ERROR / 缺少素材文件 / 可选素材尚未提供
```

## 部署

`Scripts/Tools/build_all_mods.ps1` 会自动发现 `compat-mods/*/`：

```powershell
.\Scripts\Tools\build_all_mods.ps1 -Only DualRoleArtPack -Deploy
```

首次部署后槽位里只有 dll，**把本目录的 `DualRoleArtPack.json` 手工拷进槽位一次**（脚本按约定不覆盖
槽位 json）。之后游戏内 mod 列表里会多一个 `DualRole Adventure Art Pack`，和主 mod 一起勾上即可。

## 已知边界

- **不覆盖**直接 `ResourceLoader.Load("res://…")` 的路径（例如主 mod 的
  `LocalSimpleTextButton` 借的 `settings_tiny_left_arrow.png`）—— 那条链不经过 `AssetCache`，
  要换得另外加补丁。
- 能力图标（`powers`）只覆盖 `ImageHelper` 的 `power_atlas.sprites/<entry>.tres` 取图路径；
  当前主 mod 的能力都关着 VFX（`ShouldPlayVfx => false`），所以不会去取 `BigIcon`（大图 VFX 仍会显示原版 missing 图，如果以后开 VFX 需要再补）。
- 四权之神【乐】的标记状态是自定义 `FourElementsMusicPower`（无效果，配图后可见），实际恢复仍由原版【再生 RegenPower】提供；
  所以【乐】有独立槽位 `powers/four_elements_music.png`，不会改到全场所有再生图标。
- 满档额外赠送的白板遗分体标记为【昔想】`FourElementsBonusClonePower`（无效果，配图后可见），槽位 `powers/four_elements_bonus_clone.png`。
- 与**第三方贴图 mod** 冲突时的规则是"谁后挂谁赢"；本 mod 只在登记过的模型 / 路径上短路，冲突面很小。
- 素材是嵌进 dll 的 ⇒ 改图必须重新 build（不是丢进槽位就生效）。
