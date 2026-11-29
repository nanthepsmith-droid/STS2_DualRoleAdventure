# BaseLibEmptyTipsFix

BaseLib 的「Mod 来源悬浮提示」在**空提示列表**上越界，本补丁只补这一处。

## 症状

悬停某个角色（通常是**你自己**或刚被挂上隐形状态的人）时，日志出现：

```
ERROR: System.ArgumentOutOfRangeException: Index was out of range. Must be non-negative and less than the size of the collection. (Parameter 'index')
   at System.Collections.Generic.List`1.get_Item(Int32 index)
   at BaseLib.Patches.UI.ModSourceTooltip.Fold(IEnumerable`1 tips, AbstractModel model, Boolean foldLast)
   at MegaCrit.Sts2.Core.Models.PowerModel.get_HoverTips_Patch5(PowerModel this)
   at MegaCrit.Sts2.Core.Entities.Creatures.Creature.get_HoverTips_Patch1(Creature this)
   at MegaCrit.Sts2.Core.Nodes.Combat.NCreature.OnFocus()
```

而且那个角色的**整块悬浮提示都不显示**（异常把属性取值器打断）。

## 根因

两段代码一撞：

1. 原版 `PowerModel.HoverTips`（`Core/Models/PowerModel.cs:349-357`）：
   ```csharp
   List<IHoverTip> list = new List<IHoverTip>();
   if (!IsVisible) return list;      // ← 不可见状态 = 空列表
   ```
2. BaseLib `ModSourceTooltip.Fold`（反编译）：
   ```csharp
   if (WhatMod.FindModName(model.GetType()) == null) return tips;   // 原版内容不参与
   List<IHoverTip> list = tips.ToList();
   int num = foldLast ? list.Count - 1 : 0;      // ← foldLast=false ⇒ 恒 0
   if (DescriptionField != null && num >= 0 && list[num] is HoverTip val) { … }
   else { list.Add(new HoverTip(TitleLoc(), text, null)); }
   ```
   `list[0]` 在空列表上抛 `ArgumentOutOfRangeException`。

于是**任何 mod 的「不可见状态」**都会触发（不限于本项目）。本项目的【战灵守卫】与【我挡】承伤状态
刻意不可见（无 PCK 图标，可见会刷引擎 ERROR），正好踩中。

## 本补丁做什么

`Fold` 的 **Harmony 前缀**：`tips` 为空 ⇒ 直接返回空结果、不执行原实现；非空 ⇒ 完全放行
（BaseLib 的「来源标注」照旧）。不改状态可视性、不改文案、不碰战斗逻辑。

- 命中时只打**一条**锚点：`[BaseLibEmptyTipsFix] 已拦截空提示列表（…）: model=…`
- BaseLib 未安装 / 未加载 / 方法形状变了 ⇒ 什么都不做，只留一条 INFO/WARN（不影响启动）

## 替代方案（不装本补丁也行）

在 BaseLib 的设置里关掉「显示战斗元素来源」（`BaseLibConfig.ShowCombatElementModSource`）——
那条 `Fold` 就不会跑，异常同样消失，只是也看不到 BaseLib 的来源标注了。
