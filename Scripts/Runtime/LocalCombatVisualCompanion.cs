using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using HarmonyLib;
using LocalMultiControl.Scripts.Runtime;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.UI;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Rooms;

namespace LocalMultiControl.Scripts.Patch;

/// <summary>
/// 战斗表现层伴生节点（r410，2026-11-28）：一个挂在 <see cref="NCombatRoom"/> 上的常驻节点，负责两件
/// **纯视觉**的事 ——
/// <list type="number">
/// <item><b>前台角色脚下光环</b>（<c>activeSeatAura</c>，默认开）：把金环挂到当前前台角色的
///   <see cref="NCreature"/> 节点里（下标 0 = 立绘之下），跟随切人/移动，死亡或离场即隐藏；</item>
/// <item><b>背景角色血条条件常显</b>（<c>alwaysShowPartyStatus</c>，默认开）：原版对非本地玩家的立绘血条
///   是「悬停才显示」，这里在「血量不满 或 格挡 &gt; 0」时把它钉住（判据
///   <see cref="PartyStatusVisibilityPolicy"/>），满血无格挡照旧隐藏。</item>
/// </list>
///
/// <para>两者都只改节点显示（`MouseFilter=Ignore`、不碰任何战斗数据）；开关任一关闭即整块不生效。
/// 节点挂在战斗房下 ⇒ 退房/退局随房间一起释放，天然 0 残留。</para>
///
/// <para>⚠ 这里**不需要**新的 Harmony 补丁来挂节点：入口复用 <c>NCombatRoomPatch</c> 的
/// <c>OnCombatSetUp</c> 后缀（见 <see cref="Ensure"/> 的调用点）。唯一需要补丁的是"别让悬停结束时
/// 把条件常显的血条淡出"，即文件末尾的 <see cref="PartyStatusKeepVisiblePatch"/>。</para>
/// </summary>
internal static class LocalCombatVisualCompanion
{
    internal const string NodeName = "LocalCombatVisualCompanion";

    /// <summary>把伴生节点挂到战斗房（幂等；重复调用无副作用）。</summary>
    internal static void Ensure(NCombatRoom? room)
    {
        if (room == null || !GodotObject.IsInstanceValid(room))
        {
            return;
        }

        if (room.GetNodeOrNull<Node>(NodeName) != null)
        {
            return;
        }

        LocalCombatVisualCompanionNode node = new()
        {
            Name = NodeName,
        };
        room.AddChild(node);
    }
}

/// <summary>
/// 伴生节点的实现：每帧维护光环，每 ~0.15s 维护队友血条。
/// 所有异常只 WARN 一次（视觉绝不影响战斗）。
/// </summary>
internal sealed partial class LocalCombatVisualCompanionNode : Node
{
    /// <summary>队友血条状态刷新间隔（秒）—— 血条不需要逐帧精确，12 席时省点主线程。</summary>
    private const double PartyStatusIntervalSeconds = 0.15;

    /// <summary>条件仍成立但条被别的路径藏掉时的自愈冷却（毫秒）。</summary>
    private const ulong PartyStatusReshowCooldownMs = 600;

    private ForegroundAuraRing? _ring;

    private NCreature? _ringOwner;

    /// <summary>上次打日志的席位（只用于去重）。</summary>
    private ulong _lastLoggedAuraSeat;

    private bool _auraLogged;

    /// <summary>状态条节点实例 id → 我们是否让它常显（玩家本体与宠物共用；只在变化时驱动原版动画，避免每帧重启 tween）。</summary>
    private readonly Dictionary<ulong, bool> _partyStatusShown = new();

    private readonly Dictionary<ulong, ulong> _partyStatusLastShowMs = new();

    /// <summary>宠物血条锚点（每场战斗只打一条，判读"宠物那条路有没有进来"）。</summary>
    private bool _petStatusLogged;

    private double _partyStatusTimer;

    private bool _warnedVisualFailure;

    public override void _Ready()
    {
        // 常驻处理：视觉跟随切人/移动/血量变化。
        SetProcess(true);
    }

    public override void _Process(double delta)
    {
        try
        {
            UpdateForegroundAura();
        }
        catch (Exception exception)
        {
            WarnOnce("前台光环", exception);
            HideAura();
        }

        _partyStatusTimer += delta;
        if (_partyStatusTimer < PartyStatusIntervalSeconds)
        {
            return;
        }

        _partyStatusTimer = 0;
        try
        {
            UpdatePartyStatus();
        }
        catch (Exception exception)
        {
            WarnOnce("队友血条常显", exception);
        }
    }

    public override void _ExitTree()
    {
        _ring?.QueueFree();
        _ring = null;
        _ringOwner = null;
        _partyStatusShown.Clear();
        _partyStatusLastShowMs.Clear();
        base._ExitTree();
    }

    private void WarnOnce(string what, Exception exception)
    {
        if (_warnedVisualFailure)
        {
            return;
        }

        _warnedVisualFailure = true;
        LocalMultiControlLogger.Warn($"{what}刷新失败（本次会话只报一次，纯视觉、不影响战斗）: {exception.GetType().Name}: {exception.Message}");
    }

    // ============================================================
    // ① 前台角色脚下光环
    // ============================================================

    private void UpdateForegroundAura()
    {
        bool enabled = LocalWakuuAutopilotConfig.ActiveSeatAura && LocalSelfCoopContext.IsEnabled;
        Player? foreground = enabled ? LocalMultiControlRuntime.TryGetForegroundPlayer() : null;
        NCombatRoom? room = NCombatRoom.Instance;

        Creature? creature = foreground?.Creature;
        NCreature? creatureNode = creature != null && room != null ? room.GetCreatureNode(creature) : null;

        bool show = ForegroundAuraPolicy.ShouldShow(
            enabled: enabled,
            localMulti: room != null,
            hasForeground: foreground != null,
            alive: creature != null && creature.IsAlive);

        if (!show || foreground == null || creatureNode == null || !GodotObject.IsInstanceValid(creatureNode))
        {
            HideAura();
            return;
        }

        if (_ringOwner != creatureNode || _ring == null || !GodotObject.IsInstanceValid(_ring))
        {
            AttachRing(creatureNode);
        }

        if (_ring == null || !GodotObject.IsInstanceValid(_ring))
        {
            return;
        }

        Control? hitbox = creatureNode.Hitbox;
        if (hitbox == null || !GodotObject.IsInstanceValid(hitbox))
        {
            // 节点刚建出来、Hitbox 还没量好 —— 下一帧再摆。
            _ring.Visible = false;
            return;
        }

        Vector2 origin = hitbox.GlobalPosition;
        Vector2 size = hitbox.Size;
        ForegroundAuraPolicy.AuraRingRect rect = ForegroundAuraPolicy.ResolveRingRect(
            origin.X, origin.Y, size.X, size.Y);

        _ring.Visible = true;
        _ring.GlobalPosition = new Vector2(rect.X, rect.Y);
        Vector2 newSize = new(rect.Width, rect.Height);
        if (!_ring.Size.IsEqualApprox(newSize))
        {
            _ring.Size = newSize;
            _ring.QueueRedraw();
        }

        if (!_auraLogged || _lastLoggedAuraSeat != foreground.NetId)
        {
            ulong seatId = foreground.NetId;
            _auraLogged = true;
            _lastLoggedAuraSeat = seatId;
            LocalMultiControlLogger.Info(
                $"[前台光环] 已挂到席位: player={seatId}, name={creatureNode.Entity?.Name ?? "?"}");
        }
    }

    private void AttachRing(NCreature creatureNode)
    {
        if (_ring != null && GodotObject.IsInstanceValid(_ring))
        {
            Node? oldParent = _ring.GetParent();
            if (oldParent != null && GodotObject.IsInstanceValid(oldParent))
            {
                oldParent.RemoveChild(_ring);
            }

            _ring.QueueFree();
        }

        _ring = new ForegroundAuraRing
        {
            Name = "LocalForegroundAuraRing",
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };

        creatureNode.AddChild(_ring);
        // 下标 0 = 画在立绘**之下**（立绘 / 血条 / 意图都在它上面），环只露出脚下一圈。
        creatureNode.MoveChild(_ring, 0);
        _ringOwner = creatureNode;
    }

    private void HideAura()
    {
        if (_ring != null && GodotObject.IsInstanceValid(_ring))
        {
            _ring.Visible = false;
        }

        // 光环只跟随"当前前台"：前台离场/死亡后保留节点但隐藏，下次切人时重新挂。
        if (_ringOwner != null)
        {
            _ringOwner = null;
            _auraLogged = false;
        }
    }

    // ============================================================
    // ② 背景角色血条/格挡条条件常显
    // ============================================================

    private void UpdatePartyStatus()
    {
        bool enabled = LocalWakuuAutopilotConfig.AlwaysShowPartyStatus && LocalSelfCoopContext.IsEnabled;
        NCombatRoom? room = NCombatRoom.Instance;
        IReadOnlyList<Player>? players = enabled
            ? CombatManager.Instance?.DebugOnlyGetState()?.Players
            : null;

        if (players == null || room == null)
        {
            // 战斗结束/退局：把记录清掉即可（节点随房间释放，不需要再驱动动画）。
            _partyStatusShown.Clear();
            _partyStatusLastShowMs.Clear();
            _petStatusLogged = false;
            return;
        }

        // 键 = 状态条节点的实例 id：玩家与宠物（Osty 等）走同一套显隐状态机。
        HashSet<ulong> aliveDisplays = new();
        int petCount = 0;
        foreach (Player player in players)
        {
            try
            {
                if (player?.Creature == null)
                {
                    continue;
                }

                // 战神等临时席位不归这条策略管（它们有自己的血条与顶部徽标）。
                if (LocalSelfCoopContext.IsTemporarySeat(player.NetId))
                {
                    continue;
                }

                ApplyPartyStatusForCreature(
                    room,
                    player.Creature,
                    want: PartyStatusVisibilityPolicy.ShouldShow(
                        enabled: true,
                        isAlive: player.Creature.IsAlive,
                        currentHp: player.Creature.CurrentHp,
                        maxHp: player.Creature.MaxHp,
                        block: player.Creature.Block),
                    aliveDisplays);

                // r418：宠物（Osty 等）的立绘血条 —— 原版按「主人不是本机」隐藏，后台席位的宠物
                // 同样悬停才显示（上游 v1.34「HP bars always visible for background characters
                // and their Osty」的后半句）。临时席位已在上方 continue 掉，故这里只处理本地真人席位。
                IReadOnlyList<Creature>? pets = player.PlayerCombatState?.Pets;
                if (pets == null)
                {
                    continue;
                }

                foreach (Creature pet in pets)
                {
                    if (pet == null)
                    {
                        continue;
                    }

                    petCount++;
                    bool wantPet = PartyStatusVisibilityPolicy.ShouldShowPetStatus(
                        enabled: true,
                        isAlive: pet.IsAlive,
                        ownerIsLocalSeat: LocalSelfCoopContext.IsLocalSessionSeat(player.NetId),
                        ownerIsTemporarySeat: false,
                        currentHp: pet.CurrentHp,
                        maxHp: pet.MaxHp,
                        block: pet.Block);

                    ApplyPartyStatusForCreature(room, pet, wantPet, aliveDisplays);
                }
            }
            catch (Exception exception)
            {
                WarnOnce("队友血条常显(单席位)", exception);
            }
        }

        if (petCount > 0 && !_petStatusLogged)
        {
            _petStatusLogged = true;
            LocalMultiControlLogger.Info(
                $"队友血条常显: 已纳入宠物血条 pets={petCount}（后台席位的 Osty 等同样按「不满血或有格挡」常显）");
        }

        if (_partyStatusShown.Count == 0)
        {
            return;
        }

        foreach (ulong displayId in _partyStatusShown.Keys.Where((id) => !aliveDisplays.Contains(id)).ToList())
        {
            _partyStatusShown.Remove(displayId);
            _partyStatusLastShowMs.Remove(displayId);
        }
    }

    /// <summary>把一个生物（玩家本体或宠物）的原版状态条按 <paramref name="want"/> 显/隐，并记入本轮存活集合。</summary>
    private void ApplyPartyStatusForCreature(NCombatRoom room, Creature creature, bool want, HashSet<ulong> aliveDisplays)
    {
        NCreature? node = room.GetCreatureNode(creature);
        if (node == null || !GodotObject.IsInstanceValid(node))
        {
            return;
        }

        NCreatureStateDisplay? display = ResolveStateDisplay(node);
        if (display == null || !GodotObject.IsInstanceValid(display))
        {
            return;
        }

        ulong displayId = display.GetInstanceId();
        aliveDisplays.Add(displayId);
        ApplyPartyStatus(displayId, display, want);
    }

    private void ApplyPartyStatus(ulong displayId, NCreatureStateDisplay display, bool want)
    {
        bool was = _partyStatusShown.TryGetValue(displayId, out bool previous) && previous;
        if (want == was)
        {
            // 自愈：条件仍成立、但条被别的路径藏了（例如我们自己还没接手时的原版隐藏）⇒ 补一次。
            if (want
                && (!display.Visible || display.Modulate.A < 0.98f)
                && ShouldReshow(displayId))
            {
                _partyStatusLastShowMs[displayId] = Time.GetTicksMsec();
                display.AnimateIn(HealthBarAnimMode.FromHidden);
            }

            return;
        }

        _partyStatusShown[displayId] = want;
        if (want)
        {
            _partyStatusLastShowMs[displayId] = Time.GetTicksMsec();
            display.AnimateIn(HealthBarAnimMode.FromHidden);
        }
        else
        {
            display.AnimateOut();
        }
    }

    private bool ShouldReshow(ulong displayId)
    {
        if (!_partyStatusLastShowMs.TryGetValue(displayId, out ulong lastMs))
        {
            return true;
        }

        return Time.GetTicksMsec() - lastMs >= PartyStatusReshowCooldownMs;
    }

    /// <summary>
    /// 取原版状态条节点：`NCreature._stateDisplay` 是私有字段（没有公开 getter），只能反射。
    /// 反射失败只 WARN 一次并整块停用（视觉项，不能影响战斗）。
    /// </summary>
    private static System.Reflection.FieldInfo? _stateDisplayField;

    private static bool _stateDisplayFieldResolved;

    private static NCreatureStateDisplay? ResolveStateDisplay(NCreature node)
    {
        if (!_stateDisplayFieldResolved)
        {
            _stateDisplayFieldResolved = true;
            try
            {
                _stateDisplayField = AccessTools.Field(typeof(NCreature), "_stateDisplay");
                if (_stateDisplayField == null)
                {
                    LocalMultiControlLogger.Warn("[队友血条常显] 找不到 NCreature._stateDisplay 字段，本项停用（不影响战斗）");
                }
            }
            catch (Exception exception)
            {
                LocalMultiControlLogger.Warn($"[队友血条常显] 反射 NCreature._stateDisplay 失败，本项停用: {exception.Message}");
            }
        }

        return _stateDisplayField?.GetValue(node) as NCreatureStateDisplay;
    }

    /// <summary>供补丁使用：从状态条节点向上找它所属的 <see cref="NCreature"/>。</summary>
    internal static Creature? ResolveOwnerCreature(NCreatureStateDisplay display)
    {
        Node? current = display.GetParent();
        while (current != null)
        {
            if (current is NCreature creatureNode)
            {
                return creatureNode.Entity;
            }

            current = current.GetParent();
        }

        return null;
    }
}

/// <summary>
/// 前台角色的脚下光环（纯自绘椭圆环）。
///
/// <para>原版那条白色悬停描边是 Spine shader 画的，C# 接不到（上游 v1.34 的注释同样这么说），
/// 所以这里自己画：两个同心椭圆环（外圈柔光 + 内圈实线），用 <c>DrawSetTransform</c> 的 Y 缩放
/// 把圆压成椭圆，再 <c>DrawArc</c>。呼吸动画只改 <c>Modulate.A</c>，不产生 tween。</para>
///
/// <para>尺寸由 <see cref="LocalCombatVisualCompanionNode"/> 每帧从 <c>NCreature.Hitbox</c> 写进来；
/// 自身不读游戏数据。</para>
/// </summary>
internal sealed partial class ForegroundAuraRing : Control
{
    private static readonly Color RingColor = new(1f, 0.82f, 0.32f, 0.88f);

    private static readonly Color GlowColor = new(1f, 0.78f, 0.25f, 0.22f);

    private double _elapsed;

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        SetProcess(true);
    }

    public override void _Process(double delta)
    {
        _elapsed += delta;
        // 轻微呼吸：让环看起来是"活的"，又不至于闪。
        Modulate = new Color(1f, 1f, 1f, 0.78f + 0.16f * (float)Math.Sin(_elapsed * 2.4d));
    }

    public override void _Draw()
    {
        Vector2 center = Size * 0.5f;
        float radiusX = Math.Max(1f, Size.X * 0.5f - 2f);
        float radiusY = Math.Max(1f, Size.Y * 0.5f - 2f);

        // 外圈柔光（宽而淡）→ 内圈实线（细而亮）。
        DrawEllipseArc(center, radiusX, radiusY, 7f, GlowColor);
        DrawEllipseArc(center, radiusX * 0.92f, radiusY * 0.92f, 2.5f, RingColor);
    }

    private void DrawEllipseArc(Vector2 center, float radiusX, float radiusY, float width, Color color)
    {
        DrawSetTransform(center, 0f, new Vector2(1f, radiusY / radiusX));
        DrawArc(Vector2.Zero, radiusX, 0f, Mathf.Tau, 64, color, width, true);
        DrawSetTransform(Vector2.Zero, 0f, Vector2.One);
    }
}
