// © 2026 Wstratos & Nguyen Gia Bao. All rights reserved.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.DependencyInjection;
using Material.Icons;
using MacSkua.Skadi.Flash.Protocol;
using MacSkua.Skadi.Models;
using MacSkua.Skadi.Services;
using Skua.Core.Interfaces;
using Skua.Core.Models;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace MacSkua.Skadi.Views;

public partial class RawTcpRunnerWindow : Window
{
    public const int MaxSquadSlots = 7;
    private const string NoneOption = "(None)";

    private sealed record ServerChoice(string Name, string Display)
    {
        public override string ToString() => Display;
    }

    private sealed record AccountChoice(string Username, string Password, string Display)
    {
        public override string ToString() => Display;
    }

    private static readonly string[] FallbackServerNames =
    [
        "Twilly", "Artix", "Yorumi", "Galanoth", "Espada", "Sepulchure", "Gravelyn", "Safiria", "Twig",
        "Swordhaven (EU)", "Yokai (SEA)"
    ];

    private const string KeepClassLabel = "(Keep current / Bot)";

    private static readonly string[] CommonClassNames =
    [
        "Arcana Invoker", "Chrono ShadowSlayer", "Chrono ShadowHunter",
        "ArchPaladin", "Lord of Order", "StoneCrusher", "Legion Revenant",
        "Verus DoomKnight", "Chaos Avenger", "Void Highlord", "ArchMage",
        "Dragon of Time", "Yami no Ronin", "ShadowWeaver of Time",
        "Chrono Prime", "Quantum Chronomancer", "King's Echo",
        "LightCaster", "Frostval Barbarian"
    ];

    private const string AutoServerName = "Auto";
    private const string DefaultFallbackServer = "Twilly";

    private readonly Func<IReadOnlyList<string>>? _openLeadersProvider;
    private readonly Func<string, string?>? _leaderMapProvider;
    private readonly Func<string, string?>? _leaderClassProvider;
    private readonly Func<string?>? _firstTabServerProvider;
    private readonly SkadiSettings _settings;
    private static readonly bool HostSupportsIpcAuth = DetectHostIpcAuthSupport();

    private static bool DetectHostIpcAuthSupport()
    {
        try
        {
            Type? hostType = Type.GetType("Skua.App.Avalonia.Services.MacTabBackendHost, MacSkua", throwOnError: false);
            return hostType?.GetField("IpcTokenEnvVar", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static) is not null;
        }
        catch
        {
            return false;
        }
    }

    private readonly ObservableCollection<RawTcpSlotItem> _slots = new();
    private readonly object _logLock = new();
    private readonly StringBuilder _allLogBuffer = new();
    private readonly record struct InternalTelemetryEvent(
        DateTime TimestampUtc,
        string Username,
        string Category,
        string Message);

    private readonly object _telemetryLock = new();
    private readonly Queue<InternalTelemetryEvent> _telemetryEvents = new(150);
    private readonly string _logDir;
    private readonly string _scriptsDir;
    private readonly string _sessionLogPath;
    private StreamWriter? _sessionLogWriter;
    private int _logFlushTickCount;
    private static readonly IBrush BrandActiveBorderBrush = new SolidColorBrush(Color.Parse("#E11D48")).ToImmutable();
    private static readonly IBrush BrandIdleBorderBrush = new SolidColorBrush(Color.Parse("#2A2E39")).ToImmutable();

    private string? _loadedBotPath;
    private RawTcpSlotItem? _selectedSlot;
    private bool _addDrawerExpanded;
    private bool _disposed;
    private int _logDirtyFlag;
    private int _scrollPending;
    private string _lastRenderedLogText = string.Empty;
    private bool _sameRoomEnabled;
    private int _sameRoomNumber;
    private bool _initializing = true;
    private DispatcherTimer? _logFlushTimer;
    private CancellationTokenSource? _startAllCts;
    private bool _ultraPrepDialogOpen;
    private readonly Dictionary<string, DateTimeOffset> _ultraPrepBatchFirstSeenUtc = new(StringComparer.OrdinalIgnoreCase);
    private bool _ultraPrepSessionRemembered;
    private bool _ultraPrepSessionApproveForge;
    private bool _ultraPrepSessionApprovePotions;

    public bool HasConfiguredSlots => _slots.Count > 0;

    private void RecordSlotTelemetryEvent(string username, string category, string message)
    {
        lock (_telemetryLock)
        {
            if (_telemetryEvents.Count >= 150)
                _telemetryEvents.Dequeue();
            _telemetryEvents.Enqueue(new InternalTelemetryEvent(
                DateTime.UtcNow,
                string.IsNullOrWhiteSpace(username) ? "SKADI" : username,
                category,
                message));
        }
    }

    public IReadOnlyList<Skua.App.Avalonia.Bridges.Skadi.SkadiTelemetryEvent> DrainTelemetryEvents()
    {
        InternalTelemetryEvent[] snapshot;
        lock (_telemetryLock)
        {
            if (_telemetryEvents.Count == 0)
                return Array.Empty<Skua.App.Avalonia.Bridges.Skadi.SkadiTelemetryEvent>();
            snapshot = _telemetryEvents.ToArray();
            _telemetryEvents.Clear();
        }

        var result = new Skua.App.Avalonia.Bridges.Skadi.SkadiTelemetryEvent[snapshot.Length];
        for (int i = 0; i < snapshot.Length; i++)
        {
            InternalTelemetryEvent ev = snapshot[i];
            result[i] = new Skua.App.Avalonia.Bridges.Skadi.SkadiTelemetryEvent(
                ev.TimestampUtc, ev.Username, ev.Category, ev.Message);
        }
        return result;
    }

    public IReadOnlyList<Skua.App.Avalonia.Bridges.Skadi.SkadiSlotTelemetry> GetSquadTelemetry()
    {
        var list = new List<Skua.App.Avalonia.Bridges.Skadi.SkadiSlotTelemetry>(_slots.Count);
        foreach (RawTcpSlotItem slot in _slots)
        {
            string map = string.IsNullOrWhiteSpace(slot.MapText) || slot.MapText == "-" ? string.Empty : slot.MapText;
            string cls = string.IsNullOrWhiteSpace(slot.ActiveClassName) ? slot.CustomClass : slot.ActiveClassName;
            string role = _settings.Mode == SkadiMode.Assist && _settings.AssistPreset == SkadiAssistPreset.Ultra
                ? (slot.EffectiveUltraRole != SkadiUltraRole.Auto ? slot.EffectiveUltraRole.ToString() : slot.UltraRole.ToString())
                : slot.SlotRole.ToString();
            string scriptName = !string.IsNullOrWhiteSpace(slot.ScriptName)
                ? slot.ScriptName
                : (slot.ScriptRunning && !string.IsNullOrWhiteSpace(_loadedBotPath) ? Path.GetFileName(_loadedBotPath) : string.Empty);

            list.Add(new Skua.App.Avalonia.Bridges.Skadi.SkadiSlotTelemetry(
                Username: slot.Username,
                Online: slot.BackendConnected && slot.LastLoggedIn,
                Map: map,
                Cell: slot.Cell,
                ClassName: cls ?? string.Empty,
                Role: role,
                Hp: slot.Hp,
                MaxHp: slot.MaxHp,
                ScriptName: scriptName,
                ScriptRunning: slot.ScriptRunning,
                AssistActive: slot.AssistActive,
                AssistLabel: slot.AssistLabel,
                DeathCount: slot.DeathCount,
                DisconnectCount: slot.DisconnectCount,
                ConnectedUtc: slot.ConnectedUtc));
        }
        return list;
    }

    public string GetDiagnosticSummary()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"SKADI Slots: {_slots.Count}/{MaxSquadSlots} | Mode: {_settings.Mode}");
        foreach (RawTcpSlotItem slot in _slots)
        {
            string state = slot.BackendConnected ? "Online" : "Offline";
            string map = string.IsNullOrWhiteSpace(slot.MapText) ? "-" : slot.MapText;
            string cls = string.IsNullOrWhiteSpace(slot.ActiveClassName) ? "-" : slot.ActiveClassName;
            sb.AppendLine($"  - {slot.Username} | {state} | Map: {map} | Class: {cls} | Role: {slot.SlotRole}");
        }
        return sb.ToString().TrimEnd();
    }
    public SkadiMode ActiveMode => _settings.Mode;
    public string SelectedSkillPreset => string.IsNullOrWhiteSpace(_settings.DefaultSkillPreset)
        ? SkadiAuraSkillCatalog.PresetAuto
        : _settings.DefaultSkillPreset;
    public bool IsSkillPinnedForLauncher => _settings.PinSkillForLauncherAuto;
    public event Action<string, bool>? LauncherSkillPreferenceChanged;
    public string? LoadedBotPath => _loadedBotPath;
    public string ActiveLeaderUsername => _settings.Mode == SkadiMode.Assist ? GetFollowTarget() : string.Empty;

    public RawTcpRunnerWindow() : this(null, null, null)
    {
    }

    public RawTcpRunnerWindow(
        Func<IReadOnlyList<string>>? openLeadersProvider,
        Func<string, string?>? leaderMapProvider,
        Func<string, string?>? leaderClassProvider = null,
        Func<string?>? firstTabServerProvider = null)
    {
        _openLeadersProvider = openLeadersProvider;
        _leaderMapProvider = leaderMapProvider;
        _leaderClassProvider = leaderClassProvider;
        _firstTabServerProvider = firstTabServerProvider;
        _settings = SkadiSettings.Load();

        InitializeComponent();

        string appSupport = ClientFileSources.SkuaDIR;
        _logDir = Path.Combine(appSupport, "raw_tcp_logs");
        _scriptsDir = ClientFileSources.SkuaScriptsDIR;
        Directory.CreateDirectory(_logDir);
        _sessionLogPath = Path.Combine(_logDir, $"skadi_session_{DateTime.Now:yyyyMMdd_HHmmss}.log");
        try
        {
            _sessionLogWriter = new StreamWriter(
                new FileStream(_sessionLogPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite),
                new UTF8Encoding(false))
            {
                AutoFlush = false
            };
        }
        catch { }

        RosterListBox.ItemsSource = _slots;
        BotProgressItems.ItemsSource = _slots;
        _slots.CollectionChanged += (_, _) =>
        {
            ReindexSlots();
            UpdateSquadCounters();
        };

        PopulateServers(
            FallbackServerNames.Select(n => new ServerChoice(n, n)).ToList(),
            string.IsNullOrWhiteSpace(_settings.Server) ? AutoServerName : _settings.Server);
        ParkModeCombo.ItemsSource = Enum.GetValues<SkadiParkMode>();
        UltraBossCombo.ItemsSource = SkadiUltraAllCoordinator.DropdownBosses;
        UltraRoleCombo.ItemsSource = Enum.GetValues<SkadiUltraRole>();
        ClassOverrideBox.ItemsSource = SkadiAuraSkillCatalog.GetAllClassNames();
        ClassOverrideBox.ItemFilter = SkadiAuraSkillCatalog.MatchesClassQuery;
        RefreshSkillChoicesForClass(_settings.DefaultClassOverride);
        HealThresholdSlider.PropertyChanged += (_, e) =>
        {
            if (e.Property == Slider.ValueProperty)
            {
                int pct = Math.Clamp((int)Math.Round(HealThresholdSlider.Value), 15, 95);
                HealThresholdText.Text = $"{pct}%";
                if (!_initializing && _settings.Maid.SmartHealThresholdPercent != pct)
                {
                    _settings.Maid.SmartHealThresholdPercent = pct;
                    _settings.Save();
                    _ = PushConfigToAllOnlineSlotsAsync();
                }
            }
        };
        LoadInlineSettingsFromModel();
        LoadSavedAccounts();
        RestoreSavedSquadAccounts();
        RefreshLeaders();
        ApplyModeUi(_settings.Mode, pushToBackends: false);
        ApplyPresetUi(_settings.AssistPreset, pushToBackends: false);
        _initializing = false;
        UpdateSquadCounters();

        Opened += async (_, _) =>
        {
            LoadSavedAccounts();
            RefreshLeaders();
            await RefreshServersAsync();
        };
        Activated += (_, _) => LoadSavedAccounts();
        SkadiUltraPrepCoordinator.TouchUiHeartbeat();
        _logFlushTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _logFlushTimer.Tick += (_, _) =>
        {
            try
            {
                if (Interlocked.Exchange(ref _logDirtyFlag, 0) == 1)
                    RefreshLogView(forceScrollToBottom: false);
                if (++_logFlushTickCount >= 8)
                {
                    _logFlushTickCount = 0;
                    lock (_logLock)
                    {
                        try { _sessionLogWriter?.Flush(); } catch { }
                    }
                    SkadiUltraPrepCoordinator.TouchUiHeartbeat();
                }

                if (_logFlushTickCount % 4 == 0)
                {
                    PollPendingUltraPrepPopup();
                    PollUltraAllOrchestrator();
                }
            }
            catch { }
        };
        _logFlushTimer.Start();
        Closing += (_, e) =>
        {
            if (!_allowWindowClose)
            {
                e.Cancel = true;
                Hide();
            }
        };
        Closed += (_, _) => CleanupResources();
    }

    private bool _allowWindowClose;

    private static void DetachFromParent(Control control)
    {
        if (control.Parent is Panel panel)
            panel.Children.Remove(control);
        else if (control.Parent is Decorator decorator && ReferenceEquals(decorator.Child, control))
            decorator.Child = null;
        else if (control.Parent is ContentControl cc && ReferenceEquals(cc.Content, control))
            cc.Content = null;
    }

    public Control GetEmbeddedLeftDock()
    {
        if (ReferenceEquals(LeftDockPanel.Parent, StandaloneRootGrid))
            DetachFromParent(LeftDockPanel);
        return LeftDockPanel;
    }

    public Control GetEmbeddedRightDock()
    {
        if (ReferenceEquals(RightDockPanel.Parent, StandaloneRootGrid))
            DetachFromParent(RightDockPanel);
        return RightDockPanel;
    }

    public void RestoreStandaloneDocks()
    {
        if (!ReferenceEquals(LeftDockPanel.Parent, StandaloneRootGrid))
        {
            DetachFromParent(LeftDockPanel);
            Grid.SetColumn(LeftDockPanel, 0);
            StandaloneRootGrid.Children.Add(LeftDockPanel);
        }
        if (!ReferenceEquals(RightDockPanel.Parent, StandaloneRootGrid))
        {
            DetachFromParent(RightDockPanel);
            Grid.SetColumn(RightDockPanel, 1);
            StandaloneRootGrid.Children.Add(RightDockPanel);
        }
    }

    public async void OnDockVisibilityChanged(bool visible)
    {
        if (!visible)
            return;

        try
        {
            LoadSavedAccounts();
            RefreshLeaders();
            await RefreshServersAsync();
        }
        catch { }
    }

    public void ShutdownAndClose()
    {
        _allowWindowClose = true;
        CleanupResources();
        try
        {
            if (IsVisible)
                Close();
        }
        catch { }
    }

    private void CleanupResources()
    {
        if (_disposed)
            return;
        _disposed = true;

        _logFlushTimer?.Stop();
        SkadiUltraPrepCoordinator.ClearUiHeartbeat();
        ShutdownAllBackends();
#if !IS_WINDOWS
        foreach (RawTcpSlotItem s in _slots)
            s.RpcClient.Dispose();
#endif
        try
        {
            _sessionLogWriter?.Flush();
            _sessionLogWriter?.Dispose();
            _sessionLogWriter = null;
        }
        catch { }
    }

    private void PollPendingUltraPrepPopup()
    {
        if (_disposed || _ultraPrepDialogOpen)
            return;

        IReadOnlyDictionary<string, List<UltraPrepAccountRequest>> batches = SkadiUltraPrepCoordinator.ReadPendingBatches();
        if (batches.Count == 0)
            return;

        int onlineSlots = Math.Max(1, _slots.Count(s => s.BackendConnected && s.LastLoggedIn));
        DateTimeOffset now = DateTimeOffset.UtcNow;

        foreach (var kv in batches)
        {
            string batchKey = kv.Key;
            List<UltraPrepAccountRequest> reqs = kv.Value;
            if (reqs.Count == 0)
                continue;

            if (!_ultraPrepBatchFirstSeenUtc.TryGetValue(batchKey, out DateTimeOffset firstSeen))
            {
                firstSeen = now;
                _ultraPrepBatchFirstSeenUtc[batchKey] = firstSeen;
            }

            int targetCount = Math.Min(onlineSlots, Math.Max(1, reqs[0].ExpectedSquadSize));
            bool readyToDisplay = reqs.Count >= targetCount || (now - firstSeen).TotalSeconds >= 1.8;
            if (!readyToDisplay)
                continue;

            _ultraPrepBatchFirstSeenUtc.Remove(batchKey);

            if (_ultraPrepSessionRemembered)
            {
                var remembered = new UltraPrepDecision(
                    BatchKey: batchKey,
                    ApproveForge: _ultraPrepSessionApproveForge,
                    ApprovePotions: _ultraPrepSessionApprovePotions,
                    RememberForSession: true,
                    DecidedUtcMs: DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                SkadiUltraPrepCoordinator.PublishDecision(remembered);
                AppendGlobalLog($"[SKADI:UltraPrep] Applied remembered session choice (Forge={remembered.ApproveForge}, Potions={remembered.ApprovePotions}) for {reqs.Count} acc(s).");
                return;
            }

            _ = ShowUltraPrepDialogAsync(batchKey, reqs);
            return;
        }
    }

    private async Task ShowUltraPrepDialogAsync(string batchKey, List<UltraPrepAccountRequest> requests)
    {
        _ultraPrepDialogOpen = true;
        try
        {
            var dialog = new UltraPrepConfirmDialog(batchKey, requests);
            Window? owner = TopLevel.GetTopLevel(this) as Window;
            if (owner is null || !owner.IsVisible)
            {
                if (Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop &&
                    desktop.MainWindow is { IsVisible: true } mainWin)
                {
                    owner = mainWin;
                }
            }

            UltraPrepDecision? decision;
            if (owner is not null && owner.IsVisible)
            {
                decision = await dialog.ShowDialog<UltraPrepDecision?>(owner);
            }
            else
            {
                var tcs = new TaskCompletionSource<UltraPrepDecision?>();
                dialog.Closed += (_, _) => tcs.TrySetResult(dialog.Result);
                dialog.Show();
                decision = await tcs.Task;
            }

            UltraPrepDecision finalDecision = decision ?? UltraPrepDecision.Skip(batchKey);
            if (finalDecision.RememberForSession)
            {
                _ultraPrepSessionRemembered = true;
                _ultraPrepSessionApproveForge = finalDecision.ApproveForge;
                _ultraPrepSessionApprovePotions = finalDecision.ApprovePotions;
            }

            SkadiUltraPrepCoordinator.PublishDecision(finalDecision);
            AppendGlobalLog($"[SKADI:UltraPrep] Squad decision: Forge={finalDecision.ApproveForge}, Potions={finalDecision.ApprovePotions} (Remember={finalDecision.RememberForSession}).");
        }
        catch (Exception ex)
        {
            SkadiUltraPrepCoordinator.PublishDecision(UltraPrepDecision.Skip(batchKey));
            AppendGlobalLog($"[SKADI:UltraPrep] Dialog error (defaulted to Skip): {ex.Message}");
        }
        finally
        {
            _ultraPrepDialogOpen = false;
        }
    }

    private enum UltraAllPhase
    {
        Idle,
        Scanning,
        Running,
        AwaitingReplayPrompt,
        Done
    }

    private UltraAllPhase _ultraAllPhase = UltraAllPhase.Idle;
    private string _ultraAllSessionId = string.Empty;
    private DateTimeOffset _ultraAllScanStartedUtc = DateTimeOffset.MinValue;
    private List<SkadiUltraBoss> _ultraAllQueue = new();
    private int _ultraAllQueueIndex;
    private bool _ultraAllIsReplay;
    private bool _ultraAllReplayDialogOpen;

    private void ResetUltraAllOrchestrator()
    {
        if (!string.IsNullOrWhiteSpace(_ultraAllSessionId))
            SkadiUltraAllCoordinator.CleanupSession(_ultraAllSessionId);
        _ultraAllSessionId = string.Empty;
        _ultraAllPhase = UltraAllPhase.Idle;
        _ultraAllQueue.Clear();
        _ultraAllQueueIndex = 0;
        _ultraAllIsReplay = false;
        _ultraAllScanStartedUtc = DateTimeOffset.MinValue;
    }

    private SkadiUltraSettings BuildEffectiveUltraSettings()
    {
        if (_settings.Ultra.Boss != SkadiUltraBoss.ALL)
            return _settings.Ultra;

        SkadiUltraBoss effectiveBoss = (_ultraAllPhase == UltraAllPhase.Running &&
                                        _ultraAllQueueIndex >= 0 &&
                                        _ultraAllQueueIndex < _ultraAllQueue.Count)
            ? _ultraAllQueue[_ultraAllQueueIndex]
            : SkadiUltraBoss.ALL;

        string sessionId = _ultraAllPhase is UltraAllPhase.Scanning or UltraAllPhase.Running
            ? _ultraAllSessionId
            : string.Empty;

        return new SkadiUltraSettings
        {
            Boss = effectiveBoss,
            RoomNumber = _settings.Ultra.RoomNumber,
            AutoAcceptQuest = _settings.Ultra.AutoAcceptQuest,
            AutoBoostAndEnhance = _settings.Ultra.AutoBoostAndEnhance,
            AutoSpendGoldThreshold = _settings.Ultra.AutoSpendGoldThreshold,
            AllowUltraPrepPopup = _settings.Ultra.AllowUltraPrepPopup,
            DefaultRole = _settings.Ultra.DefaultRole,
            ExpectedSquadSize = _settings.Ultra.ExpectedSquadSize,
            AllQueueSessionId = sessionId,
            IsAllReplayMode = _ultraAllIsReplay
        };
    }

    private void PollUltraAllOrchestrator()
    {
        if (_disposed)
            return;

        bool allModeActive = _settings.Mode == SkadiMode.Assist &&
                             _settings.AssistPreset == SkadiAssistPreset.Ultra &&
                             _settings.Ultra.Boss == SkadiUltraBoss.ALL;
        if (!allModeActive)
        {
            if (_ultraAllPhase != UltraAllPhase.Idle)
                ResetUltraAllOrchestrator();
            return;
        }

        int onlineLoggedIn = _slots.Count(s => s.BackendConnected && s.LastLoggedIn && !s.ScriptRunning);
        if (onlineLoggedIn <= 0)
        {
            if (_ultraAllPhase != UltraAllPhase.Idle)
                ResetUltraAllOrchestrator();
            return;
        }

        switch (_ultraAllPhase)
        {
            case UltraAllPhase.Idle:
            {
                _ultraAllSessionId = SkadiUltraAllCoordinator.CreateSessionId();
                _ultraAllScanStartedUtc = DateTimeOffset.UtcNow;
                _ultraAllQueue.Clear();
                _ultraAllQueueIndex = 0;
                _ultraAllIsReplay = false;
                _ultraAllPhase = UltraAllPhase.Scanning;
                AppendGlobalLog($"[SKADI:UltraAll] Scanning Daily (4) & Weekly (7) Ultra quests across {onlineLoggedIn} account(s)...");
                _ = PushConfigToAllOnlineSlotsAsync();
                break;
            }

            case UltraAllPhase.Scanning:
            {
                Dictionary<string, HashSet<int>> scans = SkadiUltraAllCoordinator.ReadQuestScans(_ultraAllSessionId);
                double elapsedSec = (DateTimeOffset.UtcNow - _ultraAllScanStartedUtc).TotalSeconds;
                bool ready = scans.Count >= onlineLoggedIn ||
                             (scans.Count > 0 && elapsedSec >= 4.0) ||
                             elapsedSec >= 7.0;
                if (!ready)
                    return;

                UltraAllPlan plan = SkadiUltraAllCoordinator.BuildQueueFromScans(scans);
                if (plan.AllCompleted)
                {
                    _ultraAllPhase = UltraAllPhase.AwaitingReplayPrompt;
                    AppendGlobalLog("[SKADI:UltraAll] All Daily (4/4) and Weekly (7/7) Ultra quests are already completed.");
                    _ = PushConfigToAllOnlineSlotsAsync();
                    _ = ShowUltraAllReplayDialogAsync("All Daily (4/4) and Weekly (7/7) Ultra quests are already completed.");
                }
                else
                {
                    _ultraAllQueue = plan.FullQueue.ToList();
                    _ultraAllQueueIndex = 0;
                    _ultraAllIsReplay = false;
                    _ultraAllPhase = UltraAllPhase.Running;
                    AppendGlobalLog(
                        $"[SKADI:UltraAll] Queue ready ({plan.PendingDailies.Count} Daily + {plan.PendingWeeklies.Count} Weekly): " +
                        string.Join(" -> ", _ultraAllQueue));
                    _ = PushConfigToAllOnlineSlotsAsync();
                }
                break;
            }

            case UltraAllPhase.Running:
            {
                if (_ultraAllQueueIndex < 0 || _ultraAllQueueIndex >= _ultraAllQueue.Count)
                {
                    _ultraAllPhase = UltraAllPhase.Done;
                    return;
                }

                SkadiUltraBoss currentBoss = _ultraAllQueue[_ultraAllQueueIndex];
                int finishedCount = SkadiUltraAllCoordinator.CountFinishedForBoss(_ultraAllSessionId, currentBoss);
                if (finishedCount < onlineLoggedIn)
                    return;

                _ultraAllQueueIndex++;
                if (_ultraAllQueueIndex < _ultraAllQueue.Count)
                {
                    SkadiUltraBoss nextBoss = _ultraAllQueue[_ultraAllQueueIndex];
                    AppendGlobalLog($"[SKADI:UltraAll] Completed {currentBoss} -> advancing to {nextBoss} ({_ultraAllQueueIndex + 1}/{_ultraAllQueue.Count})...");
                    _ = PushConfigToAllOnlineSlotsAsync();
                }
                else if (!_ultraAllIsReplay)
                {
                    _ultraAllPhase = UltraAllPhase.AwaitingReplayPrompt;
                    AppendGlobalLog("[SKADI:UltraAll] Finished all pending Daily & Weekly Ultra bosses!");
                    _ = PushConfigToAllOnlineSlotsAsync();
                    _ = ShowUltraAllReplayDialogAsync("All Daily and Weekly Ultra bosses have now been completed.");
                }
                else
                {
                    _ultraAllPhase = UltraAllPhase.Done;
                    AppendGlobalLog("[SKADI:UltraAll] Weekly replay queue completed (7/7) — squad parked safely.");
                    _ = PushConfigToAllOnlineSlotsAsync();
                }
                break;
            }
        }
    }

    private async Task ShowUltraAllReplayDialogAsync(string subtitle)
    {
        if (_ultraAllReplayDialogOpen)
            return;
        _ultraAllReplayDialogOpen = true;
        try
        {
            var dialog = new UltraAllReplayDialog(subtitle);
            Window? owner = TopLevel.GetTopLevel(this) as Window;
            if (owner is null || !owner.IsVisible)
            {
                if (Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop &&
                    desktop.MainWindow is { IsVisible: true } mainWin)
                {
                    owner = mainWin;
                }
            }

            bool replay = false;
            if (owner is not null && owner.IsVisible)
            {
                replay = await dialog.ShowDialog<bool>(owner);
            }
            else
            {
                var tcs = new TaskCompletionSource<bool>();
                dialog.Closed += (_, _) => tcs.TrySetResult(dialog.Result);
                dialog.Show();
                replay = await tcs.Task;
            }

            if (replay && _settings.Ultra.Boss == SkadiUltraBoss.ALL)
            {
                if (!string.IsNullOrWhiteSpace(_ultraAllSessionId))
                    SkadiUltraAllCoordinator.CleanupSession(_ultraAllSessionId);
                _ultraAllSessionId = SkadiUltraAllCoordinator.CreateSessionId();
                _ultraAllQueue = SkadiUltraAllCoordinator.BuildWeeklyReplayQueue().ToList();
                _ultraAllQueueIndex = 0;
                _ultraAllIsReplay = true;
                _ultraAllPhase = UltraAllPhase.Running;
                AppendGlobalLog($"[SKADI:UltraAll] Weekly replay approved — running all 7 Weekly Ultras: {string.Join(" -> ", _ultraAllQueue)}");
                _ = PushConfigToAllOnlineSlotsAsync();
            }
            else
            {
                _ultraAllPhase = UltraAllPhase.Done;
                AppendGlobalLog("[SKADI:UltraAll] Replay declined — squad remains parked.");
                _ = PushConfigToAllOnlineSlotsAsync();
            }
        }
        catch (Exception ex)
        {
            _ultraAllPhase = UltraAllPhase.Done;
            AppendGlobalLog($"[SKADI:UltraAll] Replay prompt error (staying parked): {ex.Message}");
        }
        finally
        {
            _ultraAllReplayDialogOpen = false;
        }
    }

    private void ModeBot_Click(object? sender, RoutedEventArgs e) => ApplyModeUi(SkadiMode.Bot, pushToBackends: true);
    private void ModeAssist_Click(object? sender, RoutedEventArgs e) => ApplyModeUi(SkadiMode.Assist, pushToBackends: true);

    private void ApplyModeUi(SkadiMode mode, bool pushToBackends)
    {
        _settings.Mode = mode;
        bool isBot = mode == SkadiMode.Bot;

        ModeBotButton.Classes.Set("active", isBot);
        ModeAssistButton.Classes.Set("active", !isBot);
        BotConfigPanel.IsVisible = isBot;
        AssistConfigPanel.IsVisible = !isBot;
        AssistInlineGroups.IsVisible = !isBot;
        BotProgressPanel.IsVisible = isBot;

        RefreshUltraRoleAssignments();

        if (!_initializing)
            _settings.Save();

        if (pushToBackends)
            _ = PushConfigToAllOnlineSlotsAsync();

        UpdateSquadCounters();
    }

    private void Preset_Click(object? sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is string tag &&
            Enum.TryParse<SkadiAssistPreset>(tag, ignoreCase: true, out var preset))
        {
            ApplyPresetUi(preset, pushToBackends: true);
        }
    }

    private void ApplyPresetUi(SkadiAssistPreset preset, bool pushToBackends)
    {
        _settings.AssistPreset = preset;
        bool isUltra = preset == SkadiAssistPreset.Ultra;
        PresetFollowButton.Classes.Set("active", preset == SkadiAssistPreset.Follow);
        PresetLeechButton.Classes.Set("active", preset == SkadiAssistPreset.Leech);
        PresetUltraButton.Classes.Set("active", isUltra);
        UltraConfigPanel.IsVisible = isUltra;

        CopyWalkCheck.IsEnabled = !isUltra;
        AlwaysGotoCheck.IsEnabled = !isUltra;
        PassiveAttackCheck.IsEnabled = !isUltra;
        AntiCounterCheck.IsEnabled = !isUltra;
        HealThresholdSlider.IsEnabled = !isUltra;

        bool prevInit = _initializing;
        _initializing = true;
        try
        {
            AutoBoostGearCheck.IsChecked = isUltra ? true : _settings.Maid.AutoEquipBoostGear;
            AutoBoostGearCheck.IsEnabled = !isUltra;
        }
        finally
        {
            _initializing = prevInit;
        }

        if (isUltra)
        {
            HealThresholdText.Text = "Auto";
            ToolTip.SetTip(HealThresholdSlider, "Locked in Ultra mode: SKADI manages per-role heal thresholds automatically (LOO 80%, AP 70%, LR 75%, OFF on Dage).");
            ToolTip.SetTip(AutoBoostGearCheck, "Locked ON in Ultra mode: SKADI equips owned Boost Gear (Weapon/Armor/Pet) before Ultra combat.");
        }
        else
        {
            int pct = Math.Clamp(_settings.Maid.SmartHealThresholdPercent, 15, 95);
            HealThresholdText.Text = $"{pct}%";
            ToolTip.SetTip(HealThresholdSlider, null);
            ToolTip.SetTip(AutoBoostGearCheck, "Auto-equip owned boost gear in Assist mode");
            if (UltraBossHpPanel is not null)
                UltraBossHpPanel.IsVisible = false;
        }

        RefreshUltraRoleAssignments();

        if (!_initializing)
            _settings.Save();

        if (pushToBackends)
            _ = PushConfigToAllOnlineSlotsAsync();

        UpdateSquadCounters();
    }

    private void UltraSetting_Changed(object? sender, RoutedEventArgs e) => SaveAndPushUltraSettings();
    private void UltraSetting_Changed(object? sender, SelectionChangedEventArgs e) => SaveAndPushUltraSettings();
    private void UltraRoomBox_LostFocus(object? sender, RoutedEventArgs e) => SaveAndPushUltraSettings();

    private void SaveAndPushUltraSettings()
    {
        if (_initializing)
            return;

        if (UltraBossCombo.SelectedItem is SkadiUltraBoss boss)
        {
            bool bossSelectionChanged = _settings.Ultra.Boss != boss;
            _settings.Ultra.Boss = boss;
            if (bossSelectionChanged)
                ResetUltraAllOrchestrator();
        }
        if (UltraRoleCombo.SelectedItem is SkadiUltraRole defaultRole)
            _settings.Ultra.DefaultRole = defaultRole;
        if (int.TryParse((UltraRoomBox.Text ?? string.Empty).Trim(), out int roomNum) && roomNum > 0)
            _settings.Ultra.RoomNumber = Math.Clamp(roomNum, 1, 999999);
        else
            UltraRoomBox.Text = _settings.Ultra.RoomNumber.ToString();
        _settings.Ultra.AutoAcceptQuest = UltraAutoQuestCheck.IsChecked != false;
        _settings.Ultra.AutoBoostAndEnhance = UltraAutoGearCheck.IsChecked != false;

        RefreshUltraRoleAssignments();
        _settings.Save();
        _ = PushConfigToAllOnlineSlotsAsync();
        UpdateSquadCounters();
    }

    private Dictionary<string, SkadiUltraRole> RefreshUltraRoleAssignments()
    {
        string rawLeader = GetFollowTarget();
        bool leaderIsInSkadiSquad = !string.IsNullOrWhiteSpace(rawLeader)
            && _slots.Any(s => string.Equals(s.Username, rawLeader, StringComparison.OrdinalIgnoreCase));
        string leader = leaderIsInSkadiSquad ? string.Empty : rawLeader;
        string leaderClass = !string.IsNullOrWhiteSpace(leader)
            ? (_leaderClassProvider?.Invoke(leader) ?? string.Empty)
            : string.Empty;

        bool isUltra = _settings.Mode == SkadiMode.Assist && _settings.AssistPreset == SkadiAssistPreset.Ultra;
        if (UltraFlowHintText is not null)
        {
            UltraFlowHintText.Text = string.IsNullOrWhiteSpace(leader)
                ? $"SKADI-only · rm {_settings.Ultra.RoomNumber}"
                : (string.IsNullOrWhiteSpace(leaderClass)
                    ? $"Leader: {leader}"
                    : $"Leader: {RawTcpSlotItem.AbbreviateClass(leaderClass)}");
        }

        var slotInputs = _slots.Select(s =>
        {
            SkadiUltraRole manual = s.UltraRole != SkadiUltraRole.Auto
                ? s.UltraRole
                : (s.SlotRole == SkadiSlotRole.DPS ? SkadiUltraRole.DPS : _settings.Ultra.DefaultRole);
            return (
                s.Username,
                ManualRole: manual,
                CurrentOrCustomClass: !string.IsNullOrWhiteSpace(s.CustomClass) ? s.CustomClass : s.ActiveClassName
            );
        }).ToList();

        Dictionary<string, SkadiUltraRole> assigned =
#if !IS_WINDOWS
            UltraSpeakerStrategy.AssignSquadRoles(slotInputs, leader, leaderClass);
#else
            new Dictionary<string, SkadiUltraRole>(StringComparer.OrdinalIgnoreCase);
#endif

        foreach (RawTcpSlotItem slot in _slots)
        {
            slot.IsUltraMode = isUltra;
            slot.EffectiveUltraRole = assigned.TryGetValue(slot.Username, out SkadiUltraRole r)
                ? r
                : SkadiUltraRole.Auto;
        }

        return assigned;
    }

    private void ToggleAddDrawer_Click(object? sender, RoutedEventArgs e)
    {
        SetAddDrawerExpanded(!_addDrawerExpanded);
    }

    private void SetAddDrawerExpanded(bool expanded)
    {
        _addDrawerExpanded = expanded;
        AddAccountDrawer.IsVisible = expanded;
        ToggleAddDrawerButton.Classes.Set("active", expanded);
        ToggleAddDrawerIcon.Kind = expanded ? MaterialIconKind.Close : MaterialIconKind.Plus;

        if (expanded)
        {
            AddAccountDrawer.Opacity = 0.55;
            Dispatcher.UIThread.Post(() => AddAccountDrawer.Opacity = 1.0, DispatcherPriority.Render);
        }
        else
        {
            ManualAccountRow.IsVisible = false;
        }
    }

    private void ReindexSlots()
    {
        for (int i = 0; i < _slots.Count; i++)
            _slots[i].SlotIndex = i + 1;
    }

    private void LoadInlineSettingsFromModel()
    {
        ClassOverrideBox.Text = _settings.DefaultClassOverride ?? string.Empty;
        RefreshSkillChoicesForClass(_settings.DefaultClassOverride);
        UpdatePinSkillButtonUi();
        CopyWalkCheck.IsChecked = _settings.Follow.CopyWalk;
        PassiveAttackCheck.IsChecked = _settings.Follow.PassiveAttack;
        AlwaysGotoCheck.IsChecked = _settings.Follow.AlwaysGoto;
        ParkModeCombo.SelectedItem = _settings.Follow.ParkMode;
        AutoReloginCheck.IsChecked = _settings.Follow.AutoRelogin;

        AntiCounterCheck.IsChecked = _settings.Maid.AntiCounter;
        SmartHealCheck.IsChecked = _settings.Maid.SmartHeal;
        int hp = Math.Clamp(_settings.Maid.SmartHealThresholdPercent, 15, 95);
        HealThresholdSlider.Value = hp;
        HealThresholdText.Text = $"{hp}%";
        LeaderChatCheck.IsChecked = _settings.Maid.LeaderChatCommands;
        AutoClassCboCheck.IsChecked = _settings.Maid.AutoClassFromCbo;
        AutoBestClassCheck.IsChecked = _settings.Maid.AutoSelectBestClass;
        AutoBoostGearCheck.IsChecked = _settings.Maid.AutoEquipBoostGear;

        QuestSyncCheck.IsChecked = _settings.LootQuest.QuestSync;
        AcceptACDropsCheck.IsChecked = _settings.LootQuest.AcceptACDrops;
        AcceptAllDropsCheck.IsChecked = _settings.LootQuest.AcceptAllDrops;
        WhitelistCheck.IsChecked = _settings.LootQuest.EnableDropWhitelist;
        WhitelistBox.Text = _settings.LootQuest.DropWhitelistCsv;
        BlacklistCheck.IsChecked = _settings.LootQuest.EnableDropBlacklist;
        BlacklistBox.Text = _settings.LootQuest.DropBlacklistCsv;

        UltraBossCombo.SelectedItem = _settings.Ultra.Boss;
        UltraRoleCombo.SelectedItem = _settings.Ultra.DefaultRole;
        UltraRoomBox.Text = _settings.Ultra.RoomNumber.ToString();
        UltraAutoQuestCheck.IsChecked = _settings.Ultra.AutoAcceptQuest;
        UltraAutoGearCheck.IsChecked = _settings.Ultra.AutoBoostAndEnhance;
    }

    private void InlineSetting_Changed(object? sender, RoutedEventArgs e) => SaveAndPushInlineSettings();
    private void ParkModeCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e) => SaveAndPushInlineSettings();
    private void InlineText_LostFocus(object? sender, RoutedEventArgs e) => SaveAndPushInlineSettings();

    private void SaveAndPushInlineSettings()
    {
        if (_initializing)
            return;

        _settings.Follow.CopyWalk = CopyWalkCheck.IsChecked == true;
        _settings.Follow.PassiveAttack = PassiveAttackCheck.IsChecked == true;
        _settings.Follow.AlwaysGoto = AlwaysGotoCheck.IsChecked == true;
        if (ParkModeCombo.SelectedItem is SkadiParkMode park)
            _settings.Follow.ParkMode = park;
        _settings.Follow.AutoRelogin = AutoReloginCheck.IsChecked == true;

        _settings.Maid.AntiCounter = AntiCounterCheck.IsChecked == true;
        _settings.Maid.SmartHeal = SmartHealCheck.IsChecked == true;
        _settings.Maid.SmartHealThresholdPercent = Math.Clamp((int)Math.Round(HealThresholdSlider.Value), 15, 95);
        _settings.Maid.LeaderChatCommands = LeaderChatCheck.IsChecked == true;
        _settings.Maid.AutoClassFromCbo = AutoClassCboCheck.IsChecked == true;
        _settings.Maid.AutoSelectBestClass = AutoBestClassCheck.IsChecked == true;
        if (AutoBoostGearCheck.IsEnabled)
            _settings.Maid.AutoEquipBoostGear = AutoBoostGearCheck.IsChecked == true;

        _settings.LootQuest.QuestSync = QuestSyncCheck.IsChecked == true;
        _settings.LootQuest.AcceptACDrops = AcceptACDropsCheck.IsChecked == true;
        _settings.LootQuest.AcceptAllDrops = AcceptAllDropsCheck.IsChecked == true;
        _settings.LootQuest.EnableDropWhitelist = WhitelistCheck.IsChecked == true;
        _settings.LootQuest.DropWhitelistCsv = (WhitelistBox.Text ?? string.Empty).Trim();
        _settings.LootQuest.EnableDropBlacklist = BlacklistCheck.IsChecked == true;
        _settings.LootQuest.DropBlacklistCsv = (BlacklistBox.Text ?? string.Empty).Trim();

        _settings.Save();
        _ = PushConfigToAllOnlineSlotsAsync();
    }

    private bool _refreshingSkillChoices;

    private void RefreshSkillChoicesForClass(string? className)
    {
        _refreshingSkillChoices = true;
        try
        {
            string[] choices = SkadiAuraSkillCatalog.GetSkillChoicesForClass(className);
            SkillPresetCombo.ItemsSource = choices;

            string current = string.IsNullOrWhiteSpace(_settings.DefaultSkillPreset)
                ? SkadiAuraSkillCatalog.PresetAuto
                : _settings.DefaultSkillPreset;

            string? match = choices.FirstOrDefault(c => c.Equals(current, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                SkillPresetCombo.SelectedItem = match;
            }
            else
            {
                SkillPresetCombo.SelectedItem = SkadiAuraSkillCatalog.PresetAuto;
                if (!_initializing && !string.Equals(_settings.DefaultSkillPreset, SkadiAuraSkillCatalog.PresetAuto, StringComparison.OrdinalIgnoreCase))
                {
                    _settings.DefaultSkillPreset = SkadiAuraSkillCatalog.PresetAuto;
                    _settings.Save();
                }
            }
        }
        finally
        {
            _refreshingSkillChoices = false;
        }
    }

    private void ClassOverrideBox_GotFocus(object? sender, FocusChangedEventArgs e)
    {
        if (!_initializing)
            ClassOverrideBox.IsDropDownOpen = true;
    }

    private void ClassOverrideBox_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_initializing || e.AddedItems is not { Count: > 0 })
            return;
        ApplyGlobalClassOverride(e.AddedItems[0]?.ToString());
    }

    private void ClassOverrideBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && !_initializing)
        {
            ApplyGlobalClassOverride(ClassOverrideBox.Text);
            ClassOverrideBox.IsDropDownOpen = false;
            e.Handled = true;
        }
    }

    private void ClassOverrideBox_LostFocus(object? sender, RoutedEventArgs e)
    {
        if (_initializing)
            return;
        ApplyGlobalClassOverride(ClassOverrideBox.Text);
    }

    private void ClearClass_Click(object? sender, RoutedEventArgs e)
    {
        ClassOverrideBox.Text = string.Empty;
        ApplyGlobalClassOverride(string.Empty);
    }

    private void ApplyGlobalClassOverride(string? raw)
    {
        string cleaned = (raw ?? string.Empty).Trim();
        if (cleaned.Equals(KeepClassLabel, StringComparison.OrdinalIgnoreCase))
            cleaned = string.Empty;
        else if (!string.IsNullOrWhiteSpace(cleaned))
            cleaned = SkadiAuraSkillCatalog.ResolveClassName(cleaned);

        if (!string.Equals(ClassOverrideBox.Text, cleaned, StringComparison.Ordinal))
            ClassOverrideBox.Text = cleaned;

        RefreshSkillChoicesForClass(cleaned);

        if (string.Equals(_settings.DefaultClassOverride, cleaned, StringComparison.OrdinalIgnoreCase))
            return;

        _settings.DefaultClassOverride = cleaned;
        _settings.Save();
        _ = ApplyGlobalClassOverrideToOnlineSlotsAsync(cleaned);
    }

    private async Task ApplyGlobalClassOverrideToOnlineSlotsAsync(string className)
    {
        string skillPreset = string.IsNullOrWhiteSpace(_settings.DefaultSkillPreset)
            ? SkadiAuraSkillCatalog.PresetAuto
            : _settings.DefaultSkillPreset;

        foreach (RawTcpSlotItem slot in _slots.Where(s => s.BackendConnected && s.BackendPort > 0).ToArray())
        {
            if (!string.IsNullOrWhiteSpace(slot.CustomClass))
                continue;
            await SendSlotCommandAsync(slot, new { cmd = "rawTcpEquipClass", className, skillPreset });
            await PushConfigToSlotAsync(slot);
        }
        AppendGlobalLog(string.IsNullOrWhiteSpace(className)
            ? "[Class] Override cleared (keep current / bot decides)."
            : $"[Class] Squad class override set to '{className}'.");
    }

    private void SkillPresetCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_initializing || _refreshingSkillChoices || e.AddedItems is not { Count: > 0 })
            return;
        ApplyGlobalSkillPreset(e.AddedItems[0]?.ToString());
    }

    private void ApplyGlobalSkillPreset(string? raw)
    {
        string cleaned = string.IsNullOrWhiteSpace(raw) ? SkadiAuraSkillCatalog.PresetAuto : raw.Trim();
        if (string.Equals(_settings.DefaultSkillPreset, cleaned, StringComparison.OrdinalIgnoreCase))
            return;

        _settings.DefaultSkillPreset = cleaned;
        if (_settings.PinSkillForLauncherAuto)
            _settings.PinnedLauncherSkillPreset = cleaned;
        _settings.Save();
        _ = PushConfigToAllOnlineSlotsAsync();
        LauncherSkillPreferenceChanged?.Invoke(cleaned, _settings.PinSkillForLauncherAuto);
        AppendGlobalLog($"[Skill] Squad skill set -> '{cleaned}'.");
    }

    private void PinSkill_Click(object? sender, RoutedEventArgs e)
    {
        string chosen = SelectedSkillPreset;
        _settings.PinSkillForLauncherAuto = !_settings.PinSkillForLauncherAuto;
        _settings.PinnedLauncherSkillPreset = _settings.PinSkillForLauncherAuto ? chosen : string.Empty;
        _settings.Save();
        UpdatePinSkillButtonUi();
        LauncherSkillPreferenceChanged?.Invoke(chosen, _settings.PinSkillForLauncherAuto);
        AppendGlobalLog(_settings.PinSkillForLauncherAuto
            ? $"[Skill] Launcher Auto pinned to SKADI combo '{chosen}' (active even when SKADI is closed)."
            : "[Skill] Launcher Auto SKADI combo pin cleared.");
    }

    private void UpdatePinSkillButtonUi()
    {
        if (PinSkillButton is null || PinSkillText is null)
            return;

        bool pinned = _settings.PinSkillForLauncherAuto;
        PinSkillButton.Background = pinned
            ? new SolidColorBrush(Color.Parse("#1F6F43"))
            : new SolidColorBrush(Color.Parse("#1E222B"));
        PinSkillButton.BorderBrush = pinned
            ? new SolidColorBrush(Color.Parse("#2EA063"))
            : new SolidColorBrush(Color.Parse("#2C323E"));
        PinSkillText.Foreground = pinned
            ? new SolidColorBrush(Color.Parse("#ECFFF4"))
            : new SolidColorBrush(Color.Parse("#B0B8C8"));
        ToolTip.SetTip(PinSkillButton, pinned
            ? $"Pinned '{SelectedSkillPreset}' for Launcher Auto (click to unset)"
            : "Set: keep this SKADI skill combo active for Launcher Auto even when SKADI is closed");
    }

    private void ToggleManual_Click(object? sender, RoutedEventArgs e)
    {
        ManualAccountRow.IsVisible = !ManualAccountRow.IsVisible;
    }

    private void RefreshLeaders_Click(object? sender, RoutedEventArgs e) => RefreshLeaders();

    public void RefreshLeaders()
    {
        LoadSavedAccounts();
        string current = !string.IsNullOrWhiteSpace(GetFollowTarget())
            ? GetFollowTarget()
            : _settings.Leader;

        List<string> leaders = new() { NoneOption };
        if (_openLeadersProvider is not null)
        {
            foreach (string name in _openLeadersProvider())
            {
                if (!string.IsNullOrWhiteSpace(name) &&
                    !name.Equals("Account", StringComparison.OrdinalIgnoreCase) &&
                    !leaders.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    leaders.Add(name);
                }
            }
        }

        if (AccountPickerCombo.ItemsSource is IEnumerable<AccountChoice> saved)
        {
            foreach (AccountChoice acc in saved)
            {
                if (!leaders.Contains(acc.Username, StringComparer.OrdinalIgnoreCase))
                    leaders.Add(acc.Username);
            }
        }

        bool prevInit = _initializing;
        _initializing = true;
        FollowCombo.ItemsSource = leaders;
        if (!string.IsNullOrWhiteSpace(current))
        {
            int idx = leaders.FindIndex(l => string.Equals(l, current, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0) FollowCombo.SelectedIndex = idx;
            else FollowCombo.Text = current;
        }
        else
        {
            FollowCombo.SelectedIndex = 0;
        }
        _initializing = prevInit;
        UpdateSquadCounters();
    }

    private string GetFollowTarget()
    {
        string raw = (!string.IsNullOrWhiteSpace(FollowCombo?.Text) ? FollowCombo.Text : FollowCombo?.SelectedItem as string ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(raw) || raw.Equals(NoneOption, StringComparison.OrdinalIgnoreCase))
            return string.Empty;
        return raw;
    }

    private void FollowCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e) => CommitLeaderChange();
    private void FollowCombo_LostFocus(object? sender, RoutedEventArgs e) => CommitLeaderChange();

    private void CommitLeaderChange()
    {
        if (_initializing)
            return;
        string leader = GetFollowTarget();
        if (!string.Equals(_settings.Leader, leader, StringComparison.OrdinalIgnoreCase))
        {
            _settings.Leader = leader;
            _settings.Save();
            RefreshUltraRoleAssignments();
            _ = PushConfigToAllOnlineSlotsAsync();
            UpdateSquadCounters();
        }
    }

    private void ServerCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_initializing)
            return;
        _settings.Server = GetSelectedServerName();
        _settings.Save();
        UpdateSquadCounters();
    }

    private int _refreshingServersFlag;

    private async void RefreshServers_Click(object? sender, RoutedEventArgs e) => await RefreshServersAsync();

    private async Task RefreshServersAsync()
    {
        if (Interlocked.Exchange(ref _refreshingServersFlag, 1) == 1)
            return;

        string current = GetSelectedServerName();
        try
        {
            using AqwHttpClient http = new();
            using CancellationTokenSource cts = new(TimeSpan.FromSeconds(10));
            IReadOnlyList<AqwServerInfo> servers = await http.GetServersAsync(cts.Token);
            if (servers.Count == 0)
                return;

            List<ServerChoice> choices = servers
                .Where(s => s.Online && !string.IsNullOrWhiteSpace(s.Name))
                .OrderByDescending(s => string.Equals(s.Name, "Twilly", StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(s => string.Equals(s.Name, "Artix", StringComparison.OrdinalIgnoreCase))
                .ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
                .Select(s => new ServerChoice(
                    s.Name,
                    s.MaxPlayers > 0 ? $"{s.Name} ({s.PlayerCount}/{s.MaxPlayers})" : s.Name))
                .ToList();

            if (choices.Count > 0)
                PopulateServers(choices, current);
        }
        catch (Exception ex)
        {
            AppendGlobalLog($"[Servers] Fallback list ({ex.Message})");
        }
        finally
        {
            Interlocked.Exchange(ref _refreshingServersFlag, 0);
        }
    }

    private void PopulateServers(List<ServerChoice> choices, string preferredName)
    {
        string? detected = _firstTabServerProvider?.Invoke();
        string autoLabel = string.IsNullOrWhiteSpace(detected)
            ? "Auto (Launcher)"
            : $"Auto ({detected})";

        List<ServerChoice> fullChoices = new(choices.Count + 1)
        {
            new ServerChoice(AutoServerName, autoLabel)
        };
        fullChoices.AddRange(choices.Where(c => !string.Equals(c.Name, AutoServerName, StringComparison.OrdinalIgnoreCase)));

        bool prevInit = _initializing;
        _initializing = true;
        ServerCombo.ItemsSource = fullChoices;
        int idx = fullChoices.FindIndex(c => string.Equals(c.Name, preferredName, StringComparison.OrdinalIgnoreCase));
        ServerCombo.SelectedIndex = idx >= 0 ? idx : 0;
        _initializing = prevInit;
    }

    private string GetSelectedServerName()
    {
        if (ServerCombo?.SelectedItem is ServerChoice choice)
            return choice.Name;
        return string.IsNullOrWhiteSpace(_settings.Server) ? AutoServerName : _settings.Server;
    }

    private string ResolveTargetServerName(out bool autoMode, out bool usedFallback)
    {
        string selected = GetSelectedServerName();
        autoMode = string.Equals(selected, AutoServerName, StringComparison.OrdinalIgnoreCase);
        if (!autoMode)
        {
            usedFallback = false;
            return selected;
        }

        string? launcherServer = _firstTabServerProvider?.Invoke();
        if (!string.IsNullOrWhiteSpace(launcherServer))
        {
            usedFallback = false;
            return launcherServer.Trim();
        }

        usedFallback = true;
        return DefaultFallbackServer;
    }

    private string FormatServerDisplay()
    {
        string resolved = ResolveTargetServerName(out bool autoMode, out bool usedFallback);
        if (!autoMode)
            return resolved;
        return usedFallback ? $"Auto → {resolved} (fallback)" : $"Auto → {resolved}";
    }

    private HashSet<string> GetOnlineLauncherAccounts()
    {
        HashSet<string> online = new(StringComparer.OrdinalIgnoreCase);
        if (_openLeadersProvider is not null)
        {
            foreach (string name in _openLeadersProvider())
            {
                if (!string.IsNullOrWhiteSpace(name) &&
                    !name.Equals("Account", StringComparison.OrdinalIgnoreCase))
                {
                    online.Add(name.Trim());
                }
            }
        }
        return online;
    }

    private void LoadSavedAccounts()
    {
        try
        {
            ISettingsService? settings = Ioc.Default.GetService<ISettingsService>();
            Dictionary<string, AccountData>? accounts = settings?.Get<Dictionary<string, AccountData>>("ManagedAccounts");
            HashSet<string> onlineInLauncher = GetOnlineLauncherAccounts();

            string? prevUser = (AccountPickerCombo?.SelectedItem as AccountChoice)?.Username;
            List<AccountChoice> choices = new();
            if (accounts is not null)
            {
                foreach (KeyValuePair<string, AccountData> kv in accounts.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
                {
                    if (onlineInLauncher.Contains(kv.Key) ||
                        (!string.IsNullOrWhiteSpace(kv.Value.DisplayName) && onlineInLauncher.Contains(kv.Value.DisplayName.Trim())))
                    {
                        continue;
                    }

                    string label = string.IsNullOrWhiteSpace(kv.Value.DisplayName)
                        ? kv.Key
                        : $"{kv.Value.DisplayName} ({kv.Key})";
                    choices.Add(new AccountChoice(kv.Key, kv.Value.Password, label));
                }
            }

            AccountPickerCombo.ItemsSource = choices;
            if (choices.Count > 0)
            {
                int idx = !string.IsNullOrWhiteSpace(prevUser)
                    ? choices.FindIndex(c => c.Username.Equals(prevUser, StringComparison.OrdinalIgnoreCase))
                    : 0;
                AccountPickerCombo.SelectedIndex = idx >= 0 ? idx : 0;
            }
            else
            {
                AccountPickerCombo.SelectedIndex = -1;
            }
        }
        catch (Exception ex)
        {
            AppendGlobalLog($"[UI] Could not load ManagedAccounts: {ex.Message}");
        }
    }

    private void AddSlot_Click(object? sender, RoutedEventArgs e)
    {
        if (AccountPickerCombo.SelectedItem is not AccountChoice choice)
            return;
        TryAddSlot(choice.Username, choice.Password, choice.Username);
    }

    private void AddManualSlot_Click(object? sender, RoutedEventArgs e)
    {
        string user = (ManualUserBox.Text ?? string.Empty).Trim();
        string pass = ManualPassBox.Text ?? string.Empty;
        if (string.IsNullOrWhiteSpace(user) || string.IsNullOrWhiteSpace(pass))
            return;

        if (TryAddSlot(user, pass, user))
        {
            ManualUserBox.Text = string.Empty;
            ManualPassBox.Text = string.Empty;
            ManualAccountRow.IsVisible = false;
        }
    }

    private bool TryAddSlot(string username, string password, string displayName)
    {
        if (_slots.Count >= MaxSquadSlots)
        {
            AppendGlobalLog($"[SKADI] Max {MaxSquadSlots} accounts reached.");
            return false;
        }

        if (_slots.Any(s => string.Equals(s.Username, username, StringComparison.OrdinalIgnoreCase)))
        {
            AppendGlobalLog($"[SKADI] '{username}' is already in squad.");
            return false;
        }

        HashSet<string> onlineInLauncher = GetOnlineLauncherAccounts();
        if (onlineInLauncher.Contains(username) ||
            (!string.IsNullOrWhiteSpace(displayName) && onlineInLauncher.Contains(displayName)))
        {
            AppendGlobalLog($"[SKADI] '{username}' is currently online in Launcher — cannot add to SKADI.");
            return false;
        }

        SkadiSlotOverride ov = _settings.GetOrCreateSlotOverride(username);
        _slots.Add(new RawTcpSlotItem
        {
            Username = username,
            Password = password,
            DisplayName = displayName,
            SlotRole = ov.Role,
            UltraRole = ov.UltraRole,
            CustomClass = ov.CustomClass
        });
        RefreshUltraRoleAssignments();
        SaveSquadAccounts();
        UpdateSquadCounters();
        return true;
    }

    private void SaveSquadAccounts()
    {
        if (_initializing)
            return;
        _settings.SquadAccounts = _slots
            .Select(s => s.Username)
            .Where(u => !string.IsNullOrWhiteSpace(u))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(MaxSquadSlots)
            .ToList();
        _settings.Save();
    }

    private void RestoreSavedSquadAccounts()
    {
        if (_settings.SquadAccounts is not { Count: > 0 })
            return;
        try
        {
            ISettingsService? settings = Ioc.Default.GetService<ISettingsService>();
            Dictionary<string, AccountData>? accounts = settings?.Get<Dictionary<string, AccountData>>("ManagedAccounts");
            if (accounts is null || accounts.Count == 0)
                return;

            HashSet<string> onlineInLauncher = GetOnlineLauncherAccounts();
            foreach (string savedUser in _settings.SquadAccounts)
            {
                if (_slots.Count >= MaxSquadSlots)
                    break;
                if (string.IsNullOrWhiteSpace(savedUser) || onlineInLauncher.Contains(savedUser))
                    continue;
                KeyValuePair<string, AccountData> match = accounts.FirstOrDefault(
                    kv => string.Equals(kv.Key, savedUser, StringComparison.OrdinalIgnoreCase));
                if (string.IsNullOrWhiteSpace(match.Key) || match.Value is null || string.IsNullOrWhiteSpace(match.Value.Password))
                    continue;
                string display = string.IsNullOrWhiteSpace(match.Value.DisplayName) ? match.Key : match.Value.DisplayName;
                if (onlineInLauncher.Contains(display))
                    continue;
                if (_slots.Any(s => string.Equals(s.Username, match.Key, StringComparison.OrdinalIgnoreCase)))
                    continue;

                SkadiSlotOverride ov = _settings.GetOrCreateSlotOverride(match.Key);
                _slots.Add(new RawTcpSlotItem
                {
                    Username = match.Key,
                    Password = match.Value.Password,
                    DisplayName = display,
                    SlotRole = ov.Role,
                    UltraRole = ov.UltraRole,
                    CustomClass = ov.CustomClass
                });
            }
            RefreshUltraRoleAssignments();
        }
        catch { }
    }

    private void RemoveSlot(RawTcpSlotItem slot)
    {
        KillSlotBackend(slot);
#if !IS_WINDOWS
        slot.RpcClient.Dispose();
#endif
        if (_selectedSlot == slot)
            _selectedSlot = null;
        _slots.Remove(slot);
        RefreshUltraRoleAssignments();
        SaveSquadAccounts();
        RefreshLogView(forceScrollToBottom: true);
        UpdateSquadCounters();
    }

    private void SlotMenu_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Control anchor && anchor.Tag is RawTcpSlotItem slot)
            ShowSlotContextMenu(anchor, slot);
    }

    private void SlotRow_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control anchor &&
            e.GetCurrentPoint(anchor).Properties.IsRightButtonPressed &&
            anchor.Tag is RawTcpSlotItem slot)
        {
            e.Handled = true;
            ShowSlotContextMenu(anchor, slot);
        }
    }

    private void ShowSlotContextMenu(Control anchor, RawTcpSlotItem slot)
    {
        MenuFlyout flyout = new();

        MenuItem roleMenu = new() { Header = $"Role ({slot.SlotRole})" };
        foreach (SkadiSlotRole role in Enum.GetValues<SkadiSlotRole>())
        {
            SkadiSlotRole selectedRole = role;
            MenuItem roleItem = new()
            {
                Header = selectedRole == slot.SlotRole ? $"● {selectedRole}" : $"  {selectedRole}"
            };
            roleItem.Click += async (_, _) =>
            {
                slot.SlotRole = selectedRole;
                _settings.GetOrCreateSlotOverride(slot.Username).Role = selectedRole;
                _settings.Save();
                if (slot.BackendConnected)
                    await PushConfigToSlotAsync(slot);
                LogForSlot(slot, $"[SKADI] Role set to {selectedRole}.");
            };
            roleMenu.Items.Add(roleItem);
        }
        flyout.Items.Add(roleMenu);

        MenuItem ultraRoleMenu = new() { Header = $"Ultra Role ({slot.UltraRole})" };
        foreach (SkadiUltraRole uRole in Enum.GetValues<SkadiUltraRole>())
        {
            SkadiUltraRole capturedURole = uRole;
            MenuItem uRoleItem = new()
            {
                Header = capturedURole == slot.UltraRole ? $"● {capturedURole}" : $"  {capturedURole}"
            };
            uRoleItem.Click += async (_, _) =>
            {
                slot.UltraRole = capturedURole;
                _settings.GetOrCreateSlotOverride(slot.Username).UltraRole = capturedURole;
                _settings.Save();
                RefreshUltraRoleAssignments();
                await PushConfigToAllOnlineSlotsAsync();
                LogForSlot(slot, $"[SKADI:Ultra] Ultra Role set to {capturedURole}.");
            };
            ultraRoleMenu.Items.Add(uRoleItem);
        }
        flyout.Items.Add(ultraRoleMenu);

        MenuItem classMenu = new()
        {
            Header = string.IsNullOrWhiteSpace(slot.CustomClass)
                ? "Equip Class"
                : $"Equip Class ({slot.CustomClass})"
        };
        MenuItem keepClassItem = new() { Header = "(Keep current / Bot)" };
        keepClassItem.Click += async (_, _) =>
        {
            slot.CustomClass = string.Empty;
            _settings.GetOrCreateSlotOverride(slot.Username).CustomClass = string.Empty;
            _settings.Save();
            if (slot.BackendConnected && slot.BackendPort > 0)
            {
                await SendSlotCommandAsync(slot, new { cmd = "rawTcpEquipClass", className = _settings.DefaultClassOverride ?? string.Empty });
                await PushConfigToSlotAsync(slot);
            }
        };
        classMenu.Items.Add(keepClassItem);
        classMenu.Items.Add(new Separator());
        foreach (string cls in CommonClassNames)
        {
            string className = cls;
            MenuItem clsItem = new() { Header = className };
            clsItem.Click += async (_, _) =>
            {
                slot.CustomClass = className;
                SkadiSlotOverride ov = _settings.GetOrCreateSlotOverride(slot.Username);
                ov.CustomClass = className;
                _settings.Save();
                if (slot.BackendConnected && slot.BackendPort > 0)
                {
                    string skillPreset = !string.IsNullOrWhiteSpace(ov.CustomSkillPreset) ? ov.CustomSkillPreset : _settings.DefaultSkillPreset;
                    await SendSlotCommandAsync(slot, new { cmd = "rawTcpEquipClass", className, skillPreset });
                    await PushConfigToSlotAsync(slot);
                    LogForSlot(slot, $"[Class] Override active -> equipping '{className}'...");
                }
            };
            classMenu.Items.Add(clsItem);
        }
        flyout.Items.Add(classMenu);

        string curSlotSkill = _settings.GetOrCreateSlotOverride(slot.Username).CustomSkillPreset;
        string effectiveSlotClass = !string.IsNullOrWhiteSpace(slot.CustomClass)
            ? slot.CustomClass
            : (!string.IsNullOrWhiteSpace(_settings.DefaultClassOverride) ? _settings.DefaultClassOverride : string.Empty);
        MenuItem skillMenu = new()
        {
            Header = string.IsNullOrWhiteSpace(curSlotSkill)
                ? "Skill Set (Auto)"
                : $"Skill Set ({curSlotSkill})"
        };
        foreach (string presetName in SkadiAuraSkillCatalog.GetSkillChoicesForClass(effectiveSlotClass))
        {
            string capturedPreset = presetName;
            MenuItem spItem = new() { Header = capturedPreset };
            spItem.Click += async (_, _) =>
            {
                string stored = capturedPreset.Equals(SkadiAuraSkillCatalog.PresetAuto, StringComparison.OrdinalIgnoreCase)
                    ? string.Empty
                    : capturedPreset;
                _settings.GetOrCreateSlotOverride(slot.Username).CustomSkillPreset = stored;
                _settings.Save();
                if (slot.BackendConnected)
                    await PushConfigToSlotAsync(slot);
                LogForSlot(slot, $"[Skill] Slot skill set -> '{capturedPreset}'.");
            };
            skillMenu.Items.Add(spItem);
        }
        flyout.Items.Add(skillMenu);

        MenuItem gotoItem = new() { Header = "Goto Leader now", IsEnabled = slot.BackendConnected };
        gotoItem.Click += async (_, _) =>
        {
            string leader = GetFollowTarget();
            if (string.IsNullOrWhiteSpace(leader))
            {
                AppendGlobalLog("[Follow] Select a Leader in Assist mode first.");
                return;
            }
            LogForSlot(slot, $"[Follow] /goto {leader}");
            await SendSlotCommandAsync(slot, new { cmd = "rawTcpGoto", player = leader });
        };
        flyout.Items.Add(gotoItem);

        MenuItem logItem = new() { Header = "View slot log" };
        logItem.Click += (_, _) =>
        {
            RosterListBox.SelectedItem = slot;
            _selectedSlot = slot;
            RefreshLogView(forceScrollToBottom: true);
        };
        flyout.Items.Add(logItem);

        flyout.Items.Add(new Separator());

        MenuItem removeItem = new() { Header = "Remove from squad" };
        removeItem.Click += (_, _) => RemoveSlot(slot);
        flyout.Items.Add(removeItem);

        flyout.ShowAt(anchor, showAtPointer: true);
    }

    private void ToggleSlotRun_Click(object? sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not RawTcpSlotItem slot)
            return;

        if (slot.IsRunning)
        {
            KillSlotBackend(slot);
        }
        else
        {
            bool shouldAutoStart = _settings.Mode == SkadiMode.Bot && !string.IsNullOrWhiteSpace(_loadedBotPath);
            bool configureFirst = shouldAutoStart && !_slots.Any(s => s.BackendConnected && s.BackendPort > 0);
            _ = StartSlotAsync(slot, autoStartScript: shouldAutoStart, configureOptionsFirst: configureFirst);
        }
    }

    public void LoadBotScriptFromHost(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return;

        Dispatcher.UIThread.Post(() =>
        {
            ApplyModeUi(SkadiMode.Bot, pushToBackends: true);
            ApplyLoadedBotPath(path, fromHost: true);
        });
    }

    public void SetSameRoomFromHost(bool enabled, int roomNumber)
    {
        _sameRoomEnabled = enabled;
        _sameRoomNumber = roomNumber;
        foreach (RawTcpSlotItem slot in _slots.Where(s => s.BackendPort > 0))
            _ = SendSlotCommandAsync(slot, new { cmd = "setSameRoom", enabled, roomNumber });
    }

    public async Task StartAllFromHostAsync(bool calledFromLauncherHost = false)
    {
        if (_slots.Count == 0)
            return;

        _startAllCts?.Cancel();
        _startAllCts?.Dispose();
        CancellationTokenSource cts = new();
        _startAllCts = cts;
        CancellationToken startCt = cts.Token;

        bool configuredPreStart = calledFromLauncherHost
            && !string.IsNullOrWhiteSpace(_loadedBotPath)
            && ScriptConfigAlreadyExists(_loadedBotPath);
        if (!configuredPreStart && _settings.Mode == SkadiMode.Bot &&
            !string.IsNullOrWhiteSpace(_loadedBotPath) && File.Exists(_loadedBotPath) &&
            _slots.Any(s => s.BackendConnected && s.BackendPort > 0))
        {
            await EnsureSharedScriptOptionsAsync(_loadedBotPath, forceDialog: false);
            configuredPreStart = true;
        }

        bool shouldAutoStartBot = _settings.Mode == SkadiMode.Bot && !string.IsNullOrWhiteSpace(_loadedBotPath);
        List<RawTcpSlotItem> list = _slots.ToList();
        try
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (startCt.IsCancellationRequested)
                    break;

                RawTcpSlotItem slot = list[i];
                if (!slot.IsRunning)
                {
                    bool configureOnThisFirstSlot = !configuredPreStart && shouldAutoStartBot && i == 0
                        && !ScriptConfigAlreadyExists(_loadedBotPath);
                    if (configureOnThisFirstSlot)
                        configuredPreStart = true;

                    TaskCompletionSource<bool>? firstSlotConfigDone = configureOnThisFirstSlot
                        ? new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                        : null;

                    _ = StartSlotAsync(slot, autoStartScript: shouldAutoStartBot, configureOptionsFirst: configureOnThisFirstSlot, onConfigReady: firstSlotConfigDone);
                    if (firstSlotConfigDone is not null)
                    {
                        await Task.WhenAny(firstSlotConfigDone.Task, Task.Delay(35_000, startCt));
                    }
                    else if (i < list.Count - 1)
                    {
                        await Task.Delay(1800, startCt);
                    }
                }
                else if (slot.BackendConnected)
                {
                    if (shouldAutoStartBot && !string.IsNullOrWhiteSpace(_loadedBotPath))
                    {
                        await SendSlotCommandAsync(slot, new { cmd = "skadiSetMode", mode = "Bot" });
                        _ = LoadAndStartScriptOnSlotAsync(slot, _loadedBotPath);
                    }
                    else
                    {
                        await PushConfigToSlotAsync(slot);
                        if (_settings.Mode == SkadiMode.Assist)
                            await SendSlotCommandAsync(slot, new { cmd = "skadiResumeAssist" });
                    }
                    if (i < list.Count - 1)
                        await Task.Delay(500, startCt);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    public void StopAllFromHost()
    {
        _startAllCts?.Cancel();
        Dispatcher.UIThread.Post(() =>
        {
            foreach (RawTcpSlotItem slot in _slots)
            {
                if (slot.BackendPort > 0 && slot.BackendConnected)
                {
                    _ = SendSlotCommandAsync(slot, new { cmd = "stopScript" });
                    if (_settings.Mode == SkadiMode.Assist)
                        _ = SendSlotCommandAsync(slot, new { cmd = "skadiPauseAssist" });
                    LogForSlot(slot, "[SKADI] Stopped (TCP stays online).");
                }
            }
        });
    }

    private async void PrimaryRun_Click(object? sender, RoutedEventArgs e)
    {
        if (_slots.Any(s => s.IsRunning))
        {
            ShutdownAllBackends();
            return;
        }

        if (_slots.Count == 0)
        {
            if (AccountPickerCombo.SelectedItem is AccountChoice choice)
            {
                TryAddSlot(choice.Username, choice.Password, choice.Username);
            }
            else
            {
                SetAddDrawerExpanded(true);
                return;
            }
        }

        await StartAllFromHostAsync(calledFromLauncherHost: false);
    }

    private void ShutdownAllBackends()
    {
        _startAllCts?.Cancel();
        foreach (RawTcpSlotItem slot in _slots)
            KillSlotBackend(slot);
    }

    private void KillSlotBackend(RawTcpSlotItem slot, bool preserveErrorState = false)
    {
        slot.RunCts?.Cancel();
        int port = slot.BackendPort;
        string ipcToken = slot.IpcToken;
        Process? proc = slot.BackendProcess;

        slot.BackendProcess = null;
        slot.BackendPort = 0;
        slot.IpcToken = string.Empty;
#if !IS_WINDOWS
        slot.RpcClient.Port = 0;
        slot.RpcClient.AuthToken = null;
#endif
        slot.BackendConnected = false;
        slot.ScriptRunning = false;
        slot.AssistActive = false;
        slot.IsRunning = false;
        if (!preserveErrorState)
            slot.SetState("idle", "Stopped");
        UpdateSquadCounters();

        if (port > 0 || proc is not null)
        {
            _ = Task.Run(async () =>
            {
                if (port > 0)
                {
                    try { await SendBackendCommandAsync(port, new { cmd = "shutdown" }, timeoutMs: 400, authToken: ipcToken).ConfigureAwait(false); } catch { }
                    await Task.Delay(250).ConfigureAwait(false);
                }
                try
                {
                    if (proc is { HasExited: false })
                        proc.Kill(entireProcessTree: true);
                }
                catch { }
                try { proc?.Dispose(); } catch { }
            });
        }
    }

    private SkadiAssistConfigPayload BuildSlotPayload(RawTcpSlotItem slot)
    {
        Dictionary<string, SkadiUltraRole> ultraMap = RefreshUltraRoleAssignments();
        SkadiSlotOverride ov = _settings.GetOrCreateSlotOverride(slot.Username);
        string effectiveClass = !string.IsNullOrWhiteSpace(slot.CustomClass)
            ? slot.CustomClass
            : (!string.IsNullOrWhiteSpace(ov.CustomClass) ? ov.CustomClass : _settings.DefaultClassOverride);
        string effectiveSkill = !string.IsNullOrWhiteSpace(ov.CustomSkillPreset)
            ? ov.CustomSkillPreset
            : _settings.DefaultSkillPreset;
        string leader = GetFollowTarget();
        bool leaderIsInSkadiSquad = !string.IsNullOrWhiteSpace(leader)
            && _slots.Any(s => string.Equals(s.Username, leader, StringComparison.OrdinalIgnoreCase));

        string effectiveLeader = (_settings.AssistPreset == SkadiAssistPreset.Ultra && leaderIsInSkadiSquad)
            ? string.Empty
            : leader;

        string leaderFullMap = !string.IsNullOrWhiteSpace(effectiveLeader)
            ? (_leaderMapProvider?.Invoke(effectiveLeader) ?? string.Empty)
            : string.Empty;
        string leaderClass = !string.IsNullOrWhiteSpace(effectiveLeader)
            ? (_leaderClassProvider?.Invoke(effectiveLeader) ?? string.Empty)
            : string.Empty;
        SkadiUltraRole assignedUltraRole = ultraMap.TryGetValue(slot.Username, out SkadiUltraRole resolvedRole)
            ? resolvedRole
            : (slot.UltraRole != SkadiUltraRole.Auto ? slot.UltraRole : _settings.Ultra.DefaultRole);
        int squadIndex = Math.Max(0, _slots.IndexOf(slot));

        return new SkadiAssistConfigPayload
        {
            Mode = _settings.Mode,
            Server = ResolveTargetServerName(out _, out _),
            Leader = effectiveLeader,
            LeaderFullMap = leaderFullMap,
            LeaderClass = leaderClass,
            Preset = _settings.AssistPreset,
            SlotRole = slot.SlotRole,
            AssignedUltraRole = assignedUltraRole,
            SquadIndex = squadIndex,
            SquadCount = Math.Max(1, _slots.Count),
            CustomClass = effectiveClass,
            CustomSkillPreset = effectiveSkill,
            Follow = _settings.Follow,
            Maid = _settings.Maid,
            LootQuest = _settings.LootQuest,
            Ultra = BuildEffectiveUltraSettings()
        };
    }

    private async Task PushConfigToSlotAsync(RawTcpSlotItem slot)
    {
        if (slot.BackendPort <= 0 || !slot.BackendConnected)
            return;

        SkadiAssistConfigPayload payload = BuildSlotPayload(slot);
        await SendSlotCommandAsync(slot, new { cmd = "skadiUpdateAssistConfig", config = payload });
    }

    private async Task PushConfigToAllOnlineSlotsAsync()
    {
        foreach (RawTcpSlotItem slot in _slots.Where(s => s.BackendConnected && s.BackendPort > 0).ToArray())
            await PushConfigToSlotAsync(slot);
    }

    private string _lastForwardedLeaderMapKey = string.Empty;
    private string _lastForwardedLeaderClass = string.Empty;

    public void ForwardLeaderMap(string leaderUsername, string fullMap, string cell = "", string pad = "", string leaderClass = "")
    {
        if (string.IsNullOrWhiteSpace(leaderUsername) || (string.IsNullOrWhiteSpace(fullMap) && string.IsNullOrWhiteSpace(leaderClass)))
            return;
        if (_settings.Mode != SkadiMode.Assist)
            return;

        string configuredLeader = GetFollowTarget();
        if (string.IsNullOrWhiteSpace(configuredLeader) ||
            !string.Equals(configuredLeader, leaderUsername.Trim(), StringComparison.OrdinalIgnoreCase))
            return;

        RawTcpSlotItem[] onlineSlots = _slots
            .Where(s => s.BackendConnected && s.BackendPort > 0 && !s.ScriptRunning)
            .ToArray();
        if (onlineSlots.Length == 0)
            return;

        string trimmedClass = (leaderClass ?? string.Empty).Trim();
        string key = $"{leaderUsername.Trim()}|{fullMap.Trim()}|{cell.Trim()}|{trimmedClass}";
        if (string.Equals(_lastForwardedLeaderMapKey, key, StringComparison.OrdinalIgnoreCase))
            return;
        _lastForwardedLeaderMapKey = key;

        bool classChanged = !string.IsNullOrWhiteSpace(trimmedClass) &&
            !string.Equals(_lastForwardedLeaderClass, trimmedClass, StringComparison.OrdinalIgnoreCase);
        if (classChanged)
            _lastForwardedLeaderClass = trimmedClass;

        if (classChanged && _settings.AssistPreset == SkadiAssistPreset.Ultra)
        {
            Dispatcher.UIThread.Post(() =>
            {
                RefreshUltraRoleAssignments();
                _ = PushConfigToAllOnlineSlotsAsync();
            });
        }

        _ = Task.Run(async () =>
        {
            foreach (RawTcpSlotItem slot in onlineSlots)
            {
                await SendSlotCommandAsync(
                    slot,
                    new
                    {
                        cmd = "skadiUpdateLeaderMap",
                        leader = leaderUsername.Trim(),
                        fullMap = fullMap.Trim(),
                        cell = cell.Trim(),
                        pad = pad.Trim(),
                        leaderClass = trimmedClass
                    },
                    timeoutMs: 1200).ConfigureAwait(false);
            }
        });
    }

    public void ForwardLeaderQuestEvents(string leaderUsername, IReadOnlyList<(string Action, int QuestId)> events)
    {
        if (events is null || events.Count == 0 || string.IsNullOrWhiteSpace(leaderUsername))
            return;
        if (_settings.Mode != SkadiMode.Assist || !_settings.LootQuest.QuestSync)
            return;

        string configuredLeader = GetFollowTarget();
        if (string.IsNullOrWhiteSpace(configuredLeader) ||
            !string.Equals(configuredLeader, leaderUsername.Trim(), StringComparison.OrdinalIgnoreCase))
            return;

        RawTcpSlotItem[] onlineSlots = _slots
            .Where(s => s.BackendConnected && s.BackendPort > 0 &&
                        !string.Equals(s.Username, leaderUsername.Trim(), StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (onlineSlots.Length == 0)
            return;

        foreach (var (action, questId) in events)
        {
            foreach (RawTcpSlotItem slot in onlineSlots)
            {
                _ = SendSlotCommandAsync(slot, new { cmd = "skadiSyncQuest", action, questId }, timeoutMs: 4000);
            }
        }
    }

    private static bool ScriptConfigAlreadyExists(string? scriptPath)
    {
        if (string.IsNullOrWhiteSpace(scriptPath))
            return false;
        try
        {
            string baseName = Path.GetFileNameWithoutExtension(scriptPath);
            if (string.IsNullOrWhiteSpace(baseName))
                return false;
            string cfgPath = Path.Combine(ClientFileSources.SkuaOptionsDIR, $"{baseName}.cfg");
            return File.Exists(cfgPath);
        }
        catch
        {
            return false;
        }
    }

    private async Task StartSlotAsync(RawTcpSlotItem slot, bool autoStartScript, bool configureOptionsFirst = false, TaskCompletionSource<bool>? onConfigReady = null)
    {
        if (slot.IsRunning)
            return;

        HashSet<string> onlineInLauncher = GetOnlineLauncherAccounts();
        if (onlineInLauncher.Contains(slot.Username) ||
            (!string.IsNullOrWhiteSpace(slot.DisplayName) && onlineInLauncher.Contains(slot.DisplayName)))
        {
            LogForSlot(slot, "[SKADI] Blocked: account is currently online in Launcher.");
            slot.SetState("error", "In Launcher");
            return;
        }

        string server = ResolveTargetServerName(out bool autoServer, out bool usedFallback);
        if (autoServer)
        {
            LogForSlot(slot, usedFallback
                ? $"[Server] Auto: no Launcher tab logged in yet — using fallback '{server}'."
                : $"[Server] Auto: detected Launcher server '{server}'.");
        }
        bool isUltraMode = _settings.Mode == SkadiMode.Assist && _settings.AssistPreset == SkadiAssistPreset.Ultra;
        string? classToEquip = isUltraMode
            ? null
            : (!string.IsNullOrWhiteSpace(slot.CustomClass)
                ? slot.CustomClass
                : (!string.IsNullOrWhiteSpace(_settings.DefaultClassOverride) ? _settings.DefaultClassOverride : null));
        SkadiSlotOverride slotOv = _settings.GetOrCreateSlotOverride(slot.Username);
        string effectiveSkillPreset = !string.IsNullOrWhiteSpace(slotOv.CustomSkillPreset)
            ? slotOv.CustomSkillPreset
            : _settings.DefaultSkillPreset;
        int port = AllocateFreePort();
        string ipcToken = HostSupportsIpcAuth
            ? Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32))
            : string.Empty;
        if (!string.IsNullOrEmpty(ipcToken))
            Skua.Core.Utils.CredentialRedactor.RegisterSecret(ipcToken);
        bool unexpectedExit = false;

        slot.RunCts = new CancellationTokenSource();
        CancellationToken ct = slot.RunCts.Token;
        slot.IsRunning = true;
        slot.BackendPort = port;
        slot.IpcToken = ipcToken;
#if !IS_WINDOWS
        slot.RpcClient.Port = port;
        slot.RpcClient.AuthToken = ipcToken;
#endif
        slot.BackendConnected = false;
        slot.SetState("connecting", "Starting");
        UpdateSquadCounters();

        try
        {
            string exePath = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName ?? "MacSkua";
            ProcessStartInfo psi = new()
            {
                FileName = exePath,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(exePath) ?? AppContext.BaseDirectory
            };
            if (string.Equals(Path.GetFileNameWithoutExtension(exePath), "dotnet", StringComparison.OrdinalIgnoreCase))
                psi.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "MacSkua.dll"));
            psi.ArgumentList.Add("--mac-tab");
            psi.ArgumentList.Add("--raw-tcp");
            psi.ArgumentList.Add("--tab-ctrl-port");
            psi.ArgumentList.Add(port.ToString(System.Globalization.CultureInfo.InvariantCulture));
            psi.ArgumentList.Add("--host-pid");
            psi.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            psi.Environment["DOTNET_GCConserveMemory"] = "5";
            if (!string.IsNullOrEmpty(ipcToken))
                psi.Environment["MACSKUA_TAB_IPC_TOKEN"] = ipcToken;

            Process? proc = Process.Start(psi);
            if (proc is null)
            {
                slot.SetState("error", "Spawn failed");
                slot.IsRunning = false;
                return;
            }
            slot.BackendProcess = proc;
            LogForSlot(slot, $"Starting SKADI Raw TCP engine (PID={proc.Id}, full Skua.Core, 0% GPU) on {server}...");

            bool ready = false;
            DateTimeOffset readyDeadline = DateTimeOffset.UtcNow.AddSeconds(15);
            while (!ct.IsCancellationRequested && !proc.HasExited && DateTimeOffset.UtcNow < readyDeadline)
            {
                string? statusResp = await SendSlotCommandAsync(slot, new { cmd = "getStatus", lite = true }, timeoutMs: 1000);
                if (!string.IsNullOrWhiteSpace(statusResp))
                {
                    ready = true;
                    break;
                }
                await Task.Delay(200, ct);
            }

            if (!ready || ct.IsCancellationRequested)
            {
                LogForSlot(slot, "[Error] SKADI backend did not respond.");
                KillSlotBackend(slot);
                return;
            }

            if (_sameRoomEnabled && _sameRoomNumber > 0)
                await SendSlotCommandAsync(slot, new { cmd = "setSameRoom", enabled = true, roomNumber = _sameRoomNumber });

            slot.SetState("connecting", "Logging in");
            bool connOk = false;
            string connMsg = "No response";
            string connClass = string.Empty;
            for (int loginAttempt = 1; loginAttempt <= 2 && !ct.IsCancellationRequested; loginAttempt++)
            {
                string? connResp = await SendSlotCommandAsync(slot, new
                {
                    cmd = "rawTcpConnect",
                    username = slot.Username,
                    password = slot.Password,
                    server
                }, timeoutMs: 45_000);

                connOk = false;
                connMsg = "No response";
                connClass = string.Empty;
                if (!string.IsNullOrWhiteSpace(connResp))
                {
                    using JsonDocument doc = JsonDocument.Parse(connResp);
                    connOk = doc.RootElement.TryGetProperty("ok", out var okEl) && okEl.GetBoolean();
                    connMsg = doc.RootElement.TryGetProperty("message", out var mEl) ? (mEl.GetString() ?? "") : "";
                    connClass = doc.RootElement.TryGetProperty("className", out var clEl) ? (clEl.GetString() ?? "") : "";
                }

                if (connOk)
                    break;

                bool retryable = connMsg.Contains("throttled", StringComparison.OrdinalIgnoreCase)
                    || connMsg.Contains("timed out", StringComparison.OrdinalIgnoreCase)
                    || connMsg.Contains("inventory", StringComparison.OrdinalIgnoreCase)
                    || connMsg.Contains("No response", StringComparison.OrdinalIgnoreCase);

                if (retryable && loginAttempt < 2)
                {
                    LogForSlot(slot, $"[Init] Attempt {loginAttempt} incomplete ({connMsg}) — retrying in 2.5s...");
                    await Task.Delay(2500, ct);
                    continue;
                }
                break;
            }

            if (!connOk)
            {
                LogForSlot(slot, $"[Error] Login failed: {connMsg}");
                slot.SetState("error", "Login failed");
                KillSlotBackend(slot);
                return;
            }

            slot.BackendConnected = true;
            slot.LastLoggedIn = true;
            slot.ConnectedUtc = DateTime.UtcNow;
            slot.DeathCount = 0;
            slot.DisconnectCount = 0;
            if (!string.IsNullOrWhiteSpace(connClass))
                slot.ActiveClassName = connClass;
            _lastForwardedLeaderMapKey = string.Empty;
            slot.SetState("online", "Online (RawTCP)");
            RecordSlotTelemetryEvent(slot.Username, "Reconnect", $"Connected on {server} (Raw TCP)");
            LogForSlot(slot, $"Connected on {server} (full Skua.Core engine ready).");

            if (!string.IsNullOrWhiteSpace(classToEquip))
                await SendSlotCommandAsync(slot, new { cmd = "rawTcpEquipClass", className = classToEquip, skillPreset = effectiveSkillPreset });

            await PushConfigToSlotAsync(slot);

            if (autoStartScript && _settings.Mode == SkadiMode.Bot &&
                !string.IsNullOrWhiteSpace(_loadedBotPath) && File.Exists(_loadedBotPath))
            {
                if (configureOptionsFirst)
                {
                    await SendSlotCommandAsync(slot, new { cmd = "configureScriptIfNeeded", path = _loadedBotPath, force = false }, timeoutMs: 300_000);
                    onConfigReady?.TrySetResult(true);
                }

                await LoadAndStartScriptOnSlotAsync(slot, _loadedBotPath);
            }
            else
            {
                onConfigReady?.TrySetResult(true);
            }

            while (!ct.IsCancellationRequested && !proc.HasExited && slot.BackendPort == port)
            {
                await PollSlotStatusAndLogsAsync(slot);
                await Task.Delay(1500, ct);
            }

            if (!ct.IsCancellationRequested && proc.HasExited && slot.BackendPort == port)
            {
                int exitCode = -1;
                try { exitCode = proc.ExitCode; } catch { }
                unexpectedExit = true;
                LogForSlot(slot, $"[Error] Backend exited unexpectedly (code={exitCode}).");
                slot.SetState("error", "Exited");
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            unexpectedExit = true;
            LogForSlot(slot, $"[Error] {ex.Message}");
            slot.SetState("error", "Error");
        }
        finally
        {
            onConfigReady?.TrySetResult(false);
            if (slot.IsRunning)
                KillSlotBackend(slot, preserveErrorState: unexpectedExit);
        }
    }

    private static bool IsBackendCommandOk(string? respJson, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(respJson))
        {
            error = "no response from backend";
            return false;
        }
        try
        {
            using JsonDocument doc = JsonDocument.Parse(respJson);
            JsonElement root = doc.RootElement;
            if (root.TryGetProperty("ok", out var okEl) && okEl.ValueKind == JsonValueKind.True)
                return true;
            if (root.TryGetProperty("error", out var errEl))
                error = errEl.GetString();
            error ??= "command rejected";
            return false;
        }
        catch
        {
            error = "invalid backend response";
            return false;
        }
    }

    private async Task LoadAndStartScriptOnSlotAsync(RawTcpSlotItem slot, string scriptPath)
    {
        if (slot.BackendPort <= 0 || !slot.BackendConnected)
            return;

        if (_sameRoomEnabled && _sameRoomNumber > 0)
            await SendSlotCommandAsync(slot, new { cmd = "setSameRoom", enabled = true, roomNumber = _sameRoomNumber });

        if (slot.ScriptRunning)
        {
            await SendSlotCommandAsync(slot, new { cmd = "stopScript" }, timeoutMs: 6_000);
            await Task.Delay(200);
        }

        string? loadResp = await SendSlotCommandAsync(slot, new { cmd = "loadScript", path = scriptPath }, timeoutMs: 10_000);
        if (!IsBackendCommandOk(loadResp, out string? loadErr))
        {
            LogForSlot(slot, $"[Bot] Failed to load {Path.GetFileName(scriptPath)}: {loadErr}");
            return;
        }

        await Task.Delay(250);
        string? startResp = await SendSlotCommandAsync(slot, new { cmd = "startScript", silentConfig = true }, timeoutMs: 10_000);
        if (!IsBackendCommandOk(startResp, out string? startErr))
        {
            LogForSlot(slot, $"[Bot] Failed to start {Path.GetFileName(scriptPath)}: {startErr}");
            return;
        }

        LogForSlot(slot, $"[Bot] Running real Skua script: {Path.GetFileName(scriptPath)}");
    }

    private async Task PollSlotStatusAndLogsAsync(RawTcpSlotItem slot)
    {
        string? statusJson = await SendSlotCommandAsync(slot, new { cmd = "getStatus" }, timeoutMs: 2000);
        if (!string.IsNullOrWhiteSpace(statusJson))
        {
            try
            {
                using JsonDocument doc = JsonDocument.Parse(statusJson);
                JsonElement r = doc.RootElement;
                string fullMap = r.TryGetProperty("fullMap", out var fm) ? (fm.GetString() ?? "") : "";
                string map = r.TryGetProperty("map", out var m) ? (m.GetString() ?? "") : "";
                string cell = r.TryGetProperty("cell", out var ce) ? (ce.GetString() ?? "") : "";
                string pad = r.TryGetProperty("pad", out var pa) ? (pa.GetString() ?? "") : "";
                int hp = r.TryGetProperty("hp", out var h) ? h.GetInt32() : 0;
                int maxHp = r.TryGetProperty("maxHp", out var mh) ? mh.GetInt32() : 0;
                bool running = r.TryGetProperty("scriptRunning", out var sr) && sr.GetBoolean();
                string scriptName = r.TryGetProperty("scriptName", out var sn) ? (sn.GetString() ?? "") : "";
                bool assistRunning = r.TryGetProperty("assistRunning", out var ar) && ar.GetBoolean();
                bool loggedIn = !r.TryGetProperty("loggedIn", out var li) || li.GetBoolean();
                string cls = r.TryGetProperty("className", out var cl) ? (cl.GetString() ?? "") : "";
                string ultraPhase = r.TryGetProperty("ultraPhase", out var up) ? (up.GetString() ?? "") : "";
                string ultraBossName = r.TryGetProperty("ultraBossName", out var ubn) ? (ubn.GetString() ?? "") : "";
                int ultraBossHp = r.TryGetProperty("ultraBossHp", out var ubh) ? ubh.GetInt32() : 0;
                int ultraBossMaxHp = r.TryGetProperty("ultraBossMaxHp", out var ubm) ? ubm.GetInt32() : 0;
                List<(string Name, int Hp, int MaxHp)>? ultraAdds = null;
                if (r.TryGetProperty("ultraAdds", out var uae) && uae.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement addEl in uae.EnumerateArray())
                    {
                        string aName = addEl.TryGetProperty("name", out var an) ? (an.GetString() ?? "") : "";
                        int aHp = addEl.TryGetProperty("hp", out var ah) ? ah.GetInt32() : 0;
                        int aMax = addEl.TryGetProperty("maxHp", out var am) ? am.GetInt32() : 0;
                        if (!string.IsNullOrWhiteSpace(aName) && aMax > 0)
                        {
                            ultraAdds ??= new List<(string, int, int)>(3);
                            ultraAdds.Add((aName, aHp, aMax));
                        }
                    }
                }
                double gcMb = r.TryGetProperty("gcMb", out var gc) ? gc.GetDouble() : 0;

                if (r.TryGetProperty("questEvents", out var qeEl) && qeEl.ValueKind == JsonValueKind.Array)
                {
                    List<(string Action, int QuestId)>? drainedQuests = null;
                    foreach (JsonElement qev in qeEl.EnumerateArray())
                    {
                        string qAct = qev.TryGetProperty("action", out var qa) ? (qa.GetString() ?? "") : "";
                        int qId = 0;
                        if (qev.TryGetProperty("id", out var idEl) && idEl.TryGetInt32(out int parsedId))
                            qId = parsedId;
                        else if (qev.TryGetProperty("questId", out var qi) && qi.TryGetInt32(out int parsedQid))
                            qId = parsedQid;
                        if (!string.IsNullOrWhiteSpace(qAct) && qId > 0)
                        {
                            RecordSlotTelemetryEvent(slot.Username, "Quest", $"{qAct} quest #{qId}");
                            drainedQuests ??= new List<(string Action, int QuestId)>();
                            drainedQuests.Add((qAct, qId));
                        }
                    }

                    if (drainedQuests is { Count: > 0 })
                        ForwardLeaderQuestEvents(slot.Username, drainedQuests);
                }

                if (!string.IsNullOrWhiteSpace(fullMap))
                    ForwardLeaderMap(slot.Username, fullMap, cell, pad, cls);

                Dispatcher.UIThread.Post(() =>
                {
                    int prevHp = slot.Hp;
                    int prevMaxHp = slot.MaxHp;
                    bool prevLoggedIn = slot.LastLoggedIn;
                    bool prevScriptRunning = slot.ScriptRunning;

                    slot.MapText = !string.IsNullOrWhiteSpace(fullMap) ? fullMap : (!string.IsNullOrWhiteSpace(map) ? map : "-");
                    slot.Cell = cell;
                    slot.Hp = hp;
                    slot.MaxHp = maxHp;
                    slot.HpText = maxHp > 0 ? $"{hp}/{maxHp}" : "-";
                    slot.ScriptRunning = running;
                    if (!string.IsNullOrWhiteSpace(scriptName))
                        slot.ScriptName = scriptName;
                    else if (!running)
                        slot.ScriptName = string.Empty;
                    slot.AssistActive = assistRunning;
                    slot.LastLoggedIn = loggedIn;

                    if (prevMaxHp > 0 && prevHp > 0 && maxHp > 0 && hp == 0)
                    {
                        slot.DeathCount++;
                        RecordSlotTelemetryEvent(slot.Username, "Death", $"Died in {slot.MapText} ({cell})");
                    }
                    if (prevLoggedIn && !loggedIn)
                    {
                        slot.DisconnectCount++;
                        RecordSlotTelemetryEvent(slot.Username, "Disconnect", "Connection lost (relogging)");
                    }
                    else if (!prevLoggedIn && loggedIn && slot.ConnectedUtc != DateTime.MinValue)
                    {
                        RecordSlotTelemetryEvent(slot.Username, "Reconnect", $"Reconnected in {slot.MapText}");
                    }
                    if (!prevScriptRunning && running)
                    {
                        string sLabel = string.IsNullOrWhiteSpace(slot.ScriptName) ? "script" : slot.ScriptName;
                        RecordSlotTelemetryEvent(slot.Username, "Script", $"Started {sLabel}");
                    }
                    else if (prevScriptRunning && !running)
                    {
                        RecordSlotTelemetryEvent(slot.Username, "Script", "Script stopped");
                    }

                    bool classChanged = !string.IsNullOrWhiteSpace(cls) &&
                        !string.Equals(slot.ActiveClassName, cls, StringComparison.OrdinalIgnoreCase);
                    if (!string.IsNullOrWhiteSpace(cls))
                        slot.ActiveClassName = cls;
                    if (classChanged && _settings.Mode == SkadiMode.Assist && _settings.AssistPreset == SkadiAssistPreset.Ultra)
                        RefreshUltraRoleAssignments();
                    slot.GcMb = gcMb;
                    if (!loggedIn)
                    {
                        slot.AssistLabel = "Relogging";
                        slot.SetState("connecting", "Relogging");
                    }
                    else if (running)
                    {
                        slot.AssistLabel = string.Empty;
                        slot.SetState("running", "Running Bot");
                    }
                    else if (assistRunning)
                    {
                        string assistLabel = _settings.AssistPreset == SkadiAssistPreset.Ultra &&
                            !string.IsNullOrWhiteSpace(ultraPhase) &&
                            !ultraPhase.Equals("Idle", StringComparison.OrdinalIgnoreCase)
                            ? $"Ultra · {ultraPhase}"
                            : $"Assist ({_settings.AssistPreset})";
                        slot.AssistLabel = assistLabel;
                        slot.SetState("assist", assistLabel);
                    }
                    else
                    {
                        slot.AssistLabel = string.Empty;
                        slot.SetState("online", "Online (TCP)");
                    }

                    double totalGc = _slots.Where(s => s.IsRunning).Sum(s => s.GcMb);
                    HostTelemetryText.Text = $"TCP · {totalGc:F0} MB";
                    UpdateUltraBossHpUi(ultraBossName, ultraBossHp, ultraBossMaxHp, ultraAdds);
                    UpdateBotProgressSummary();
                });
            }
            catch { }
        }

        string? logJson = await SendSlotCommandAsync(slot, new { cmd = "rawTcpDrainLogs" }, timeoutMs: 2000);
        if (!string.IsNullOrWhiteSpace(logJson))
        {
            try
            {
                using JsonDocument doc = JsonDocument.Parse(logJson);
                if (doc.RootElement.TryGetProperty("lines", out var linesEl) && linesEl.ValueKind == JsonValueKind.Array)
                {
                    List<string> batch = new();
                    foreach (JsonElement item in linesEl.EnumerateArray())
                    {
                        string? line = item.GetString();
                        if (!string.IsNullOrWhiteSpace(line))
                            batch.Add(line);
                    }
                    if (batch.Count > 0)
                    {
                        Dispatcher.UIThread.Post(() =>
                        {
                            foreach (string line in batch)
                                LogForSlot(slot, line);
                        });
                    }
                }
            }
            catch { }
        }
    }

    private static string FormatCompactHp(int value)
    {
        if (value >= 1_000_000)
            return $"{value / 1_000_000.0:0.00}M";
        if (value >= 1_000)
            return $"{value / 1_000.0:0.0}k";
        return value.ToString();
    }

    private void UpdateUltraBossHpUi(
        string bossName,
        int bossHp,
        int bossMaxHp,
        IReadOnlyList<(string Name, int Hp, int MaxHp)>? adds)
    {
        if (UltraBossHpPanel is null)
            return;

        bool isUltra = _settings.Mode == SkadiMode.Assist && _settings.AssistPreset == SkadiAssistPreset.Ultra;
        if (!isUltra)
        {
            UltraBossHpPanel.IsVisible = false;
            return;
        }

        if (bossMaxHp > 0)
        {
            double pct = Math.Clamp(bossHp * 100.0 / bossMaxHp, 0.0, 100.0);
            UltraBossHpPanel.IsVisible = true;
            if (UltraBossNameText is not null)
                UltraBossNameText.Text = string.IsNullOrWhiteSpace(bossName) ? _settings.Ultra.Boss.ToString() : bossName;
            if (UltraBossPctText is not null)
                UltraBossPctText.Text = $"{(int)Math.Round(pct)}%";
            if (UltraBossHpBar is not null)
                UltraBossHpBar.Value = pct;
            if (UltraBossHpDetailText is not null)
                UltraBossHpDetailText.Text = $"{FormatCompactHp(Math.Max(0, bossHp))} / {FormatCompactHp(bossMaxHp)} HP";

            UpdateUltraAddRow(UltraAdd0Panel, UltraAdd0NameText, UltraAdd0PctText, UltraAdd0HpBar, adds is { Count: > 0 } ? adds[0] : null);
            UpdateUltraAddRow(UltraAdd1Panel, UltraAdd1NameText, UltraAdd1PctText, UltraAdd1HpBar, adds is { Count: > 1 } ? adds[1] : null);
            UpdateUltraAddRow(UltraAdd2Panel, UltraAdd2NameText, UltraAdd2PctText, UltraAdd2HpBar, adds is { Count: > 2 } ? adds[2] : null);
        }
        else if (!_slots.Any(s => s.IsRunning))
        {
            UltraBossHpPanel.IsVisible = false;
        }
    }

    private static void UpdateUltraAddRow(
        StackPanel? panel,
        TextBlock? nameText,
        TextBlock? pctText,
        ProgressBar? hpBar,
        (string Name, int Hp, int MaxHp)? add)
    {
        if (panel is null)
            return;
        if (add is null || add.Value.MaxHp <= 0)
        {
            panel.IsVisible = false;
            return;
        }

        double pct = Math.Clamp(add.Value.Hp * 100.0 / add.Value.MaxHp, 0.0, 100.0);
        panel.IsVisible = true;
        if (nameText is not null)
            nameText.Text = add.Value.Name;
        if (pctText is not null)
            pctText.Text = add.Value.Hp > 0 ? $"{FormatCompactHp(add.Value.Hp)} ({(int)Math.Round(pct)}%)" : "DEAD";
        if (hpBar is not null)
            hpBar.Value = pct;
    }

    private async void LoadBot_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            IStorageProvider? storage = TopLevel.GetTopLevel(LeftDockPanel)?.StorageProvider ?? StorageProvider;
            if (storage is null)
                return;

            IStorageFolder? startFolder = Directory.Exists(_scriptsDir)
                ? await storage.TryGetFolderFromPathAsync(_scriptsDir)
                : null;

            IReadOnlyList<IStorageFile> files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Select Bot Script (.cs / .gbot)",
                AllowMultiple = false,
                SuggestedStartLocation = startFolder,
                FileTypeFilter = OperatingSystem.IsMacOS()
                    ? null
                    :
                    [
                        new FilePickerFileType("Skua & Grimoire Bots") { Patterns = ["*.cs", "*.gbot"] },
                        FilePickerFileTypes.All
                    ]
            });

            if (files.Count == 0)
                return;

            string? path = files[0].TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                return;

            ApplyModeUi(SkadiMode.Bot, pushToBackends: true);
            ApplyLoadedBotPath(path, fromHost: false);
        }
        catch (Exception ex)
        {
            AppendGlobalLog($"[Bot] Load error: {ex.Message}");
        }
    }

    private async void RunBot_Click(object? sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_loadedBotPath) || !File.Exists(_loadedBotPath))
            return;

        ApplyModeUi(SkadiMode.Bot, pushToBackends: false);
        if (_slots.Count == 0)
        {
            SetAddDrawerExpanded(true);
            return;
        }

        await StartAllFromHostAsync(calledFromLauncherHost: false);
    }

    private void ApplyLoadedBotPath(string path, bool fromHost)
    {
        bool isGbot = path.EndsWith(".gbot", StringComparison.OrdinalIgnoreCase);
        _loadedBotPath = path;
        LoadedBotText.Text = Path.GetFileName(path);
        ClearBotButton.IsVisible = true;
        ScriptOptionsButton.IsEnabled = !isGbot;
        string src = fromHost ? "Host Load All" : "SKADI";
        string engineDesc = isGbot ? "Gbot JSON engine, 0 Roslyn" : "Real Skua C# engine";
        AppendGlobalLog($"[Bot:{src}] Loaded {Path.GetFileName(path)} ({engineDesc})");
        foreach (RawTcpSlotItem slot in _slots.Where(s => s.BackendConnected && s.BackendPort > 0))
            _ = SendSlotCommandAsync(slot, new { cmd = "loadScript", path });
        UpdateSquadCounters();
    }

    private void ClearBot_Click(object? sender, RoutedEventArgs e)
    {
        _loadedBotPath = null;
        LoadedBotText.Text = "No script loaded";
        ClearBotButton.IsVisible = false;
        ScriptOptionsButton.IsEnabled = false;
        UpdateSquadCounters();
    }

    private async void ScriptOptions_Click(object? sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_loadedBotPath) || !File.Exists(_loadedBotPath))
            return;

        await EnsureSharedScriptOptionsAsync(_loadedBotPath, forceDialog: true);
    }

    private async Task EnsureSharedScriptOptionsAsync(string scriptPath, bool forceDialog)
    {
        if (scriptPath.EndsWith(".gbot", StringComparison.OrdinalIgnoreCase))
        {
            if (forceDialog)
                AppendGlobalLog($"[Options] {Path.GetFileName(scriptPath)} uses built-in .gbot JSON settings.");
            return;
        }

        try
        {
            RawTcpSlotItem? onlineSlot = _slots.FirstOrDefault(s => s.BackendConnected && s.BackendPort > 0);
            if (onlineSlot is not null)
            {
                string? resp = await SendSlotCommandAsync(
                    onlineSlot,
                    new { cmd = "configureScriptIfNeeded", path = scriptPath, force = forceDialog },
                    timeoutMs: 300_000);
                if (!string.IsNullOrWhiteSpace(resp))
                {
                    using JsonDocument doc = JsonDocument.Parse(resp);
                    if (doc.RootElement.TryGetProperty("ok", out var okEl) && okEl.GetBoolean())
                    {
                        bool hasOpts = doc.RootElement.TryGetProperty("hasOptions", out var hoEl) && hoEl.GetBoolean();
                        if (!hasOpts && forceDialog)
                            AppendGlobalLog($"[Options] {Path.GetFileName(scriptPath)} has no configurable options.");
                        return;
                    }
                }
            }

            IScriptManager? scriptManager = Ioc.Default.GetService<IScriptManager>();
            if (scriptManager is null)
                return;

            object? compiled = await Task.Run(() => scriptManager.Compile(File.ReadAllText(scriptPath)));
            if (compiled is null)
                return;

            scriptManager.LoadScriptConfig(compiled);
            var cfg = scriptManager.Config;
            bool hasOptions = cfg is not null && (cfg.Options.Count > 0 || cfg.MultipleOptions.Count > 0);
            if (!hasOptions)
            {
                if (forceDialog)
                    AppendGlobalLog($"[Options] {Path.GetFileName(scriptPath)} has no configurable options.");
                return;
            }

            if (forceDialog || !File.Exists(cfg!.OptionsFile))
            {
                AppendGlobalLog($"[Options] Opening shared options for {Path.GetFileName(scriptPath)}...");
                await Task.Run(() => cfg!.Configure());
                AppendGlobalLog($"[Options] Saved shared config -> {Path.GetFileName(cfg!.OptionsFile)}");
            }
        }
        catch (Exception ex)
        {
            AppendGlobalLog($"[Options] Error configuring script: {ex.Message}");
        }
    }

    private void RosterListBox_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        _selectedSlot = RosterListBox.SelectedItem as RawTcpSlotItem;
        RefreshLogView(forceScrollToBottom: true);
    }

    private void ShowAllLogs_Click(object? sender, RoutedEventArgs e)
    {
        RosterListBox.SelectedItem = null;
        _selectedSlot = null;
        RefreshLogView(forceScrollToBottom: true);
    }

    private void ClearLog_Click(object? sender, RoutedEventArgs e)
    {
        if (_selectedSlot is not null)
            _selectedSlot.ClearLog();
        else
        {
            lock (_logLock)
            {
                _allLogBuffer.Clear();
            }
        }
        RefreshLogView(forceScrollToBottom: true);
    }

    private void OpenLogs_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (OperatingSystem.IsMacOS())
                Process.Start("open", _logDir);
            else if (OperatingSystem.IsWindows())
                Process.Start(new ProcessStartInfo("explorer.exe", _logDir) { UseShellExecute = true });
        }
        catch { }
    }

    private void LogForSlot(RawTcpSlotItem slot, string line)
    {
        string safeLine = Skua.Core.Utils.CredentialRedactor.Redact(line);
        string prefixed = $"[{slot.HeaderName}] {safeLine}";
        slot.AppendLog(safeLine);
        slot.UpdateBotProgressFromLog(safeLine);
        AppendGlobalLog(prefixed, refresh: false);

        RawTcpSlotItem? selected = _selectedSlot;
        if (selected is null || selected == slot)
            Volatile.Write(ref _logDirtyFlag, 1);
    }

    private void AppendGlobalLog(string line, bool refresh = true)
    {
        string safeLine = Skua.Core.Utils.CredentialRedactor.Redact(line);
        lock (_logLock)
        {
            if (_allLogBuffer.Length > 24_000)
            {
                int cut = _allLogBuffer.Length - 16_000;
                int nl = -1;
                for (int i = cut; i < _allLogBuffer.Length; i++)
                {
                    if (_allLogBuffer[i] == '\n') { nl = i + 1; break; }
                }
                _allLogBuffer.Remove(0, nl > 0 ? nl : cut);
            }
            _allLogBuffer.AppendLine(safeLine);
            try { _sessionLogWriter?.WriteLine($"{DateTime.Now:HH:mm:ss} {safeLine}"); } catch { }
        }
        if (refresh && _selectedSlot is null)
            Volatile.Write(ref _logDirtyFlag, 1);
    }

    private void RefreshLogView(bool forceScrollToBottom = false)
    {
        RawTcpSlotItem? selected = _selectedSlot;
        LogHeaderText.Text = selected is null
            ? "Console · All squad"
            : $"Console · {selected.HeaderName}";

        string text;
        if (selected is null)
        {
            lock (_logLock)
            {
                text = _allLogBuffer.ToString();
            }
        }
        else
        {
            text = selected.GetLogSnapshot();
        }

        bool wasAtBottom = forceScrollToBottom
            || LogScrollViewer.Extent.Height <= LogScrollViewer.Viewport.Height + 4
            || LogScrollViewer.Offset.Y >= LogScrollViewer.Extent.Height - LogScrollViewer.Viewport.Height - 28;

        if (!string.Equals(_lastRenderedLogText, text, StringComparison.Ordinal))
        {
            _lastRenderedLogText = text;
            LogOutputBox.Text = text;
        }

        if (wasAtBottom && Interlocked.Exchange(ref _scrollPending, 1) == 0)
        {
            Dispatcher.UIThread.Post(() =>
            {
                Volatile.Write(ref _scrollPending, 0);
                try { LogScrollViewer?.ScrollToEnd(); } catch { }
            }, DispatcherPriority.Background);
        }
    }

    private string? _lastAutoServerLabel;

    private void UpdateSquadCounters()
    {
        SyncAutoServerLabel();
        int running = _slots.Count(s => s.IsRunning);
        SquadCounterText.Text = $"{_slots.Count}/{MaxSquadSlots}";
        AddSlotButton.IsEnabled = _slots.Count < MaxSquadSlots;

        bool hasSlots = _slots.Count > 0;
        EmptyRosterState.IsVisible = !hasSlots;
        RosterListBox.IsVisible = hasSlots;
        if (RunBotButton is not null)
            RunBotButton.IsEnabled = hasSlots && !string.IsNullOrWhiteSpace(_loadedBotPath) && File.Exists(_loadedBotPath);

        bool anyRunning = running > 0;
        PrimaryRunText.Text = anyRunning ? "Disconnect" : "Start All";
        PrimaryRunButton.Classes.Set("tac-primary", !anyRunning);
        PrimaryRunButton.Classes.Set("tac-danger", anyRunning);
        BrandAvatarBorder.BorderBrush = anyRunning ? BrandActiveBorderBrush : BrandIdleBorderBrush;

        string leader = GetFollowTarget();
        string modeDesc = _settings.Mode == SkadiMode.Bot
            ? (!string.IsNullOrWhiteSpace(_loadedBotPath) ? $"Bot · {Path.GetFileName(_loadedBotPath)}" : "Bot (.cs)")
            : (string.IsNullOrWhiteSpace(leader)
                ? $"Assistant ({_settings.AssistPreset})"
                : $"Assistant ({_settings.AssistPreset}) → {leader}");

        FooterSummaryText.Text = anyRunning
            ? $"{running} active · {modeDesc} · {FormatServerDisplay()}"
            : $"Ready · {modeDesc} · {FormatServerDisplay()}";

        UpdateBotProgressSummary();
    }

    private void UpdateBotProgressSummary()
    {
        if (BotRunCountText is null || BotIdleCountText is null || BotAlertCountText is null)
            return;

        bool hasSlots = _slots.Count > 0;
        if (BotProgressEmptyText is not null)
            BotProgressEmptyText.IsVisible = !hasSlots;
        if (BotProgressItems is not null)
            BotProgressItems.IsVisible = hasSlots;

        int runCount = _slots.Count(s => s.IsRunning && s.ScriptRunning);
        int idleCount = _slots.Count(s => s.IsRunning && !s.ScriptRunning);
        int alertCount = _slots.Count(s => s.HasBotAlert);
        int totalDeaths = _slots.Sum(s => s.DeathCount);
        int totalDc = _slots.Sum(s => s.DisconnectCount);

        BotRunCountText.Text = runCount.ToString();
        BotIdleCountText.Text = idleCount.ToString();
        BotAlertCountText.Text = alertCount.ToString();

        if (BotStatsFooterText is not null)
            BotStatsFooterText.Text = $"Deaths: {totalDeaths} · DC: {totalDc}";

        if (BotUptimeText is not null)
        {
            DateTime earliest = _slots
                .Where(s => s.IsRunning && s.ConnectedUtc != DateTime.MinValue)
                .Select(s => s.ConnectedUtc)
                .DefaultIfEmpty(DateTime.MinValue)
                .Min();
            if (earliest != DateTime.MinValue)
            {
                TimeSpan elapsed = DateTime.UtcNow - earliest;
                if (elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;
                BotUptimeText.Text = $"{(int)elapsed.TotalHours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}";
            }
            else
            {
                BotUptimeText.Text = "00:00:00";
            }
        }
    }

    private void SyncAutoServerLabel()
    {
        if (ServerCombo?.ItemsSource is not List<ServerChoice> list || list.Count == 0)
            return;

        string? detected = _firstTabServerProvider?.Invoke();
        string desiredLabel = string.IsNullOrWhiteSpace(detected)
            ? "Auto (Launcher)"
            : $"Auto ({detected.Trim()})";
        if (string.Equals(_lastAutoServerLabel, desiredLabel, StringComparison.Ordinal))
            return;

        _lastAutoServerLabel = desiredLabel;
        int autoIdx = list.FindIndex(c => string.Equals(c.Name, AutoServerName, StringComparison.OrdinalIgnoreCase));
        if (autoIdx < 0)
            return;

        int prevSelected = ServerCombo.SelectedIndex;
        list[autoIdx] = new ServerChoice(AutoServerName, desiredLabel);
        bool prevInit = _initializing;
        _initializing = true;
        ServerCombo.ItemsSource = null;
        ServerCombo.ItemsSource = list;
        ServerCombo.SelectedIndex = prevSelected >= 0 && prevSelected < list.Count ? prevSelected : 0;
        _initializing = prevInit;
    }

    private static int AllocateFreePort()
    {
        using TcpListener l = new(IPAddress.Loopback, 0);
        l.Start();
        return ((IPEndPoint)l.LocalEndpoint).Port;
    }

    private static Task<string?> SendSlotCommandAsync(RawTcpSlotItem slot, object payload, int timeoutMs = 4000)
    {
#if !IS_WINDOWS
        return slot.RpcClient.SendAsync(payload, timeoutMs);
#else
        return SendBackendCommandAsync(slot.BackendPort, payload, timeoutMs, slot.IpcToken);
#endif
    }

    private static async Task<string?> SendBackendCommandAsync(int port, object payload, int timeoutMs = 4000, string? authToken = null)
    {
        if (port <= 0)
            return null;
        try
        {
            using CancellationTokenSource cts = new(timeoutMs);
            using TcpClient client = new();
            await client.ConnectAsync(IPAddress.Loopback, port, cts.Token).ConfigureAwait(false);
            using NetworkStream stream = client.GetStream();
            using StreamWriter writer = new(stream, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
            using StreamReader reader = new(stream, Encoding.UTF8, leaveOpen: true);

            if (!string.IsNullOrEmpty(authToken))
            {
                string authJson = JsonSerializer.Serialize(new { cmd = "auth", token = authToken });
                await writer.WriteLineAsync(authJson.AsMemory(), cts.Token).ConfigureAwait(false);
                string? authResp = await reader.ReadLineAsync(cts.Token).ConfigureAwait(false);
                if (authResp is null || !authResp.Contains("\"ok\":true", StringComparison.Ordinal))
                    return null;
            }

            string json = JsonSerializer.Serialize(payload);
            await writer.WriteLineAsync(json.AsMemory(), cts.Token).ConfigureAwait(false);
            return await reader.ReadLineAsync(cts.Token).ConfigureAwait(false);
        }
        catch
        {
            return null;
        }
    }
}
