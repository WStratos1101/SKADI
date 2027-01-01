// © 2026 Wstratos & Nguyen Gia Bao. All rights reserved.
#if !IS_WINDOWS
using Newtonsoft.Json.Linq;
using MacSkua.Skadi.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace MacSkua.Skadi.Services;

public sealed class UltraSpeakerStrategy : IUltraBossStrategy
{
    public const int SpeakerWeeklyQuestId = 9173;
    public static readonly (int X, int Y) SpeakerInPos = (360, 380);
    public static readonly (int X, int Y) SpeakerOutPos = (50, 490);

    private static readonly SkadiUltraRole[] StandardRoleOrder =
    [
        SkadiUltraRole.LR,
        SkadiUltraRole.AP,
        SkadiUltraRole.LOO,
        SkadiUltraRole.DPS
    ];

    private readonly object _lock = new();
    private int _speakerCounter;
    private int _tauntTurn;
    private int _truthTurn;
    private string _lastAssignedTauntClass = string.Empty;
    private bool _bossWasDamaged;

    public string LastAssignedTauntClass
    {
        get { lock (_lock) { return _lastAssignedTauntClass; } }
    }

    public SkadiUltraBoss Boss => SkadiUltraBoss.UltraSpeaker;
    public string MapName => "ultraspeaker";
    public string EnterCell => "Enter";
    public string BossCell => "Boss";
    public string BossPad => "Left";
    public string BossName => "The First Speaker";
    public int WeeklyQuestId => SpeakerWeeklyQuestId;
    public (int X, int Y) InPosition => SpeakerInPos;
    public (int X, int Y) OutPosition => SpeakerOutPos;

    public int CurrentCounter
    {
        get { lock (_lock) { return _speakerCounter; } }
    }

    public int CurrentTauntTurn
    {
        get { lock (_lock) { return _tauntTurn; } }
    }

    public bool RequiresEnrageScroll(SkadiUltraRole role)
    {
        return role is SkadiUltraRole.LR or SkadiUltraRole.AP or SkadiUltraRole.LOO or SkadiUltraRole.DPS;
    }

    public string GetCanonicalClassName(SkadiUltraRole role, string? customClassOverride = null)
    {
        return role switch
        {
            SkadiUltraRole.LR => "Legion Revenant",
            SkadiUltraRole.AP => "ArchPaladin",
            SkadiUltraRole.LOO => "Lord of Order",
            SkadiUltraRole.DPS => !string.IsNullOrWhiteSpace(customClassOverride)
                ? customClassOverride.Trim()
                : "Verus DoomKnight",
            _ => !string.IsNullOrWhiteSpace(customClassOverride)
                ? customClassOverride.Trim()
                : string.Empty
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

    public static string ResolveTaunterForBeat(bool isTruth, int truthTurn)
    {
        if (!isTruth)
            return "LOO";
        return (Math.Abs(truthTurn) % 2) == 0 ? "AP" : "LR";
    }

    public static (string? TauntClass, string? MoveClass, UltraMoveTarget MoveDir, int WaitMs) WhatActionRaw(int speakerCounter)
    {
        return speakerCounter switch
        {
            0 => ("LR", null, UltraMoveTarget.None, 0),
            1 => ("LOO", "DPS", UltraMoveTarget.In, 0),
            2 => ("AP", "DPS", UltraMoveTarget.Out, 0),
            3 => ("LOO", null, UltraMoveTarget.None, 0),
            4 => ("LR", "LOO", UltraMoveTarget.In, 0),
            5 => ("AP", "LOO", UltraMoveTarget.Out, 0),
            6 => ("LOO", null, UltraMoveTarget.None, 0),
            7 => ("LR", null, UltraMoveTarget.None, 0),
            8 => ("LOO", "AP", UltraMoveTarget.In, 0),
            9 => ("AP", "AP", UltraMoveTarget.Out, 0),
            10 => ("LOO", null, UltraMoveTarget.None, 0),
            11 => ("AP", "LR", UltraMoveTarget.In, 0),
            12 => ("LOO", "LR", UltraMoveTarget.Out, 0),
            13 => ("AP", null, UltraMoveTarget.None, 0),
            14 => ("LR", null, UltraMoveTarget.None, 0),
            15 => ("LOO", "DPS", UltraMoveTarget.In, 0),
            _ => (null, null, UltraMoveTarget.None, 0)
        };
    }

    private static string ResolveRoleTag(SkadiUltraRole role)
    {
        return role switch
        {
            SkadiUltraRole.LR => "LR",
            SkadiUltraRole.AP => "AP",
            SkadiUltraRole.LOO => "LOO",
            _ => "DPS"
        };
    }

    public UltraActionDecision ProcessCtPacket(JObject ctObj, SkadiUltraRole role, string? equippedClassName = null)
    {
        string roleTag = ResolveRoleTag(role);
        bool isArcanaInvoker = role == SkadiUltraRole.DPS && SkadiAuraSkillCatalog.IsArcanaInvoker(equippedClassName);

        string? zoneSet = (ctObj["args"] as JObject)?["zoneSet"]?.Value<string>()
            ?? ctObj["zoneSet"]?.Value<string>();
        bool isZoneA = string.Equals(zoneSet, "A", StringComparison.OrdinalIgnoreCase);

        int forceSkill = 0;
        int waitMs = 0;
        UltraMoveTarget moveTarget = UltraMoveTarget.None;
        int immediateSkill = 0;
        string eventLabel = string.Empty;
        int counterAfter = CurrentCounter;

        if (ctObj["anims"] is JArray anims)
        {
            foreach (JObject anim in anims.OfType<JObject>())
            {
                string msg = anim["msg"]?.Value<string>() ?? string.Empty;
                if (string.IsNullOrEmpty(msg))
                    continue;

                bool isListen = msg.Contains("listen", StringComparison.OrdinalIgnoreCase);
                bool isTruth = msg.Contains("truth", StringComparison.OrdinalIgnoreCase);
                if (!isListen && !isTruth)
                    continue;

                eventLabel = isTruth ? "TRUTH" : "LISTEN";

                (string? TauntClass, string? MoveClass, UltraMoveTarget MoveDir, int WaitMs) action;
                string? tauntClass;
                lock (_lock)
                {
                    int current = _speakerCounter;
                    action = WhatActionRaw(current);
                    tauntClass = action.TauntClass;
                    _lastAssignedTauntClass = tauntClass ?? string.Empty;
                    if (isTruth)
                        _truthTurn++;
                    if (current >= 15)
                        _speakerCounter = 1;
                    _speakerCounter++;
                    _tauntTurn++;
                    counterAfter = _speakerCounter;
                }

                if (!string.IsNullOrEmpty(action.MoveClass) &&
                    string.Equals(roleTag, action.MoveClass, StringComparison.OrdinalIgnoreCase) &&
                    action.MoveDir != UltraMoveTarget.None)
                {
                    moveTarget = action.MoveDir;
                }

                if (string.Equals(roleTag, tauntClass, StringComparison.OrdinalIgnoreCase))
                {
                    forceSkill = 5;
                    waitMs = 0;
                }

                if (string.Equals(roleTag, "LR", StringComparison.OrdinalIgnoreCase))
                {
                    immediateSkill = 1;
                }
            }
        }

        if (isZoneA && forceSkill == 0)
        {
            if (role == SkadiUltraRole.AP)
            {
                forceSkill = 2;
                waitMs = 1000;
            }
            else if (role == SkadiUltraRole.LOO)
            {
                forceSkill = 2;
                waitMs = 3200;
            }
            else if (!isArcanaInvoker)
            {
                forceSkill = 1;
                waitMs = 0;
            }
            if (string.IsNullOrEmpty(eventLabel))
                eventLabel = "ZONE_A";
        }
        else if (isZoneA && string.IsNullOrEmpty(eventLabel))
        {
            eventLabel = "ZONE_A";
        }

        return new UltraActionDecision(forceSkill, waitMs, moveTarget, counterAfter, eventLabel, immediateSkill);
    }

    public UltraActionDecision EvaluateStateReset(bool playerAlive, string currentCell, int bossHp, int bossMaxHp)
    {
        lock (_lock)
        {
            if (bossMaxHp > 0 && bossHp > 0 && bossHp < (int)(bossMaxHp * 0.90))
                _bossWasDamaged = true;

            if (!string.Equals(currentCell, BossCell, StringComparison.OrdinalIgnoreCase))
            {
                if (_speakerCounter != 0 || _tauntTurn != 0 || _truthTurn != 0 || _bossWasDamaged)
                {
                    _speakerCounter = 0;
                    _tauntTurn = 0;
                    _truthTurn = 0;
                    _bossWasDamaged = false;
                    return new UltraActionDecision(0, 0, UltraMoveTarget.None, 0, "RESET:LEFT_BOSS", ResetTriggered: true);
                }
                return new UltraActionDecision(0, 0, UltraMoveTarget.None, 0, string.Empty);
            }

            if (_bossWasDamaged && bossMaxHp > 0 && bossHp >= bossMaxHp)
            {
                _speakerCounter = 0;
                _tauntTurn = 0;
                _truthTurn = 0;
                _bossWasDamaged = false;
                return new UltraActionDecision(0, 0, UltraMoveTarget.None, 0, "RESET:BOSS_WIPE", ResetTriggered: true);
            }

            return new UltraActionDecision(0, 0, UltraMoveTarget.None, _speakerCounter, string.Empty);
        }
    }

    public void SyncCounter(int counter, int tauntTurn = -1)
    {
        lock (_lock)
        {
            if (counter >= 0)
                _speakerCounter = counter;
            if (tauntTurn >= 0)
                _tauntTurn = tauntTurn;
        }
    }

    public void Reset(string reason)
    {
        lock (_lock)
        {
            _speakerCounter = 0;
            _tauntTurn = 0;
            _truthTurn = 0;
            _bossWasDamaged = false;
        }
    }

    public static SkadiUltraRole InferRoleFromClass(string? className)
    {
        if (string.IsNullOrWhiteSpace(className))
            return SkadiUltraRole.Auto;

        string cls = className.Trim();
        if (cls.Equals("Legion Revenant", StringComparison.OrdinalIgnoreCase) ||
            cls.Equals("LR", StringComparison.OrdinalIgnoreCase))
            return SkadiUltraRole.LR;

        if (cls.Equals("ArchPaladin", StringComparison.OrdinalIgnoreCase) ||
            cls.Equals("AP", StringComparison.OrdinalIgnoreCase))
            return SkadiUltraRole.AP;

        if (cls.Equals("Lord of Order", StringComparison.OrdinalIgnoreCase) ||
            cls.Equals("LOO", StringComparison.OrdinalIgnoreCase))
            return SkadiUltraRole.LOO;

        return SkadiUltraRole.DPS;
    }

    public static Dictionary<string, SkadiUltraRole> AssignSquadRoles(
        IReadOnlyList<(string Username, SkadiUltraRole ManualRole, string CurrentOrCustomClass)> slots,
        string? leaderUsername,
        string? leaderClass)
    {
        var result = new Dictionary<string, SkadiUltraRole>(StringComparer.OrdinalIgnoreCase);
        var usedRoles = new HashSet<SkadiUltraRole>();

        if (!string.IsNullOrWhiteSpace(leaderUsername))
        {
            SkadiUltraRole leaderRole = InferRoleFromClass(leaderClass);
            if (leaderRole != SkadiUltraRole.Auto)
                usedRoles.Add(leaderRole);
        }

        foreach (var slot in slots)
        {
            if (slot.ManualRole != SkadiUltraRole.Auto)
            {
                result[slot.Username] = slot.ManualRole;
                usedRoles.Add(slot.ManualRole);
            }
        }

        foreach (var slot in slots)
        {
            if (result.ContainsKey(slot.Username))
                continue;
            SkadiUltraRole inferred = InferRoleFromClass(slot.CurrentOrCustomClass);
            if (inferred != SkadiUltraRole.Auto && !usedRoles.Contains(inferred))
            {
                result[slot.Username] = inferred;
                usedRoles.Add(inferred);
            }
        }

        foreach (var slot in slots)
        {
            if (result.ContainsKey(slot.Username))
                continue;
            SkadiUltraRole next = StandardRoleOrder.FirstOrDefault(r => !usedRoles.Contains(r));
            if (next == SkadiUltraRole.Auto)
                next = SkadiUltraRole.DPS;
            result[slot.Username] = next;
            usedRoles.Add(next);
        }

        return result;
    }

    public static SkadiUltraRole ResolveFallbackRole(int squadIndex, string? leaderUsername, string? leaderClass)
    {
        var pool = new List<SkadiUltraRole>(StandardRoleOrder);
        if (!string.IsNullOrWhiteSpace(leaderUsername))
        {
            SkadiUltraRole leaderRole = InferRoleFromClass(leaderClass);
            if (leaderRole != SkadiUltraRole.Auto)
                pool.Remove(leaderRole);
        }
        if (pool.Count == 0)
            return SkadiUltraRole.DPS;
        return squadIndex >= 0 && squadIndex < pool.Count ? pool[squadIndex] : SkadiUltraRole.DPS;
    }
}
#endif
