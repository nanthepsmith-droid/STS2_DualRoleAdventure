# assets/ —— 素材放这里

把裁剪好的 png 按 `manifest.json` 里的 `file` 路径放进来（子目录自动创建），然后重新 build：

```powershell
cd D:\Download\pain\STS2_DualRoleAdventure-itriedtofix
dotnet build compat-mods\DualRoleArtPack\DualRoleArtPack.csproj -c Release
```

png 会以**嵌入资源**编进 `DualRoleArtPack.dll`（本项目没有 pck，运行期也不能往 `res://` 里写文件）。
没放的槽位运行期会打一条 WARN 并回退原版贴图，不会出现白图。

| 类别 | 尺寸 | 说明 |
|---|---|---|
| 卡面（卡牌内显示） | 250×190 | 必须严格这个尺寸（卡框按它排版） |
| 卡面·检视大图 | 1000×760 | 可缺省；缺省时检视页用 250×190 的卡面放大 |
| 遗物图标 | 256×256 | 小图标按 60×60 等比缩放显示，大图标直接用 256 |
| 遗物轮廓（可选） | 256×256 | 图标后的黑色投影；缺省时复用图标本身 |
| 能力图标（buff/状态） | 256×256 | 状态栏显示 40×40；**配了图才会让主 mod 的对应状态显示出来**（没配保持不可见） |
| 火堆选项图标 | 256×169 | 按钮区域按比例填充 |

裁剪工具：`Scripts/Tools/asset_crop/index.html`

1. 双击打开（Chrome / Edge），左侧选槽位；
2. 把原图拖进右侧，滚轮 / 拖拽调取景（比例锁死，不会裁歪）；
3. 点「选择 assets 目录」授权 `compat-mods/DualRoleArtPack/assets`，再点「导出到当前槽位」——
   工具会按 `manifest.json` 里的相对路径**自动建子目录**并写入严格目标尺寸的 png
   （卡牌一次导卡面 + 检视大图；遗物额外生成外扩一圈的黑色轮廓）。
4. 重新 build（见上）。

不支持目录授权时走浏览器下载，文件名不变，自己按 `manifest.json` 的 `file` 路径放进对应子目录。
