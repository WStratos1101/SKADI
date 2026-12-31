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
using Skua.App.Avalonia.Services;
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

        string appSupport = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Library", "Application Support", "MacSkua");
        _logDir = Path.Combine(appSupport, "raw_tcp_logs");
        _scriptsDir = Path.Combine(appSupport, "Scripts");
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
        UltraBossCombo.ItemsSource = Enum.GetValues<SkadiUltraBoss>();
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
                }
            }
            catch { }
        };
        _logFlushTimer.Start();
        Closed += (_, _) => CleanupResources();
    }

    public Control GetEmbeddedLeftDock()
    {
        if (LeftDockPanel.Parent == StandaloneRootGrid)
            StandaloneRootGrid.Children.Remove(LeftDockPanel);
        return LeftDockPanel;
    }

    public Control GetEmbeddedRightDock()
    {
        if (RightDockPanel.Parent == StandaloneRootGrid)
            StandaloneRootGrid.Children.Remove(RightDockPanel);
        return RightDockPanel;
    }

    public async void OnDockVisibilityChanged(bool visible)
    {
        if (!visible)
            return;

        LoadSavedAccounts();
        RefreshLeaders();
        await RefreshServersAsync();
    }

    public void ShutdownAndClose()
    {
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
        _settings.Save();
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
            _settings.Ultra.Boss = boss;
        if (UltraRoleCombo.SelectedItem is SkadiUltraRole defaultRole)
            _settings.Ultra.DefaultRole = defaultRole;
        if (int.TryParse((UltraRoomBox.Text ?? string.Empty).Trim(), out int roomNum) && roomNum > 0)
            _settings.Ultra.RoomNumber = Math.Clamp(roomNum, 1, 999999);
        else
            UltraRoomBox.Text = _settings.Ultra.RoomNumber.ToString();
        _settings.Ultra.AutoAcceptQuest = UltraAutoQuestCheck.IsChecked != false;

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
        _settings.Save();
        _ = PushConfigToAllOnlineSlotsAsync();
        AppendGlobalLog($"[Skill] Squad skill set -> '{cleaned}'.");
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

    private async void RefreshServers_Click(object? sender, RoutedEventArgs e) => await RefreshServersAsync();

    private async Task RefreshServersAsync()
    {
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
        Process? proc = slot.BackendProcess;

        slot.BackendProcess = null;
        slot.BackendPort = 0;
#if !IS_WINDOWS
        slot.RpcClient.Port = 0;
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
                    try { await SendBackendCommandAsync(port, new { cmd = "shutdown" }, timeoutMs: 400).ConfigureAwait(false); } catch { }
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
            Ultra = _settings.Ultra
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
        bool unexpectedExit = false;

        slot.RunCts = new CancellationTokenSource();
        CancellationToken ct = slot.RunCts.Token;
        slot.IsRunning = true;
        slot.BackendPort = port;
#if !IS_WINDOWS
        slot.RpcClient.Port = port;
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
                Arguments = $"--mac-tab --raw-tcp --tab-ctrl-port {port} --host-pid {Environment.ProcessId}",
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(exePath) ?? AppContext.BaseDirectory
            };
            psi.Environment["DOTNET_GCConserveMemory"] = "5";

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
                double gcMb = r.TryGetProperty("gcMb", out var gc) ? gc.GetDouble() : 0;

                if (r.TryGetProperty("questEvents", out var qeEl) && qeEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement qev in qeEl.EnumerateArray())
                    {
                        string qAct = qev.TryGetProperty("action", out var qa) ? (qa.GetString() ?? "") : "";
                        int qId = qev.TryGetProperty("questId", out var qi) ? qi.GetInt32() : 0;
                        if (!string.IsNullOrWhiteSpace(qAct) && qId > 0)
                            RecordSlotTelemetryEvent(slot.Username, "Quest", $"{qAct} quest #{qId}");
                    }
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
        string prefixed = $"[{slot.HeaderName}] {line}";
        slot.AppendLog(line);
        slot.UpdateBotProgressFromLog(line);
        AppendGlobalLog(prefixed, refresh: false);

        RawTcpSlotItem? selected = _selectedSlot;
        if (selected is null || selected == slot)
            Volatile.Write(ref _logDirtyFlag, 1);
    }

    private void AppendGlobalLog(string line, bool refresh = true)
    {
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
            _allLogBuffer.AppendLine(line);
            try { _sessionLogWriter?.WriteLine($"{DateTime.Now:HH:mm:ss} {line}"); } catch { }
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
        return SendBackendCommandAsync(slot.BackendPort, payload, timeoutMs);
#endif
    }

    private static async Task<string?> SendBackendCommandAsync(int port, object payload, int timeoutMs = 4000)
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
