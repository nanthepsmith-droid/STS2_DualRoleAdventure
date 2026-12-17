using System;
using System.Collections.Generic;
using Godot;
using HarmonyLib;
using LocalMultiControl.Scripts.Runtime;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Multiplayer;
using MegaCrit.Sts2.Core.Runs;

namespace LocalMultiControl.Scripts.Patch;

// ============================================================
// 召唤物（宠物）+ 战神血量显示（marker r86 起；⑱ 战神于 2026-10-22 / r300 并入）。
// 挂在多人顶部的「玩家状态条」NMultiplayerPlayerState 上：持有召唤物的玩家
// （**不判职业**——Osty 可以由亡灵契约师为其他玩家召唤、其他角色也能合法持有 Necrobinder
// 卡牌召唤；The Queen 等走原版 AddPet 体系的 mod 召唤物同样在列）
// 在自身 HP 条右侧逐行显示其 PlayerCombatState.Pets 里每一只召唤物的迷你血条 + 名字 + 血量。
// 死亡（尸体保留、可复活阶段）显示 0-X 置灰。
//
// ⑱（2026-10-22 用户点名「把战神的血条放到本体玩家的旁边，用召唤物血条」）：
// 战神**不是 pet**，它是 CombatState 里的**临时 Player**（有自己的立绘 + 立绘上方血条）
// ⇒ 原来这块面板里完全看不到它。现在数据源改成「Pets ∪ 绑主=本人的在册战神」
// （行规划见纯逻辑 `WarGodHpBadgePolicy`）：召唤物在前、战神在后，战神行带 `战神·档位` 前缀，
// 行数超上限压成「还有 N 个（已折叠）」一行。立绘上方的原血条**保留不动**（A 档口径）。
//
// 视觉与交互：
// - 面板是 NMultiplayerPlayerState 的普通子 Control（非 TopLevel，随父条整体移动/隐藏），
//   MouseFilter=Ignore 不挡任何点击；锚定在 HP 条右缘外侧、与其顶端同高，逐行向下排
//   （切前台按钮在名字行高度，与血条行的垂直带错开）。
// - 每帧从 Pets 读值重算条宽/文本，天然覆盖「中途召唤 / 死亡 / 复活 / 战斗结束清空」。
// - 仅本地双控 + run 进行中 + 开关开时显示；门禁任一不满足即整体隐藏。
// 注意：补丁类必须类级 [HarmonyPatch]（PatchAll 只应用类上带标记的类型）。
// ============================================================
[HarmonyPatch(typeof(NMultiplayerPlayerState), nameof(NMultiplayerPlayerState._Ready))]
internal static class NMultiplayerPlayerStatePetHpPatch
{
    [HarmonyPostfix]
    private static void Postfix(NMultiplayerPlayerState __instance)
    {
        LocalPlayerPetHpBadgeUi.Ensure(__instance);
    }
}

/// <summary>
/// 玩家状态条上的迷你血条面板：为每个 NMultiplayerPlayerState 挂一个常驻 tracker，
/// 由 tracker 逐帧把该玩家的「召唤物 ∪ 绑主=本人的在册战神」刷成一行行迷你血条。
/// </summary>
internal static partial class LocalPlayerPetHpBadgeUi
{
    private const string TrackerName = "LocalPetHpBadgeTracker";

    /// <summary>面板锚点：HP 条右缘再往右几像素。</summary>
    private const float AnchorRightOfHpBar = 6f;

    /// <summary>单行宽度/高度。</summary>
    private const float RowWidth = 150f;
    private const float RowHeight = 16f;

    /// <summary>行与行之间垂直间距。</summary>
    private const float RowSeparation = 2f;

    private const float FgInsetX = 2f;
    private const float FgInsetY = 2f;

    private static Font? _font;

    private static Font GetFont()
    {
        if (_font != null)
        {
            return _font;
        }

        _font = new SystemFont
        {
            FontNames = new[]
            {
                "Microsoft YaHei UI",
                "Microsoft YaHei",
                "PingFang SC",
                "Noto Sans CJK SC",
                "Source Han Sans SC",
            },
        };
        return _font;
    }

    public static void Ensure(NMultiplayerPlayerState state)
    {
        if (state == null || state.GetNodeOrNull<Node>(TrackerName) != null)
        {
            return;
        }

        LocalPlayerPetHpBadgeTracker tracker = new()
        {
            Name = TrackerName,
        };
        tracker.Initialize(state);
        state.AddChild(tracker);
    }

    /// <summary>一行面板控件（根 = Bg 容器，Fg 与文本是其子节点）。</summary>
    private sealed partial class PetHpRow
    {
        public required ColorRect Bg { get; init; }

        public required ColorRect Fg { get; init; }

        public required Label Label { get; init; }
    }

    /// <summary>
    /// 常驻每帧 tracker：读「state.Player 的 Pets ∪ 绑主=本人的在册战神」，把血条面板钉在该玩家 HP 条右侧。
    /// 面板为该 state 的普通子节点（非 TopLevel），随父条整体移动/显隐。
    /// </summary>
    private sealed partial class LocalPlayerPetHpBadgeTracker : Node
    {
        private NMultiplayerPlayerState? _state;

        private Control? _panel;

        private readonly List<PetHpRow> _rows = new();

        private int _lastRowCount = -1;

        private bool _loggedLayoutDiag;

        public void Initialize(NMultiplayerPlayerState state)
        {
            _state = state;
            SetProcess(true);
        }

        public override void _Process(double delta)
        {
            if (_state == null || !GodotObject.IsInstanceValid(_state))
            {
                QueueFree();
                return;
            }

            try
            {
                Refresh();
            }
            catch (Exception e)
            {
                LocalMultiControlLogger.Warn($"召唤物/战神血条刷新失败: {e.Message}");
            }
        }

        private void Refresh()
        {
            bool enabled = LocalWakuuAutopilotConfig.PetHpBadge
                && LocalSelfCoopContext.IsEnabled
                && RunManager.Instance != null
                && RunManager.Instance.IsInProgress;

            Player? player = _state!.Player;
            if (!enabled || player == null)
            {
                Hide();
                return;
            }

            // 数据源：召唤物（r86 既有）+ 绑主=本人的在册战神（⑱）+ 绑主=本人的在册遗分体（2026-12-17）
            // + 席位状态角标（QOL-3）。行规划在纯逻辑里做（可单测）。
            List<HpBadgeEntry> petEntries = BuildPetEntries(player.PlayerCombatState?.Pets);
            List<HpBadgeEntry> warGodEntries = BuildWarGodEntries(player);
            List<HpBadgeEntry> cloneEntries = BuildCloneEntries(player);
            List<string> statusLabels = LocalWakuuAutopilotConfig.SeatStatusBadge
                ? BuildStatusLabels(player)
                : new List<string>();
            List<HpBadgeRow> specs = WarGodHpBadgePolicy.BuildRows(
                petEntries,
                warGodEntries,
                WarGodHpBadgePolicy.DefaultMaxRows,
                statusLabels,
                cloneEntries);

            if (specs.Count == 0)
            {
                Hide();
                return;
            }

            EnsurePanel();
            ReconcileRows(specs.Count);

            NHealthBar? healthBar = ResolveHealthBar(_state!);
            Control? hpBarContainer = healthBar?.HpBarContainer;
            if (hpBarContainer == null || !GodotObject.IsInstanceValid(hpBarContainer))
            {
                // 拿不到血条容器时不摆位（保留已构建行，等下一帧）
                return;
            }

            Rect2 hpRect = hpBarContainer.GetGlobalRect();
            Vector2 localOffset = hpRect.Position - _state!.GlobalPosition;
            float totalHeight = _rows.Count * RowHeight
                + Math.Max(0, _rows.Count - 1) * RowSeparation;
            _panel!.Visible = true;
            // 锚在 HP 条右缘外侧、与其顶端同高；血条行向下排（切按钮在名字行，垂直带错开）。
            _panel.Position = new Vector2(localOffset.X + hpRect.Size.X + AnchorRightOfHpBar, localOffset.Y);
            _panel.Size = new Vector2(RowWidth, totalHeight);

            if (!_loggedLayoutDiag)
            {
                _loggedLayoutDiag = true;
                LocalMultiControlLogger.Info(
                    $"召唤物/战神/遗分体血条：player={player.NetId}, pets={petEntries.Count}, 战神={warGodEntries.Count}, "
                    + $"遗分体={cloneEntries.Count}, 状态={statusLabels.Count}, 行数={_rows.Count}, "
                    + $"stateRect={_state!.GetGlobalRect()}, hpRect={hpRect}, panel={_panel.Position}（仅首帧）");
            }

            for (int i = 0; i < _rows.Count && i < specs.Count; i++)
            {
                UpdateRow(_rows[i], specs[i]);
            }
        }

        private void Hide()
        {
            if (_panel != null)
            {
                _panel.Visible = false;
            }

            _lastRowCount = -1;
        }

        /// <summary>召唤物 → 行数据（名字/血量/存活；读不到名字就留空，由策略兜成 `Pet`）。</summary>
        private static List<HpBadgeEntry> BuildPetEntries(IReadOnlyList<Creature>? pets)
        {
            List<HpBadgeEntry> entries = new();
            if (pets == null)
            {
                return entries;
            }

            foreach (Creature pet in pets)
            {
                if (pet == null)
                {
                    continue;
                }

                string name;
                try
                {
                    name = pet.Name;
                }
                catch (Exception)
                {
                    name = string.Empty;
                }

                entries.Add(new HpBadgeEntry(
                    HpBadgeEntryKind.Pet,
                    name,
                    (int)pet.CurrentHp,
                    (int)pet.MaxHp,
                    pet.IsAlive));
            }

            return entries;
        }

        /// <summary>
        /// 绑主=本人 的在册战神 → 行数据（⑱）。文案 = `战神·档位`；
        /// 死亡（尸体留场等复活）同样出一行 0-X 置灰，与召唤物口径一致。
        /// 读不到战斗态 / 没有战神 ⇒ 空列表（面板只剩召唤物，行为退回 r86）。
        /// </summary>
        private static List<HpBadgeEntry> BuildWarGodEntries(Player owner)
        {
            List<HpBadgeEntry> entries = new();
            CombatState? combatState;
            try
            {
                combatState = CombatManager.Instance.DebugOnlyGetState();
            }
            catch (Exception)
            {
                return entries;
            }

            if (combatState == null)
            {
                return entries;
            }

            foreach ((Player warGod, HellwarWarGodTier tier) in
                     HellwarWarGodFactory.CollectWarGodsOfSummoner(combatState, owner.NetId))
            {
                Creature? creature = warGod.Creature;
                if (creature == null)
                {
                    continue;
                }

                entries.Add(new HpBadgeEntry(
                    HpBadgeEntryKind.WarGod,
                    WarGodHpBadgePolicy.DescribeWarGod(tier),
                    (int)creature.CurrentHp,
                    (int)creature.MaxHp,
                    creature.IsAlive));
            }

            return entries;
        }

        /// <summary>
        /// 绑主=本人 的在册遗分体 → 行数据（2026-12-17 用户追加：遗分体与战神一样在本体血条旁显示血条）。
        /// 文案 = `遗分体·喜/怒/哀/乐/昔想`；死亡（尸体留场等复活）同样出一行 0-X 置灰。
        /// </summary>
        private static List<HpBadgeEntry> BuildCloneEntries(Player owner)
        {
            List<HpBadgeEntry> entries = new();
            try
            {
                foreach ((Player clone, FourElementsBuffKind? buff) in
                         FourElementsCloneFactory.CollectClonesOfSummoner(owner.NetId))
                {
                    Creature? creature = clone.Creature;
                    if (creature == null)
                    {
                        continue;
                    }

                    entries.Add(new HpBadgeEntry(
                        HpBadgeEntryKind.Clone,
                        WarGodHpBadgePolicy.DescribeClone(buff),
                        (int)creature.CurrentHp,
                        (int)creature.MaxHp,
                        creature.IsAlive));
                }
            }
            catch (Exception)
            {
                // 读不到在册遗分体 ⇒ 空列表（面板只剩召唤物 / 战神）
            }

            return entries;
        }

        /// <summary>
        /// QOL-3：该玩家**自己那一份**的「污染 / 沙坑」层数。
        /// <list type="bullet">
        /// <item>污染 = 他身上的 <c>TaintedPower</c>（debuff，层数 = 攻击加成）；</item>
        /// <item>沙坑 = 敌方 creature 上 <c>Target == 他</c> 的那份 <c>SandpitPower</c> 实例
        /// （每玩家一份，绝不能读"当前前台那份" —— 那正是 BUG-41 修掉的显示错人）。</item>
        /// </list>
        /// 都只读数据；读不到按 0 处理（不抛、不刷日志）。
        /// </summary>
        private static List<string> BuildStatusLabels(Player player)
        {
            int tainted = 0;
            int sandpit = 0;

            try
            {
                tainted = player.Creature?.GetPowerAmount<TaintedPower>() ?? 0;
            }
            catch (Exception)
            {
                tainted = 0;
            }

            try
            {
                CombatState? combatState = CombatManager.Instance.DebugOnlyGetState();
                if (combatState != null && player.Creature != null)
                {
                    foreach (Creature creature in combatState.Creatures)
                    {
                        if (creature == null || creature.IsPlayer)
                        {
                            continue;
                        }

                        foreach (PowerModel power in creature.Powers)
                        {
                            if (power is SandpitPower sandpitPower && sandpitPower.Target == player.Creature)
                            {
                                sandpit += sandpitPower.Amount;
                            }
                        }
                    }
                }
            }
            catch (Exception)
            {
                sandpit = 0;
            }

            return SeatStatusBadgePolicy.BuildLabels(tainted, sandpit);
        }

        /// <summary>把一行数据刷到面板控件上（数值每帧更新，行控件复用避免频繁建删）。</summary>
        private static void UpdateRow(PetHpRow row, HpBadgeRow spec)
        {
            row.Label.Text = spec.Label;

            // 折叠提示行与 QOL-3 的状态角标都只有文字，不画血条。
            bool textOnly = spec.IsOverflow || spec.IsStatus;
            float innerWidth = Mathf.Max(0f, RowWidth - FgInsetX * 2f);
            float innerHeight = Mathf.Max(0f, RowHeight - FgInsetY * 2f);
            float ratio = textOnly ? 0f : Mathf.Clamp(spec.Ratio, 0f, 1f);
            row.Fg.Size = new Vector2(innerWidth * ratio, innerHeight);
            row.Fg.Visible = !textOnly && spec.Alive && ratio > 0f;
            row.Fg.Color = spec.Alive ? new Color(0.85f, 0.22f, 0.2f, 0.95f) : new Color(0.4f, 0.4f, 0.4f, 0.9f);
            row.Label.AddThemeColorOverride(
                "font_color",
                !spec.Alive
                    ? new Color(0.72f, 0.72f, 0.72f)
                    : spec.IsStatus
                        ? new Color(1f, 0.86f, 0.45f)
                        : spec.IsOverflow
                            ? new Color(0.78f, 0.78f, 0.78f)
                            : new Color(1f, 0.96f, 0.88f));
        }

        private static NHealthBar? ResolveHealthBar(NMultiplayerPlayerState state)
        {
            try
            {
                return AccessTools.Field(typeof(NMultiplayerPlayerState), "_healthBar")
                    ?.GetValue(state) as NHealthBar;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private void EnsurePanel()
        {
            if (_panel != null && GodotObject.IsInstanceValid(_panel))
            {
                return;
            }

            Control panel = new()
            {
                Name = "LocalPetHpBadgePanel",
                MouseFilter = Control.MouseFilterEnum.Ignore,
            };
            _state!.AddChild(panel);
            _panel = panel;
            _rows.Clear();
            _lastRowCount = -1;
        }

        /// <summary>行数变化时重建全部行（宠物/战神都极少，重建成本可忽略）。</summary>
        private void ReconcileRows(int count)
        {
            if (_rows.Count == count && _lastRowCount == count)
            {
                return;
            }

            foreach (PetHpRow row in _rows)
            {
                row.Bg.QueueFree();
            }

            _rows.Clear();
            for (int i = 0; i < count; i++)
            {
                ColorRect bg = new()
                {
                    Name = "Bg",
                    MouseFilter = Control.MouseFilterEnum.Ignore,
                    Color = new Color(0f, 0f, 0f, 0.62f),
                    Position = new Vector2(0f, i * (RowHeight + RowSeparation)),
                    Size = new Vector2(RowWidth, RowHeight),
                };

                ColorRect fg = new()
                {
                    Name = "Fg",
                    MouseFilter = Control.MouseFilterEnum.Ignore,
                    Position = new Vector2(FgInsetX, FgInsetY),
                    Size = new Vector2(RowWidth - FgInsetX * 2f, RowHeight - FgInsetY * 2f),
                };

                Label label = new()
                {
                    Name = "Label",
                    MouseFilter = Control.MouseFilterEnum.Ignore,
                    Size = new Vector2(RowWidth, RowHeight),
                };
                label.AddThemeFontOverride("font", GetFont());
                label.AddThemeFontSizeOverride("font_size", 13);
                label.AddThemeColorOverride("font_outline_color", new Color(0.05f, 0.05f, 0.05f, 0.9f));
                label.AddThemeConstantOverride("outline_size", 4);
                label.HorizontalAlignment = HorizontalAlignment.Center;
                label.VerticalAlignment = VerticalAlignment.Center;

                bg.AddChild(fg);
                bg.AddChild(label);
                _panel!.AddChild(bg);

                _rows.Add(new PetHpRow { Bg = bg, Fg = fg, Label = label });
            }

            _lastRowCount = count;
        }
    }
}
