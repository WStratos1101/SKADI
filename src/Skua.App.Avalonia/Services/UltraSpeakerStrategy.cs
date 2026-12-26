// © 2026 Wstratos & Nguyen Gia Bao. All rights reserved.
#if !IS_WINDOWS
using Newtonsoft.Json.Linq;
using Skua.App.Avalonia.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skua.App.Avalonia.Services;

public sealed class UltraSpeakerStrategy : IUltraBossStrategy
{
    public const int SpeakerWeeklyQuestId = 9173;
    public static readonly (int X, int Y) SpeakerInPos = (203, 301);
    public static readonly (int X, int Y) SpeakerOutPos = (100, 321);

    private static readonly SkadiUltraRole[] StandardRoleOrder =
    [
        SkadiUltraRole.LR,
        SkadiUltraRole.AP,
        SkadiUltraRole.LOO,
        SkadiUltraRole.DPS
    ];

    private readonly object _lock = new();
    private int _speakerCounter;
    private bool _bossWasDamaged;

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

    public bool RequiresEnrageScroll(SkadiUltraRole role)
    {
        return role is SkadiUltraRole.LR or SkadiUltraRole.AP or SkadiUltraRole.LOO;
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

    public static (string? TauntClass, string? MoveClass, UltraMoveTarget MoveDir, int WaitMs) WhatActionRaw(int speakerCounter)
    {
        return speakerCounter switch
        {
            0 => ("LR", null, UltraMoveTarget.None, 0),
            1 => ("LOO", "VDK", UltraMoveTarget.In, 0),
            2 => ("AP", "VDK", UltraMoveTarget.Out, 0),
            3 => ("LOO", null, UltraMoveTarget.None, 500),
            4 => (null, "LR", UltraMoveTarget.In, 0),
            5 => ("LR", "LR", UltraMoveTarget.Out, 500),
            6 => (null, null, UltraMoveTarget.None, 0),
            7 => ("LOO", null, UltraMoveTarget.None, 500),
            8 => (null, "AP", UltraMoveTarget.In, 0),
            9 => ("AP", "AP", UltraMoveTarget.Out, 0),
            10 => ("LR", null, UltraMoveTarget.None, 500),
            11 => (null, "LOO", UltraMoveTarget.In, 0),
            12 => ("LOO", "LOO", UltraMoveTarget.Out, 500),
            13 => (null, null, UltraMoveTarget.None, 0),
            14 => ("LR", null, UltraMoveTarget.None, 0),
            15 => ("LOO", "VDK", UltraMoveTarget.In, 500),
            _ => (null, null, UltraMoveTarget.None, 0)
        };
    }

    private static string ResolveThreeManClassTag(SkadiUltraRole role, string? equippedClassName)
    {
        return role switch
        {
            SkadiUltraRole.LR => "LR",
            SkadiUltraRole.AP => "AP",
            SkadiUltraRole.LOO => "LOO",
            SkadiUltraRole.DPS => SkadiAuraSkillCatalog.IsArcanaInvoker(equippedClassName) ? "AI" : "VDK",
            _ => "VDK"
        };
    }

    public UltraActionDecision ProcessCtPacket(JObject ctObj, SkadiUltraRole role, string? equippedClassName = null)
    {
        string classTag = ResolveThreeManClassTag(role, equippedClassName);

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
                lock (_lock)
                {
                    int current = _speakerCounter;
                    action = WhatActionRaw(current);
                    if (current >= 15)
                        _speakerCounter = 1;
                    _speakerCounter++;
                    counterAfter = _speakerCounter;
                }

                if (!string.IsNullOrEmpty(action.MoveClass) &&
                    string.Equals(classTag, action.MoveClass, StringComparison.OrdinalIgnoreCase) &&
                    action.MoveDir != UltraMoveTarget.None)
                {
                    moveTarget = action.MoveDir;
                }

                if (!string.IsNullOrEmpty(action.TauntClass) &&
                    string.Equals(classTag, action.TauntClass, StringComparison.OrdinalIgnoreCase))
                {
                    forceSkill = 5;
                    waitMs = action.WaitMs;
                }

                if (string.Equals(classTag, "LR", StringComparison.OrdinalIgnoreCase))
                {
                    immediateSkill = 1;
                }
            }
        }

        if (isZoneA && forceSkill == 0 && !string.Equals(classTag, "AI", StringComparison.OrdinalIgnoreCase))
        {
            forceSkill = 1;
            waitMs = 0;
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

            if (!playerAlive)
            {
                if (_speakerCounter != 0 || _bossWasDamaged)
                {
                    _speakerCounter = 0;
                    _bossWasDamaged = false;
                    return new UltraActionDecision(0, 0, UltraMoveTarget.None, 0, "RESET:DEAD", ResetTriggered: true);
                }
                return new UltraActionDecision(0, 0, UltraMoveTarget.None, 0, string.Empty);
            }

            if (!string.Equals(currentCell, BossCell, StringComparison.OrdinalIgnoreCase))
            {
                if (_speakerCounter != 0 || _bossWasDamaged)
                {
                    _speakerCounter = 0;
                    _bossWasDamaged = false;
                    return new UltraActionDecision(0, 0, UltraMoveTarget.None, 0, "RESET:LEFT_BOSS", ResetTriggered: true);
                }
                return new UltraActionDecision(0, 0, UltraMoveTarget.None, 0, string.Empty);
            }

            if (_bossWasDamaged && bossMaxHp > 0 && bossHp >= bossMaxHp)
            {
                _speakerCounter = 0;
                _bossWasDamaged = false;
                return new UltraActionDecision(0, 0, UltraMoveTarget.None, 0, "RESET:BOSS_WIPE", ResetTriggered: true);
            }

            return new UltraActionDecision(0, 0, UltraMoveTarget.None, _speakerCounter, string.Empty);
        }
    }

    public void Reset(string reason)
    {
        lock (_lock)
        {
            _speakerCounter = 0;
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
