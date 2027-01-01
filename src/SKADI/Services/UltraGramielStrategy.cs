// © 2026 Wstratos & Nguyen Gia Bao. All rights reserved.
#if !IS_WINDOWS
using System;
using System.Collections.Generic;
using System.Linq;
using MacSkua.Skadi.Models;
using Newtonsoft.Json.Linq;
using Skua.Core.Models.Monsters;

namespace MacSkua.Skadi.Services;

public sealed class UltraGramielStrategy : IUltraBossStrategy
{
    public const int GramielWeeklyQuestId = 10301;
    public const int GramielMapId = 1;
    public const int CrystalAMapId = 2;
    public const int CrystalBMapId = 3;

    private const double BalanceStartDiffPercent = 5.0;
    private const double BalanceStopDiffPercent = 1.0;
    private const int TauntTargetHoldMs = 1500;

    private static readonly string[] PriorityTargets = { "Grace Crystal" };
    private static readonly string[] TauntTargets = { "Grace Crystal", "Gramiel the Graceful" };
    private static readonly SkadiUltraRole[] PhaseTwoFallbackOrder =
    {
        SkadiUltraRole.LR, SkadiUltraRole.AP, SkadiUltraRole.LOO, SkadiUltraRole.DPS
    };

    private readonly object _lock = new();
    private int _counter;
    private int _tauntTurn;
    private int _crystalACounter;
    private int _crystalBCounter;
    private bool _phaseTwoActive;
    private int _phaseTwoAttackCount;
    private bool _crystalBalancing;
    private bool _bossWasDamaged;
    private long _lastFallbackSlot = -1;
    private DateTimeOffset _tauntTargetHoldUntilUtc = DateTimeOffset.MinValue;

    public SkadiUltraBoss Boss => SkadiUltraBoss.UltraGramiel;
    public string MapName => "ultragramiel";
    public string EnterCell => "Enter";
    public string BossCell => "r2";
    public string BossPad => "Down";
    public string BossName => "Gramiel the Graceful";
    public int WeeklyQuestId => GramielWeeklyQuestId;
    public (int X, int Y) InPosition => (250, 380);
    public (int X, int Y) OutPosition => (120, 420);
    public IReadOnlyList<string> PriorityTargetNames => PriorityTargets;
    public IReadOnlyList<string> TauntTargetNames => TauntTargets;
    public bool SupportsTimedTauntLoop => true;
    public int TauntIntervalSeconds => 12;

    public int CurrentCounter { get { lock (_lock) return _counter; } }
    public int CurrentTauntTurn { get { lock (_lock) return _tauntTurn; } }
    public bool IsPhaseTwoActive { get { lock (_lock) return _phaseTwoActive; } }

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
                : "StoneCrusher",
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
            SkadiUltraRole.DPS => 3, // StoneCrusher Land's Embrace HoT/DR
            _ => 0
        };
    }

    public static string? GetCrystalPartnerRoleTag(SkadiUltraRole role)
    {
        return role switch
        {
            SkadiUltraRole.AP => "LR",
            SkadiUltraRole.LR => "AP",
            SkadiUltraRole.DPS => "LOO",
            SkadiUltraRole.LOO => "DPS",
            _ => null
        };
    }

    public void ExtendTauntTargetHold()
    {
        lock (_lock)
        {
            _tauntTurn++;
            _tauntTargetHoldUntilUtc = DateTimeOffset.UtcNow.AddMilliseconds(TauntTargetHoldMs);
        }
    }

    public static int GetAssignedCrystalMapId(SkadiUltraRole role)
    {
        return role is SkadiUltraRole.LOO or SkadiUltraRole.DPS
            ? CrystalBMapId
            : CrystalAMapId;
    }

    public static int GetPhaseTwoTauntAttackIndex(SkadiUltraRole role)
    {
        return role switch
        {
            SkadiUltraRole.LR => 1,
            SkadiUltraRole.AP => 3,
            SkadiUltraRole.LOO => 5,
            SkadiUltraRole.DPS => 7,
            _ => 0
        };
    }

    public void ObserveRoomState(IReadOnlyList<Monster>? monsters)
    {
        if (monsters is null || monsters.Count == 0)
            return;

        bool anyCrystalAlive = monsters.Any(m =>
            m.Alive && m.HP > 0 &&
            (m.MapID is CrystalAMapId or CrystalBMapId ||
             (!string.IsNullOrWhiteSpace(m.Name) && m.Name.Contains("Grace Crystal", StringComparison.OrdinalIgnoreCase))));

        lock (_lock)
        {
            if (anyCrystalAlive)
            {
                _phaseTwoActive = false;
                _phaseTwoAttackCount = 0;
            }
            else if (!_phaseTwoActive && monsters.Any(m => m.Alive && m.HP > 0))
            {
                _phaseTwoActive = true;
                _phaseTwoAttackCount = 0;
            }
        }
    }

    public Monster? ResolveTauntTarget(SkadiUltraRole role, IReadOnlyList<Monster>? monsters, Monster? boss)
    {
        if (monsters is null || monsters.Count == 0)
            return boss;

        ObserveRoomState(monsters);
        if (IsPhaseTwoActive)
            return monsters.FirstOrDefault(m => m.Alive && m.HP > 0 && m.MapID == GramielMapId) ?? boss;

        int assignedId = GetAssignedCrystalMapId(role);
        Monster? assigned = monsters.FirstOrDefault(m => m.Alive && m.HP > 0 && m.MapID == assignedId);
        if (assigned is not null)
            return assigned;

        Monster? otherCrystal = monsters.FirstOrDefault(m =>
            m.Alive && m.HP > 0 &&
            (m.MapID is CrystalAMapId or CrystalBMapId ||
             (!string.IsNullOrWhiteSpace(m.Name) && m.Name.Contains("Grace Crystal", StringComparison.OrdinalIgnoreCase))));
        return otherCrystal ?? boss;
    }

    public Monster? ResolvePriorityTarget(
        SkadiUltraRole role,
        IReadOnlyList<Monster>? monsters,
        Monster? boss,
        bool gramielHasSafeguard,
        DateTimeOffset nowUtc)
    {
        if (monsters is null || monsters.Count == 0)
            return boss;

        ObserveRoomState(monsters);

        Monster? crystalA = monsters.FirstOrDefault(m => m.Alive && m.HP > 0 && m.MapID == CrystalAMapId);
        Monster? crystalB = monsters.FirstOrDefault(m => m.Alive && m.HP > 0 && m.MapID == CrystalBMapId);
        Monster? gramiel = monsters.FirstOrDefault(m => m.Alive && m.HP > 0 && m.MapID == GramielMapId) ?? boss;

        if (crystalA is null && crystalB is null)
            return gramiel;

        if (crystalA is null || crystalB is null)
        {
            lock (_lock) _crystalBalancing = false;
            return crystalA ?? crystalB;
        }

        int assignedId = GetAssignedCrystalMapId(role);
        Monster assignedCrystal = assignedId == CrystalAMapId ? crystalA : crystalB;

        bool holdingTaunt;
        lock (_lock) holdingTaunt = nowUtc < _tauntTargetHoldUntilUtc;
        if (holdingTaunt)
            return assignedCrystal;

        if (gramielHasSafeguard && gramiel is not null)
            return gramiel;

        double pctA = crystalA.MaxHP > 0 ? (crystalA.HP * 100.0 / crystalA.MaxHP) : 100.0;
        double pctB = crystalB.MaxHP > 0 ? (crystalB.HP * 100.0 / crystalB.MaxHP) : 100.0;
        double diff = Math.Abs(pctA - pctB);

        bool balancing;
        lock (_lock)
        {
            if (!_crystalBalancing && diff >= BalanceStartDiffPercent)
                _crystalBalancing = true;
            else if (_crystalBalancing && diff <= BalanceStopDiffPercent)
                _crystalBalancing = false;
            balancing = _crystalBalancing;
        }

        if (balancing)
            return pctA >= pctB ? crystalA : crystalB;

        return assignedCrystal;
    }

    public UltraActionDecision ProcessCtPacket(JObject ctObj, SkadiUltraRole role, string? equippedClassName = null)
    {
        if (ctObj["anims"] is not JArray anims)
            return new UltraActionDecision(0, 0, UltraMoveTarget.None, CurrentCounter, string.Empty);

        foreach (JObject a in anims.OfType<JObject>())
        {
            string msg = a["msg"]?.Value<string>() ?? string.Empty;
            string animStr = a["animStr"]?.Value<string>() ?? a["strFrame"]?.Value<string>() ?? string.Empty;
            string cInf = a["cInf"]?.Value<string>() ?? string.Empty;
            bool isGramielCaster = string.Equals(cInf, "m:1", StringComparison.OrdinalIgnoreCase);

            if (msg.Contains("Liberator", StringComparison.OrdinalIgnoreCase) ||
                animStr.Equals("Charge2", StringComparison.OrdinalIgnoreCase) ||
                animStr.Equals("ChargeAttack2", StringComparison.OrdinalIgnoreCase))
            {
                lock (_lock)
                {
                    _phaseTwoActive = true;
                    _phaseTwoAttackCount = 0;
                    _counter++;
                }
                return new UltraActionDecision(0, 0, UltraMoveTarget.None, CurrentCounter, "GRAMIEL_PHASE2_CYCLE");
            }

            if (!isGramielCaster && !IsPhaseTwoActive &&
                (msg.Contains("defense shattering attack", StringComparison.OrdinalIgnoreCase) ||
                 msg.Contains("charge", StringComparison.OrdinalIgnoreCase) ||
                 msg.Contains("crystal", StringComparison.OrdinalIgnoreCase)))
            {
                bool isCrystalA = string.Equals(cInf, "m:2", StringComparison.OrdinalIgnoreCase);
                bool isCrystalB = string.Equals(cInf, "m:3", StringComparison.OrdinalIgnoreCase);

                if (isCrystalA && role is SkadiUltraRole.LOO or SkadiUltraRole.DPS)
                    continue;
                if (isCrystalB && role is SkadiUltraRole.LR or SkadiUltraRole.AP)
                    continue;

                int forceSkill = 0;
                lock (_lock)
                {
                    _counter++;
                    if (isCrystalA)
                    {
                        SkadiUltraRole assigned = (_crystalACounter++ % 2 == 0) ? SkadiUltraRole.AP : SkadiUltraRole.LR;
                        if (role == assigned)
                            forceSkill = 5;
                    }
                    else if (isCrystalB)
                    {
                        SkadiUltraRole assigned = (_crystalBCounter++ % 2 == 0) ? SkadiUltraRole.DPS : SkadiUltraRole.LOO;
                        if (role == assigned)
                            forceSkill = 5;
                    }
                    else if (RequiresEnrageScroll(role))
                    {
                        forceSkill = 5;
                    }

                    if (forceSkill == 5)
                    {
                        _tauntTurn++;
                        _tauntTargetHoldUntilUtc = DateTimeOffset.UtcNow.AddMilliseconds(TauntTargetHoldMs);
                    }
                }
                return new UltraActionDecision(forceSkill, 0, UltraMoveTarget.None, CurrentCounter, "CRYSTAL_CHARGE");
            }

            if (isGramielCaster && animStr.StartsWith("Attack", StringComparison.OrdinalIgnoreCase))
            {
                lock (_lock)
                {
                    if (!_phaseTwoActive)
                        continue;

                    _phaseTwoAttackCount = (_phaseTwoAttackCount % 7) + 1;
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
            if (bossHp >= (int)(bossMaxHp * 0.98))
                return false;

            _phaseTwoActive = true;

            int myIndex = Array.IndexOf(PhaseTwoFallbackOrder, role);
            if (myIndex < 0)
                return false;

            long globalSlot = nowUtc.ToUnixTimeMilliseconds() / 5000L;
            int activeIdx = (int)(globalSlot % PhaseTwoFallbackOrder.Length);
            if (activeIdx == myIndex && globalSlot != _lastFallbackSlot)
            {
                _lastFallbackSlot = globalSlot;
                _tauntTurn++;
                return true;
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
                if (_counter != 0 || _tauntTurn != 0 || _bossWasDamaged || _phaseTwoActive)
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
        _crystalACounter = 0;
        _crystalBCounter = 0;
        _phaseTwoActive = false;
        _phaseTwoAttackCount = 0;
        _crystalBalancing = false;
        _bossWasDamaged = false;
        _lastFallbackSlot = -1;
        _tauntTargetHoldUntilUtc = DateTimeOffset.MinValue;
    }
}
#endif
