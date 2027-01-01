// © 2026 Wstratos & Nguyen Gia Bao. All rights reserved.
#if !IS_WINDOWS
using Newtonsoft.Json.Linq;
using MacSkua.Skadi.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace MacSkua.Skadi.Services;

public static class UltraBossStrategyFactory
{
    public static IUltraBossStrategy Create(SkadiUltraBoss boss)
    {
        return boss switch
        {
            SkadiUltraBoss.UltraSpeaker => new UltraSpeakerStrategy(),
            SkadiUltraBoss.UltraEzrajal => new ConfigurableUltraStrategy(
                boss: SkadiUltraBoss.UltraEzrajal,
                mapName: "ultraezrajal",
                enterCell: "Enter",
                bossCell: "r2",
                bossPad: "Left",
                bossName: "Ultra Ezrajal",
                questId: 8152,
                enrageRoles: Array.Empty<SkadiUltraRole>(),
                requiresCounterPause: true),
            SkadiUltraBoss.UltraWarden => new ConfigurableUltraStrategy(
                boss: SkadiUltraBoss.UltraWarden,
                mapName: "ultrawarden",
                enterCell: "Enter",
                bossCell: "r2",
                bossPad: "Left",
                bossName: "Ultra Warden",
                questId: 8153,
                enrageRoles: new[] { SkadiUltraRole.LOO, SkadiUltraRole.LR },
                timedTauntRoles: new[] { SkadiUltraRole.LOO, SkadiUltraRole.LR },
                tauntIntervalSeconds: 12),
            SkadiUltraBoss.UltraEngineer => new ConfigurableUltraStrategy(
                boss: SkadiUltraBoss.UltraEngineer,
                mapName: "ultraengineer",
                enterCell: "Enter",
                bossCell: "r2",
                bossPad: "Left",
                bossName: "Ultra Engineer",
                questId: 8154,
                enrageRoles: Array.Empty<SkadiUltraRole>(),
                priorityTargetNames: new[] { "Attack Drone", "Defense Drone" },
                requiresCounterPause: true),
            SkadiUltraBoss.UltraTyndarius => new ConfigurableUltraStrategy(
                boss: SkadiUltraBoss.UltraTyndarius,
                mapName: "ultratyndarius",
                enterCell: "Enter",
                bossCell: "Boss",
                bossPad: "Left",
                bossName: "Ultra Avatar Tyndarius",
                questId: 8245,
                enrageRoles: new[] { SkadiUltraRole.LR, SkadiUltraRole.AP, SkadiUltraRole.LOO, SkadiUltraRole.DPS },
                priorityTargetNames: new[] { "Ultra Fire Orb" },
                priorityTargetsForRoles: new[] { SkadiUltraRole.LR, SkadiUltraRole.DPS },
                tauntTargetNames: new[] { "Ultra Fire Orb", "Ultra Avatar Tyndarius" },
                timedTauntRoles: new[] { SkadiUltraRole.LR, SkadiUltraRole.AP, SkadiUltraRole.LOO, SkadiUltraRole.DPS },
                tauntIntervalSeconds: 11),
            SkadiUltraBoss.UltraDrago => new ConfigurableUltraStrategy(
                boss: SkadiUltraBoss.UltraDrago,
                mapName: "ultradrago",
                enterCell: "Enter",
                bossCell: "Boss",
                bossPad: "Left",
                bossName: "King Drago",
                questId: 8397,
                enrageRoles: new[] { SkadiUltraRole.LR, SkadiUltraRole.AP, SkadiUltraRole.LOO, SkadiUltraRole.DPS },
                priorityTargetNames: new[] { "Bowmaster Algie", "Executioner Dene" },
                tauntTargetNames: new[] { "Bowmaster Algie", "Executioner Dene", "King Drago" },
                timedTauntRoles: new[] { SkadiUltraRole.LR, SkadiUltraRole.AP, SkadiUltraRole.LOO, SkadiUltraRole.DPS },
                tauntIntervalSeconds: 11),
            SkadiUltraBoss.UltraNulgath => new ConfigurableUltraStrategy(
                boss: SkadiUltraBoss.UltraNulgath,
                mapName: "ultranulgath",
                enterCell: "Enter",
                bossCell: "Boss",
                bossPad: "Right",
                bossName: "Nulgath the Archfiend",
                questId: 8692,
                enrageRoles: new[] { SkadiUltraRole.LR, SkadiUltraRole.AP },
                priorityTargetNames: new[] { "Overfiend Blade" },
                priorityTargetsForRoles: new[] { SkadiUltraRole.DPS, SkadiUltraRole.LR },
                tauntTargetNames: new[] { "Nulgath the Archfiend" },
                timedTauntRoles: new[] { SkadiUltraRole.LR, SkadiUltraRole.AP },
                tauntIntervalSeconds: 14),
            SkadiUltraBoss.UltraDage => new ConfigurableUltraStrategy(
                boss: SkadiUltraBoss.UltraDage,
                mapName: "ultradage",
                enterCell: "Enter",
                bossCell: "Boss",
                bossPad: "Right",
                bossName: "Dage the Dark Lord",
                questId: 8547,
                enrageRoles: new[] { SkadiUltraRole.AP, SkadiUltraRole.DPS },
                suppressHealOnAura: "Noxious Decay",
                timedTauntRoles: new[] { SkadiUltraRole.AP, SkadiUltraRole.DPS },
                tauntIntervalSeconds: 10,
                inPos: (122, 420),
                outPos: (856, 420),
                zoneWalkEnabled: true),
            SkadiUltraBoss.UltraDarkon => new ConfigurableUltraStrategy(
                boss: SkadiUltraBoss.UltraDarkon,
                mapName: "ultradarkon",
                enterCell: "Enter",
                bossCell: "r2",
                bossPad: "Left",
                bossName: "Darkon the Conductor",
                questId: 8746,
                enrageRoles: new[] { SkadiUltraRole.LR, SkadiUltraRole.DPS },
                tauntIntervalSeconds: 12,
                healHoldRole: SkadiUltraRole.LOO,
                healHoldBossHpRange: (4_500_000, 6_500_000)),
            SkadiUltraBoss.ChampionDrakath => new ConfigurableUltraStrategy(
                boss: SkadiUltraBoss.ChampionDrakath,
                mapName: "championdrakath",
                enterCell: "Enter",
                bossCell: "r2",
                bossPad: "Left",
                bossName: "Champion Drakath",
                questId: 8300,
                enrageRoles: new[] { SkadiUltraRole.DPS, SkadiUltraRole.AP },
                timedTauntRoles: new[] { SkadiUltraRole.DPS, SkadiUltraRole.AP },
                tauntIntervalSeconds: 11,
                hpThresholdTaunts: new[]
                {
                    (18_300_000, SkadiUltraRole.DPS),
                    (16_300_000, SkadiUltraRole.AP),
                    (14_300_000, SkadiUltraRole.DPS),
                    (12_300_000, SkadiUltraRole.AP),
                }),
            SkadiUltraBoss.UltraGramiel => new UltraGramielStrategy(),
            _ => new UltraSpeakerStrategy()
        };
    }
}

public sealed class ConfigurableUltraStrategy : IUltraBossStrategy
{
    private readonly object _lock = new();
    private readonly HashSet<SkadiUltraRole> _enrageRoles;
    private readonly HashSet<SkadiUltraRole> _timedTauntRoles;
    private readonly SkadiUltraRole[] _timedTauntOrder;
    private readonly (int ThresholdHp, SkadiUltraRole Role)[] _hpThresholds;
    private readonly HashSet<int> _triggeredHpThresholds = new();
    private readonly HashSet<SkadiUltraRole> _priorityTargetsForRoles;
    private readonly bool _zoneWalkEnabled;
    private readonly SkadiUltraRole _healHoldRole;
    private readonly (int MinHp, int MaxHp)? _healHoldBossHpRange;

    private int _counter;
    private int _tauntTurn;
    private int _darkonAtk3Count;
    private bool _bossWasDamaged;
    private long _lastFiredGlobalSlot = -1;
    private DateTimeOffset _lastPacketTauntUtc = DateTimeOffset.MinValue;

    private static readonly string[] DragoAlgieTargets = { "Bowmaster Algie", "King Drago" };
    private static readonly string[] DragoDeneTargets = { "Executioner Dene", "King Drago" };
    private static readonly string[] TyndariusBossTargets = { "Ultra Avatar Tyndarius" };
    private static readonly string[] TyndariusOrbTargets = { "Ultra Fire Orb", "Ultra Avatar Tyndarius" };

    public SkadiUltraBoss Boss { get; }
    public string MapName { get; }
    public string EnterCell { get; }
    public string BossCell { get; }
    public string BossPad { get; }
    public string BossName { get; }
    public int WeeklyQuestId { get; }
    public (int X, int Y) InPosition { get; }
    public (int X, int Y) OutPosition { get; }
    public IReadOnlyList<string> PriorityTargetNames { get; }
    public IReadOnlyList<string> TauntTargetNames { get; }
    public bool RequiresCounterPause { get; }
    public string? SuppressHealOnAura { get; }
    public bool SupportsTimedTauntLoop => _timedTauntOrder.Length > 0 || _hpThresholds.Length > 0;
    public int TauntIntervalSeconds { get; }

    public int CurrentCounter { get { lock (_lock) return _counter; } }
    public int CurrentTauntTurn { get { lock (_lock) return _tauntTurn; } }

    public ConfigurableUltraStrategy(
        SkadiUltraBoss boss,
        string mapName,
        string enterCell,
        string bossCell,
        string bossPad,
        string bossName,
        int questId,
        IEnumerable<SkadiUltraRole> enrageRoles,
        IReadOnlyList<string>? priorityTargetNames = null,
        IEnumerable<SkadiUltraRole>? priorityTargetsForRoles = null,
        IReadOnlyList<string>? tauntTargetNames = null,
        bool requiresCounterPause = false,
        string? suppressHealOnAura = null,
        IEnumerable<SkadiUltraRole>? timedTauntRoles = null,
        int tauntIntervalSeconds = 10,
        (int ThresholdHp, SkadiUltraRole Role)[]? hpThresholdTaunts = null,
        (int X, int Y)? inPos = null,
        (int X, int Y)? outPos = null,
        bool zoneWalkEnabled = false,
        SkadiUltraRole healHoldRole = SkadiUltraRole.Auto,
        (int MinHp, int MaxHp)? healHoldBossHpRange = null)
    {
        Boss = boss;
        MapName = mapName;
        EnterCell = enterCell;
        BossCell = bossCell;
        BossPad = bossPad;
        BossName = bossName;
        WeeklyQuestId = questId;
        _enrageRoles = new HashSet<SkadiUltraRole>(enrageRoles);
        PriorityTargetNames = priorityTargetNames ?? Array.Empty<string>();
        TauntTargetNames = tauntTargetNames ?? Array.Empty<string>();
        _priorityTargetsForRoles = priorityTargetsForRoles is not null
            ? new HashSet<SkadiUltraRole>(priorityTargetsForRoles)
            : new HashSet<SkadiUltraRole>();
        RequiresCounterPause = requiresCounterPause;
        SuppressHealOnAura = suppressHealOnAura;
        _timedTauntOrder = timedTauntRoles?.ToArray() ?? Array.Empty<SkadiUltraRole>();
        _timedTauntRoles = new HashSet<SkadiUltraRole>(_timedTauntOrder);
        TauntIntervalSeconds = Math.Max(6, tauntIntervalSeconds);
        _hpThresholds = hpThresholdTaunts ?? Array.Empty<(int, SkadiUltraRole)>();
        InPosition = inPos ?? (250, 380);
        OutPosition = outPos ?? (120, 420);
        _zoneWalkEnabled = zoneWalkEnabled;
        _healHoldRole = healHoldRole;
        _healHoldBossHpRange = healHoldBossHpRange;
    }

    public bool ShouldHoldNonEmergencyHeal(SkadiUltraRole role, int bossHp, int bossMaxHp)
    {
        if (_healHoldBossHpRange is null || _healHoldRole == SkadiUltraRole.Auto || role != _healHoldRole)
            return false;
        return bossHp >= _healHoldBossHpRange.Value.MinHp && bossHp <= _healHoldBossHpRange.Value.MaxHp;
    }

    public IReadOnlyList<string> GetTauntTargetNames(SkadiUltraRole role)
    {
        if (Boss == SkadiUltraBoss.UltraDrago)
        {
            return role switch
            {
                SkadiUltraRole.LR or SkadiUltraRole.LOO => DragoAlgieTargets,
                SkadiUltraRole.AP or SkadiUltraRole.DPS => DragoDeneTargets,
                _ => TauntTargetNames
            };
        }
        if (Boss == SkadiUltraBoss.UltraTyndarius)
        {
            return role switch
            {
                SkadiUltraRole.AP or SkadiUltraRole.LOO => TyndariusBossTargets,
                SkadiUltraRole.LR or SkadiUltraRole.DPS => TyndariusOrbTargets,
                _ => TauntTargetNames
            };
        }
        return TauntTargetNames;
    }

    public bool ShouldPrioritizeAdds(SkadiUltraRole role)
    {
        if (PriorityTargetNames.Count == 0)
            return false;
        return _priorityTargetsForRoles.Count == 0 || _priorityTargetsForRoles.Contains(role);
    }

    public bool RequiresEnrageScroll(SkadiUltraRole role) => _enrageRoles.Contains(role);

    public string GetCanonicalClassName(SkadiUltraRole role, string? customClassOverride = null)
    {
        return role switch
        {
            SkadiUltraRole.LR => Boss == SkadiUltraBoss.ChampionDrakath ? "StoneCrusher" : "Legion Revenant",
            SkadiUltraRole.AP => "ArchPaladin",
            SkadiUltraRole.LOO => "Lord of Order",
            SkadiUltraRole.DPS => !string.IsNullOrWhiteSpace(customClassOverride)
                ? customClassOverride.Trim()
                : Boss switch
                {
                    SkadiUltraBoss.UltraDage or SkadiUltraBoss.ChampionDrakath or SkadiUltraBoss.UltraTyndarius => "Chaos Avenger",
                    _ => "Verus DoomKnight"
                },
            _ => !string.IsNullOrWhiteSpace(customClassOverride) ? customClassOverride.Trim() : string.Empty
        };
    }

    public int GetSmartHealSkillIndex(SkadiUltraRole role)
    {
        return role switch
        {
            SkadiUltraRole.AP => 2,
            SkadiUltraRole.LOO => 2,
            SkadiUltraRole.LR => 3,
            _ => 0
        };
    }

    public UltraActionDecision ProcessCtPacket(JObject ctObj, SkadiUltraRole role, string? equippedClassName = null)
    {
        if (_zoneWalkEnabled && ctObj["args"] is JObject argsObj && argsObj.ContainsKey("zoneSet"))
        {
            string zoneSet = argsObj["zoneSet"]?.Value<string>() ?? string.Empty;
            if (string.Equals(zoneSet, "A", StringComparison.OrdinalIgnoreCase))
                return new UltraActionDecision(0, 0, UltraMoveTarget.In, CurrentCounter, "ZONE_A");
            if (string.Equals(zoneSet, "B", StringComparison.OrdinalIgnoreCase))
                return new UltraActionDecision(0, 0, UltraMoveTarget.Out, CurrentCounter, "ZONE_B");
            if (string.IsNullOrEmpty(zoneSet))
                return new UltraActionDecision(0, 0, UltraMoveTarget.Center, CurrentCounter, "ZONE_CLEAR");
        }

        if (RequiresCounterPause && ctObj["anims"] is JArray anims)
        {
            foreach (JObject a in anims.OfType<JObject>())
            {
                string msg = a["msg"]?.Value<string>() ?? string.Empty;
                if (msg.Contains("counter attack", StringComparison.OrdinalIgnoreCase))
                {
                    lock (_lock) _counter++;
                    return new UltraActionDecision(0, 0, UltraMoveTarget.None, CurrentCounter, "COUNTER_PREPARE");
                }
            }
        }

        if (ctObj["anims"] is JArray phaseAnims)
        {
            foreach (JObject a in phaseAnims.OfType<JObject>())
            {
                string msg = a["msg"]?.Value<string>() ?? string.Empty;
                string animStr = a["animStr"]?.Value<string>() ?? a["strFrame"]?.Value<string>() ?? string.Empty;

                if (Boss == SkadiUltraBoss.UltraNulgath &&
                    msg.Contains("Abyss!", StringComparison.OrdinalIgnoreCase))
                {
                    lock (_lock)
                    {
                        _counter++;
                        _lastPacketTauntUtc = DateTimeOffset.UtcNow;
                    }
                    if (role == SkadiUltraRole.AP)
                        return new UltraActionDecision(5, 2000, UltraMoveTarget.None, CurrentCounter, "ABYSS_TAUNT_AP");
                    if (role == SkadiUltraRole.LR)
                        return new UltraActionDecision(5, 7000, UltraMoveTarget.None, CurrentCounter, "ABYSS_TAUNT_LR");
                    return new UltraActionDecision(0, 0, UltraMoveTarget.None, CurrentCounter, "ABYSS_CYCLE");
                }

                if (Boss == SkadiUltraBoss.UltraDarkon)
                {
                    string cInf = a["cInf"]?.Value<string>() ?? string.Empty;
                    bool isMonsterCast = string.IsNullOrEmpty(cInf) ||
                        cInf.StartsWith("m:", StringComparison.OrdinalIgnoreCase);
                    if (!isMonsterCast)
                        continue;

                    bool isAtk2 = animStr.Equals("Attack2", StringComparison.OrdinalIgnoreCase);
                    bool isAtk3 = animStr.Equals("Attack3", StringComparison.OrdinalIgnoreCase);
                    if (isAtk2 || isAtk3 || msg.Contains("elegy", StringComparison.OrdinalIgnoreCase))
                    {
                        int atk3Cycle = 0;
                        lock (_lock)
                        {
                            _counter++;
                            if (isAtk3)
                            {
                                _darkonAtk3Count++;
                                atk3Cycle = _darkonAtk3Count;
                                _lastPacketTauntUtc = DateTimeOffset.UtcNow;
                            }
                        }
                        if (isAtk2 && role == SkadiUltraRole.AP)
                            return new UltraActionDecision(2, 0, UltraMoveTarget.None, CurrentCounter, "PHASE_NUKE");
                        if (isAtk3)
                        {
                            if (role == SkadiUltraRole.LOO)
                            {
                                bool healTurn = atk3Cycle == 1 || (atk3Cycle % 2) == 0;
                                return new UltraActionDecision(healTurn ? 2 : 0, 0, UltraMoveTarget.None, CurrentCounter, "DARKON_ATK3");
                            }
                            bool lrTurn = (atk3Cycle % 2) == 1;
                            if ((lrTurn && role == SkadiUltraRole.LR) || (!lrTurn && role == SkadiUltraRole.DPS))
                                return new UltraActionDecision(5, 1250, UltraMoveTarget.None, CurrentCounter, "DARKON_TAUNT");
                            return new UltraActionDecision(0, 0, UltraMoveTarget.None, CurrentCounter, "DARKON_ATK3");
                        }
                        return new UltraActionDecision(0, 0, UltraMoveTarget.None, CurrentCounter, "PHASE_NUKE");
                    }
                }
            }
        }

        return new UltraActionDecision(0, 0, UltraMoveTarget.None, CurrentCounter, string.Empty);
    }

    public bool ShouldTauntOnTick(SkadiUltraRole role, int bossHp, int bossMaxHp, DateTimeOffset nowUtc)
    {
        if (bossHp <= 0 || bossMaxHp <= 0)
            return false;

        lock (_lock)
        {
            if (_hpThresholds.Length > 0 && bossHp > 10_200_000)
            {
                for (int idx = 0; idx < _hpThresholds.Length; idx++)
                {
                    var (thresholdHp, assignedRole) = _hpThresholds[idx];
                    if (_triggeredHpThresholds.Contains(thresholdHp))
                        continue;

                    if (bossHp <= thresholdHp)
                    {
                        _triggeredHpThresholds.Add(thresholdHp);
                        if (bossHp < thresholdHp - 900_000)
                            continue;
                        if (assignedRole != role)
                            return false;
                        _tauntTurn++;
                        return true;
                    }
                }
                return false;
            }

            if (Boss == SkadiUltraBoss.UltraNulgath)
            {
                if (_lastPacketTauntUtc != DateTimeOffset.MinValue &&
                    (nowUtc - _lastPacketTauntUtc).TotalSeconds < 22.0)
                {
                    return false;
                }
                if (_lastPacketTauntUtc == DateTimeOffset.MinValue && role == SkadiUltraRole.AP)
                    return false;
            }

            if (Boss == SkadiUltraBoss.UltraDarkon &&
                _lastPacketTauntUtc != DateTimeOffset.MinValue &&
                (nowUtc - _lastPacketTauntUtc).TotalSeconds < 20.0)
            {
                return false;
            }

            if (Boss == SkadiUltraBoss.UltraTyndarius && _timedTauntRoles.Contains(role))
            {
                if (role is SkadiUltraRole.AP or SkadiUltraRole.LOO)
                {
                    int pairIdx = role == SkadiUltraRole.AP ? 0 : 1;
                    long globalSlot = nowUtc.ToUnixTimeMilliseconds() / 5500L;
                    if ((int)(globalSlot % 2) == pairIdx && globalSlot != _lastFiredGlobalSlot)
                    {
                        _lastFiredGlobalSlot = globalSlot;
                        _tauntTurn++;
                        return true;
                    }
                    return false;
                }

                long orbSlot = nowUtc.ToUnixTimeMilliseconds() / 10500L;
                if (orbSlot != _lastFiredGlobalSlot)
                {
                    _lastFiredGlobalSlot = orbSlot;
                    _tauntTurn++;
                    return true;
                }
                return false;
            }

            if (Boss == SkadiUltraBoss.UltraDrago && _timedTauntRoles.Contains(role))
            {
                int pairIdx = role is SkadiUltraRole.LR or SkadiUltraRole.AP ? 0 : 1;
                long globalSlot = nowUtc.ToUnixTimeMilliseconds() / 5500L;
                int activePairIdx = (int)(globalSlot % 2);
                if (activePairIdx == pairIdx && globalSlot != _lastFiredGlobalSlot)
                {
                    _lastFiredGlobalSlot = globalSlot;
                    _tauntTurn++;
                    return true;
                }
                return false;
            }

            if (_timedTauntOrder.Length > 0 && _timedTauntRoles.Contains(role))
            {
                int myIndex = Array.IndexOf(_timedTauntOrder, role);
                double staggerSec = Math.Max(5.0, (double)TauntIntervalSeconds / _timedTauntOrder.Length);
                long bucketMs = (long)Math.Round(staggerSec * 1000.0);
                long globalSlot = nowUtc.ToUnixTimeMilliseconds() / bucketMs;
                int activeIdx = (int)(globalSlot % _timedTauntOrder.Length);
                if (activeIdx == myIndex && globalSlot != _lastFiredGlobalSlot)
                {
                    _lastFiredGlobalSlot = globalSlot;
                    _tauntTurn++;
                    return true;
                }
            }

            return false;
        }
    }

    public UltraActionDecision EvaluateStateReset(bool playerAlive, string currentCell, int bossHp, int bossMaxHp)
    {
        lock (_lock)
        {
            if (bossMaxHp > 0 && bossHp > 0 && bossHp < (int)(bossMaxHp * 0.90))
                _bossWasDamaged = true;

            if (!string.Equals(currentCell, BossCell, StringComparison.OrdinalIgnoreCase))
            {
                if (_counter != 0 || _tauntTurn != 0 || _bossWasDamaged || _triggeredHpThresholds.Count > 0)
                {
                    ResetLocked();
                    return new UltraActionDecision(0, 0, UltraMoveTarget.None, 0, "RESET:LEFT_BOSS", ResetTriggered: true);
                }
                return new UltraActionDecision(0, 0, UltraMoveTarget.None, 0, string.Empty);
            }

            if (_bossWasDamaged && bossMaxHp > 0 && bossHp >= bossMaxHp)
            {
                ResetLocked();
                return new UltraActionDecision(0, 0, UltraMoveTarget.None, 0, "RESET:BOSS_WIPE", ResetTriggered: true);
            }

            return new UltraActionDecision(0, 0, UltraMoveTarget.None, _counter, string.Empty);
        }
    }

    public void SyncCounter(int counter, int tauntTurn = -1)
    {
        lock (_lock)
        {
            if (counter >= 0) _counter = counter;
            if (tauntTurn >= 0) _tauntTurn = tauntTurn;
        }
    }

    public void Reset(string reason)
    {
        lock (_lock) ResetLocked();
    }

    private void ResetLocked()
    {
        _counter = 0;
        _tauntTurn = 0;
        _darkonAtk3Count = 0;
        _bossWasDamaged = false;
        _lastFiredGlobalSlot = -1;
        _lastPacketTauntUtc = DateTimeOffset.MinValue;
        _triggeredHpThresholds.Clear();
    }
}
#endif
