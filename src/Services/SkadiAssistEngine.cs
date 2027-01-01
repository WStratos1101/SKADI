// © 2026 Wstratos & Nguyen Gia Bao. All rights reserved.
#if !IS_WINDOWS
using Newtonsoft.Json.Linq;
using MacSkua.Skadi.Flash;
using Skua.App.Avalonia.Flash;
using MacSkua.Skadi.Models;
using Skua.Core.Interfaces;
using Skua.Core.Models;
using Skua.Core.Models.Monsters;
using Skua.Core.Models.Players;
using Skua.Core.Models.Skills;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace MacSkua.Skadi.Services;

public sealed class SkadiAssistEngine : IDisposable
{
    public enum OwnerState
    {
        Idle,
        BotRunning,
        AssistActive,
        AutoSuspended
    }

    private readonly IScriptInterface _bot;
    private readonly IScriptManager _scriptManager;
    private readonly RawTcpFlashUtil _rawFlash;
    private readonly Action<string> _log;
    private readonly SkadiUltraAssist _ultraAssist;

    private readonly object _configLock = new();
    private SkadiAssistConfigPayload _config = new();
    private volatile bool _userPaused;
    private volatile bool _assistEnabled;
    private volatile bool _counterActive;
    private DateTimeOffset _counterUntilUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastGotoUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastMoveCopyUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastReloginUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastDropSyncUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastHealUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastClassEquipAttemptUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastBoostGearCheckUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _leaderMissingSinceUtc = DateTimeOffset.MinValue;
    private bool _skillStartedByAssist;
    private bool _skillPausedByAssist;
    private bool _dropsManagedByAssist;
    private bool _parked;
    private volatile bool _gotoBlockedByLockedZone;
    private string _leaderFullMap = string.Empty;
    private string _leaderCell = string.Empty;
    private string _leaderPad = string.Empty;
    private string _leaderClass = string.Empty;
    private string _lastSkillKey = string.Empty;
    private string _missingDesiredClass = string.Empty;
    private readonly object _questDropsLock = new();
    private readonly HashSet<string> _questSyncRequiredDrops = new(StringComparer.OrdinalIgnoreCase);

    private CancellationTokenSource? _loopCts;
    private Task? _loopTask;

    public OwnerState CurrentOwner { get; private set; } = OwnerState.Idle;
    public bool IsAssistRunning => CurrentOwner == OwnerState.AssistActive;
    public SkadiUltraAssist UltraAssist => _ultraAssist;

    public SkadiAssistEngine(
        IScriptInterface bot,
        IScriptManager scriptManager,
        RawTcpFlashUtil rawFlash,
        Action<string> log)
    {
        _bot = bot;
        _scriptManager = scriptManager;
        _rawFlash = rawFlash;
        _log = log;
        _ultraAssist = new SkadiUltraAssist(_bot, _rawFlash, _log);
        _rawFlash.RawPacketReceived += OnRawPacket;
    }

    public void UpdateConfig(SkadiAssistConfigPayload payload)
    {
        bool enableAssist;
        bool isUltraPreset;
        SkadiAssistConfigPayload snapshot;
        string? forcedClass;
        lock (_configLock)
        {
            string prevLeader = _config.Leader ?? string.Empty;
            _config = payload ?? new SkadiAssistConfigPayload();
            if (!string.Equals(prevLeader.Trim(), (_config.Leader ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase))
            {
                _leaderFullMap = string.Empty;
                _leaderCell = string.Empty;
                _leaderPad = string.Empty;
                _leaderClass = string.Empty;
                _gotoBlockedByLockedZone = false;
            }
            if (!string.IsNullOrWhiteSpace(_config.LeaderFullMap))
                _leaderFullMap = _config.LeaderFullMap.Trim();
            if (!string.IsNullOrWhiteSpace(_config.LeaderCell))
                _leaderCell = _config.LeaderCell.Trim();
            if (!string.IsNullOrWhiteSpace(_config.LeaderPad))
                _leaderPad = _config.LeaderPad.Trim();
            if (!string.IsNullOrWhiteSpace(_config.LeaderClass))
                _leaderClass = _config.LeaderClass.Trim();
            enableAssist = _config.Mode == SkadiMode.Assist;
            isUltraPreset = enableAssist && _config.Preset == SkadiAssistPreset.Ultra;
            snapshot = _config;
            forcedClass = string.IsNullOrWhiteSpace(_config.CustomClass) ? null : _config.CustomClass.Trim();
        }

        _rawFlash.ForcedClassOverride = isUltraPreset ? null : forcedClass;

        if (enableAssist)
        {
            _assistEnabled = true;
            _userPaused = false;
            _parked = false;
            if (isUltraPreset)
            {
                _counterActive = false;
                try { _bot.Combat.StopAttacking = false; } catch { }
                StopAssistSkill();
                _ultraAssist.OnActivated(snapshot);
            }
            else
            {
                _ultraAssist.OnDeactivated(_scriptManager.ScriptRunning);
            }
            EnsureLoopStarted();
            ApplyLootDropConfig();
            _log($"[SKADI:Assist] Config updated (Leader='{payload?.Leader}', Preset={payload?.Preset}, Role={payload?.SlotRole}, UltraRole={payload?.AssignedUltraRole}).");
        }
        else
        {
            DisableAssist("Switched to Bot (.cs) mode");
        }
    }

    public void UpdateLeaderMap(string leader, string fullMap, string cell = "", string pad = "", string leaderClass = "")
    {
        if (string.IsNullOrWhiteSpace(leader))
            return;

        bool mapChanged = false;
        lock (_configLock)
        {
            if (string.Equals((_config.Leader ?? string.Empty).Trim(), leader.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrWhiteSpace(fullMap))
                {
                    string trimmed = fullMap.Trim();
                    if (!string.Equals(_leaderFullMap, trimmed, StringComparison.OrdinalIgnoreCase))
                    {
                        _leaderFullMap = trimmed;
                        mapChanged = true;
                    }
                }
                if (!string.IsNullOrWhiteSpace(cell))
                    _leaderCell = cell.Trim();
                if (!string.IsNullOrWhiteSpace(pad))
                    _leaderPad = pad.Trim();
                if (!string.IsNullOrWhiteSpace(leaderClass))
                    _leaderClass = leaderClass.Trim();
            }
        }

        if (mapChanged)
        {
            _parked = false;
            _lastGotoUtc = DateTimeOffset.MinValue;
            _leaderMissingSinceUtc = DateTimeOffset.MinValue;
        }
    }

    public void SetMode(SkadiMode mode)
    {
        lock (_configLock)
        {
            _config.Mode = mode;
        }

        if (mode == SkadiMode.Bot)
        {
            DisableAssist("Bot (.cs) mode active");
        }
        else
        {
            _assistEnabled = true;
            _parked = false;
            EnsureLoopStarted();
            ApplyLootDropConfig();
            _log("[SKADI:Assist] Assist mode enabled.");
        }
    }

    public void SetPaused(bool paused)
    {
        _userPaused = paused;
        if (paused)
        {
            _counterActive = false;
            try { _bot.Combat.StopAttacking = false; } catch { }
            if (!_scriptManager.ScriptRunning)
            {
                try { _bot.Combat.CancelAutoAttack(); } catch { }
                try { _bot.Combat.CancelTarget(); } catch { }
            }
            PauseAssistSkill();
            lock (_configLock)
            {
                if (_config.Preset == SkadiAssistPreset.Ultra)
                    _ultraAssist.OnDeactivated(_scriptManager.ScriptRunning);
            }
            _log("[SKADI:Assist] Paused.");
        }
        else if (_assistEnabled && !_scriptManager.ScriptRunning)
        {
            SkadiAssistConfigPayload snapshot;
            bool isUltra;
            lock (_configLock)
            {
                snapshot = _config;
                isUltra = _config.Preset == SkadiAssistPreset.Ultra;
            }
            if (isUltra)
                _ultraAssist.OnActivated(snapshot);
            else
                ResumeAssistSkill();
            _log("[SKADI:Assist] Resumed.");
        }
    }

    public void DisableAssist(string reason)
    {
        _assistEnabled = false;
        _counterActive = false;
        try { _bot.Combat.StopAttacking = false; } catch { }

        bool scriptOwnsBot = _scriptManager.ScriptRunning;
        _ultraAssist.OnDeactivated(scriptOwnsBot);
        if (_dropsManagedByAssist)
        {
            _dropsManagedByAssist = false;
            if (!scriptOwnsBot)
            {
                try
                {
                    _bot.Options.AcceptAllDrops = false;
                    _bot.Options.AcceptACDrops = false;
                    _bot.Drops.RejectElse = false;
                }
                catch { }
            }
        }

        if (scriptOwnsBot)
        {
            _skillStartedByAssist = false;
            _skillPausedByAssist = false;
            _lastSkillKey = string.Empty;
            CurrentOwner = OwnerState.BotRunning;
        }
        else
        {
            StopAssistSkill();
            CurrentOwner = OwnerState.Idle;
        }

        _log($"[SKADI:Assist] Stopped ({reason}).");
    }

    private readonly SemaphoreSlim _questSyncGate = new(1, 1);

    public void SyncQuestFromLeader(string action, int questId)
    {
        if (questId <= 0 || !_assistEnabled || _userPaused || _scriptManager.ScriptRunning)
            return;

        SkadiAssistConfigPayload cfg;
        lock (_configLock) { cfg = _config; }
        if (cfg.Mode != SkadiMode.Assist || !cfg.LootQuest.QuestSync)
            return;

        if (cfg.Preset == SkadiAssistPreset.Ultra && questId is 2330 or 2331 or 2344)
            return;

        string normalized = (action ?? string.Empty).Trim().ToLowerInvariant();
        _ = Task.Run(() => SyncQuestFromLeaderCoreAsync(normalized, questId));
    }

    internal async Task SyncQuestFromLeaderCoreAsync(
        string normalized,
        int questId,
        int turnInDelayMs = 350,
        int acceptDelayMs = 250)
    {
        await _questSyncGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (normalized == "accept")
            {
                if (!_bot.Quests.IsInProgress(questId))
                {
                    try { _bot.Quests.EnsureLoad(questId); } catch { }
                    _bot.Quests.Accept(questId);
                    _log($"[SKADI:QuestSync] Auto-accepted quest {questId} (synced from Leader).");
                }
                RegisterQuestSyncRequiredDrops(questId);
            }
            else if (normalized == "complete")
            {
                try { _bot.Quests.EnsureLoad(questId); } catch { }
                RegisterQuestSyncRequiredDrops(questId);
                await PickupPendingQuestDropsAsync(questId).ConfigureAwait(false);

                bool wasInProgress = _bot.Quests.IsInProgress(questId);
                int usedRewardId = -1;
                bool completed = _bot.Quests.Complete(questId);

                if (!completed && _bot.Quests.IsInProgress(questId))
                {
                    int fallbackRewardId = ResolveFirstRewardItemId(questId);
                    if (fallbackRewardId > 0)
                    {
                        if (turnInDelayMs > 0)
                            await Task.Delay(turnInDelayMs).ConfigureAwait(false);
                        completed = _bot.Quests.Complete(questId, fallbackRewardId);
                        if (completed)
                            usedRewardId = fallbackRewardId;
                    }
                }

                if (completed)
                {
                    const int MaxStackedTurnIns = 20;
                    int completedCount = 1;
                    Skua.Core.Models.Quests.Quest? questMeta = null;
                    try { questMeta = _bot.Quests.EnsureLoad(questId); } catch { }

                    bool canRepeatStack = questMeta is not null
                        && !questMeta.Once
                        && questMeta.Requirements is { Count: > 0 };

                    while (canRepeatStack
                        && completedCount < MaxStackedTurnIns
                        && _assistEnabled
                        && !_userPaused
                        && !_scriptManager.ScriptRunning)
                    {
                        if (turnInDelayMs > 0)
                            await Task.Delay(turnInDelayMs).ConfigureAwait(false);

                        bool dailyDone = false;
                        try { dailyDone = _bot.Quests.IsDailyComplete(questId); } catch { }
                        if (dailyDone)
                            break;

                        bool stillCompletable = _bot.Quests.CanComplete(questId);
                        if (!stillCompletable && _bot.Quests.CanCompleteFullCheck(questId))
                        {
                            if (!_bot.Quests.IsInProgress(questId))
                            {
                                _bot.Quests.Accept(questId);
                                if (acceptDelayMs > 0)
                                    await Task.Delay(acceptDelayMs).ConfigureAwait(false);
                            }
                            stillCompletable = _bot.Quests.CanComplete(questId);
                        }

                        if (!stillCompletable)
                            break;

                        bool nextCompleted = usedRewardId > 0
                            ? _bot.Quests.Complete(questId, usedRewardId)
                            : _bot.Quests.Complete(questId);
                        if (!nextCompleted)
                            break;

                        completedCount++;
                    }

                    string countSuffix = completedCount > 1 ? $" x{completedCount}" : string.Empty;
                    _log($"[SKADI:QuestSync] Auto-completed quest {questId}{countSuffix} (synced from Leader).");
                }
                else if (wasInProgress)
                {
                    _log($"[SKADI:QuestSync] FAILED to complete quest {questId} (server rejected turn-in - missing drops or reward choice).");
                }
                else
                {
                    _log($"[SKADI:QuestSync] Skipped turn-in for quest {questId} (not active on this account).");
                }
            }
        }
        catch (Exception ex)
        {
            _log($"[SKADI:QuestSync] Sync {normalized} quest {questId} error: {ex.Message}");
        }
        finally
        {
            _questSyncGate.Release();
        }
    }

    private void EnsureLoopStarted()
    {
        if (_loopTask is { IsCompleted: false })
            return;

        _loopCts?.Cancel();
        _loopCts?.Dispose();
        _loopCts = new CancellationTokenSource();
        CancellationToken ct = _loopCts.Token;
        _loopTask = Task.Run(() => AssistLoopAsync(ct), ct);
    }

    private async Task AssistLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (_scriptManager.ScriptRunning)
                {
                    if (CurrentOwner != OwnerState.AutoSuspended && CurrentOwner != OwnerState.BotRunning)
                    {
                        if (_assistEnabled)
                            _log("[SKADI:Assist] Auto-Suspended while .cs script owns this account.");
                        _skillStartedByAssist = false;
                        _skillPausedByAssist = false;
                    }
                    CurrentOwner = _assistEnabled ? OwnerState.AutoSuspended : OwnerState.BotRunning;
                    await Task.Delay(500, ct).ConfigureAwait(false);
                    continue;
                }

                if (!_assistEnabled || _userPaused)
                {
                    CurrentOwner = OwnerState.Idle;
                    await Task.Delay(500, ct).ConfigureAwait(false);
                    continue;
                }

                SkadiAssistConfigPayload cfg;
                lock (_configLock) { cfg = _config; }

                if (cfg.Mode != SkadiMode.Assist)
                {
                    CurrentOwner = OwnerState.Idle;
                    await Task.Delay(500, ct).ConfigureAwait(false);
                    continue;
                }

                CurrentOwner = OwnerState.AssistActive;

                if (!_bot.Player.LoggedIn)
                {
                    if (cfg.Follow.AutoRelogin && (DateTimeOffset.UtcNow - _lastReloginUtc).TotalSeconds >= 12)
                    {
                        _lastReloginUtc = DateTimeOffset.UtcNow;
                        string srv = string.IsNullOrWhiteSpace(cfg.Server) ? "Twilly" : cfg.Server;
                        _log($"[SKADI:Assist] Disconnected — attempting Auto-Relogin ({srv})...");
                        try { _bot.Servers.EnsureRelogin(srv); } catch { }
                    }
                    await Task.Delay(1000, ct).ConfigureAwait(false);
                    continue;
                }

                if (cfg.Preset == SkadiAssistPreset.Ultra)
                {
                    string uLeaderMap, uLeaderCell, uLeaderPad, uLeaderClass;
                    lock (_configLock)
                    {
                        uLeaderMap = _leaderFullMap;
                        uLeaderCell = _leaderCell;
                        uLeaderPad = _leaderPad;
                        uLeaderClass = _leaderClass;
                    }
                    await _ultraAssist.TickAsync(cfg, uLeaderMap, uLeaderCell, uLeaderPad, uLeaderClass, ct).ConfigureAwait(false);
                    continue;
                }

                if (cfg.Maid.AntiCounter && _counterActive)
                {
                    if (DateTimeOffset.UtcNow >= _counterUntilUtc)
                    {
                        _counterActive = false;
                        _bot.Combat.StopAttacking = false;
                        ResumeAssistSkill();
                        _log("[SKADI:Follow] Counter ended — resuming combat.");
                    }
                    else
                    {
                        _bot.Combat.StopAttacking = true;
                        PauseAssistSkill();
                        try { _bot.Combat.CancelAutoAttack(); } catch { }
                        await Task.Delay(250, ct).ConfigureAwait(false);
                        continue;
                    }
                }

                string leader = (cfg.Leader ?? string.Empty).Trim();
                bool leaderInSameCell = false;
                if (!string.IsNullOrWhiteSpace(leader) &&
                    !string.Equals(leader, _bot.Player.Username, StringComparison.OrdinalIgnoreCase))
                {
                    string knownLeaderRoom;
                    string knownLeaderCell;
                    string knownLeaderPad;
                    lock (_configLock)
                    {
                        knownLeaderRoom = _leaderFullMap;
                        knownLeaderCell = _leaderCell;
                        knownLeaderPad = _leaderPad;
                    }

                    PlayerInfo? leaderInfo = FindLeaderInMap(leader);
                    if (leaderInfo is null)
                    {
                        PauseAssistSkill();
                        DateTimeOffset now = DateTimeOffset.UtcNow;
                        if (_leaderMissingSinceUtc == DateTimeOffset.MinValue)
                            _leaderMissingSinceUtc = now;

                        if (cfg.Follow.AlwaysGoto)
                        {
                            bool knownRoomDiffers = !string.IsNullOrWhiteSpace(knownLeaderRoom)
                                && knownLeaderRoom.Contains('-')
                                && !string.Equals(_bot.Map.FullName, knownLeaderRoom, StringComparison.OrdinalIgnoreCase);

                            bool isLockedZoneTarget = _gotoBlockedByLockedZone || IsKnownLockedZoneMap(knownLeaderRoom);
                            bool hasMapNameFallback = _gotoBlockedByLockedZone
                                && !string.IsNullOrWhiteSpace(knownLeaderRoom)
                                && !string.Equals(_bot.Map.Name, knownLeaderRoom.Split('-')[0], StringComparison.OrdinalIgnoreCase);

                            bool shouldDirectJoin = (isLockedZoneTarget && knownRoomDiffers) || hasMapNameFallback;

                            double gotoCooldown = _parked ? 15.0 : 4.0;
                            if ((now - _lastGotoUtc).TotalSeconds >= gotoCooldown)
                            {
                                _lastGotoUtc = now;
                                if (_parked)
                                {
                                    _parked = false;
                                    _leaderMissingSinceUtc = now;
                                }
                                try
                                {
                                    if (shouldDirectJoin)
                                    {
                                        string reason = _gotoBlockedByLockedZone ? " (/goto blocked)" : " (locked zone)";
                                        _log($"[SKADI:Follow] /join {knownLeaderRoom}{reason}...");
                                        _bot.Send.Packet($"%xt%zm%cmd%{_bot.Map.RoomID}%tfer%{_bot.Player.Username}%{knownLeaderRoom}%");
                                    }
                                    else
                                    {
                                        _bot.Send.Packet($"%xt%zm%cmd%{_bot.Map.RoomID}%goto%{leader}%");
                                    }
                                }
                                catch { }
                            }
                            else if (!_parked && cfg.Follow.ParkMode != SkadiParkMode.Stay &&
                                     (now - _leaderMissingSinceUtc).TotalSeconds >= 25.0 &&
                                     (now - _lastGotoUtc).TotalSeconds >= 3.5)
                            {
                                _lastGotoUtc = now;
                                ParkAccount(cfg.Follow.ParkMode);
                            }
                        }
                        else if (!_parked && cfg.Follow.ParkMode != SkadiParkMode.Stay &&
                                 (now - _leaderMissingSinceUtc).TotalSeconds >= 20.0)
                        {
                            ParkAccount(cfg.Follow.ParkMode);
                        }

                        await Task.Delay(450, ct).ConfigureAwait(false);
                        continue;
                    }

                    _leaderMissingSinceUtc = DateTimeOffset.MinValue;
                    _parked = false;
                    _gotoBlockedByLockedZone = false;

                    string leaderCell = !string.IsNullOrWhiteSpace(leaderInfo?.Cell)
                        ? leaderInfo!.Cell
                        : knownLeaderCell;
                    string leaderPad = !string.IsNullOrWhiteSpace(leaderInfo?.Pad)
                        ? leaderInfo!.Pad
                        : (!string.IsNullOrWhiteSpace(knownLeaderPad) ? knownLeaderPad : "Left");

                    if (!string.IsNullOrWhiteSpace(leaderCell) &&
                        !string.Equals(_bot.Player.Cell, leaderCell, StringComparison.OrdinalIgnoreCase))
                    {
                        PauseAssistSkill();
                        _log($"[SKADI:Follow] Jump {_bot.Player.Cell} -> {leaderCell}/{leaderPad}");
                        try { _bot.Map.Jump(leaderCell, leaderPad, autoCorrect: false); } catch { }
                        await Task.Delay(350, ct).ConfigureAwait(false);
                        continue;
                    }

                    leaderInSameCell = true;
                }

                SkadiSlotRole effectiveRole = ResolveEffectiveRole(cfg);
                if (cfg.Maid.SmartHeal && effectiveRole != SkadiSlotRole.Leech &&
                    (DateTimeOffset.UtcNow - _lastHealUtc).TotalMilliseconds >= 1100)
                {
                    if (ShouldSmartHeal(cfg.Maid.SmartHealThresholdPercent))
                    {
                        _lastHealUtc = DateTimeOffset.UtcNow;
                        TryCastHealSkill();
                    }
                }

                if (effectiveRole == SkadiSlotRole.Leech || cfg.Preset == SkadiAssistPreset.Leech)
                {
                    PauseAssistSkill();
                }
                else
                {
                    List<Monster>? cellMonsters = _bot.Monsters.CurrentMonsters;
                    Monster? target = SelectTarget(cellMonsters, cfg.Preset);
                    bool allowAttack = target is not null && (!cfg.Follow.PassiveAttack || leaderInSameCell || _bot.Player.InCombat);

                    if (allowAttack && target is not null)
                    {
                        EnsureAssistSkillRunning(cfg, effectiveRole);
                        if (!_bot.Player.HasTarget || _bot.Player.Target?.MapID != target.MapID)
                        {
                            try { _bot.Combat.Attack(target.MapID); } catch { }
                        }
                    }
                    else
                    {
                        PauseAssistSkill();
                    }
                }

                if ((DateTimeOffset.UtcNow - _lastDropSyncUtc).TotalSeconds >= 5)
                {
                    _lastDropSyncUtc = DateTimeOffset.UtcNow;
                    ApplyLootDropConfig();
                }

                await Task.Delay(350, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _log($"[SKADI:Assist] Loop warning: {ex.Message}");
                try { await Task.Delay(800, ct).ConfigureAwait(false); } catch { break; }
            }
        }
    }

    private void OnRawPacket(string content)
    {
        if (!_assistEnabled || _userPaused || _scriptManager.ScriptRunning)
            return;

        SkadiAssistConfigPayload cfg;
        lock (_configLock) { cfg = _config; }
        if (cfg.Mode != SkadiMode.Assist)
            return;

        try
        {
            if (cfg.Preset == SkadiAssistPreset.Ultra)
            {
                if (content.StartsWith('{') &&
                    (content.Contains("\"ct\"", StringComparison.Ordinal) ||
                     content.Contains("\"event\"", StringComparison.Ordinal) ||
                     content.Contains("\"zoneSet\"", StringComparison.Ordinal)))
                {
                    JObject root = JObject.Parse(content);
                    if (root["b"]?["o"] is JObject o)
                    {
                        string? cmd = o["cmd"]?.Value<string>();
                        if (string.Equals(cmd, "ct", StringComparison.Ordinal) ||
                            string.Equals(cmd, "event", StringComparison.Ordinal))
                        {
                            _ultraAssist.OnCtPacket(o, cfg);
                        }
                    }
                }
                return;
            }

            if (content.StartsWith("%xt%", StringComparison.Ordinal))
            {
                HandlePipePacket(content, cfg);
            }
            else if (content.StartsWith('{'))
            {
                HandleJsonPacket(content, cfg);
            }
        }
        catch { }
    }

    private void HandlePipePacket(string content, SkadiAssistConfigPayload cfg)
    {
        string[] parts = content.Split('%', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 3 || parts[0] != "xt")
            return;

        string cmd = parts[1];

        if (cmd == "uotls" && cfg.Follow.CopyWalk && parts.Length >= 5 &&
            !string.IsNullOrWhiteSpace(cfg.Leader) &&
            string.Equals(parts[3], cfg.Leader.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            if ((DateTimeOffset.UtcNow - _lastMoveCopyUtc).TotalMilliseconds >= 350)
            {
                int tx = -1, ty = -1;
                foreach (string kv in parts[4].Split(','))
                {
                    int sep = kv.IndexOf(':');
                    if (sep <= 0) continue;
                    string k = kv[..sep];
                    string v = kv[(sep + 1)..];
                    if (k == "tx" && int.TryParse(v, out int parsedTx)) tx = parsedTx;
                    else if (k == "ty" && int.TryParse(v, out int parsedTy)) ty = parsedTy;
                }
                if (tx > 0 && ty > 0)
                {
                    _lastMoveCopyUtc = DateTimeOffset.UtcNow;
                    int rid = _bot.Map.RoomID;
                    _ = Task.Run(() =>
                    {
                        try { _bot.Send.Packet($"%xt%zm%mv%{rid}%{tx}%{ty}%10%"); } catch { }
                    });
                }
            }
        }

        if (cmd == "chatm" && cfg.Maid.LeaderChatCommands && parts.Length >= 5 &&
            !string.IsNullOrWhiteSpace(cfg.Leader))
        {
            string rawMsg = parts[3];
            string sender = parts[4];
            if (string.Equals(sender, cfg.Leader.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                int tilde = rawMsg.IndexOf('~');
                string text = (tilde >= 0 ? rawMsg[(tilde + 1)..] : rawMsg).Trim();
                if (text.StartsWith('.'))
                    HandleLeaderChatCommand(text, cfg);
            }
        }

        if ((cmd == "warning" || cmd == "server") && parts.Length >= 4)
        {
            string msg = parts[3];
            if (msg.Contains("Locked zone", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("Cannot goto", StringComparison.OrdinalIgnoreCase))
            {
                if (!_gotoBlockedByLockedZone)
                {
                    _gotoBlockedByLockedZone = true;
                    _lastGotoUtc = DateTimeOffset.MinValue;
                    _log($"[SKADI:Follow] {msg} — switching from /goto to /join.");
                }
            }
            if (cfg.Maid.AntiCounter &&
                (msg.Contains("prepares a counter attack", StringComparison.OrdinalIgnoreCase) ||
                 msg.Contains("counter attack", StringComparison.OrdinalIgnoreCase)))
            {
                TriggerAntiCounter(4.5, msg);
            }
        }
    }

    private void HandleJsonPacket(string content, SkadiAssistConfigPayload cfg)
    {
        if (!cfg.Maid.AntiCounter && !cfg.Follow.CopyWalk)
            return;

        if (cfg.Maid.AntiCounter && content.Contains("counter", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                JObject root = JObject.Parse(content);
                JObject? o = root["b"]?["o"] as JObject;
                string? cmd = o?["cmd"]?.Value<string>();
                if (cmd == "ct" && o?["anims"] is JArray anims)
                {
                    foreach (JObject anim in anims.OfType<JObject>())
                    {
                        string msg = anim["msg"]?.Value<string>() ?? string.Empty;
                        if (msg.Contains("prepares a counter attack", StringComparison.OrdinalIgnoreCase))
                        {
                            TriggerAntiCounter(4.5, msg);
                            break;
                        }
                    }
                }
            }
            catch { }
        }
    }

    private void HandleLeaderChatCommand(string text, SkadiAssistConfigPayload cfg)
    {
        string[] tokens = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0)
            return;

        string verb = tokens[0].ToLowerInvariant();
        string arg = tokens.Length > 1 ? string.Join(' ', tokens.Skip(1)).Trim() : string.Empty;

        _ = Task.Run(() =>
        {
            try
            {
                switch (verb)
                {
                    case ".tp":
                    case ".goto":
                        _parked = false;
                        _bot.Send.Packet($"%xt%zm%cmd%{_bot.Map.RoomID}%goto%{cfg.Leader.Trim()}%");
                        _log($"[SKADI:Chat] Executed {verb} -> {cfg.Leader}");
                        break;

                    case ".join" when !string.IsNullOrWhiteSpace(arg):
                        _parked = false;
                        PauseAssistSkill();
                        _bot.Map.Join(arg);
                        _log($"[SKADI:Chat] Executed .join {arg}");
                        break;

                    case ".acc" when cfg.LootQuest.QuestSync && int.TryParse(arg, out int accId):
                        SyncQuestFromLeader("accept", accId);
                        _log($"[SKADI:Chat] Requested accept quest {accId}");
                        break;

                    case ".turnin" when cfg.LootQuest.QuestSync && int.TryParse(arg, out int tiId):
                        SyncQuestFromLeader("complete", tiId);
                        _log($"[SKADI:Chat] Requested turn-in quest {tiId}");
                        break;

                    case ".park":
                        ParkAccount(cfg.Follow.ParkMode == SkadiParkMode.Stay ? SkadiParkMode.Whitemap : cfg.Follow.ParkMode);
                        break;

                    case ".stop":
                        SetPaused(true);
                        break;

                    case ".resume":
                    case ".start":
                        SetPaused(false);
                        break;
                }
            }
            catch (Exception ex)
            {
                _log($"[SKADI:Chat] Command '{text}' error: {ex.Message}");
            }
        });
    }

    private void TriggerAntiCounter(double seconds, string reason)
    {
        _counterActive = true;
        _counterUntilUtc = DateTimeOffset.UtcNow.AddSeconds(seconds);
        _bot.Combat.StopAttacking = true;
        PauseAssistSkill();
        try { _bot.Combat.CancelAutoAttack(); } catch { }
        _log($"[SKADI:Follow] Anti-Counter triggered ({seconds:F1}s): {reason}");
    }

    private void ParkAccount(SkadiParkMode mode)
    {
        _parked = true;
        PauseAssistSkill();
        try
        {
            if (mode == SkadiParkMode.House)
            {
                _bot.Send.Packet($"%xt%zm%house%1%{_bot.Player.Username}%");
                _log("[SKADI:Follow] Parked at House.");
            }
            else if (mode == SkadiParkMode.Whitemap)
            {
                _bot.Map.Join("whitemap-100000");
                _log("[SKADI:Follow] Parked at whitemap-100000.");
            }
        }
        catch { }
    }

    private static readonly HashSet<string> KnownLockedZoneMaps = new(StringComparer.OrdinalIgnoreCase)
    {
        "ultraspeaker", "ultradage", "ultranulgath", "ultradarkon", "ultradrago",
        "championdrakath", "ultraezrajal", "ultrawarden", "ultraengineer",
        "ultratyndarius", "ultrakala", "ultramalgor", "templedelve",
        "astraviajudgement", "voidflibbi", "voidnightbane", "voidxyfrag",
        "grimchallenge", "kathooldepths", "voidnerfkitten", "ultragrams"
    };

    private static bool IsKnownLockedZoneMap(string? fullOrBaseMap)
    {
        if (string.IsNullOrWhiteSpace(fullOrBaseMap))
            return false;
        string baseMap = fullOrBaseMap.Split('-')[0].Trim();
        return baseMap.StartsWith("ultra", StringComparison.OrdinalIgnoreCase)
            || KnownLockedZoneMaps.Contains(baseMap);
    }

    private PlayerInfo? FindLeaderInMap(string leader)
    {
        try
        {
            List<PlayerInfo>? players = _bot.Map.Players;
            if (players is null)
                return null;
            return players.FirstOrDefault(p =>
                !string.IsNullOrWhiteSpace(p.Name) &&
                string.Equals(p.Name, leader, StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return null;
        }
    }

    private static SkadiSlotRole ResolveEffectiveRole(SkadiAssistConfigPayload cfg)
    {
        if (cfg.SlotRole != SkadiSlotRole.Auto)
            return cfg.SlotRole;
        return cfg.Preset == SkadiAssistPreset.Leech
            ? SkadiSlotRole.Leech
            : SkadiSlotRole.DPS;
    }

    private static Monster? SelectTarget(List<Monster>? monsters, SkadiAssistPreset preset)
    {
        if (monsters is null || monsters.Count == 0)
            return null;

        IEnumerable<Monster> alive = monsters.Where(m => m.Alive && m.HP > 0);
        return alive.OrderByDescending(m => m.MaxHP).FirstOrDefault();
    }

    private bool ShouldSmartHeal(int thresholdPercent)
    {
        try
        {
            int hp = _bot.Player.Health;
            int maxHp = _bot.Player.MaxHealth;
            if (maxHp > 0 && (hp * 100 / maxHp) <= thresholdPercent)
                return true;

            List<PlayerInfo>? cellPlayers = _bot.Map.CellPlayers;
            if (cellPlayers is not null)
            {
                foreach (PlayerInfo p in cellPlayers)
                {
                    if (p.MaxHP > 0 && p.HP > 0 && (p.HP * 100 / p.MaxHP) <= thresholdPercent)
                        return true;
                }
            }
        }
        catch { }
        return false;
    }

    private void TryCastHealSkill()
    {
        try
        {
            string currentClass = _bot.Flash.GetGameObject<string>("world.myAvatar.objData.strClassName")
                ?? _bot.Player.CurrentClass?.Name
                ?? string.Empty;

            int primaryHeal = ResolveClassHealSkillIndex(currentClass);
            if (primaryHeal <= 0)
                return;
            if (_bot.Skills.CanUseSkill(primaryHeal))
            {
                _bot.Skills.UseSkill(primaryHeal);
                return;
            }
            if (_bot.Skills.CanUseSkill(2))
                _bot.Skills.UseSkill(2);
            else if (_bot.Skills.CanUseSkill(3))
                _bot.Skills.UseSkill(3);
        }
        catch { }
    }

    private static int ResolveClassHealSkillIndex(string? className)
    {
        if (string.IsNullOrWhiteSpace(className))
            return 2;
        string cls = className.Trim().ToLowerInvariant();
        if (cls.Contains("chrono shadow") || cls == "css" || cls == "csh" ||
            cls.Contains("arcana invoker") || cls == "ai")
        {
            return 0;
        }
        if (cls.Contains("legion revenant") || cls == "lr" ||
            cls.Contains("stonecrusher") || cls == "sc" ||
            cls.Contains("lightcaster") || cls == "lc" ||
            cls.Contains("dragon of time") || cls == "dot" ||
            cls.Contains("chaos avenger") || cls == "cav" ||
            cls.Contains("frostval") || cls == "fb")
        {
            return 3;
        }
        return 2;
    }

    private void EnsureAssistSkillRunning(SkadiAssistConfigPayload cfg, SkadiSlotRole role)
    {
        string desiredClass = !string.IsNullOrWhiteSpace(cfg.CustomClass)
            ? cfg.CustomClass.Trim()
            : string.Empty;

        if (string.IsNullOrWhiteSpace(desiredClass) && cfg.Maid.AutoClassFromCbo)
        {
            desiredClass = TryReadCboClass("SoloClass");
        }

        if (string.IsNullOrWhiteSpace(desiredClass) && cfg.Maid.AutoSelectBestClass && !_bot.Player.InCombat)
        {
            bool bossInCell = false;
            try
            {
                bossInCell = _bot.Monsters.CurrentMonsters?.Any(m => m.Alive && m.MaxHP >= SkadiLoadoutHelper.BossMaxHpThreshold) == true;
            }
            catch { }
            desiredClass = SkadiLoadoutHelper.ResolveBestOwnedClass(_bot, bossInCell) ?? string.Empty;
        }

        if (cfg.Maid.AutoEquipBoostGear && !_bot.Player.InCombat &&
            (DateTimeOffset.UtcNow - _lastBoostGearCheckUtc).TotalSeconds >= 60.0)
        {
            _lastBoostGearCheckUtc = DateTimeOffset.UtcNow;
            SkadiLoadoutHelper.TryEquipBestBoostGear(_bot, _log);
        }

        string currentClassName = _bot.Flash.GetGameObject<string>("world.myAvatar.objData.strClassName")
            ?? _bot.Player.CurrentClass?.Name
            ?? string.Empty;

        if (string.IsNullOrWhiteSpace(desiredClass))
        {
            _missingDesiredClass = string.Empty;
            desiredClass = currentClassName;
        }
        else
        {
            if (string.Equals(currentClassName, desiredClass, StringComparison.OrdinalIgnoreCase))
            {
                _missingDesiredClass = string.Empty;
            }
            else
            {
                bool alreadyConfirmedMissing = string.Equals(_missingDesiredClass, desiredClass, StringComparison.OrdinalIgnoreCase);
                if (!alreadyConfirmedMissing && (DateTimeOffset.UtcNow - _lastClassEquipAttemptUtc).TotalSeconds >= 8.0)
                {
                    _lastClassEquipAttemptUtc = DateTimeOffset.UtcNow;
                    try
                    {
                        if (!_bot.Inventory.Contains(desiredClass))
                        {
                            _bot.Bank.Open();
                            Thread.Sleep(350);
                            if (_bot.Bank.Contains(desiredClass))
                                _bot.Bank.ToInventory(desiredClass);
                        }
                        if (_bot.Inventory.Contains(desiredClass))
                        {
                            _missingDesiredClass = string.Empty;
                            _bot.Inventory.EquipItem(desiredClass);
                        }
                        else
                        {
                            _missingDesiredClass = desiredClass;
                            _log($"[SKADI:Assist] Class '{desiredClass}' not owned - keeping '{currentClassName}' (won't re-check Bank until class changes).");
                        }
                    }
                    catch { }
                }
                desiredClass = !string.IsNullOrWhiteSpace(currentClassName) ? currentClassName : desiredClass;
            }
        }

        ClassUseMode useMode = role == SkadiSlotRole.Heal
            ? ClassUseMode.Supp
            : ClassUseMode.Solo;

        string key = $"{desiredClass}|{useMode}|{cfg.CustomSkillPreset}";

        if (!_skillStartedByAssist || !string.Equals(_lastSkillKey, key, StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                if (SkadiAuraSkillCatalog.TryResolveNamedPreset(cfg.CustomSkillPreset, out var namedPreset, out ClassUseMode? namedMode))
                {
                    if (namedMode.HasValue && !string.IsNullOrWhiteSpace(desiredClass))
                        _bot.Skills.StartAdvanced(desiredClass, autoEquip: false, useMode: namedMode.Value);
                    else
                        _bot.Skills.StartAdvanced(namedPreset.Skills, namedPreset.Timeout, namedPreset.UseMode);
                }
                else if (SkadiAuraSkillCatalog.TryGetOptimizedForClass(desiredClass, out var auraPreset))
                {
                    _bot.Skills.StartAdvanced(auraPreset.Skills, auraPreset.Timeout, auraPreset.UseMode);
                }
                else if (!string.IsNullOrWhiteSpace(desiredClass))
                {
                    _bot.Skills.StartAdvanced(desiredClass, autoEquip: false, useMode: useMode);
                }
                else
                {
                    _bot.Skills.StartAdvanced("1 | 2 | 3 | 4");
                }

                _lastSkillKey = key;
                _skillStartedByAssist = true;
                _skillPausedByAssist = false;
            }
            catch { }
        }
        else if (_skillPausedByAssist)
        {
            ResumeAssistSkill();
        }
    }

    private void PauseAssistSkill()
    {
        if (_skillStartedByAssist && !_skillPausedByAssist)
        {
            try
            {
                _bot.Skills.Pause();
                _skillPausedByAssist = true;
            }
            catch { }
        }
    }

    private void ResumeAssistSkill()
    {
        if (_skillStartedByAssist && _skillPausedByAssist)
        {
            try
            {
                _bot.Skills.Resume();
                _skillPausedByAssist = false;
            }
            catch { }
        }
    }

    private void StopAssistSkill()
    {
        if (_skillStartedByAssist)
        {
            try { _bot.Skills.Resume(); } catch { }
            try { _bot.Skills.Stop(); } catch { }
            _skillStartedByAssist = false;
            _skillPausedByAssist = false;
            _lastSkillKey = string.Empty;
        }
    }

    private void ApplyLootDropConfig()
    {
        if (!_assistEnabled || _scriptManager.ScriptRunning)
            return;

        SkadiAssistConfigPayload cfg;
        lock (_configLock) { cfg = _config; }

        try
        {
            string[] whitelist = SkadiLootQuestSettings.SplitCsv(cfg.LootQuest.DropWhitelistCsv);
            string[] blacklist = SkadiLootQuestSettings.SplitCsv(cfg.LootQuest.DropBlacklistCsv);

            bool acceptAll = cfg.LootQuest.AcceptAllDrops;
            bool acceptAc = cfg.LootQuest.AcceptACDrops;
            bool useWhitelist = cfg.LootQuest.EnableDropWhitelist && whitelist.Length > 0;
            bool useBlacklist = cfg.LootQuest.EnableDropBlacklist && blacklist.Length > 0;

            if (useBlacklist)
            {
                string[] current = _bot.Drops.CurrentDrops.ToArray();
                bool hasBlacklisted = current.Any(d =>
                    blacklist.Any(b => string.Equals(b, d, StringComparison.OrdinalIgnoreCase)));
                if (hasBlacklisted)
                {
                    string[] keep = current
                        .Where(d => !blacklist.Any(b => string.Equals(b, d, StringComparison.OrdinalIgnoreCase)))
                        .ToArray();
                    _bot.Drops.RejectExcept(keep);
                }
            }

            string[] questSyncDrops;
            lock (_questDropsLock)
                questSyncDrops = _questSyncRequiredDrops.Count > 0 ? _questSyncRequiredDrops.ToArray() : Array.Empty<string>();

            bool hasQuestSyncDrops = cfg.LootQuest.QuestSync && questSyncDrops.Length > 0;

            _bot.Options.AcceptAllDrops = acceptAll;
            _bot.Options.AcceptACDrops = acceptAc;

            if ((useWhitelist || hasQuestSyncDrops) && !acceptAll)
            {
                _bot.Drops.Clear();
                if (useWhitelist)
                    _bot.Drops.Add(whitelist);
                if (hasQuestSyncDrops)
                    _bot.Drops.Add(questSyncDrops);
                _bot.Drops.RejectElse = useWhitelist && !acceptAc;
            }
            else
            {
                _bot.Drops.RejectElse = false;
            }

            if (acceptAll || acceptAc || useWhitelist || hasQuestSyncDrops)
            {
                _dropsManagedByAssist = true;
                if (!_bot.Drops.Enabled)
                    _bot.Drops.Start();
            }
            else if (_dropsManagedByAssist)
            {
                _dropsManagedByAssist = false;
                if (_bot.Drops.Enabled)
                    _bot.Drops.Stop();
            }
        }
        catch { }
    }

    private static string TryReadCboClass(string key)
    {
        try
        {
            string cboPath = Path.Combine(ClientFileSources.SkuaOptionsDIR, "CBO_Storage.txt");
            if (!File.Exists(cboPath))
                return string.Empty;

            foreach (string line in File.ReadLines(cboPath))
            {
                if (string.IsNullOrWhiteSpace(line))
                    continue;
                int idx = line.IndexOf(':');
                if (idx <= 0) continue;
                string k = line[..idx].Trim();
                if (string.Equals(k, key, StringComparison.OrdinalIgnoreCase))
                {
                    string val = line[(idx + 1)..].Trim();
                    if (!string.IsNullOrWhiteSpace(val) && !val.Equals("Generic", StringComparison.OrdinalIgnoreCase))
                        return val;
                }
            }
        }
        catch { }
        return string.Empty;
    }

    private void RegisterQuestSyncRequiredDrops(int questId)
    {
        try
        {
            var quest = _bot.Quests.Tree?.FirstOrDefault(q => q.ID == questId);
            if (quest?.Requirements is null || quest.Requirements.Count == 0)
                return;

            var added = new List<string>();
            lock (_questDropsLock)
            {
                foreach (var req in quest.Requirements)
                {
                    if (req is null || req.Temp || string.IsNullOrWhiteSpace(req.Name))
                        continue;
                    if (_questSyncRequiredDrops.Add(req.Name.Trim()))
                        added.Add(req.Name.Trim());
                }
            }

            if (added.Count > 0)
            {
                _bot.Drops.Add(added.ToArray());
                if (!_bot.Drops.Enabled)
                    _bot.Drops.Start();
                _dropsManagedByAssist = true;
            }
        }
        catch { }
    }

    private async Task PickupPendingQuestDropsAsync(int questId)
    {
        try
        {
            var quest = _bot.Quests.Tree?.FirstOrDefault(q => q.ID == questId);
            if (quest?.Requirements is null || quest.Requirements.Count == 0)
                return;

            var currentDrops = _bot.Drops.CurrentDrops;
            if (currentDrops is null || !currentDrops.Any())
                return;

            var toPick = new List<string>();
            foreach (var req in quest.Requirements)
            {
                if (req is null || req.Temp || string.IsNullOrWhiteSpace(req.Name))
                    continue;
                if (currentDrops.Any(d => string.Equals(d, req.Name, StringComparison.OrdinalIgnoreCase)))
                    toPick.Add(req.Name);
            }

            if (toPick.Count > 0)
            {
                _bot.Drops.Pickup(toPick.ToArray());
                await Task.Delay(400).ConfigureAwait(false);
            }
        }
        catch { }
    }

    private int ResolveFirstRewardItemId(int questId)
    {
        try
        {
            var quest = _bot.Quests.Tree?.FirstOrDefault(q => q.ID == questId);
            if (quest?.Rewards is null || quest.Rewards.Count == 0)
                return -1;
            var first = quest.Rewards.FirstOrDefault(r => r is not null && r.ID > 0);
            return first?.ID ?? -1;
        }
        catch
        {
            return -1;
        }
    }

    public void Dispose()
    {
        _rawFlash.RawPacketReceived -= OnRawPacket;
        _assistEnabled = false;
        _counterActive = false;
        try { _bot.Combat.StopAttacking = false; } catch { }
        try { _loopCts?.Cancel(); } catch { }
        try { _ultraAssist.Dispose(); } catch { }
        StopAssistSkill();
        try { _loopCts?.Dispose(); } catch { }
    }
}
#endif
