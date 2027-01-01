// © 2026 Wstratos & Nguyen Gia Bao. All rights reserved.
#if !IS_WINDOWS
using Newtonsoft.Json.Linq;
using MacSkua.Skadi.Flash;
using Skua.App.Avalonia.Flash;
using MacSkua.Skadi.Models;
using Skua.Core.Interfaces;
using Skua.Core.Models.Items;
using Skua.Core.Models.Monsters;
using Skua.Core.Models.Players;
using Skua.Core.Models.Skills;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace MacSkua.Skadi.Services;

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

    private const string ScrollOfEnrageName = SkadiUltraScrollService.ScrollOfEnrageName;
    private const int SmartHealThresholdPercent = 75;

    private readonly IScriptInterface _bot;
    private readonly RawTcpFlashUtil _rawFlash;
    private readonly Action<string> _log;

    private IUltraBossStrategy _strategy;
    private UltraPhase _phase = UltraPhase.Idle;
    private SkadiUltraRole _activeRole = SkadiUltraRole.Auto;
    private bool _skillStarted;
    private bool _skillPaused;
    private string _activeSkillKey = string.Empty;
    private bool _bossEngaged;
    private bool _initialBuffCast;
    private bool _loggedDeathInBoss;
    private bool _ultraCounterActive;
    private DateTimeOffset _ultraCounterUntilUtc = DateTimeOffset.MinValue;
    private string _activeRoomKey = string.Empty;
    private string _lastAliveSelfAuras = string.Empty;
    private bool _scrollPrepared;
    private bool _potionsConsumedThisRun;
    private bool _scrollRestockFailed;
    private bool _lifeStealScrollEquipped;
    private bool _safeHealUsedThisWindow;
    private bool _darkonQuashReleased;
    private bool _darkonReachedLowHp;
    private bool _darkonPhase3Latched;
    private bool _classPrepared;
    private bool _questPrepared;
    private bool _housePrepared;
    private DateTimeOffset _lastJoinAttemptUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastJumpAttemptUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastHealUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastForceSkillUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastSlot5CastUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastStatusLogUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _enterReadySinceUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _completedEnteredUtc = DateTimeOffset.MinValue;
    private bool _loggedAllSquadDone;
    private string _lastAllScannedSessionId = string.Empty;
    private string _activeAllQueueSessionId = string.Empty;
    private UltraMoveTarget _lastMoveTarget = UltraMoveTarget.None;
    private volatile int _pendingForceSkill;
    private volatile int _pendingForceWaitMs;
    private string _currentBossName = string.Empty;
    private volatile int _currentBossHp;
    private volatile int _currentBossMaxHp;
    private volatile IReadOnlyList<(string Name, int Hp, int MaxHp)> _currentAddStatus = Array.Empty<(string, int, int)>();

    public UltraPhase CurrentPhase => _phase;
    public SkadiUltraRole ActiveRole => _activeRole;
    public IUltraBossStrategy Strategy => _strategy;
    public string CurrentBossName => _currentBossName;
    public int CurrentBossHp => _currentBossHp;
    public int CurrentBossMaxHp => _currentBossMaxHp;
    public IReadOnlyList<(string Name, int Hp, int MaxHp)> CurrentAddStatus => _currentAddStatus;

    public SkadiUltraAssist(IScriptInterface bot, RawTcpFlashUtil rawFlash, Action<string> log)
    {
        _bot = bot;
        _rawFlash = rawFlash;
        _log = log;
        _strategy = new UltraSpeakerStrategy();
    }

    public void OnActivated(SkadiAssistConfigPayload cfg)
    {
        if (cfg.Ultra?.Boss == SkadiUltraBoss.ALL)
        {
            StopUltraSkill();
            _phase = UltraPhase.Idle;
            return;
        }

        string incomingAllSession = cfg.Ultra?.AllQueueSessionId ?? string.Empty;
        bool allSessionChanged = !string.Equals(_activeAllQueueSessionId, incomingAllSession, StringComparison.Ordinal);
        _activeAllQueueSessionId = incomingAllSession;

        bool bossChanged = EnsureStrategyForBoss(cfg.Ultra?.Boss ?? SkadiUltraBoss.UltraSpeaker);
        SkadiUltraRole resolved = ResolveEffectiveRole(cfg, cfg.LeaderClass);
        bool roleChanged = resolved != _activeRole;

        _activeRole = resolved;
        if (_phase == UltraPhase.Idle || roleChanged || bossChanged || allSessionChanged)
        {
            _phase = UltraPhase.PrepHouse;
            _housePrepared = false;
            _classPrepared = false;
            _scrollPrepared = false;
            _potionsConsumedThisRun = false;
            _scrollRestockFailed = false;
            _lifeStealScrollEquipped = false;
            _safeHealUsedThisWindow = false;
            _questPrepared = false;
            _bossEngaged = false;
            _loggedAllSquadDone = false;
            _initialBuffCast = false;
            _ultraCounterActive = false;
            _ultraCounterUntilUtc = DateTimeOffset.MinValue;
            try { _bot.Combat.StopAttacking = false; } catch { }
            _pendingForceSkill = 0;
            _pendingForceWaitMs = 0;
            _currentBossName = string.Empty;
            _currentBossHp = 0;
            _currentBossMaxHp = 0;
            _currentAddStatus = Array.Empty<(string, int, int)>();
            _lastMoveTarget = UltraMoveTarget.None;
            _strategy.Reset("activated");
            StopUltraSkill();

            try
            {
                _bot.Options.AcceptACDrops = true;
                if (!_bot.Drops.Enabled)
                    _bot.Drops.Start();
            }
            catch { }

            string flowName = string.IsNullOrWhiteSpace(cfg.Leader)
                ? $"SKADI-only (room {cfg.Ultra?.RoomNumber ?? 9999})"
                : $"Launcher+SKADI (Leader='{cfg.Leader}', LeaderClass='{cfg.LeaderClass}')";
            _log($"[SKADI:Ultra] Active - Boss={_strategy.Boss}, Role={_activeRole}, Flow={flowName}. CopyWalk/AlwaysGoto/PassiveAttack/AntiCounter locked OFF.");
            LogReadinessPreCheck(cfg);
        }
    }

    private void LogReadinessPreCheck(SkadiAssistConfigPayload cfg)
    {
        try
        {
            string targetClass = ResolveTargetClassForRole(_activeRole, cfg.CustomClass);
            bool hasClass = string.IsNullOrWhiteSpace(targetClass) ||
                _bot.Inventory.Contains(targetClass) ||
                _bot.Bank.Contains(targetClass);
            bool needsEnrage = _strategy.RequiresEnrageScroll(_activeRole);
            bool hasEnrage = !needsEnrage ||
                _bot.Inventory.Contains(ScrollOfEnrageName) ||
                _bot.Bank.Contains(ScrollOfEnrageName);

            string classStatus = string.IsNullOrWhiteSpace(targetClass)
                ? "Current"
                : (hasClass ? $"{targetClass} (OK)" : $"{targetClass} (MISSING)");
            string enrageStatus = !needsEnrage ? "Not needed" : (hasEnrage ? "OK" : "Missing (will craft)");
            _log($"[SKADI:Ultra] Readiness: Boss={_strategy.BossName}, Map=/{_strategy.MapName}, Quest=#{_strategy.WeeklyQuestId}, Class={classStatus}, Enrage={enrageStatus}");
        }
        catch { }
    }

    public void OnDeactivated(bool scriptOwnsBot)
    {
        _phase = UltraPhase.Idle;
        _pendingForceSkill = 0;
        _pendingForceWaitMs = 0;
        _bossEngaged = false;
        _initialBuffCast = false;
        _ultraCounterActive = false;
        _ultraCounterUntilUtc = DateTimeOffset.MinValue;
        try { _bot.Combat.StopAttacking = false; } catch { }
        _lastMoveTarget = UltraMoveTarget.None;
        _strategy.Reset("deactivated");
        if (!scriptOwnsBot)
            StopUltraSkill();
        else
        {
            _skillStarted = false;
            _skillPaused = false;
        }
    }

    public void OnCtPacket(JObject ctObj, SkadiAssistConfigPayload cfg)
    {
        if (_phase != UltraPhase.FightingBoss && _phase != UltraPhase.JoinWaitEnter)
            return;

        string currentMap = _bot.Map.Name ?? string.Empty;
        if (!string.Equals(currentMap, _strategy.MapName, StringComparison.OrdinalIgnoreCase))
            return;

        string currentCell = _bot.Player.Cell ?? string.Empty;
        bool inBossCell = string.Equals(currentCell, _strategy.BossCell, StringComparison.OrdinalIgnoreCase);

        if (!inBossCell || _phase != UltraPhase.FightingBoss)
            return;

        SkadiUltraRole role = _activeRole != SkadiUltraRole.Auto
            ? _activeRole
            : ResolveEffectiveRole(cfg, cfg.LeaderClass);
        string equippedClass = _bot.Flash.GetGameObject<string>("world.myAvatar.objData.strClassName")
            ?? _bot.Player.CurrentClass?.Name
            ?? string.Empty;

        try
        {
            if (ctObj["p"] is JObject pMap)
            {
                string myName = _bot.Player.Username ?? string.Empty;
                JProperty? myProp = pMap.Properties().FirstOrDefault(p =>
                    string.Equals(p.Name, myName, StringComparison.OrdinalIgnoreCase));
                if (myProp?.Value is JObject myP)
                {
                    int newHp = myP["intHP"]?.Value<int>() ?? -1;
                    int newState = myP["intState"]?.Value<int>() ?? -1;
                    if ((newHp == 0 || newState == 0) && !_loggedDeathInBoss)
                    {
                        var hits = new List<string>();
                        if (ctObj["sarsa"] is JArray sarsa)
                        {
                            foreach (JObject s in sarsa.OfType<JObject>())
                            {
                                string cInf = s["cInf"]?.Value<string>() ?? "";
                                if (s["a"] is JArray aList)
                                {
                                    foreach (JObject hit in aList.OfType<JObject>())
                                    {
                                        string hpDmg = hit["hp"]?.ToString() ?? "";
                                        string typ = hit["type"]?.Value<string>() ?? "";
                                        string tInf = hit["tInf"]?.Value<string>() ?? "";
                                        hits.Add($"{cInf}->{tInf}:{hpDmg}({typ})");
                                    }
                                }
                            }
                        }
                        string bossAurasStr = string.Empty;
                        try
                        {
                            var bAuras = _bot.Target.Auras;
                            if (bAuras is { Count: > 0 })
                                bossAurasStr = string.Join(", ", bAuras.Select(a => $"{a.Name}({a.Value})"));
                        }
                        catch { }
                        string animsStr = ctObj["anims"] is JArray animArr
                            ? string.Join("; ", animArr.OfType<JObject>().Select(x => x["msg"]?.Value<string>() ?? x["strFrame"]?.Value<string>() ?? "").Where(x => !string.IsNullOrEmpty(x)))
                            : string.Empty;
                        _log($"[SKADI:Ultra] FATAL_CT counter={_strategy.CurrentCounter} Role={_activeRole} hits=[{string.Join(", ", hits.Take(6))}] anims=[{animsStr}] selfAuras=[{_lastAliveSelfAuras}] bossAuras=[{bossAurasStr}]");
                    }
                    else if (newHp > 0)
                    {
                        try
                        {
                            var sAuras = _bot.Self.Auras;
                            if (sAuras is { Count: > 0 })
                                _lastAliveSelfAuras = string.Join(", ", sAuras.Select(a => $"{a.Name}({a.Value})"));
                        }
                        catch { }
                    }
                }
            }
        }
        catch { }

        if (_strategy.RequiresCounterPause && ctObj["a"] is JArray counterAuraEntries)
        {
            foreach (JObject entry in counterAuraEntries.OfType<JObject>())
            {
                string? cmd = entry["cmd"]?.Value<string>();
                if (!string.Equals(cmd, "aura+", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(cmd, "aura-", StringComparison.OrdinalIgnoreCase))
                    continue;

                bool isCounterAura = false;
                double auraDurSec = 6.0;
                if (entry["auras"] is JArray auraList)
                {
                    foreach (JObject a in auraList.OfType<JObject>())
                    {
                        string? nam = a["nam"]?.Value<string>();
                        if (!string.IsNullOrWhiteSpace(nam) &&
                            nam.Contains("Counter Attack", StringComparison.OrdinalIgnoreCase))
                        {
                            isCounterAura = true;
                            if (a["dur"] is JToken durTok && double.TryParse(durTok.ToString(), out double parsedDur) && parsedDur > 0.5 && parsedDur < 30.0)
                                auraDurSec = parsedDur;
                            break;
                        }
                    }
                }
                else if (entry["aura"] is JObject singleAura)
                {
                    string? nam = singleAura["nam"]?.Value<string>();
                    if (!string.IsNullOrWhiteSpace(nam) &&
                        nam.Contains("Counter Attack", StringComparison.OrdinalIgnoreCase))
                    {
                        isCounterAura = true;
                        if (singleAura["dur"] is JToken durTok && double.TryParse(durTok.ToString(), out double parsedDur) && parsedDur > 0.5 && parsedDur < 30.0)
                            auraDurSec = parsedDur;
                    }
                }

                if (!isCounterAura)
                    continue;

                if (string.Equals(cmd, "aura+", StringComparison.OrdinalIgnoreCase))
                {
                    _ultraCounterActive = true;
                    DateTimeOffset until = DateTimeOffset.UtcNow.AddSeconds(auraDurSec + 0.6);
                    if (until > _ultraCounterUntilUtc)
                        _ultraCounterUntilUtc = until;
                    PauseUltraSkill();
                    try
                    {
                        _bot.Combat.StopAttacking = true;
                        _bot.Combat.CancelAutoAttack();
                        _bot.Combat.CancelTarget();
                    }
                    catch { }
                }
                else
                {
                    _ultraCounterUntilUtc = DateTimeOffset.UtcNow.AddMilliseconds(250);
                }
            }
        }

        UltraActionDecision decision = _strategy.ProcessCtPacket(ctObj, role, equippedClass);
        if (string.IsNullOrEmpty(decision.EventLabel))
            return;

        if (string.Equals(decision.EventLabel, "COUNTER_PREPARE", StringComparison.OrdinalIgnoreCase))
        {
            _ultraCounterActive = true;
            _ultraCounterUntilUtc = DateTimeOffset.UtcNow.AddSeconds(7.5);
            PauseUltraSkill();
            try
            {
                _bot.Combat.StopAttacking = true;
                _bot.Combat.CancelAutoAttack();
                _bot.Combat.CancelTarget();
            }
            catch { }
            _log($"[SKADI:Ultra] {_strategy.BossName} preparing Counter Attack -> pausing skills & attacks (7.5s / until aura clears).");
            return;
        }

        int selfHp = _bot.Player.Health;
        int selfMaxHp = _bot.Player.MaxHealth;
        Monster? bossNow = FindBossInCell();
        int bossPct = (bossNow is not null && bossNow.MaxHP > 0)
            ? (int)Math.Round(bossNow.HP * 100.0 / bossNow.MaxHP)
            : -1;

        bool isTauntBeat = string.Equals(decision.EventLabel, "TRUTH", StringComparison.OrdinalIgnoreCase) ||
                           string.Equals(decision.EventLabel, "LISTEN", StringComparison.OrdinalIgnoreCase);
        if (isTauntBeat && _bot.Player.Alive && selfHp > 0)
        {
            PublishSharedCounter(decision.Counter, _strategy.CurrentTauntTurn);
        }

        if (isTauntBeat && decision.ForceSkillIndex == 0 && _bot.Player.Alive && selfHp > 0 &&
            role is SkadiUltraRole.LR or SkadiUltraRole.LOO or SkadiUltraRole.AP or SkadiUltraRole.DPS)
        {
            int beatCounter = decision.Counter == 2 && _strategy.CurrentTauntTurn > 15
                ? 15
                : Math.Max(0, decision.Counter - 1);
            if (ShouldTakeBackupTaunt(role, beatCounter, out string deadPrimaryRole))
            {
                decision = decision with { ForceSkillIndex = 5, ForceSkillWaitMs = 0 };
                _log($"[SKADI:Ultra] BackupTaunt -> Role={role} taking over Slot 5 for dead/absent {deadPrimaryRole} (counter={decision.Counter})!");
            }
        }

        if (string.Equals(decision.EventLabel, "CRYSTAL_CHARGE", StringComparison.OrdinalIgnoreCase) &&
            decision.ForceSkillIndex == 0 && _bot.Player.Alive && selfHp > 0 &&
            _strategy is UltraGramielStrategy gramielStratForBackup &&
            (DateTimeOffset.UtcNow - _lastSlot5CastUtc).TotalSeconds >= 9.0)
        {
            string? partnerTag = UltraGramielStrategy.GetCrystalPartnerRoleTag(role);
            if (!string.IsNullOrEmpty(partnerTag) && !IsRoleAliveInBoss(partnerTag))
            {
                gramielStratForBackup.ExtendTauntTargetHold();
                decision = decision with { ForceSkillIndex = 5, ForceSkillWaitMs = 0 };
                _log($"[SKADI:Ultra] BackupTaunt -> Role={role} covering dead/absent {partnerTag} on CRYSTAL_CHARGE (counter={decision.Counter})!");
            }
        }

        _log($"[SKADI:Ultra] ct={decision.EventLabel} -> counter={decision.Counter} (Role={role}, ForceSkill={decision.ForceSkillIndex}@{decision.ForceSkillWaitMs}ms, Move={decision.MoveTarget}, HP={selfHp}/{selfMaxHp}, Boss={bossPct}%)");

        if (isTauntBeat && role == SkadiUltraRole.AP && _bot.Player.Alive && selfHp > 0)
        {
            int sealDelayMs = decision.ForceSkillIndex == 5 ? 280 : 0;
            _ = Task.Run(async () =>
            {
                try
                {
                    if (sealDelayMs > 0)
                        await Task.Delay(sealDelayMs).ConfigureAwait(false);
                    DateTimeOffset deadline = DateTimeOffset.UtcNow.AddMilliseconds(900);
                    while (!_bot.Skills.CanUseSkill(3) && DateTimeOffset.UtcNow < deadline)
                        await Task.Delay(60).ConfigureAwait(false);
                    if (_bot.Player.Alive && _bot.Skills.CanUseSkill(3))
                        _bot.Skills.UseSkill(3);
                }
                catch { }
            });
        }

        bool isZoneWalkEvent = string.Equals(decision.EventLabel, "ZONE_A", StringComparison.OrdinalIgnoreCase) ||
                               string.Equals(decision.EventLabel, "ZONE_B", StringComparison.OrdinalIgnoreCase) ||
                               string.Equals(decision.EventLabel, "ZONE_CLEAR", StringComparison.OrdinalIgnoreCase);
        if (decision.MoveTarget != UltraMoveTarget.None && (decision.MoveTarget != _lastMoveTarget || isZoneWalkEvent))
        {
            _lastMoveTarget = decision.MoveTarget;
            var (x, y) = decision.MoveTarget switch
            {
                UltraMoveTarget.In => _strategy.InPosition,
                UltraMoveTarget.Center => (500, 420),
                _ => _strategy.OutPosition
            };
            try
            {
                _bot.Player.WalkTo(x, y);
            }
            catch { }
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

        if (_strategy.Boss == SkadiUltraBoss.UltraSpeaker &&
            string.Equals(decision.EventLabel, "ZONE_A", StringComparison.OrdinalIgnoreCase) &&
            role is SkadiUltraRole.AP or SkadiUltraRole.LR && _bot.Player.Alive && selfHp > 0)
        {
            int delayMs = role == SkadiUltraRole.AP ? 1800 : 2400;
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(delayMs).ConfigureAwait(false);
                    DateTimeOffset deadline = DateTimeOffset.UtcNow.AddMilliseconds(900);
                    while (!_bot.Skills.CanUseSkill(3) && DateTimeOffset.UtcNow < deadline)
                        await Task.Delay(60).ConfigureAwait(false);
                    if (_bot.Player.Alive && _bot.Skills.CanUseSkill(3))
                        _bot.Skills.UseSkill(3);
                }
                catch { }
            });
        }

        if (_strategy.Boss == SkadiUltraBoss.UltraDarkon && role == SkadiUltraRole.AP &&
            decision.ForceSkillIndex == 2 && _darkonPhase3Latched && _bot.Player.Alive && selfHp > 0)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(3800).ConfigureAwait(false);
                    if (_bot.Player.Alive && _darkonPhase3Latched)
                        await ExecuteForceSkillAsync(2, 0).ConfigureAwait(false);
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
        if (cfg.Ultra?.Boss == SkadiUltraBoss.ALL)
        {
            await RunAllQuestScanTickAsync(cfg, ct).ConfigureAwait(false);
            return;
        }

        string incomingAllSession = cfg.Ultra?.AllQueueSessionId ?? string.Empty;
        bool allSessionChanged = !string.Equals(_activeAllQueueSessionId, incomingAllSession, StringComparison.Ordinal);
        bool bossChanged = EnsureStrategyForBoss(cfg.Ultra?.Boss ?? SkadiUltraBoss.UltraSpeaker);
        if (bossChanged || allSessionChanged)
        {
            OnActivated(cfg);
            return;
        }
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
                await RunEnsureScrollAsync(cfg, ct).ConfigureAwait(false);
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
            {
                string curMap = _bot.Map.Name ?? string.Empty;
                if (string.Equals(curMap, _strategy.MapName, StringComparison.OrdinalIgnoreCase))
                {
                    if (string.Equals(_bot.Player.Cell, _strategy.BossCell, StringComparison.OrdinalIgnoreCase))
                    {
                        try { _bot.Map.Jump(_strategy.EnterCell, "Spawn", autoCorrect: false); } catch { }
                        await Task.Delay(350, ct).ConfigureAwait(false);
                        return;
                    }

                    bool leaderBackInBoss = hasLeader && string.Equals(leaderCell, _strategy.BossCell, StringComparison.OrdinalIgnoreCase);
                    if (leaderBackInBoss)
                    {
                        _strategy.Reset("next-pull-leader");
                        _loggedAllSquadDone = false;
                        _phase = UltraPhase.JoinWaitEnter;
                        _log("[SKADI:Ultra] Leader entered Boss for next pull - re-arming Ultra strategy...");
                        return;
                    }

                    if (!hasLeader)
                    {
                        bool myQuestPending = cfg.Ultra?.AutoAcceptQuest != false &&
                                              _strategy.WeeklyQuestId > 0 &&
                                              _bot.Quests.IsInProgress(_strategy.WeeklyQuestId);
                        PublishQuestCompletionStatus(_activeRoomKey, done: !myQuestPending);

                        if (myQuestPending || HasAnySquadMemberPendingQuest(_activeRoomKey))
                        {
                            if ((DateTimeOffset.UtcNow - _completedEnteredUtc).TotalSeconds >= 18.0)
                            {
                                _strategy.Reset("next-pull-pending-quest");
                                _loggedAllSquadDone = false;
                                _phase = UltraPhase.JoinWaitEnter;
                                _log($"[SKADI:Ultra] Squad member still needs quest #{_strategy.WeeklyQuestId} - regrouping in Enter for next pull...");
                                return;
                            }
                        }
                        else if (!_loggedAllSquadDone)
                        {
                            _loggedAllSquadDone = true;
                            _log($"[SKADI:Ultra] All squad members completed quest #{_strategy.WeeklyQuestId} ({_strategy.BossName}) - parked safely in Enter.");
                            if (!string.IsNullOrWhiteSpace(cfg.Ultra?.AllQueueSessionId))
                            {
                                SkadiUltraAllCoordinator.PublishBossFinished(
                                    cfg.Ultra.AllQueueSessionId,
                                    _bot.Player.Username ?? string.Empty,
                                    _strategy.Boss);
                            }
                        }
                    }
                }
                await Task.Delay(1000, ct).ConfigureAwait(false);
                break;
            }
        }
    }

    private async Task RunAllQuestScanTickAsync(SkadiAssistConfigPayload cfg, CancellationToken ct)
    {
        string sessionId = cfg.Ultra?.AllQueueSessionId ?? string.Empty;
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            await Task.Delay(500, ct).ConfigureAwait(false);
            return;
        }

        if (!string.Equals(_lastAllScannedSessionId, sessionId, StringComparison.Ordinal))
        {
            _lastAllScannedSessionId = sessionId;
            StopUltraSkill();
            List<int> completed = new();
            try
            {
                int roomId = _bot.Map.RoomID > 0 ? _bot.Map.RoomID : 1;
                string idsJoined = string.Join("%", SkadiUltraAllCoordinator.AllUltraQuestIds);
                _bot.Send.Packet($"%xt%zm%getQuests%{roomId}%{idsJoined}%");
                await Task.Delay(750, ct).ConfigureAwait(false);

                foreach (int qid in SkadiUltraAllCoordinator.AllUltraQuestIds)
                {
                    try
                    {
                        if (_bot.Quests.IsDailyComplete(qid))
                            completed.Add(qid);
                    }
                    catch { }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { }

            string username = _bot.Player.Username ?? string.Empty;
            SkadiUltraAllCoordinator.PublishQuestScan(sessionId, username, completed);
            _log($"[SKADI:UltraAll] Quest scan complete: {completed.Count}/{SkadiUltraAllCoordinator.AllUltraQuestIds.Length} Ultra quests already completed.");
        }

        await Task.Delay(500, ct).ConfigureAwait(false);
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
                    _bot.Combat.CancelAutoAttack();
                    _bot.Combat.CancelTarget();
                    if (!string.Equals(curCell, "Enter", StringComparison.OrdinalIgnoreCase))
                        _bot.Map.Jump("Enter", "Spawn", autoCorrect: false);
                }
                catch { }

                DateTimeOffset safeDeadline = DateTimeOffset.UtcNow.AddSeconds(10);
                while ((!_bot.Player.Alive || _bot.Player.InCombat) && DateTimeOffset.UtcNow < safeDeadline && !ct.IsCancellationRequested)
                    await Task.Delay(350, ct).ConfigureAwait(false);

                try
                {
                    _bot.Send.Packet($"%xt%zm%house%1%{_bot.Player.Username}%");
                }
                catch { }
                await Task.Delay(1200, ct).ConfigureAwait(false);

                if (_bot.Player.MaxHealth > 0 && _bot.Player.Health < (int)(_bot.Player.MaxHealth * 0.90))
                {
                    try { _bot.Player.Rest(); } catch { }
                    DateTimeOffset restDeadline = DateTimeOffset.UtcNow.AddSeconds(4);
                    while (_bot.Player.MaxHealth > 0 && _bot.Player.Health < (int)(_bot.Player.MaxHealth * 0.90) &&
                           DateTimeOffset.UtcNow < restDeadline && !ct.IsCancellationRequested)
                        await Task.Delay(300, ct).ConfigureAwait(false);
                }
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

            string targetClass = ResolveTargetClassForRole(_activeRole, cfg.CustomClass);

            if (!string.IsNullOrWhiteSpace(targetClass))
            {
                if (!string.Equals(currentClass, targetClass, StringComparison.OrdinalIgnoreCase))
                {
                    _log($"[SKADI:Ultra] Role={_activeRole} -> equipping '{targetClass}'...");
                    bool equipped = await EnsureItemInInventoryAndEquipAsync(targetClass, isUsable: false, ct).ConfigureAwait(false);
                    if (!equipped && _activeRole == SkadiUltraRole.LR &&
                        string.Equals(targetClass, "StoneCrusher", StringComparison.OrdinalIgnoreCase))
                    {
                        _log("[SKADI:Ultra] StoneCrusher not found — falling back to Legion Revenant for LR slot...");
                        equipped = await EnsureItemInInventoryAndEquipAsync("Legion Revenant", isUsable: false, ct).ConfigureAwait(false);
                    }
                    if (!equipped && _activeRole == SkadiUltraRole.DPS &&
                        string.Equals(targetClass, "StoneCrusher", StringComparison.OrdinalIgnoreCase))
                    {
                        _log("[SKADI:Ultra] StoneCrusher not found — trying Chaos Avenger for DPS...");
                        equipped = await EnsureItemInInventoryAndEquipAsync("Chaos Avenger", isUsable: false, ct).ConfigureAwait(false);
                    }
                    if (!equipped && _activeRole == SkadiUltraRole.DPS &&
                        string.Equals(targetClass, "LightCaster", StringComparison.OrdinalIgnoreCase))
                    {
                        _log("[SKADI:Ultra] LightCaster not found — falling back to Verus DoomKnight for DPS...");
                        equipped = await EnsureItemInInventoryAndEquipAsync("Verus DoomKnight", isUsable: false, ct).ConfigureAwait(false);
                    }
                    if (!equipped && _activeRole == SkadiUltraRole.DPS &&
                        string.Equals(targetClass, "Chaos Avenger", StringComparison.OrdinalIgnoreCase))
                    {
                        foreach (string fallbackClass in ResolveCavFallbackClasses(_strategy.Boss))
                        {
                            _log($"[SKADI:Ultra] Chaos Avenger not found — trying '{fallbackClass}' for DPS...");
                            equipped = await EnsureItemInInventoryAndEquipAsync(fallbackClass, isUsable: false, ct).ConfigureAwait(false);
                            if (equipped)
                                break;
                        }
                    }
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

            string effectiveClass = _bot.Flash.GetGameObject<string>("world.myAvatar.objData.strClassName")
                ?? _bot.Player.CurrentClass?.Name
                ?? targetClass;
            int roomNum = cfg.Ultra?.RoomNumber ?? 9999;
            string batchKey = SkadiUltraPrepCoordinator.BuildBatchKey(_strategy.Boss.ToString(), roomNum);
            await SkadiUltraGearService.PrepareUltraLoadoutAndPotionsAsync(
                _bot,
                _strategy.Boss,
                _activeRole,
                effectiveClass,
                allowAutoEnhance: cfg.Ultra?.AutoBoostAndEnhance != false,
                goldThreshold: cfg.Ultra?.AutoSpendGoldThreshold ?? SkadiUltraGearService.DefaultAutoSpendGoldThreshold,
                allowPopup: cfg.Ultra?.AllowUltraPrepPopup != false,
                batchKey: batchKey,
                expectedSquadSize: cfg.Ultra?.ExpectedSquadSize ?? 4,
                bossDisplayName: _strategy.BossName,
                log: _log,
                ct: ct).ConfigureAwait(false);

            _classPrepared = true;
        }

        _phase = UltraPhase.EnsureScroll;
    }

    private async Task RunEnsureScrollAsync(SkadiAssistConfigPayload cfg, CancellationToken ct)
    {
        if (!_scrollPrepared)
        {
            if (!_potionsConsumedThisRun)
            {
                string activeClass = _bot.Flash.GetGameObject<string>("world.myAvatar.objData.strClassName")
                    ?? _bot.Player.CurrentClass?.Name
                    ?? string.Empty;
                UltraPotionSpec potionSpec = SkadiUltraPotionService.ResolveSpec(_activeRole, activeClass);
                await SkadiUltraPotionService.ConsumePreFightPotionsAsync(_bot, potionSpec, _log, ct).ConfigureAwait(false);
                _potionsConsumedThisRun = true;
            }

            if (_strategy.RequiresEnrageScroll(_activeRole))
            {
                int goldThreshold = cfg.Ultra?.AutoSpendGoldThreshold ?? SkadiUltraGearService.DefaultAutoSpendGoldThreshold;
                await SkadiUltraScrollService.EnsureEnrageScrollEquippedAsync(_bot, _log, ct, goldThreshold).ConfigureAwait(false);
                InventoryItem? scrollAfter = FindItemInInventory(ScrollOfEnrageName);
                _scrollRestockFailed = scrollAfter is null || scrollAfter.Quantity <= 0;
            }
            else if (_strategy.Boss is SkadiUltraBoss.UltraDage or SkadiUltraBoss.UltraDarkon)
            {
                _lifeStealScrollEquipped = await SkadiUltraScrollService.TryEquipLifeStealScrollAsync(
                    _bot, _strategy.BossName, _log, ct).ConfigureAwait(false);
                if (!_lifeStealScrollEquipped)
                    _log($"[SKADI:Ultra] Role={_activeRole} does not require {ScrollOfEnrageName}.");
            }
            else
            {
                _log($"[SKADI:Ultra] Role={_activeRole} does not require {ScrollOfEnrageName}.");
            }

            _scrollPrepared = true;
        }

        _phase = UltraPhase.AcceptQuest;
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
                        _bot.Send.Packet($"%xt%zm%getQuests%{_bot.Map.RoomID}%{qid}%");
                        await Task.Delay(250, ct).ConfigureAwait(false);
                        _bot.Send.Packet($"%xt%zm%acceptQuest%{_bot.Map.RoomID}%{qid}%");
                        await Task.Delay(350, ct).ConfigureAwait(false);
                        _log($"[SKADI:Ultra] Requested weekly quest {qid} ({_strategy.BossName}).");
                    }
                }
                catch (OperationCanceledException) { throw; }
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

        string currentFullMap = _bot.Map.FullName ?? string.Empty;
        if (!string.Equals(currentFullMap, targetFullMap, StringComparison.OrdinalIgnoreCase))
        {
            if (_activeRoomKey.Length > 0 && !string.Equals(_activeRoomKey, targetFullMap, StringComparison.OrdinalIgnoreCase))
            {
                _strategy.Reset("room-changed");
                _activeRoomKey = string.Empty;
            }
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

        if (!_bot.Player.Alive || _bot.Player.Health <= 0)
        {
            await Task.Delay(500, ct).ConfigureAwait(false);
            return;
        }
        if (!string.Equals(_bot.Player.Cell, _strategy.EnterCell, StringComparison.OrdinalIgnoreCase))
        {
            try { _bot.Map.Jump(_strategy.EnterCell, "Spawn", autoCorrect: false); } catch { }
            await Task.Delay(350, ct).ConfigureAwait(false);
            return;
        }

        if (_strategy.RequiresEnrageScroll(_activeRole))
        {
            InventoryItem? scrollNow = FindItemInInventory(ScrollOfEnrageName);
            if (scrollNow is null || scrollNow.Quantity <= 0)
            {
                if (!_scrollRestockFailed)
                {
                    _log($"[SKADI:Ultra] {ScrollOfEnrageName} depleted/missing in Enter — returning to EnsureScroll to restock...");
                    _scrollPrepared = false;
                    _phase = UltraPhase.EnsureScroll;
                    return;
                }
            }
            else
            {
                _scrollRestockFailed = false;
                if (_rawFlash.EquippedConsumableItemId != scrollNow.ID)
                {
                    _log($"[SKADI:Ultra] Re-equipping {ScrollOfEnrageName} (x{scrollNow.Quantity}) into slot 5 (cleared after reconnect)...");
                    try
                    {
                        _bot.Inventory.EquipUsableItem(scrollNow);
                        await Task.Delay(500, ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch { }
                }
            }
        }
        else if (_lifeStealScrollEquipped)
        {
            InventoryItem? lsNow = FindItemInInventory(SkadiUltraScrollService.ScrollOfLifeStealName);
            if (lsNow is not null && _rawFlash.EquippedConsumableItemId != lsNow.ID)
            {
                try
                {
                    _bot.Inventory.EquipUsableItem(lsNow);
                    await Task.Delay(450, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { throw; }
                catch { }
            }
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

            _activeRoomKey = targetFullMap;
            PublishRoleIdentity(targetFullMap, _activeRole);
            var shared = TryReadSharedCounter(targetFullMap);
            int aliveInBoss = _bot.Map.Players?.Count(p =>
                string.Equals(p.Cell, _strategy.BossCell, StringComparison.OrdinalIgnoreCase) &&
                (p.MaxHP <= 0 || p.HP > 0)) ?? 0;

            if (shared.Counter > 0 && aliveInBoss >= 1)
            {
                if (shared.Counter != _strategy.CurrentCounter || shared.TauntTurn != _strategy.CurrentTauntTurn)
                    _strategy.SyncCounter(shared.Counter, shared.TauntTurn);
                _log($"[SKADI:Ultra] Rejoining Leader '{leaderName}' in {_strategy.BossCell} (synced counter={_strategy.CurrentCounter})!");
            }
            else
            {
                _strategy.Reset("enter-boss-leader-fresh");
                PublishSharedCounter(0, 0);
                _log($"[SKADI:Ultra] Leader '{leaderName}' detected in {_strategy.BossCell} — jumping in!");
            }
        }
        else
        {
            int expected = Math.Clamp(cfg.SquadCount > 0 ? cfg.SquadCount : (cfg.Ultra?.ExpectedSquadSize ?? 4), 1, 7);
            var players = _bot.Map.Players;
            int aliveInEnter = players?.Count(p =>
                string.Equals(p.Cell, _strategy.EnterCell, StringComparison.OrdinalIgnoreCase) &&
                (p.MaxHP <= 0 || p.HP > 0)) ?? 1;
            int aliveInBoss = players?.Count(p =>
                string.Equals(p.Cell, _strategy.BossCell, StringComparison.OrdinalIgnoreCase) &&
                (p.MaxHP <= 0 || p.HP > 0)) ?? 0;
            int totalAlive = aliveInEnter + aliveInBoss;

            if (aliveInEnter >= expected)
            {
                if (_enterReadySinceUtc == DateTimeOffset.MinValue)
                {
                    _enterReadySinceUtc = DateTimeOffset.UtcNow;
                    await Task.Delay(300, ct).ConfigureAwait(false);
                    return;
                }
                if ((DateTimeOffset.UtcNow - _enterReadySinceUtc).TotalMilliseconds < 900)
                {
                    await Task.Delay(200, ct).ConfigureAwait(false);
                    return;
                }
                _enterReadySinceUtc = DateTimeOffset.MinValue;
                _activeRoomKey = targetFullMap;
                PublishRoleIdentity(targetFullMap, _activeRole);
                bool pendingNow = cfg.Ultra?.AutoAcceptQuest != false &&
                                  _strategy.WeeklyQuestId > 0 &&
                                  _bot.Quests.IsInProgress(_strategy.WeeklyQuestId);
                PublishQuestCompletionStatus(targetFullMap, done: !pendingNow);
                _strategy.Reset("enter-boss-fresh");
                PublishSharedCounter(0, 0);
                CastPreEntrySelfBuffs(_activeRole);
                if (_strategy.Boss is SkadiUltraBoss.UltraTyndarius or SkadiUltraBoss.UltraGramiel)
                {
                    _log($"[SKADI:Ultra] Squad ready in Enter ({aliveInEnter}/{expected}) - simultaneous entry on {_strategy.Boss}!");
                }
                else if (_activeRole == SkadiUltraRole.DPS)
                {
                    _log($"[SKADI:Ultra] Squad ready in Enter ({aliveInEnter}/{expected}) - DPS staggering 1.2s for support opening buffs...");
                    await Task.Delay(1200, ct).ConfigureAwait(false);
                }
                else if (_activeRole is SkadiUltraRole.LR or SkadiUltraRole.LOO)
                {
                    _log($"[SKADI:Ultra] Squad ready in Enter ({aliveInEnter}/{expected}) - jumping into {_strategy.BossCell}!");
                    await Task.Delay(350, ct).ConfigureAwait(false);
                }
                else
                {
                    _log($"[SKADI:Ultra] Squad ready in Enter ({aliveInEnter}/{expected}) - jumping into {_strategy.BossCell}!");
                }
            }
            else if (aliveInBoss >= 1 && (totalAlive >= expected || TryReadSharedCounter(targetFullMap).Counter > 0))
            {
                _enterReadySinceUtc = DateTimeOffset.MinValue;
                _activeRoomKey = targetFullMap;
                PublishRoleIdentity(targetFullMap, _activeRole);
                CastPreEntrySelfBuffs(_activeRole);
                var shared = TryReadSharedCounter(targetFullMap);
                if (shared.Counter > 0 && (shared.Counter != _strategy.CurrentCounter || shared.TauntTurn != _strategy.CurrentTauntTurn))
                    _strategy.SyncCounter(shared.Counter, shared.TauntTurn);
                _log($"[SKADI:Ultra] Squad entering {_strategy.BossCell} ({aliveInBoss} in Boss, {totalAlive}/{expected} alive, counter={_strategy.CurrentCounter}) - following in!");
            }
            else
            {
                _enterReadySinceUtc = DateTimeOffset.MinValue;
                if ((DateTimeOffset.UtcNow - _lastStatusLogUtc).TotalSeconds >= 5)
                {
                    _lastStatusLogUtc = DateTimeOffset.UtcNow;
                    _log($"[SKADI:Ultra] Waiting in Enter ({targetFullMap}): {aliveInEnter}/{expected} alive in Enter ({aliveInBoss} in Boss)...");
                }
                await Task.Delay(350, ct).ConfigureAwait(false);
                return;
            }
        }

        _bossEngaged = false;
        _initialBuffCast = false;
        _darkonQuashReleased = false;
        _darkonReachedLowHp = false;
        _darkonPhase3Latched = false;
        _ultraCounterActive = false;
        _ultraCounterUntilUtc = DateTimeOffset.MinValue;
        try { _bot.Combat.StopAttacking = false; } catch { }
        _pendingForceSkill = 0;
        _pendingForceWaitMs = 0;
        _lastMoveTarget = UltraMoveTarget.None;
        _phase = UltraPhase.FightingBoss;
    }

    private async Task RunFightingBossTickAsync(SkadiAssistConfigPayload cfg, CancellationToken ct)
    {
        string currentMap = _bot.Map.Name ?? string.Empty;
        if (!string.Equals(currentMap, _strategy.MapName, StringComparison.OrdinalIgnoreCase))
        {
            StopUltraSkill();
            _bossEngaged = false;
            _pendingForceSkill = 0;
            _pendingForceWaitMs = 0;
            _currentBossName = string.Empty;
            _currentBossHp = 0;
            _currentBossMaxHp = 0;
            _currentAddStatus = Array.Empty<(string, int, int)>();
            _lastMoveTarget = UltraMoveTarget.None;
            _initialBuffCast = false;
            _scrollPrepared = false;
            _lifeStealScrollEquipped = false;
            _phase = UltraPhase.EnsureScroll;
            _log($"[SKADI:Ultra] Not in '{_strategy.MapName}' (currently '{currentMap}') — re-equipping scroll & returning to JoinWaitEnter...");
            await Task.Delay(350, ct).ConfigureAwait(false);
            return;
        }

        string currentCell = _bot.Player.Cell ?? string.Empty;
        if (!string.Equals(currentCell, _strategy.BossCell, StringComparison.OrdinalIgnoreCase))
        {
            if (_bossEngaged)
            {
                int aliveInBossNow = _bot.Map.Players?.Count(p =>
                    string.Equals(p.Cell, _strategy.BossCell, StringComparison.OrdinalIgnoreCase) &&
                    (p.MaxHP <= 0 || p.HP > 0)) ?? 0;

                StopUltraSkill();
                _bossEngaged = false;
                _pendingForceSkill = 0;
                _pendingForceWaitMs = 0;
                _lastMoveTarget = UltraMoveTarget.None;
                _initialBuffCast = false;

                if (aliveInBossNow == 0)
                {
                    _strategy.Reset("bounced-to-enter-wipe");
                    PublishSharedCounter(0, 0);
                    _phase = UltraPhase.JoinWaitEnter;
                    _log("[SKADI:Ultra] Returned to Enter (0 alive in Boss) — resetting counter & regrouping 4/4...");
                }
                else
                {
                    _phase = UltraPhase.JoinWaitEnter;
                    _log($"[SKADI:Ultra] Respawned in Enter while {aliveInBossNow} teammates are in Boss — keeping counter={_strategy.CurrentCounter} & rejoining...");
                }
                await Task.Delay(250, ct).ConfigureAwait(false);
                return;
            }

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
        _currentBossName = boss?.Name ?? _strategy.BossName;
        _currentBossHp = Math.Max(0, bossHp);
        _currentBossMaxHp = Math.Max(0, bossMaxHp);
        _currentAddStatus = SnapshotAliveAdds(boss);

        UltraActionDecision resetCheck = _strategy.EvaluateStateReset(_bot.Player.Alive, currentCell, bossHp, bossMaxHp);
        if (resetCheck.ResetTriggered)
        {
            _pendingForceSkill = 0;
            _pendingForceWaitMs = 0;
            _currentBossName = string.Empty;
            _currentBossHp = 0;
            _currentBossMaxHp = 0;
            _currentAddStatus = Array.Empty<(string, int, int)>();
            _lastMoveTarget = UltraMoveTarget.None;
            _initialBuffCast = false;
            _log($"[SKADI:Ultra] Counter reset to 0 ({resetCheck.EventLabel}).");
            if (string.Equals(resetCheck.EventLabel, "RESET:BOSS_WIPE", StringComparison.OrdinalIgnoreCase))
            {
                PublishSharedCounter(0, 0);
                StopUltraSkill();
                _bossEngaged = false;
                _loggedDeathInBoss = false;
                _darkonQuashReleased = false;
                _darkonReachedLowHp = false;
                _darkonPhase3Latched = false;
                _ultraCounterActive = false;
                _ultraCounterUntilUtc = DateTimeOffset.MinValue;
                try { _bot.Combat.StopAttacking = false; } catch { }
                _phase = UltraPhase.JoinWaitEnter;
                if (_bot.Player.Alive && _bot.Player.Health > 0)
                {
                    try { _bot.Map.Jump(_strategy.EnterCell, "Spawn", autoCorrect: false); } catch { }
                    _log("[SKADI:Ultra] Boss wiped to 100% HP — jumping to Enter to regroup 4/4...");
                }
                else
                {
                    _log("[SKADI:Ultra] Boss wiped to 100% HP — waiting for respawn to regroup 4/4...");
                }
                await Task.Delay(400, ct).ConfigureAwait(false);
                return;
            }
        }

        if (!_bot.Player.Alive || _bot.Player.Health <= 0)
        {
            if (!_loggedDeathInBoss)
            {
                _loggedDeathInBoss = true;
                if (_strategy.Boss == SkadiUltraBoss.UltraDage)
                    _lastMoveTarget = UltraMoveTarget.None;
                int bPct = bossMaxHp > 0 ? (int)Math.Round(bossHp * 100.0 / bossMaxHp) : -1;
                string selfAurasStr = string.Empty;
                try
                {
                    var auras = _bot.Self.Auras;
                    if (auras is { Count: > 0 })
                        selfAurasStr = string.Join(", ", auras.Select(a => $"{a.Name}({a.Value})"));
                }
                catch { }
                _log($"[SKADI:Ultra] DIED in Boss at counter={_strategy.CurrentCounter} (Role={_activeRole}, Boss={bPct}%, Auras=[{selfAurasStr}]).");
            }
            await Task.Delay(350, ct).ConfigureAwait(false);
            return;
        }
        _loggedDeathInBoss = false;

        if (_bossEngaged && (boss is null || !boss.Alive || bossHp <= 0))
        {
            StopUltraSkill();
            _bossEngaged = false;
            _strategy.Reset("boss-defeated");
            _log($"[SKADI:Ultra] {_strategy.BossName} defeated!");
            await TryCompleteWeeklyQuestAsync(cfg, ct).ConfigureAwait(false);
            bool stillPending = cfg.Ultra?.AutoAcceptQuest != false &&
                                _strategy.WeeklyQuestId > 0 &&
                                _bot.Quests.IsInProgress(_strategy.WeeklyQuestId);
            PublishQuestCompletionStatus(_activeRoomKey, done: !stillPending);
            try { _bot.Map.Jump(_strategy.EnterCell, "Spawn", autoCorrect: false); } catch { }
            _completedEnteredUtc = DateTimeOffset.UtcNow;
            _loggedAllSquadDone = false;
            _phase = UltraPhase.Completed;
            return;
        }

        if (!_bossEngaged && (boss is null || !boss.Alive || bossHp <= 0))
        {
            int aliveInBoss = _bot.Map.Players?.Count(p =>
                string.Equals(p.Cell, _strategy.BossCell, StringComparison.OrdinalIgnoreCase) &&
                (p.MaxHP <= 0 || p.HP > 0)) ?? 0;
            if (aliveInBoss <= 1)
            {
                StopUltraSkill();
                _strategy.Reset("rejoined-dead-boss");
                try { _bot.Map.Jump(_strategy.EnterCell, "Spawn", autoCorrect: false); } catch { }
                _phase = UltraPhase.JoinWaitEnter;
                await Task.Delay(400, ct).ConfigureAwait(false);
                return;
            }
        }

        if (boss is not null && boss.Alive && bossHp > 0)
            _bossEngaged = true;

        if (_strategy is UltraGramielStrategy gramielStrat)
        {
            try { gramielStrat.ObserveRoomState(_bot.Monsters.CurrentMonsters); } catch { }
        }
        Monster? target = FindPriorityTargetOrBoss(boss);
        if (target is not null && target.Alive && target.HP > 0 &&
            (!_bot.Player.HasTarget || _bot.Player.Target?.MapID != target.MapID))
        {
            try { _bot.Combat.Attack(target.MapID); } catch { }
        }

        if (_lastMoveTarget == UltraMoveTarget.None)
        {
            if (_strategy.Boss == SkadiUltraBoss.UltraDage)
            {
                _lastMoveTarget = UltraMoveTarget.Center;
                try { _bot.Player.WalkTo(500, 420); } catch { }
            }
            else
            {
                _lastMoveTarget = UltraMoveTarget.Out;
                var (outX, outY) = _strategy.OutPosition;
                try { _bot.Player.WalkTo(outX, outY); } catch { }
            }
        }

        if (!_initialBuffCast)
        {
            _initialBuffCast = true;
            CastInitialRoleBuffs(_activeRole, boss);
        }

        if (_strategy.RequiresCounterPause && _ultraCounterActive)
        {
            bool counterAuraStillUp = false;
            try { counterAuraStillUp = _bot.Target.Auras?.Any(a => a.Name != null && a.Name.Contains("Counter Attack", StringComparison.OrdinalIgnoreCase)) == true; } catch { }
            if (!counterAuraStillUp && DateTimeOffset.UtcNow >= _ultraCounterUntilUtc)
            {
                _ultraCounterActive = false;
                try { _bot.Combat.StopAttacking = false; } catch { }
                ResumeUltraSkill();
            }
            else
            {
                PauseUltraSkill();
                if (string.IsNullOrWhiteSpace(_strategy.SuppressHealOnAura))
                {
                    int safeHeal = _strategy.GetSmartHealSkillIndex(_activeRole);
                    if (safeHeal > 0 && (DateTimeOffset.UtcNow - _lastHealUtc).TotalMilliseconds >= 650 &&
                        IsPartyBelowHpThreshold(SmartHealThresholdPercent))
                    {
                        _lastHealUtc = DateTimeOffset.UtcNow;
                        try
                        {
                            if (_bot.Skills.CanUseSkill(safeHeal))
                                _bot.Skills.UseSkill(safeHeal);
                        }
                        catch { }
                    }
                }
                await Task.Delay(180, ct).ConfigureAwait(false);
                return;
            }
        }

        if (_strategy.SupportsTimedTauntLoop && _strategy.RequiresEnrageScroll(_activeRole) &&
            _pendingForceSkill == 0)
        {
            bool shouldTaunt = _strategy.ShouldTauntOnTick(_activeRole, bossHp, bossMaxHp, DateTimeOffset.UtcNow);
            if (!shouldTaunt && ShouldCoverDeadTauntPartner(_activeRole, bossHp))
            {
                shouldTaunt = true;
                _log($"[SKADI:Ultra] PartnerBackupTaunt -> Role={_activeRole} covering dead/absent partner (Boss={bossHp:N0} HP)!");
            }
            if (shouldTaunt)
            {
                _pendingForceSkill = 5;
                _pendingForceWaitMs = 0;
                _ = ExecuteForceSkillAsync(5, 0);
            }
        }

        bool healSuppressed = !string.IsNullOrWhiteSpace(_strategy.SuppressHealOnAura);

        bool allowLifeStealScroll = _lifeStealScrollEquipped && _pendingForceSkill == 0 &&
            (healSuppressed || (_strategy.Boss == SkadiUltraBoss.UltraDarkon && !_strategy.RequiresEnrageScroll(_activeRole)));
        if (allowLifeStealScroll && (DateTimeOffset.UtcNow - _lastHealUtc).TotalMilliseconds >= 900)
        {
            int curHp = _bot.Player.Health;
            int curMaxHp = _bot.Player.MaxHealth;
            int lifeStealThreshold = healSuppressed ? 85 : (_darkonPhase3Latched ? 88 : 75);
            if (curMaxHp > 0 && curHp > 0 && (curHp * 100 / curMaxHp) < lifeStealThreshold && _bot.Skills.CanUseSkill(5))
            {
                _lastHealUtc = DateTimeOffset.UtcNow;
                try { _bot.Skills.UseSkill(5); } catch { }
            }
        }

        if (_strategy.Boss == SkadiUltraBoss.UltraDarkon && bossHp > 0 && bossHp <= 4_600_000)
            _darkonReachedLowHp = true;

        bool darkonPhase3 = _darkonPhase3Latched;
        if (_strategy.Boss == SkadiUltraBoss.UltraDarkon && !darkonPhase3 && _darkonReachedLowHp)
        {
            if (bossHp > 12_000_000 && bossHp < bossMaxHp)
            {
                _darkonPhase3Latched = true;
                darkonPhase3 = true;
            }
        }

        int healSkill = _strategy.GetSmartHealSkillIndex(_activeRole);
        bool skipGenericSmartHeal = _strategy.Boss == SkadiUltraBoss.UltraDarkon &&
            _activeRole is SkadiUltraRole.AP or SkadiUltraRole.LOO;
        int baseHealThreshold = _strategy.Boss == SkadiUltraBoss.UltraSpeaker
            ? (_activeRole == SkadiUltraRole.LOO ? 70 : (_activeRole == SkadiUltraRole.AP ? 65 : SmartHealThresholdPercent))
            : (_activeRole == SkadiUltraRole.LOO ? 80 : (_activeRole == SkadiUltraRole.AP ? 70 : SmartHealThresholdPercent));
        int effectiveHealThreshold = _strategy.ShouldHoldNonEmergencyHeal(_activeRole, bossHp, bossMaxHp)
            ? 65
            : baseHealThreshold;
        if (!healSuppressed && !skipGenericSmartHeal && healSkill > 0 && _pendingForceSkill == 0 && (DateTimeOffset.UtcNow - _lastHealUtc).TotalMilliseconds >= 450)
        {
            if (IsPartyBelowHpThreshold(effectiveHealThreshold))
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

        if (_strategy.Boss == SkadiUltraBoss.UltraDarkon && _activeRole == SkadiUltraRole.LOO &&
            !_darkonQuashReleased && ((bossHp > 0 && bossHp <= 5_000_000) || darkonPhase3))
        {
            _darkonQuashReleased = true;
            _pendingForceSkill = 4;
            _pendingForceWaitMs = 0;
            _log($"[SKADI:Ultra] UltraDarkon Phase 3 pre-nuke ({bossHp:N0} HP, P3={darkonPhase3}) -> LOO firing held Skill 4 (Quash)!");
            _ = Task.Run(() => ExecuteForceSkillAsync(4, 0), ct);
        }

        if (target is not null && target.Alive && target.HP > 0)
        {
            bool darkonHoldLoo4 = _strategy.Boss == SkadiUltraBoss.UltraDarkon &&
                _activeRole == SkadiUltraRole.LOO &&
                !_darkonQuashReleased &&
                !darkonPhase3 &&
                bossHp > 5_000_000 && bossHp <= 10_000_000;
            EnsureUltraSkillRunning(cfg, holdLooSkill4: darkonHoldLoo4, blockApSkill3: false);
            if (!_bot.Player.HasTarget || _bot.Player.Target?.MapID != target.MapID)
            {
                try { _bot.Combat.Attack(target.MapID); } catch { }
            }
        }

        await Task.Delay(250, ct).ConfigureAwait(false);
    }

    private async Task ExecuteForceSkillAsync(int skillIndex, int waitMs)
    {
        if (skillIndex <= 0)
            return;

        bool pausedRotation = false;
        try
        {
            if (waitMs > 0)
                await Task.Delay(waitMs).ConfigureAwait(false);

            if (_phase != UltraPhase.FightingBoss)
                return;

            DateTimeOffset now = DateTimeOffset.UtcNow;
            if ((now - _lastForceSkillUtc).TotalMilliseconds < 350 && _pendingForceSkill == 0)
                return;

            bool pauseBeforeWait = (skillIndex is 2 or 4 or 5) && _skillStarted;
            if (pauseBeforeWait)
            {
                try
                {
                    _bot.Skills.Pause();
                    pausedRotation = true;
                }
                catch { }
            }

            int maxWaitMs = skillIndex == 5 ? 2200
                : ((_strategy.Boss is SkadiUltraBoss.UltraDarkon or SkadiUltraBoss.UltraSpeaker) && (skillIndex == 2 || skillIndex == 4) ? 2600 : 1200);
            DateTimeOffset readyDeadline = DateTimeOffset.UtcNow.AddMilliseconds(maxWaitMs);
            while (!_bot.Skills.CanUseSkill(skillIndex) && DateTimeOffset.UtcNow < readyDeadline)
                await Task.Delay(50).ConfigureAwait(false);

            bool readyBefore = _bot.Skills.CanUseSkill(skillIndex);
            Monster? boss = FindBossInCell();
            Monster? tauntTarget = skillIndex == 5 ? FindTauntTarget(boss) : boss;
            if (readyBefore)
            {
                if (!pausedRotation && skillIndex == 5 && _skillStarted)
                {
                    try
                    {
                        _bot.Skills.Pause();
                        pausedRotation = true;
                    }
                    catch { }
                }

                if (tauntTarget is not null && tauntTarget.Alive && (!_bot.Player.HasTarget || _bot.Player.Target?.MapID != tauntTarget.MapID))
                    _bot.Combat.Attack(tauntTarget.MapID);

                _bot.Skills.UseSkill(skillIndex);
                await Task.Delay(80).ConfigureAwait(false);
                if (_bot.Skills.CanUseSkill(skillIndex))
                    _bot.Skills.UseSkill(skillIndex);
            }

            if (skillIndex == 5 && _strategy.PriorityTargetNames.Count > 0)
            {
                Monster? priorityTarget = FindPriorityTargetOrBoss(boss);
                if (priorityTarget is not null && priorityTarget.Alive &&
                    priorityTarget.MapID != tauntTarget?.MapID)
                {
                    try { _bot.Combat.Attack(priorityTarget.MapID); } catch { }
                }
            }

            _lastForceSkillUtc = DateTimeOffset.UtcNow;
            if (skillIndex == 5 && readyBefore)
                _lastSlot5CastUtc = _lastForceSkillUtc;
            string label = skillIndex == 5 ? $"Slot 5 ({ScrollOfEnrageName})" : $"Slot {skillIndex}";
            if (readyBefore)
                _log($"[SKADI:Ultra] ForceSkill -> {label} cast (wait={waitMs}ms, counter={_strategy.CurrentCounter}).");
            else
                _log($"[SKADI:Ultra] ForceSkill -> {label} SKIPPED (not ready: alive={_bot.Player.Alive}, hp={_bot.Player.Health}, counter={_strategy.CurrentCounter}).");
        }
        catch { }
        finally
        {
            if (_pendingForceSkill == skillIndex)
            {
                _pendingForceSkill = 0;
                _pendingForceWaitMs = 0;
            }
            if (pausedRotation && _skillStarted && !_ultraCounterActive && !_skillPaused)
            {
                try { _bot.Skills.Resume(); } catch { }
            }
        }
    }

    private void CastPreEntrySelfBuffs(SkadiUltraRole role)
    {
        bool noHealBoss = !string.IsNullOrWhiteSpace(_strategy.SuppressHealOnAura);
        try
        {
            if (role == SkadiUltraRole.LOO)
            {
                if (_bot.Skills.CanUseSkill(3)) _bot.Skills.UseSkill(3);
            }
            else if (role == SkadiUltraRole.LR)
            {
                if (!noHealBoss && _bot.Skills.CanUseSkill(3)) _bot.Skills.UseSkill(3);
                if (_bot.Skills.CanUseSkill(4)) _bot.Skills.UseSkill(4);
            }
            else if (role == SkadiUltraRole.DPS && _strategy.Boss == SkadiUltraBoss.UltraGramiel)
            {
                if (_bot.Skills.CanUseSkill(3)) _bot.Skills.UseSkill(3);
                if (_bot.Skills.CanUseSkill(4)) _bot.Skills.UseSkill(4);
            }
        }
        catch { }
    }

    private void CastInitialRoleBuffs(SkadiUltraRole role, Monster? boss = null)
    {
        bool noHealBoss = !string.IsNullOrWhiteSpace(_strategy.SuppressHealOnAura);
        try
        {
            if (role == SkadiUltraRole.LOO)
            {
                if (_bot.Skills.CanUseSkill(3)) _bot.Skills.UseSkill(3);
                if (_bot.Skills.CanUseSkill(4)) _bot.Skills.UseSkill(4);
            }
            else if (role == SkadiUltraRole.AP)
            {
                if (boss is not null && boss.Alive && boss.HP > 0 &&
                    _bot.Player.Target?.MapID != boss.MapID)
                {
                    try { _bot.Combat.Attack(boss.MapID); } catch { }
                }
                if (_bot.Skills.CanUseSkill(3)) _bot.Skills.UseSkill(3);
                if (_bot.Skills.CanUseSkill(1)) _bot.Skills.UseSkill(1);
            }
            else if (role == SkadiUltraRole.LR)
            {
                if (!noHealBoss && _bot.Skills.CanUseSkill(3)) _bot.Skills.UseSkill(3);
                if (_bot.Skills.CanUseSkill(4)) _bot.Skills.UseSkill(4);
            }
            else if (role == SkadiUltraRole.DPS && _strategy.Boss == SkadiUltraBoss.UltraGramiel)
            {
                if (_bot.Skills.CanUseSkill(3)) _bot.Skills.UseSkill(3);
                if (_bot.Skills.CanUseSkill(4)) _bot.Skills.UseSkill(4);
            }
        }
        catch { }
    }

    internal static string[] ResolveCavFallbackClasses(SkadiUltraBoss boss)
    {
        if (boss == SkadiUltraBoss.UltraDage)
            return new[] { "Verus DoomKnight", "King's Echo", "Legion Revenant" };

        return new[] { "Verus DoomKnight", "King's Echo", "Void Highlord", "Legion Revenant" };
    }

    internal static string ResolveSupportRotation(
        SkadiUltraBoss boss,
        SkadiUltraRole role,
        string? suppressHealOnAura,
        bool holdLooSkill4 = false,
        bool blockApSkill3 = false,
        bool gramielPhaseTwo = false)
    {
        if (!string.IsNullOrWhiteSpace(suppressHealOnAura))
        {
            return role switch
            {
                SkadiUltraRole.LR => "1 | 2 | 4",
                SkadiUltraRole.AP => "3 | 1",
                SkadiUltraRole.LOO => "1 | 3 | 4",
                _ => "1 | 2 | 3 | 4"
            };
        }

        if (boss == SkadiUltraBoss.UltraDarkon)
        {
            return role switch
            {
                SkadiUltraRole.AP => blockApSkill3 ? "1" : "3 | 1",
                SkadiUltraRole.LOO => holdLooSkill4 ? "1 | 3" : "1 | 3 | 4",
                _ => "1 | 2 | 3 | 4"
            };
        }

        if (boss == SkadiUltraBoss.UltraSpeaker)
        {
            return role switch
            {
                SkadiUltraRole.LR => "2 | 3 | 4",
                SkadiUltraRole.AP => "3 | 1",
                SkadiUltraRole.LOO => "1 | 3 | 4",
                _ => "1 | 2 | 3 | 4"
            };
        }

        if (boss == SkadiUltraBoss.ChampionDrakath)
        {
            return role switch
            {
                SkadiUltraRole.LR => "3 | 4 | 2 | 1",
                SkadiUltraRole.AP => "3 | 2 | 1",
                SkadiUltraRole.LOO => "2 | 3 | 1 | 4",
                _ => "1 | 2 | 3 | 4"
            };
        }

        if (boss == SkadiUltraBoss.UltraGramiel)
        {
            return role switch
            {
                SkadiUltraRole.LR => gramielPhaseTwo ? "3 | 4 | 2 | 1" : "3 | 4 | 2",
                SkadiUltraRole.AP => "3 | 2 | 1",
                SkadiUltraRole.LOO => "2 | 3 | 1 | 4",
                SkadiUltraRole.DPS => "3 | 2 | 4 | 1",
                _ => "3 | 2 | 4 | 1"
            };
        }

        return role switch
        {
            SkadiUltraRole.LR => "1 | 2 | 3 | 4",
            SkadiUltraRole.AP => "3 | 1 | 2",
            SkadiUltraRole.LOO => "1 | 2 | 3 | 4",
            _ => "1 | 2 | 3 | 4"
        };
    }

    private void EnsureUltraSkillRunning(SkadiAssistConfigPayload cfg, bool holdLooSkill4 = false, bool blockApSkill3 = false)
    {
        string currentClass = _bot.Flash.GetGameObject<string>("world.myAvatar.objData.strClassName")
            ?? _bot.Player.CurrentClass?.Name
            ?? ResolveTargetClassForRole(_activeRole, cfg.CustomClass);

        bool gramielPhaseTwo = _strategy is UltraGramielStrategy gs && gs.IsPhaseTwoActive;
        string key = $"{_strategy.Boss}|{_activeRole}|{currentClass}|{cfg.CustomSkillPreset}|h4={holdLooSkill4}|b3={blockApSkill3}|gp2={gramielPhaseTwo}";
        if (_skillStarted && string.Equals(_activeSkillKey, key, StringComparison.OrdinalIgnoreCase))
        {
            if (_skillPaused && !_ultraCounterActive)
                ResumeUltraSkill();
            return;
        }

        try
        {
            bool isStoneCrusherSupport = !string.IsNullOrWhiteSpace(currentClass) &&
                (currentClass.Equals("StoneCrusher", StringComparison.OrdinalIgnoreCase) ||
                 currentClass.Equals("Infinity Titan", StringComparison.OrdinalIgnoreCase));

            bool noHealBoss = !string.IsNullOrWhiteSpace(_strategy.SuppressHealOnAura);
            bool isLrOrSc = isStoneCrusherSupport ||
                (!string.IsNullOrWhiteSpace(currentClass) &&
                 currentClass.Equals("Legion Revenant", StringComparison.OrdinalIgnoreCase));

            if (_activeRole == SkadiUltraRole.DPS)
            {
                if (noHealBoss && isLrOrSc)
                {
                    _bot.Skills.StartAdvanced("1 | 2 | 4", 120, SkillUseMode.UseIfAvailable);
                }
                else if (SkadiAuraSkillCatalog.TryResolveNamedPreset(cfg.CustomSkillPreset, out var namedPreset, out ClassUseMode? namedMode))
                {
                    if (namedMode.HasValue && !string.IsNullOrWhiteSpace(currentClass))
                        _bot.Skills.StartAdvanced(currentClass, autoEquip: false, useMode: namedMode.Value);
                    else
                        _bot.Skills.StartAdvanced(namedPreset.Skills, namedPreset.Timeout, namedPreset.UseMode);
                }
                else if (isStoneCrusherSupport)
                {
                    string scRotation = _strategy.Boss == SkadiUltraBoss.UltraGramiel
                        ? ResolveSupportRotation(_strategy.Boss, _activeRole, _strategy.SuppressHealOnAura, holdLooSkill4, blockApSkill3, gramielPhaseTwo)
                        : "3 | 2 | 4 | 1";
                    _bot.Skills.StartAdvanced(scRotation, 120, SkillUseMode.UseIfAvailable);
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
                string rotation = ResolveSupportRotation(_strategy.Boss, _activeRole, _strategy.SuppressHealOnAura, holdLooSkill4, blockApSkill3, gramielPhaseTwo);
                _bot.Skills.StartAdvanced(rotation, 120, SkillUseMode.UseIfAvailable);
            }

            _activeSkillKey = key;
            _skillStarted = true;
            _skillPaused = false;
            try { _bot.Skills.Resume(); } catch { }
        }
        catch { }
    }

    private void PauseUltraSkill()
    {
        if (_skillStarted && !_skillPaused)
        {
            try { _bot.Skills.Pause(); } catch { }
            _skillPaused = true;
        }
    }

    private void ResumeUltraSkill()
    {
        if (_skillStarted && _skillPaused)
        {
            try { _bot.Skills.Resume(); } catch { }
            _skillPaused = false;
        }
    }

    private void StopUltraSkill()
    {
        if (_skillStarted)
        {
            try { _bot.Skills.Resume(); } catch { }
            try { _bot.Skills.Stop(); } catch { }
            _skillStarted = false;
            _skillPaused = false;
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
            try
            {
                _bot.Options.AcceptACDrops = true;
                if (!_bot.Drops.Enabled)
                    _bot.Drops.Start();
                var pending = _bot.Drops.CurrentDrops?.ToArray();
                if (pending is { Length: > 0 })
                    _bot.Drops.Pickup(pending);
            }
            catch { }

            await Task.Delay(900, ct).ConfigureAwait(false);
            if (!_bot.Quests.IsInProgress(qid))
                return;

            for (int attempt = 1; attempt <= 2 && !ct.IsCancellationRequested; attempt++)
            {
                _bot.Send.Packet($"%xt%zm%tryQuestComplete%{_bot.Map.RoomID}%{qid}%-1%false%1%wvz%");
                await Task.Delay(700, ct).ConfigureAwait(false);
                if (!_bot.Quests.IsInProgress(qid))
                {
                    _log($"[SKADI:Ultra] Weekly quest {qid} ({_strategy.BossName}) completed!");
                    return;
                }
            }

            _log($"[SKADI:Ultra] Weekly quest {qid} ({_strategy.BossName}) still in progress after turn-in attempt (check drops/daily lock).");
        }
        catch (OperationCanceledException) { throw; }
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
                await SkadiBankHelper.TryWithdrawFromBankAsync(_bot, itemName, _log, ct, openBankFirst: true)
                    .ConfigureAwait(false);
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
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }

    private InventoryItem? FindItemInInventory(string name)
        => SkadiBankHelper.FindInInventory(_bot, name);

    private IReadOnlyList<(string Name, int Hp, int MaxHp)> SnapshotAliveAdds(Monster? boss)
    {
        try
        {
            List<Monster>? monsters = _bot.Monsters.CurrentMonsters;
            if (monsters is null || monsters.Count <= 1)
                return Array.Empty<(string, int, int)>();

            int bossMapId = boss?.MapID ?? -1;
            List<Monster> adds = monsters
                .Where(m => m.MapID != bossMapId && m.MaxHP > 0 && !string.IsNullOrWhiteSpace(m.Name))
                .OrderBy(m => m.MapID)
                .Take(3)
                .ToList();
            if (adds.Count == 0)
                return Array.Empty<(string, int, int)>();

            var nameCounts = adds
                .GroupBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

            var result = new List<(string Name, int Hp, int MaxHp)>(adds.Count);
            foreach (Monster a in adds)
            {
                string label = nameCounts.TryGetValue(a.Name, out int c) && c > 1
                    ? $"{a.Name} #{a.MapID}"
                    : a.Name;
                result.Add((label, a.Alive ? Math.Max(0, a.HP) : 0, a.MaxHP));
            }
            return result;
        }
        catch
        {
            return Array.Empty<(string, int, int)>();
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

    private Monster? FindTauntTarget(Monster? boss)
    {
        if (_strategy is UltraGramielStrategy gramielStrat)
        {
            try { return gramielStrat.ResolveTauntTarget(_activeRole, _bot.Monsters.CurrentMonsters, boss); }
            catch { return boss; }
        }

        IReadOnlyList<string> tauntTargets = _strategy.GetTauntTargetNames(_activeRole);
        if (tauntTargets.Count > 0)
        {
            try
            {
                List<Monster>? monsters = _bot.Monsters.CurrentMonsters;
                if (monsters is { Count: > 0 })
                {
                    foreach (string name in tauntTargets)
                    {
                        List<Monster> matches = monsters
                            .Where(m => m.Alive && m.HP > 0 && !string.IsNullOrWhiteSpace(m.Name) &&
                                        m.Name.Contains(name, StringComparison.OrdinalIgnoreCase))
                            .OrderBy(m => m.MapID)
                            .ToList();
                        if (matches.Count == 1)
                            return matches[0];
                        if (matches.Count >= 2)
                        {
                            bool secondHalf = _activeRole is SkadiUltraRole.LOO or SkadiUltraRole.DPS;
                            return secondHalf ? matches[^1] : matches[0];
                        }
                    }
                }
            }
            catch { }
        }
        return boss;
    }

    private Monster? FindPriorityTargetOrBoss(Monster? boss)
    {
        if (_strategy is UltraGramielStrategy gramielStrat)
        {
            try
            {
                bool hasSafeguard = false;
                try
                {
                    string auraJson = _bot.Target.GetMonsterAura(UltraGramielStrategy.GramielMapId) ?? string.Empty;
                    hasSafeguard = auraJson.Contains("Safeguard", StringComparison.OrdinalIgnoreCase);
                }
                catch { }
                return gramielStrat.ResolvePriorityTarget(
                    _activeRole,
                    _bot.Monsters.CurrentMonsters,
                    boss,
                    hasSafeguard,
                    DateTimeOffset.UtcNow);
            }
            catch { return boss; }
        }

        if (_strategy.PriorityTargetNames.Count > 0)
        {
            bool shouldFocusAdds = _strategy is not ConfigurableUltraStrategy cfgStrat || cfgStrat.ShouldPrioritizeAdds(_activeRole);
            if (shouldFocusAdds)
            {
                try
                {
                    List<Monster>? monsters = _bot.Monsters.CurrentMonsters;
                    if (monsters is { Count: > 0 })
                    {
                        foreach (string priorityName in _strategy.PriorityTargetNames)
                        {
                            List<Monster> matches = monsters
                                .Where(m => m.Alive && m.HP > 0 &&
                                            !string.IsNullOrWhiteSpace(m.Name) &&
                                            m.Name.Contains(priorityName, StringComparison.OrdinalIgnoreCase))
                                .OrderBy(m => m.MapID)
                                .ToList();
                            if (matches.Count == 1)
                                return matches[0];
                            if (matches.Count >= 2)
                            {
                                bool secondHalf = _activeRole is SkadiUltraRole.LOO or SkadiUltraRole.DPS;
                                return secondHalf ? matches[^1] : matches[0];
                            }
                        }
                    }
                }
                catch { }
            }
        }
        return boss;
    }

    private bool EnsureStrategyForBoss(SkadiUltraBoss boss)
    {
        if (_strategy.Boss == boss)
            return false;
        _strategy = UltraBossStrategyFactory.Create(boss);
        return true;
    }

    private static string GetSharedCounterFilePath(string roomKey)
    {
        string safe = string.IsNullOrWhiteSpace(roomKey)
            ? "default"
            : new string(roomKey.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) || c == '-' ? c : '_').ToArray());
        return Path.Combine(Path.GetTempPath(), $"macskua_skadi_ultra_counter_{safe}.txt");
    }

    private static string GetRoleIdentityFilePath(string roomKey, string roleTag)
    {
        string safe = string.IsNullOrWhiteSpace(roomKey)
            ? "default"
            : new string(roomKey.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) || c == '-' ? c : '_').ToArray());
        return Path.Combine(Path.GetTempPath(), $"macskua_skadi_ultra_role_{safe}_{roleTag.ToLowerInvariant()}.txt");
    }

    internal static string GetQuestStatusFilePath(string roomKey, string username)
    {
        string safeRoom = string.IsNullOrWhiteSpace(roomKey)
            ? "default"
            : new string(roomKey.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) || c == '-' ? c : '_').ToArray());
        string safeUser = string.IsNullOrWhiteSpace(username)
            ? "unknown"
            : new string(username.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray());
        return Path.Combine(Path.GetTempPath(), $"macskua_skadi_ultra_qstat_{safeRoom}_{safeUser}.txt");
    }

    internal static void PublishQuestCompletionStatusStatic(string roomKey, string username, bool done)
    {
        if (string.IsNullOrWhiteSpace(roomKey) || string.IsNullOrWhiteSpace(username))
            return;
        try
        {
            string path = GetQuestStatusFilePath(roomKey, username);
            string tmp = $"{path}.{Environment.ProcessId}.tmp";
            long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            File.WriteAllText(tmp, $"{(done ? "DONE" : "PENDING")}|{nowMs}");
            File.Move(tmp, path, overwrite: true);
        }
        catch { }
    }

    private void PublishQuestCompletionStatus(string roomKey, bool done)
    {
        PublishQuestCompletionStatusStatic(roomKey, _bot.Player.Username ?? string.Empty, done);
    }

    internal static bool HasAnySquadMemberPendingQuest(string roomKey)
    {
        if (string.IsNullOrWhiteSpace(roomKey))
            return false;
        try
        {
            string safeRoom = new string(roomKey.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) || c == '-' ? c : '_').ToArray());
            string prefix = $"macskua_skadi_ultra_qstat_{safeRoom}_";
            long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            foreach (string file in Directory.EnumerateFiles(Path.GetTempPath(), $"{prefix}*.txt"))
            {
                try
                {
                    string[] parts = File.ReadAllText(file).Trim().Split('|');
                    if (parts.Length < 2)
                        continue;
                    if (!long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out long tsMs))
                        continue;
                    if (Math.Abs(nowMs - tsMs) > 600_000) // ignore stale entries > 10 min
                        continue;
                    if (string.Equals(parts[0], "PENDING", StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                catch { }
            }
        }
        catch { }
        return false;
    }

    private void PublishRoleIdentity(string roomKey, SkadiUltraRole role)
    {
        if (string.IsNullOrWhiteSpace(roomKey) || role == SkadiUltraRole.Auto)
            return;
        string myUser = _bot.Player.Username ?? string.Empty;
        if (string.IsNullOrWhiteSpace(myUser))
            return;
        try
        {
            string roleTag = role switch
            {
                SkadiUltraRole.LR => "LR",
                SkadiUltraRole.LOO => "LOO",
                SkadiUltraRole.AP => "AP",
                _ => "DPS"
            };
            string path = GetRoleIdentityFilePath(roomKey, roleTag);
            string tmp = $"{path}.{Environment.ProcessId}.tmp";
            File.WriteAllText(tmp, myUser.Trim());
            File.Move(tmp, path, overwrite: true);
        }
        catch { }
    }

    private bool IsRoleAliveInBoss(string roleTag)
    {
        if (string.IsNullOrWhiteSpace(_activeRoomKey))
            return true;
        try
        {
            string path = GetRoleIdentityFilePath(_activeRoomKey, roleTag);
            if (!File.Exists(path))
                return true;
            string username = File.ReadAllText(path).Trim();
            if (string.IsNullOrWhiteSpace(username))
                return true;
            PlayerInfo? info = FindPlayerInMap(username);
            if (info is null)
                return false;
            return string.Equals(info.Cell, _strategy.BossCell, StringComparison.OrdinalIgnoreCase)
                && (info.MaxHP <= 0 || info.HP > 0);
        }
        catch
        {
            return true;
        }
    }

    private bool ShouldCoverDeadTauntPartner(SkadiUltraRole myRole, int bossHp)
    {
        if (!_bot.Player.Alive || _bot.Player.Health <= 0)
            return false;
        if ((DateTimeOffset.UtcNow - _lastSlot5CastUtc).TotalSeconds < 9.0)
            return false;

        string? partnerRoleTag = (_strategy.Boss, myRole) switch
        {
            (SkadiUltraBoss.ChampionDrakath, SkadiUltraRole.AP) when bossHp > 0 && bossHp <= 10_200_000 => "DPS",
            (SkadiUltraBoss.ChampionDrakath, SkadiUltraRole.DPS) when bossHp > 0 && bossHp <= 10_200_000 => "AP",
            (SkadiUltraBoss.UltraDrago, SkadiUltraRole.LR) => "LOO",
            (SkadiUltraBoss.UltraDrago, SkadiUltraRole.LOO) => "LR",
            (SkadiUltraBoss.UltraDrago, SkadiUltraRole.AP) => "DPS",
            (SkadiUltraBoss.UltraDrago, SkadiUltraRole.DPS) => "AP",
            (SkadiUltraBoss.UltraTyndarius, SkadiUltraRole.AP) => "LOO",
            (SkadiUltraBoss.UltraTyndarius, SkadiUltraRole.LOO) => "AP",
            (SkadiUltraBoss.UltraDage, SkadiUltraRole.AP) => "DPS",
            (SkadiUltraBoss.UltraDage, SkadiUltraRole.DPS) => "AP",
            _ => null
        };

        if (partnerRoleTag is null || IsRoleAliveInBoss(partnerRoleTag))
            return false;

        try
        {
            return _bot.Skills.CanUseSkill(5);
        }
        catch
        {
            return false;
        }
    }

    private bool ShouldTakeBackupTaunt(SkadiUltraRole myRole, int beatCounter, out string deadPrimaryRole)
    {
        deadPrimaryRole = (_strategy as UltraSpeakerStrategy)?.LastAssignedTauntClass ?? string.Empty;
        if (string.IsNullOrEmpty(deadPrimaryRole))
            deadPrimaryRole = UltraSpeakerStrategy.WhatActionRaw(beatCounter).TauntClass ?? string.Empty;
        if (string.IsNullOrEmpty(deadPrimaryRole))
            return false;

        bool primaryAlive = IsRoleAliveInBoss(deadPrimaryRole);
        if (primaryAlive)
            return false;

        bool slot5Ready = false;
        try
        {
            slot5Ready = _bot.Skills.CanUseSkill(5)
                && (DateTimeOffset.UtcNow - _lastSlot5CastUtc).TotalSeconds >= 8.5;
        }
        catch { }

        bool dpsAlive = IsRoleAliveInBoss("DPS");
        int nextBeat = beatCounter >= 15 ? 2 : beatCounter + 1;
        string nextPrimary = UltraSpeakerStrategy.WhatActionRaw(nextBeat).TauntClass ?? string.Empty;
        bool nextPrimaryAlive = !string.IsNullOrEmpty(nextPrimary) && IsRoleAliveInBoss(nextPrimary);

        return EvaluateBackupTauntDecision(
            myRole,
            deadPrimaryRole,
            nextPrimary,
            primaryAliveInBoss: false,
            dpsAliveInBoss: dpsAlive,
            nextPrimaryAliveInBoss: nextPrimaryAlive,
            slot5Ready: slot5Ready);
    }

    internal static bool EvaluateBackupTauntDecision(
        SkadiUltraRole myRole,
        string deadPrimaryRole,
        string nextPrimaryRole,
        bool primaryAliveInBoss,
        bool dpsAliveInBoss,
        bool nextPrimaryAliveInBoss,
        bool slot5Ready)
    {
        if (primaryAliveInBoss || !slot5Ready || string.IsNullOrEmpty(deadPrimaryRole))
            return false;

        string myTag = myRole switch
        {
            SkadiUltraRole.LR => "LR",
            SkadiUltraRole.LOO => "LOO",
            SkadiUltraRole.AP => "AP",
            SkadiUltraRole.DPS => "DPS",
            _ => string.Empty
        };
        if (string.IsNullOrEmpty(myTag) || string.Equals(myTag, deadPrimaryRole, StringComparison.OrdinalIgnoreCase))
            return false;

        if (myRole == SkadiUltraRole.DPS)
            return true;

        if (dpsAliveInBoss)
            return false;

        if (string.Equals(myTag, nextPrimaryRole, StringComparison.OrdinalIgnoreCase))
            return true;

        return !nextPrimaryAliveInBoss;
    }

    private void PublishSharedCounter(int counter, int tauntTurn)
    {
        if (string.IsNullOrWhiteSpace(_activeRoomKey))
            return;
        try
        {
            if (counter > 0)
            {
                var existing = TryReadSharedCounter(_activeRoomKey);
                if (existing.TauntTurn > tauntTurn)
                    return;
            }
            string path = GetSharedCounterFilePath(_activeRoomKey);
            string tmp = $"{path}.{Environment.ProcessId}.tmp";
            long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            File.WriteAllText(tmp, $"{counter}|{tauntTurn}|{nowMs}");
            File.Move(tmp, path, overwrite: true);
        }
        catch { }
    }

    private static (int Counter, int TauntTurn) TryReadSharedCounter(string roomKey)
    {
        if (string.IsNullOrWhiteSpace(roomKey))
            return (0, 0);
        try
        {
            string path = GetSharedCounterFilePath(roomKey);
            if (!File.Exists(path))
                return (0, 0);
            string text = File.ReadAllText(path).Trim();
            string[] parts = text.Split('|');
            if (parts.Length < 3)
                return (0, 0);
            if (!int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int counter))
                return (0, 0);
            if (!int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int tauntTurn))
                return (0, 0);
            if (!long.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out long tsMs))
                return (0, 0);
            long ageMs = Math.Abs(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - tsMs);
            return ageMs <= 15000 ? (counter, tauntTurn) : (0, 0);
        }
        catch
        {
            return (0, 0);
        }
    }

    public void Dispose()
    {
        OnDeactivated(scriptOwnsBot: false);
    }
}
#endif
