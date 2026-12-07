# DualRoleArtPack

主 mod **DualRoleAdventure** 的**素材补丁 mod**：给主 mod 新建的卡面 / 遗物图标 / 火堆选项图标换上你自己画的图，
不再借原版贴图。独立 dll，**需要与主 mod 同时启用**；没放素材时它什么都不做（完全回退原版）。

## 为什么需要单独一个 mod

主 mod 是 dll-only、**没有 pck**，运行期不能往 `res://` 里塞文件，所以它的自定义卡 / 遗物只能"借"原版贴图：

| 主 mod 的东西 | 借的原版素材 |
|---|---|
| 【我挡】/【你攻】/【合体】卡面 | Ironclad【防御】/【打击】/ Defect【堆栈 Stack】的卡面 |
| 5 个瓦库遗物图标 | 【呢喃耳环 whispering_earring】 |
| 4 个火堆选项图标 | 主 mod 自己在 `res://images/ui/rest_site/option_lmc_*.png` 上注册的借来图标 |

本 mod 把 png **嵌进 dll**（csproj 的 `EmbeddedResource`），启动时解成 `ImageTexture`，然后：

1. **按模型 id** 覆写 `CardModel.Portrait` / `CardModel.BigPortrait` /
   `RelicModel.Icon` / `RelicModel.IconOutline` / `RelicModel.BigIcon` 的返回值
   —— 只命中我们自己的模型，原版【防御】卡面和原版【呢喃耳环】**不受影响**；
2. **按完整 `res://` 路径**短路 `AssetCache.GetTexture2D` —— 只用于主 mod 自己硬拼的火堆选项路径。

刻意没做的：不打 `AssetCache.GetAsset`（泛型强转，替身类型对不上）、不打 `GetCompressedTexture2D`
（我们的贴图是 `ImageTexture`，强转 `CompressedTexture2D` 会抛 `InvalidCastException`）。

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
  外扩才能看到边，原版正是 85×85 的略大剪影）。

所有文件名 / 目标尺寸都写在 `manifest.json` 里，工具和运行期共用同一份。

## 目标尺寸

| 类别 | 尺寸 | 说明 |
|---|---|---|
| 卡面（卡牌内显示） | **250×190** | 卡框等比填充，比例不对会被裁边 |
| 卡面·检视大图 | **1000×760** | 可选；缺省时检视页用卡面放大 |
| 遗物图标 | **256×256** | 小图标按 60×60 等比显示，大图标直接用 256 |
| 遗物轮廓 | **256×256** | 可选；缺省时运行期用图标本身（= 看不到投影） |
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
  "paths":  [ { "path": "res://images/ui/rest_site/option_lmc_purify.png",  // 完整 res:// 路径，大小写敏感
                "file": "rest/option_lmc_purify.png", "width": 256, "height": 169 } ]
}
```

- `id` 是 `ModelId.Entry`（类名 Slugify 成大写蛇形，例如 `LocalWakuuDaddyShieldCard` →
  `LOCAL_WAKUU_DADDY_SHIELD_CARD`），比对**不区分大小写**。
- 字段缺省 / 文件缺失 ⇒ 该槽位打 WARN 并**回退原版贴图**（不会白图、不会崩）。
- 想加新槽位：`assets/` 放 png + 这里加一条 + 重新 build。
- 改完记得同步裁剪工具里的内置副本（`Scripts/Tools/asset_crop/index.html` 的 `FALLBACK_MANIFEST`）
  —— 双击 `index.html` 时浏览器禁用 `fetch`，用的是那份内置副本。

## 日志锚点

启动后 grep `[DualRoleArtPack]`：

```
[DualRoleArtPack] 素材清单加载完成: 卡面=3, 检视大图=3, 遗物=5, 按路径=4, 贴图总数=20
[DualRoleArtPack] INIT_OK: patched=6, failed=0, textures=20, cards=3, relics=5, paths=4, mode=replace
```

| 行 | 含义 |
|---|---|
| `mode=replace` | 至少有一条素材生效 |
| `mode=vanilla-fallback` + `素材为空` WARN | 一个 png 都没放，本 mod 不替换任何贴图（正常状态） |
| `缺少素材文件 X（Y）→ 该槽位回退原版贴图` | 清单登记了但文件没编进去 |
| `尺寸 W×H 与清单标注 … 不一致` | 比例多半不对，用裁剪工具重导 |
| `挂补丁失败: <目标>` | 游戏更新改名，需要跟着改（不影响其它目标） |
| `INIT_ERROR` | 初始化异常；**不会抛**，不影响游戏与主 mod |

## 验证契约

```
BUG / 改动: 素材补丁 mod 替换主 mod 借用的原版贴图
EXPECTED:   放素材后，主 mod 的 3 张卡面 / 5 个遗物图标 / 4 个火堆选项图标变成自己的图；原版同名素材不变
SETUP:      主 mod 与 DualRoleArtPack 同时启用；assets/ 里按 manifest 放好 png 并重新 build
ACTION:     1. 进一局带瓦库的队伍  2. 看手牌里的【我挡】/【你攻】/【合体】
            3. 打开遗物栏看 5 个瓦库遗物  4. 走到火堆看 4 个自定义选项
OBSERVE:    卡面 / 图标是不是自己的图；再确认原版 Ironclad【防御】卡面与【呢喃耳环】图标仍是原版
PASS:       自定义模型显示新图 + 原版模型不变 + 日志 `[DualRoleArtPack] INIT_OK: ... mode=replace`
FAIL:       自定义模型仍是原版图（看 `缺少素材文件` / `尺寸` WARN）或原版模型被一起改掉
LOG ANCHORS: [DualRoleArtPack] 素材清单加载完成 / INIT_OK / INIT_ERROR / 缺少素材文件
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
- **不覆盖**状态图标（`power_atlas`）：主 mod 的 `LocalWakuuDaddyShieldPower` 等状态是
  `IsVisibleInternal => false`，本来就不显示。
- 与**第三方贴图 mod** 冲突时的规则是"谁后挂谁赢"；本 mod 只在登记过的模型 / 路径上短路，冲突面很小。
- 素材是嵌进 dll 的 ⇒ 改图必须重新 build（不是丢进槽位就生效）。
