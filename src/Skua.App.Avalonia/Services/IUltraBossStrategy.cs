// © 2026 Wstratos & Nguyen Gia Bao. All rights reserved.
#if !IS_WINDOWS
using Newtonsoft.Json.Linq;
using Skua.App.Avalonia.Models;

namespace Skua.App.Avalonia.Services;

public enum UltraMoveTarget
{
    None,
    In,
    Out
}

public readonly record struct UltraActionDecision(
    int ForceSkillIndex,
    int ForceSkillWaitMs,
    UltraMoveTarget MoveTarget,
    int Counter,
    string EventLabel,
    int ImmediateSkillIndex = 0,
    bool ResetTriggered = false)
{
    public bool ForceTaunt => ForceSkillIndex == 5;
}

public interface IUltraBossStrategy
{
    SkadiUltraBoss Boss { get; }
    string MapName { get; }
    string EnterCell { get; }
    string BossCell { get; }
    string BossPad { get; }
    string BossName { get; }
    int WeeklyQuestId { get; }
    (int X, int Y) InPosition { get; }
    (int X, int Y) OutPosition { get; }
    int CurrentCounter { get; }

    bool RequiresEnrageScroll(SkadiUltraRole role);
    string GetCanonicalClassName(SkadiUltraRole role, string? customClassOverride = null);
    int GetSmartHealSkillIndex(SkadiUltraRole role);

    UltraActionDecision ProcessCtPacket(JObject ctObj, SkadiUltraRole role, string? equippedClassName = null);
    UltraActionDecision EvaluateStateReset(bool playerAlive, string currentCell, int bossHp, int bossMaxHp);
    void Reset(string reason);
}
#endif
