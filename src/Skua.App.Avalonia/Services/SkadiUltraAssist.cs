// © 2026 Wstratos & Nguyen Gia Bao. All rights reserved.
#if !IS_WINDOWS
using Newtonsoft.Json.Linq;
using Skua.App.Avalonia.Flash;
using Skua.App.Avalonia.Models;
using Skua.Core.Interfaces;
using Skua.Core.Models.Items;
using Skua.Core.Models.Monsters;
using Skua.Core.Models.Players;
using Skua.Core.Models.Skills;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Skua.App.Avalonia.Services;

public sealed class SkadiUltraAssist : IDisposable
{
    public enum UltraPhase
    {
        Idle,
        PrepHouse,
        EquipClass,
        EnsureScroll,
        AcceptQuest,
        JoinWaitEnter,
        FightingBoss,
        Completed
    }

    private const string ScrollOfEnrageName = "Scroll of Enrage";
    private const int SpellcraftInkShopId = 549;
    private const int SpellcraftScrollShopId = 622;
    private const int SmartHealThresholdPercent = 70;

    private readonly IScriptInterface _bot;
    private readonly RawTcpFlashUtil _rawFlash;
    private readonly Action<string> _log;

    private IUltraBossStrategy _strategy;
    private UltraPhase _phase = UltraPhase.Idle;
    private SkadiUltraRole _activeRole = SkadiUltraRole.Auto;
    private bool _skillStarted;
    private string _activeSkillKey = string.Empty;
    private bool _bossEngaged;
    private bool _initialBuffCast;
    private bool _scrollPrepared;
    private bool _classPrepared;
    private bool _questPrepared;
    private bool _housePrepared;
    private DateTimeOffset _lastJoinAttemptUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastJumpAttemptUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastHealUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastForceSkillUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastStatusLogUtc = DateTimeOffset.MinValue;
    private UltraMoveTarget _lastMoveTarget = UltraMoveTarget.None;
    private volatile int _pendingForceSkill;
    private volatile int _pendingForceWaitMs;

    public UltraPhase CurrentPhase => _phase;
    public SkadiUltraRole ActiveRole => _activeRole;
    public IUltraBossStrategy Strategy => _strategy;

    public SkadiUltraAssist(IScriptInterface bot, RawTcpFlashUtil rawFlash, Action<string> log)
    {
        _bot = bot;
        _rawFlash = rawFlash;
        _log = log;
        _strategy = new UltraSpeakerStrategy();
    }

    public void OnActivated(SkadiAssistConfigPayload cfg)
    {
        EnsureStrategyForBoss(cfg.Ultra?.Boss ?? SkadiUltraBoss.UltraSpeaker);
        SkadiUltraRole resolved = ResolveEffectiveRole(cfg, cfg.LeaderClass);
        bool roleChanged = resolved != _activeRole;

        _activeRole = resolved;
        if (_phase == UltraPhase.Idle || roleChanged)
        {
            _phase = UltraPhase.PrepHouse;
            _housePrepared = false;
            _classPrepared = false;
            _scrollPrepared = false;
            _questPrepared = false;
            _bossEngaged = false;
            _initialBuffCast = false;
            _pendingForceSkill = 0;
            _pendingForceWaitMs = 0;
            _lastMoveTarget = UltraMoveTarget.None;
            _strategy.Reset("activated");
            StopUltraSkill();

            string flowName = string.IsNullOrWhiteSpace(cfg.Leader)
                ? $"SKADI-only (room {cfg.Ultra?.RoomNumber ?? 9999})"
                : $"Launcher+SKADI (Leader='{cfg.Leader}', LeaderClass='{cfg.LeaderClass}')";
            _log($"[SKADI:Ultra] Active — Boss={_strategy.Boss}, Role={_activeRole}, Flow={flowName}. CopyWalk/AlwaysGoto/PassiveAttack/AntiCounter locked OFF.");
        }
    }

    public void OnDeactivated(bool scriptOwnsBot)
    {
        _phase = UltraPhase.Idle;
        _pendingForceSkill = 0;
        _pendingForceWaitMs = 0;
        _bossEngaged = false;
        _initialBuffCast = false;
        _lastMoveTarget = UltraMoveTarget.None;
        _strategy.Reset("deactivated");
        if (!scriptOwnsBot)
            StopUltraSkill();
        else
            _skillStarted = false;
    }

    public void OnCtPacket(JObject ctObj, SkadiAssistConfigPayload cfg)
    {
        if (_phase != UltraPhase.FightingBoss)
            return;

        string currentCell = _bot.Player.Cell ?? string.Empty;
        if (!string.Equals(currentCell, _strategy.BossCell, StringComparison.OrdinalIgnoreCase))
            return;

        SkadiUltraRole role = _activeRole != SkadiUltraRole.Auto
            ? _activeRole
            : ResolveEffectiveRole(cfg, cfg.LeaderClass);
        string equippedClass = _bot.Flash.GetGameObject<string>("world.myAvatar.objData.strClassName")
            ?? _bot.Player.CurrentClass?.Name
            ?? string.Empty;

        UltraActionDecision decision = _strategy.ProcessCtPacket(ctObj, role, equippedClass);
        if (string.IsNullOrEmpty(decision.EventLabel))
            return;

        _log($"[SKADI:Ultra] ct={decision.EventLabel} -> counter={decision.Counter} (Role={role}, ForceSkill={decision.ForceSkillIndex}@{decision.ForceSkillWaitMs}ms, Move={decision.MoveTarget})");

        if (decision.MoveTarget != UltraMoveTarget.None && decision.MoveTarget != _lastMoveTarget)
        {
            _lastMoveTarget = decision.MoveTarget;
            var (x, y) = decision.MoveTarget == UltraMoveTarget.In
                ? _strategy.InPosition
                : _strategy.OutPosition;
            _ = Task.Run(() =>
            {
                try { _bot.Player.WalkTo(x, y); } catch { }
            });
        }

        if (decision.ImmediateSkillIndex > 0)
        {
            int imm = decision.ImmediateSkillIndex;
            _ = Task.Run(() =>
            {
                try
                {
                    _bot.Skills.UseSkill(imm);
                    _bot.Skills.UseSkill(imm);
                }
                catch { }
            });
        }

        if (decision.ForceSkillIndex > 0)
        {
            if (decision.ForceSkillIndex == 5 && !_strategy.RequiresEnrageScroll(role))
                return;

            _pendingForceSkill = decision.ForceSkillIndex;
            _pendingForceWaitMs = decision.ForceSkillWaitMs;
            int skillToCast = decision.ForceSkillIndex;
            int waitMs = decision.ForceSkillWaitMs;
            _ = Task.Run(() => ExecuteForceSkillAsync(skillToCast, waitMs));
        }
    }

    public async Task TickAsync(
        SkadiAssistConfigPayload cfg,
        string leaderFullMap,
        string leaderCell,
        string leaderPad,
        string leaderClass,
        CancellationToken ct)
    {
        EnsureStrategyForBoss(cfg.Ultra?.Boss ?? SkadiUltraBoss.UltraSpeaker);
        string effectiveLeaderClass = !string.IsNullOrWhiteSpace(leaderClass) ? leaderClass : cfg.LeaderClass;
        SkadiUltraRole role = ResolveEffectiveRole(cfg, effectiveLeaderClass);
        if (role != _activeRole && _phase != UltraPhase.FightingBoss)
        {
            _activeRole = role;
            _classPrepared = false;
            _scrollPrepared = false;
            _log($"[SKADI:Ultra] Role updated -> {_activeRole} (LeaderClass='{effectiveLeaderClass}').");
        }
        else if (_activeRole == SkadiUltraRole.Auto)
        {
            _activeRole = role;
        }

        if (_phase == UltraPhase.Idle)
            OnActivated(cfg);

        bool hasLeader = !string.IsNullOrWhiteSpace(cfg.Leader)
            && !string.Equals(cfg.Leader.Trim(), _bot.Player.Username, StringComparison.OrdinalIgnoreCase);

        switch (_phase)
        {
            case UltraPhase.PrepHouse:
                await RunPrepHouseAsync(hasLeader, ct).ConfigureAwait(false);
                break;

            case UltraPhase.EquipClass:
                await RunEquipClassAsync(cfg, ct).ConfigureAwait(false);
                break;

            case UltraPhase.EnsureScroll:
                await RunEnsureScrollAsync(ct).ConfigureAwait(false);
                break;

            case UltraPhase.AcceptQuest:
                await RunAcceptQuestAsync(cfg, ct).ConfigureAwait(false);
                break;

            case UltraPhase.JoinWaitEnter:
                await RunJoinAndWaitEnterAsync(cfg, hasLeader, leaderFullMap, leaderCell, ct).ConfigureAwait(false);
                break;

            case UltraPhase.FightingBoss:
                await RunFightingBossTickAsync(cfg, ct).ConfigureAwait(false);
                break;

            case UltraPhase.Completed:
                await Task.Delay(1000, ct).ConfigureAwait(false);
                break;
        }
    }

    private async Task RunPrepHouseAsync(bool hasLeader, CancellationToken ct)
    {
        if (!_housePrepared)
        {
            StopUltraSkill();
            string curMap = _bot.Map.Name ?? string.Empty;
            string curCell = _bot.Player.Cell ?? string.Empty;

            bool needsSafeSpot = hasLeader
                || _bot.Player.InCombat
                || string.Equals(curCell, _strategy.BossCell, StringComparison.OrdinalIgnoreCase)
                || !curMap.StartsWith("house", StringComparison.OrdinalIgnoreCase);

            if (needsSafeSpot && !string.IsNullOrWhiteSpace(_bot.Player.Username))
            {
                _log("[SKADI:Ultra] Moving to House / safe cell for prep...");
                try
                {
                    _bot.Send.Packet($"%xt%zm%house%1%{_bot.Player.Username}%");
                }
                catch { }
                await Task.Delay(1200, ct).ConfigureAwait(false);
            }

            _housePrepared = true;
        }

        _phase = UltraPhase.EquipClass;
    }

    private async Task RunEquipClassAsync(SkadiAssistConfigPayload cfg, CancellationToken ct)
    {
        if (!_classPrepared)
        {
            string currentClass = _bot.Flash.GetGameObject<string>("world.myAvatar.objData.strClassName")
                ?? _bot.Player.CurrentClass?.Name
                ?? string.Empty;

            string targetClass;
            if (_activeRole == SkadiUltraRole.DPS && string.IsNullOrWhiteSpace(cfg.CustomClass))
            {
                bool wearingTaunterClass = UltraSpeakerStrategy.InferRoleFromClass(currentClass) is
                    SkadiUltraRole.LR or SkadiUltraRole.AP or SkadiUltraRole.LOO;
                targetClass = (!string.IsNullOrWhiteSpace(currentClass) && !wearingTaunterClass)
                    ? currentClass
                    : ResolveTargetClassForRole(_activeRole, cfg.CustomClass);
            }
            else
            {
                targetClass = ResolveTargetClassForRole(_activeRole, cfg.CustomClass);
            }

            if (!string.IsNullOrWhiteSpace(targetClass))
            {
                if (!string.Equals(currentClass, targetClass, StringComparison.OrdinalIgnoreCase))
                {
                    _log($"[SKADI:Ultra] Role={_activeRole} -> equipping '{targetClass}'...");
                    bool equipped = await EnsureItemInInventoryAndEquipAsync(targetClass, isUsable: false, ct).ConfigureAwait(false);
                    if (!equipped && _activeRole == SkadiUltraRole.DPS &&
                        string.Equals(targetClass, "Verus DoomKnight", StringComparison.OrdinalIgnoreCase))
                    {
                        _log("[SKADI:Ultra] Verus DoomKnight not found — trying Arcana Invoker for DPS...");
                        equipped = await EnsureItemInInventoryAndEquipAsync("Arcana Invoker", isUsable: false, ct).ConfigureAwait(false);
                    }
                    if (!equipped)
                        _log($"[SKADI:Ultra] Warning: '{targetClass}' not found in Inventory/Bank; keeping '{currentClass}'.");
                }
                else
                {
                    _log($"[SKADI:Ultra] Role={_activeRole} class '{targetClass}' already equipped.");
                }
            }

            _classPrepared = true;
        }

        _phase = UltraPhase.EnsureScroll;
    }

    private async Task RunEnsureScrollAsync(CancellationToken ct)
    {
        if (!_scrollPrepared)
        {
            if (_strategy.RequiresEnrageScroll(_activeRole))
            {
                InventoryItem? scroll = FindItemInInventory(ScrollOfEnrageName);
                if (scroll is null || scroll.Quantity < 5)
                {
                    try
                    {
                        _bot.Bank.Open();
                        await Task.Delay(450, ct).ConfigureAwait(false);
                        if (_bot.Bank.Contains(ScrollOfEnrageName))
                        {
                            _bot.Bank.ToInventory(ScrollOfEnrageName);
                            await Task.Delay(450, ct).ConfigureAwait(false);
                            scroll = FindItemInInventory(ScrollOfEnrageName);
                        }
                    }
                    catch { }
                }

                if (scroll is null || scroll.Quantity < 5)
                {
                    _log($"[SKADI:Ultra] {ScrollOfEnrageName} low/missing — heading to spellcraft to buy/merge...");
                    await RestockScrollOfEnrageAsync(ct).ConfigureAwait(false);
                    scroll = FindItemInInventory(ScrollOfEnrageName);
                }

                if (scroll is not null)
                {
                    _log($"[SKADI:Ultra] Equipping {ScrollOfEnrageName} (x{scroll.Quantity}) into slot 5 (geia)...");
                    try
                    {
                        _bot.Inventory.EquipUsableItem(scroll);
                        await Task.Delay(500, ct).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        _log($"[SKADI:Ultra] EquipUsableItem warning: {ex.Message}");
                    }
                }
                else
                {
                    _log($"[SKADI:Ultra] Warning: {ScrollOfEnrageName} still unavailable — taunt slot 5 may fail!");
                }
            }
            else
            {
                _log($"[SKADI:Ultra] Role={_activeRole} does not require {ScrollOfEnrageName}.");
            }

            _scrollPrepared = true;
        }

        _phase = UltraPhase.AcceptQuest;
    }

    private async Task RestockScrollOfEnrageAsync(CancellationToken ct)
    {
        try
        {
            if (!string.Equals(_bot.Map.Name, "spellcraft", StringComparison.OrdinalIgnoreCase))
            {
                _bot.Map.Join("spellcraft-9999");
                await Task.Delay(1500, ct).ConfigureAwait(false);
            }

            if (FindItemInInventory("Zealous Ink") is null)
            {
                try
                {
                    _bot.Shops.Load(SpellcraftInkShopId);
                    await Task.Delay(600, ct).ConfigureAwait(false);
                    if (_bot.Shops.Items?.Any(i => string.Equals(i.Name, "Zealous Ink", StringComparison.OrdinalIgnoreCase)) == true)
                    {
                        _bot.Shops.BuyItem("Zealous Ink", 5);
                        await Task.Delay(700, ct).ConfigureAwait(false);
                    }
                }
                catch { }
            }

            for (int attempt = 0; attempt < 5 && !ct.IsCancellationRequested; attempt++)
            {
                InventoryItem? current = FindItemInInventory(ScrollOfEnrageName);
                if (current is not null && current.Quantity >= 5)
                    break;
                if (FindItemInInventory("Zealous Ink") is null)
                    break;

                _log($"[SKADI:Ultra] Crafting {ScrollOfEnrageName} via Spellcraft (batch {attempt + 1})...");
                try
                {
                    _bot.Send.Packet("%xt%zm%crafting%1%spellComplete%1%2330%%");
                }
                catch { }
                await Task.Delay(2500, ct).ConfigureAwait(false);
            }

            if (FindItemInInventory(ScrollOfEnrageName) is null)
            {
                try
                {
                    _bot.Shops.Load(SpellcraftScrollShopId);
                    await Task.Delay(600, ct).ConfigureAwait(false);
                    if (_bot.Shops.Items?.Any(i => string.Equals(i.Name, ScrollOfEnrageName, StringComparison.OrdinalIgnoreCase)) == true)
                    {
                        _bot.Shops.BuyItem(ScrollOfEnrageName, 20);
                        await Task.Delay(600, ct).ConfigureAwait(false);
                    }
                }
                catch { }
            }
        }
        catch (Exception ex)
        {
            _log($"[SKADI:Ultra] Restock {ScrollOfEnrageName} warning: {ex.Message}");
        }
    }

    private async Task RunAcceptQuestAsync(SkadiAssistConfigPayload cfg, CancellationToken ct)
    {
        if (!_questPrepared)
        {
            if (cfg.Ultra?.AutoAcceptQuest != false && _strategy.WeeklyQuestId > 0)
            {
                try
                {
                    int qid = _strategy.WeeklyQuestId;
                    if (!_bot.Quests.IsInProgress(qid))
                    {
                        _bot.Send.Packet($"%xt%zm%acceptQuest%{_bot.Map.RoomID}%{qid}%");
                        await Task.Delay(350, ct).ConfigureAwait(false);
                        _log($"[SKADI:Ultra] Requested weekly quest {qid} ({_strategy.BossName}).");
                    }
                }
                catch (Exception ex)
                {
                    _log($"[SKADI:Ultra] Quest accept warning: {ex.Message}");
                }
            }

            _questPrepared = true;
        }

        _phase = UltraPhase.JoinWaitEnter;
    }

    private async Task RunJoinAndWaitEnterAsync(
        SkadiAssistConfigPayload cfg,
        bool hasLeader,
        string leaderFullMap,
        string leaderCell,
        CancellationToken ct)
    {
        string targetFullMap;
        if (hasLeader)
        {
            if (string.IsNullOrWhiteSpace(leaderFullMap) ||
                !leaderFullMap.StartsWith(_strategy.MapName, StringComparison.OrdinalIgnoreCase))
            {
                if ((DateTimeOffset.UtcNow - _lastStatusLogUtc).TotalSeconds >= 6)
                {
                    _lastStatusLogUtc = DateTimeOffset.UtcNow;
                    _log($"[SKADI:Ultra] Waiting for Leader '{cfg.Leader}' to enter '{_strategy.MapName}' (currently '{leaderFullMap}')...");
                }
                await Task.Delay(500, ct).ConfigureAwait(false);
                return;
            }
            targetFullMap = leaderFullMap.Trim();
        }
        else
        {
            int room = Math.Clamp(cfg.Ultra?.RoomNumber ?? 9999, 1, 999999);
            targetFullMap = $"{_strategy.MapName}-{room}";
        }

        if (!string.Equals(_bot.Map.FullName, targetFullMap, StringComparison.OrdinalIgnoreCase))
        {
            if ((DateTimeOffset.UtcNow - _lastJoinAttemptUtc).TotalSeconds >= 4.5)
            {
                _lastJoinAttemptUtc = DateTimeOffset.UtcNow;
                _log($"[SKADI:Ultra] /join {targetFullMap} (Enter)...");
                try
                {
                    _bot.Send.Packet($"%xt%zm%cmd%{_bot.Map.RoomID}%tfer%{_bot.Player.Username}%{targetFullMap}%");
                }
                catch { }
            }
            await Task.Delay(500, ct).ConfigureAwait(false);
            return;
        }

        if (!string.Equals(_bot.Player.Cell, _strategy.EnterCell, StringComparison.OrdinalIgnoreCase))
        {
            try { _bot.Map.Jump(_strategy.EnterCell, "Spawn", autoCorrect: false); } catch { }
            await Task.Delay(350, ct).ConfigureAwait(false);
            return;
        }

        if (hasLeader)
        {
            string leaderName = cfg.Leader.Trim();
            PlayerInfo? leaderInfo = FindPlayerInMap(leaderName);
            bool leaderInBoss = string.Equals(leaderCell, _strategy.BossCell, StringComparison.OrdinalIgnoreCase)
                || (leaderInfo is not null && string.Equals(leaderInfo.Cell, _strategy.BossCell, StringComparison.OrdinalIgnoreCase));

            if (!leaderInBoss)
            {
                if ((DateTimeOffset.UtcNow - _lastStatusLogUtc).TotalSeconds >= 6)
                {
                    _lastStatusLogUtc = DateTimeOffset.UtcNow;
                    _log($"[SKADI:Ultra] Ready in Enter ({targetFullMap}) — waiting for Leader '{leaderName}' to enter {_strategy.BossCell}...");
                }
                await Task.Delay(400, ct).ConfigureAwait(false);
                return;
            }

            _log($"[SKADI:Ultra] Leader '{leaderName}' detected in {_strategy.BossCell} — jumping in!");
        }
        else
        {
            int expected = Math.Clamp(cfg.SquadCount > 0 ? cfg.SquadCount : (cfg.Ultra?.ExpectedSquadSize ?? 4), 1, 7);
            int presentCount = _bot.Map.Players?.Count ?? 1;
            if (presentCount < expected)
            {
                if ((DateTimeOffset.UtcNow - _lastStatusLogUtc).TotalSeconds >= 5)
                {
                    _lastStatusLogUtc = DateTimeOffset.UtcNow;
                    _log($"[SKADI:Ultra] Waiting in Enter ({targetFullMap}): {presentCount}/{expected} squad members present...");
                }
                await Task.Delay(450, ct).ConfigureAwait(false);
                return;
            }

            _log($"[SKADI:Ultra] Squad ready in Enter ({presentCount}/{expected}) — jumping into {_strategy.BossCell}!");
        }

        _strategy.Reset("enter-boss");
        _bossEngaged = false;
        _initialBuffCast = false;
        _pendingForceSkill = 0;
        _pendingForceWaitMs = 0;
        _lastMoveTarget = UltraMoveTarget.None;
        _phase = UltraPhase.FightingBoss;
    }

    private async Task RunFightingBossTickAsync(SkadiAssistConfigPayload cfg, CancellationToken ct)
    {
        string currentCell = _bot.Player.Cell ?? string.Empty;
        if (!string.Equals(currentCell, _strategy.BossCell, StringComparison.OrdinalIgnoreCase))
        {
            _strategy.EvaluateStateReset(_bot.Player.Alive, currentCell, 0, 0);
            if ((DateTimeOffset.UtcNow - _lastJumpAttemptUtc).TotalSeconds >= 2.0)
            {
                _lastJumpAttemptUtc = DateTimeOffset.UtcNow;
                try { _bot.Map.Jump(_strategy.BossCell, _strategy.BossPad, autoCorrect: false); } catch { }
            }
            await Task.Delay(300, ct).ConfigureAwait(false);
            return;
        }

        Monster? boss = FindBossInCell();
        int bossHp = boss?.HP ?? 0;
        int bossMaxHp = boss?.MaxHP ?? 0;

        UltraActionDecision resetCheck = _strategy.EvaluateStateReset(_bot.Player.Alive, currentCell, bossHp, bossMaxHp);
        if (resetCheck.ResetTriggered)
        {
            _pendingForceSkill = 0;
            _pendingForceWaitMs = 0;
            _lastMoveTarget = UltraMoveTarget.None;
            _initialBuffCast = false;
            _log($"[SKADI:Ultra] Counter reset to 0 ({resetCheck.EventLabel}).");
        }

        if (!_bot.Player.Alive || _bot.Player.Health <= 0)
        {
            await Task.Delay(350, ct).ConfigureAwait(false);
            return;
        }

        if (_bossEngaged && (boss is null || !boss.Alive || bossHp <= 0))
        {
            StopUltraSkill();
            _bossEngaged = false;
            _strategy.Reset("boss-defeated");
            _log($"[SKADI:Ultra] {_strategy.BossName} defeated!");
            await TryCompleteWeeklyQuestAsync(cfg, ct).ConfigureAwait(false);
            _phase = UltraPhase.Completed;
            return;
        }

        if (boss is not null && boss.Alive && bossHp > 0)
            _bossEngaged = true;

        if (_lastMoveTarget == UltraMoveTarget.None)
        {
            _lastMoveTarget = UltraMoveTarget.Out;
            var (outX, outY) = _strategy.OutPosition;
            try { _bot.Player.WalkTo(outX, outY); } catch { }
        }

        if (!_initialBuffCast)
        {
            _initialBuffCast = true;
            CastInitialRoleBuffs(_activeRole);
        }

        int healSkill = _strategy.GetSmartHealSkillIndex(_activeRole);
        if (healSkill > 0 && (DateTimeOffset.UtcNow - _lastHealUtc).TotalMilliseconds >= 900)
        {
            if (IsPartyBelowHpThreshold(SmartHealThresholdPercent))
            {
                _lastHealUtc = DateTimeOffset.UtcNow;
                try
                {
                    if (_bot.Skills.CanUseSkill(healSkill))
                        _bot.Skills.UseSkill(healSkill);
                }
                catch { }
            }
        }

        if (boss is not null && boss.Alive && bossHp > 0)
        {
            EnsureUltraSkillRunning(cfg);
            if (!_bot.Player.HasTarget || _bot.Player.Target?.MapID != boss.MapID)
            {
                try { _bot.Combat.Attack(boss.MapID); } catch { }
            }
        }

        await Task.Delay(250, ct).ConfigureAwait(false);
    }

    private async Task ExecuteForceSkillAsync(int skillIndex, int waitMs)
    {
        if (skillIndex <= 0)
            return;

        try
        {
            if (waitMs > 0)
                await Task.Delay(waitMs).ConfigureAwait(false);

            DateTimeOffset now = DateTimeOffset.UtcNow;
            if ((now - _lastForceSkillUtc).TotalMilliseconds < 350 && _pendingForceSkill == 0)
                return;

            Monster? boss = FindBossInCell();
            if (boss is not null && boss.Alive && (!_bot.Player.HasTarget || _bot.Player.Target?.MapID != boss.MapID))
                _bot.Combat.Attack(boss.MapID);

            DateTimeOffset readyDeadline = DateTimeOffset.UtcNow.AddMilliseconds(1500);
            while (!_bot.Skills.CanUseSkill(skillIndex) && DateTimeOffset.UtcNow < readyDeadline)
                await Task.Delay(80).ConfigureAwait(false);

            _bot.Skills.UseSkill(skillIndex);
            _bot.Skills.UseSkill(skillIndex);
            _lastForceSkillUtc = DateTimeOffset.UtcNow;
            if (_pendingForceSkill == skillIndex)
            {
                _pendingForceSkill = 0;
                _pendingForceWaitMs = 0;
            }
            string label = skillIndex == 5 ? $"Slot 5 ({ScrollOfEnrageName})" : $"Slot {skillIndex}";
            _log($"[SKADI:Ultra] ForceSkill -> {label} cast (wait={waitMs}ms, counter={_strategy.CurrentCounter}).");
        }
        catch { }
    }

    private void CastInitialRoleBuffs(SkadiUltraRole role)
    {
        try
        {
            if (role == SkadiUltraRole.LOO)
            {
                if (_bot.Skills.CanUseSkill(2)) _bot.Skills.UseSkill(2);
                if (_bot.Skills.CanUseSkill(3)) _bot.Skills.UseSkill(3);
            }
            else if (role == SkadiUltraRole.AP)
            {
                if (_bot.Skills.CanUseSkill(2)) _bot.Skills.UseSkill(2);
                if (_bot.Skills.CanUseSkill(4)) _bot.Skills.UseSkill(4);
            }
            else if (role == SkadiUltraRole.LR)
            {
                if (_bot.Skills.CanUseSkill(3)) _bot.Skills.UseSkill(3);
                if (_bot.Skills.CanUseSkill(4)) _bot.Skills.UseSkill(4);
            }
        }
        catch { }
    }

    private void EnsureUltraSkillRunning(SkadiAssistConfigPayload cfg)
    {
        string currentClass = _bot.Flash.GetGameObject<string>("world.myAvatar.objData.strClassName")
            ?? _bot.Player.CurrentClass?.Name
            ?? ResolveTargetClassForRole(_activeRole, cfg.CustomClass);

        string key = $"{_activeRole}|{currentClass}|{cfg.CustomSkillPreset}";
        if (_skillStarted && string.Equals(_activeSkillKey, key, StringComparison.OrdinalIgnoreCase))
            return;

        try
        {
            if (_activeRole == SkadiUltraRole.DPS)
            {
                if (SkadiAuraSkillCatalog.TryResolveNamedPreset(cfg.CustomSkillPreset, out var namedPreset, out ClassUseMode? namedMode))
                {
                    if (namedMode.HasValue && !string.IsNullOrWhiteSpace(currentClass))
                        _bot.Skills.StartAdvanced(currentClass, autoEquip: false, useMode: namedMode.Value);
                    else
                        _bot.Skills.StartAdvanced(namedPreset.Skills, namedPreset.Timeout, namedPreset.UseMode);
                }
                else if (SkadiAuraSkillCatalog.TryGetOptimizedForClass(currentClass, out var auraPreset))
                {
                    _bot.Skills.StartAdvanced(auraPreset.Skills, auraPreset.Timeout, auraPreset.UseMode);
                }
                else if (!string.IsNullOrWhiteSpace(currentClass))
                {
                    _bot.Skills.StartAdvanced(currentClass, autoEquip: false, useMode: ClassUseMode.Solo);
                }
                else
                {
                    _bot.Skills.StartAdvanced("1 | 2 | 3 | 4");
                }
            }
            else
            {
                string rotation = _activeRole switch
                {
                    SkadiUltraRole.LR => "2 | 3 | 4",
                    SkadiUltraRole.AP => "1 | 2 | 3 | 4",
                    SkadiUltraRole.LOO => "1 | 2 | 3 | 4",
                    _ => "1 | 2 | 3 | 4"
                };
                _bot.Skills.StartAdvanced(rotation, 120, SkillUseMode.UseIfAvailable);
            }

            _activeSkillKey = key;
            _skillStarted = true;
        }
        catch { }
    }

    private void StopUltraSkill()
    {
        if (_skillStarted)
        {
            try { _bot.Skills.Stop(); } catch { }
            _skillStarted = false;
            _activeSkillKey = string.Empty;
        }
    }

    private async Task TryCompleteWeeklyQuestAsync(SkadiAssistConfigPayload cfg, CancellationToken ct)
    {
        if (cfg.Ultra?.AutoAcceptQuest == false || _strategy.WeeklyQuestId <= 0)
            return;

        int qid = _strategy.WeeklyQuestId;
        try
        {
            await Task.Delay(800, ct).ConfigureAwait(false);
            if (_bot.Quests.IsInProgress(qid) && _bot.Quests.CanComplete(qid))
            {
                _bot.Quests.Complete(qid);
                _log($"[SKADI:Ultra] Completed weekly quest {qid} ({_strategy.BossName})!");
            }
        }
        catch (Exception ex)
        {
            _log($"[SKADI:Ultra] Complete quest {qid} warning: {ex.Message}");
        }
    }

    private async Task<bool> EnsureItemInInventoryAndEquipAsync(string itemName, bool isUsable, CancellationToken ct)
    {
        try
        {
            if (!_bot.Inventory.Contains(itemName))
            {
                _bot.Bank.Open();
                await Task.Delay(450, ct).ConfigureAwait(false);
                if (_bot.Bank.Contains(itemName))
                {
                    _bot.Bank.ToInventory(itemName);
                    await Task.Delay(450, ct).ConfigureAwait(false);
                }
            }

            if (!_bot.Inventory.Contains(itemName))
                return false;

            if (isUsable)
            {
                InventoryItem? item = FindItemInInventory(itemName);
                if (item is not null)
                    _bot.Inventory.EquipUsableItem(item);
            }
            else
            {
                _bot.Inventory.EquipItem(itemName);
            }

            await Task.Delay(500, ct).ConfigureAwait(false);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private InventoryItem? FindItemInInventory(string name)
    {
        try
        {
            return _bot.Inventory.Items?.FirstOrDefault(i =>
                !string.IsNullOrWhiteSpace(i.Name) &&
                string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return null;
        }
    }

    private Monster? FindBossInCell()
    {
        try
        {
            List<Monster>? monsters = _bot.Monsters.CurrentMonsters;
            if (monsters is null || monsters.Count == 0)
                return null;
            return monsters.FirstOrDefault(m =>
                    !string.IsNullOrWhiteSpace(m.Name) &&
                    m.Name.Contains(_strategy.BossName, StringComparison.OrdinalIgnoreCase))
                ?? monsters.OrderByDescending(m => m.MaxHP).FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }

    private PlayerInfo? FindPlayerInMap(string username)
    {
        try
        {
            if (_bot.Map.TryGetPlayer(username, out PlayerInfo? direct) && direct is not null)
                return direct;
            return _bot.Map.Players?.FirstOrDefault(p =>
                !string.IsNullOrWhiteSpace(p.Name) &&
                string.Equals(p.Name, username, StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return null;
        }
    }

    private bool IsPartyBelowHpThreshold(int thresholdPercent)
    {
        try
        {
            int hp = _bot.Player.Health;
            int maxHp = _bot.Player.MaxHealth;
            if (maxHp > 0 && hp > 0 && (hp * 100 / maxHp) < thresholdPercent)
                return true;

            List<PlayerInfo>? cellPlayers = _bot.Map.CellPlayers;
            if (cellPlayers is not null)
            {
                foreach (PlayerInfo p in cellPlayers)
                {
                    if (p.MaxHP > 0 && p.HP > 0 && (p.HP * 100 / p.MaxHP) < thresholdPercent)
                        return true;
                }
            }
        }
        catch { }
        return false;
    }

    private string ResolveTargetClassForRole(SkadiUltraRole role, string? customClassOverride)
    {
        return _strategy.GetCanonicalClassName(role, customClassOverride);
    }

    private SkadiUltraRole ResolveEffectiveRole(SkadiAssistConfigPayload cfg, string? leaderClass)
    {
        if (cfg.AssignedUltraRole != SkadiUltraRole.Auto)
            return cfg.AssignedUltraRole;
        if (cfg.Ultra is not null && cfg.Ultra.DefaultRole != SkadiUltraRole.Auto)
            return cfg.Ultra.DefaultRole;
        return UltraSpeakerStrategy.ResolveFallbackRole(cfg.SquadIndex, cfg.Leader, leaderClass);
    }

    private void EnsureStrategyForBoss(SkadiUltraBoss boss)
    {
        if (_strategy.Boss == boss)
            return;
        _strategy = boss switch
        {
            SkadiUltraBoss.UltraSpeaker => new UltraSpeakerStrategy(),
            _ => new UltraSpeakerStrategy()
        };
    }

    public void Dispose()
    {
        OnDeactivated(scriptOwnsBot: false);
    }
}
#endif
