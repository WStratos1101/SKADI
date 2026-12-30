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
                tauntIntervalSeconds: 10),
            SkadiUltraBoss.UltraEngineer => new ConfigurableUltraStrategy(
                boss: SkadiUltraBoss.UltraEngineer,
                mapName: "ultraengineer",
                enterCell: "Enter",
                bossCell: "r2",
                bossPad: "Left",
                bossName: "Ultra Engineer",
                questId: 8154,
                enrageRoles: Array.Empty<SkadiUltraRole>(),
                priorityTargetNames: new[] { "Defense Drone", "Attack Drone" },
                requiresCounterPause: true),
            SkadiUltraBoss.UltraTyndarius => new ConfigurableUltraStrategy(
                boss: SkadiUltraBoss.UltraTyndarius,
                mapName: "ultratyndarius",
                enterCell: "Enter",
                bossCell: "Boss",
                bossPad: "Left",
                bossName: "Ultra Avatar Tyndarius",
                questId: 8245,
                enrageRoles: new[] { SkadiUltraRole.LR, SkadiUltraRole.DPS },
                priorityTargetNames: new[] { "Ultra Fire Orb" },
                priorityTargetsForRoles: new[] { SkadiUltraRole.LR, SkadiUltraRole.DPS },
                timedTauntRoles: new[] { SkadiUltraRole.LR, SkadiUltraRole.DPS },
                tauntIntervalSeconds: 10),
            SkadiUltraBoss.UltraDrago => new ConfigurableUltraStrategy(
                boss: SkadiUltraBoss.UltraDrago,
                mapName: "ultradrago",
                enterCell: "Enter",
                bossCell: "Boss",
                bossPad: "Left",
                bossName: "King Drago",
                questId: 8397,
                enrageRoles: new[] { SkadiUltraRole.LR, SkadiUltraRole.AP },
                priorityTargetNames: new[] { "Executioner Dene", "Bowmaster Algie" },
                timedTauntRoles: new[] { SkadiUltraRole.LR, SkadiUltraRole.AP },
                tauntIntervalSeconds: 10),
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
                timedTauntRoles: new[] { SkadiUltraRole.LR, SkadiUltraRole.AP },
                tauntIntervalSeconds: 10),
            SkadiUltraBoss.UltraDage => new ConfigurableUltraStrategy(
                boss: SkadiUltraBoss.UltraDage,
                mapName: "ultradage",
                enterCell: "Enter",
                bossCell: "Boss",
                bossPad: "Right",
                bossName: "Dage the Dark Lord",
                questId: 8547,
                enrageRoles: Array.Empty<SkadiUltraRole>(),
                suppressHealOnAura: "Noxious Decay",
                inPos: (140, 400),
                outPos: (820, 400),
                zoneWalkEnabled: true),
            SkadiUltraBoss.UltraDarkon => new ConfigurableUltraStrategy(
                boss: SkadiUltraBoss.UltraDarkon,
                mapName: "ultradarkon",
                enterCell: "Enter",
                bossCell: "r2",
                bossPad: "Left",
                bossName: "Darkon the Conductor",
                questId: 8746,
                enrageRoles: new[] { SkadiUltraRole.LR, SkadiUltraRole.AP },
                timedTauntRoles: new[] { SkadiUltraRole.LR, SkadiUltraRole.AP },
                tauntIntervalSeconds: 10,
                healHoldRole: SkadiUltraRole.LOO,
                healHoldBossHpRange: (4_500_000, 10_000_000)),
            SkadiUltraBoss.ChampionDrakath => new ConfigurableUltraStrategy(
                boss: SkadiUltraBoss.ChampionDrakath,
                mapName: "championdrakath",
                enterCell: "Enter",
                bossCell: "r2",
                bossPad: "Left",
                bossName: "Champion Drakath",
                questId: 8300,
                enrageRoles: new[] { SkadiUltraRole.AP, SkadiUltraRole.DPS },
                hpThresholdTauntMillions: new[] { 18, 16, 14, 12, 8, 6, 4 },
                hpThresholdTauntRoles: new[] { SkadiUltraRole.AP, SkadiUltraRole.DPS }),
            SkadiUltraBoss.UltraGramiel => new ConfigurableUltraStrategy(
                boss: SkadiUltraBoss.UltraGramiel,
                mapName: "ultragramiel",
                enterCell: "Enter",
                bossCell: "r2",
                bossPad: "Down",
                bossName: "Gramiel the Graceful",
                questId: 10301,
                enrageRoles: new[] { SkadiUltraRole.LR, SkadiUltraRole.AP, SkadiUltraRole.LOO, SkadiUltraRole.DPS },
                priorityTargetNames: new[] { "Grace Crystal" },
                timedTauntRoles: new[] { SkadiUltraRole.LR, SkadiUltraRole.AP, SkadiUltraRole.LOO, SkadiUltraRole.DPS },
                tauntIntervalSeconds: 12),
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
    private readonly int[] _hpThresholds;
    private readonly HashSet<int> _triggeredHpThresholds = new();
    private readonly SkadiUltraRole[] _hpThresholdTauntOrder;
    private readonly HashSet<SkadiUltraRole> _priorityTargetsForRoles;
    private readonly bool _zoneWalkEnabled;
    private readonly SkadiUltraRole _healHoldRole;
    private readonly (int MinHp, int MaxHp)? _healHoldBossHpRange;

    private int _counter;
    private int _tauntTurn;
    private bool _bossWasDamaged;
    private long _lastFiredGlobalSlot = -1;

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
        bool requiresCounterPause = false,
        string? suppressHealOnAura = null,
        IEnumerable<SkadiUltraRole>? timedTauntRoles = null,
        int tauntIntervalSeconds = 10,
        int[]? hpThresholdTauntMillions = null,
        IEnumerable<SkadiUltraRole>? hpThresholdTauntRoles = null,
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
        _priorityTargetsForRoles = priorityTargetsForRoles is not null
            ? new HashSet<SkadiUltraRole>(priorityTargetsForRoles)
            : new HashSet<SkadiUltraRole>();
        RequiresCounterPause = requiresCounterPause;
        SuppressHealOnAura = suppressHealOnAura;
        _timedTauntOrder = timedTauntRoles?.ToArray() ?? Array.Empty<SkadiUltraRole>();
        _timedTauntRoles = new HashSet<SkadiUltraRole>(_timedTauntOrder);
        TauntIntervalSeconds = Math.Max(6, tauntIntervalSeconds);
        _hpThresholds = hpThresholdTauntMillions ?? Array.Empty<int>();
        _hpThresholdTauntOrder = hpThresholdTauntRoles?.ToArray() ?? Array.Empty<SkadiUltraRole>();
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
            SkadiUltraRole.LR => "Legion Revenant",
            SkadiUltraRole.AP => "ArchPaladin",
            SkadiUltraRole.LOO => "Lord of Order",
            SkadiUltraRole.DPS => !string.IsNullOrWhiteSpace(customClassOverride)
                ? customClassOverride.Trim()
                : (Boss == SkadiUltraBoss.UltraDage ? "Chaos Avenger" : "Verus DoomKnight"),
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
        if (_zoneWalkEnabled)
        {
            string? zoneSet = ctObj["args"]?["zoneSet"]?.Value<string>();
            if (string.Equals(zoneSet, "A", StringComparison.OrdinalIgnoreCase))
                return new UltraActionDecision(0, 0, UltraMoveTarget.In, CurrentCounter, "ZONE_A");
            if (string.Equals(zoneSet, "B", StringComparison.OrdinalIgnoreCase))
                return new UltraActionDecision(0, 0, UltraMoveTarget.Out, CurrentCounter, "ZONE_B");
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
                string animStr = a["strFrame"]?.Value<string>() ?? a["animStr"]?.Value<string>() ?? string.Empty;

                if (Boss == SkadiUltraBoss.UltraDarkon &&
                    (animStr.Equals("Attack2", StringComparison.OrdinalIgnoreCase) ||
                     animStr.Equals("Attack3", StringComparison.OrdinalIgnoreCase) ||
                     msg.Contains("elegy", StringComparison.OrdinalIgnoreCase)))
                {
                    lock (_lock) _counter++;
                    return new UltraActionDecision(0, 0, UltraMoveTarget.None, CurrentCounter, "PHASE_NUKE");
                }

                if (Boss == SkadiUltraBoss.UltraGramiel &&
                    (msg.Contains("charge", StringComparison.OrdinalIgnoreCase) ||
                     msg.Contains("crystal", StringComparison.OrdinalIgnoreCase)))
                {
                    lock (_lock) _counter++;
                    return new UltraActionDecision(0, 0, UltraMoveTarget.None, CurrentCounter, "CRYSTAL_CHARGE");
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
            if (_hpThresholds.Length > 0)
            {
                if (_hpThresholdTauntOrder.Length == 0)
                    return false;
                for (int idx = 0; idx < _hpThresholds.Length; idx++)
                {
                    int millions = _hpThresholds[idx];
                    int thresholdHp = millions * 1_000_000;
                    if (!_triggeredHpThresholds.Contains(millions) &&
                        bossHp <= thresholdHp + 350_000 &&
                        bossHp >= Math.Max(1, thresholdHp - 250_000))
                    {
                        _triggeredHpThresholds.Add(millions);
                        SkadiUltraRole assignedRole = _hpThresholdTauntOrder[idx % _hpThresholdTauntOrder.Length];
                        if (assignedRole != role)
                            return false;
                        _tauntTurn++;
                        return true;
                    }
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
        _bossWasDamaged = false;
        _lastFiredGlobalSlot = -1;
        _triggeredHpThresholds.Clear();
    }
}
#endif
