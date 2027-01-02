// © 2026 Wstratos & Nguyen Gia Bao. All rights reserved.
// SKADI Assistant — Proprietary (LICENSE-SKADI). Canonical repo: https://github.com/WStratos1101/SKADI

using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using MacSkua.Skadi.Flash;
using MacSkua.Skadi.Models;
using MacSkua.Skadi.Services;
using MacSkua.Skadi.Views;
using Skua.App.Avalonia.Bridges.Skadi;
using Skua.Core.Interfaces;
using Skua.Core.Models.Skills;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;

namespace MacSkua.Skadi;

public sealed class SkadiModuleEntry : ISkadiModule
{
    private static readonly string ResolvedVersion = FormatAssemblyVersion();

    private static string FormatAssemblyVersion()
    {
        Version? v = typeof(SkadiModuleEntry).Assembly.GetName().Version;
        return v is not null ? $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}" : "2.8.10";
    }

    public string ModuleVersion => ResolvedVersion;
    public string CopyrightNotice => "© 2026 Wstratos & Nguyen Gia Bao. All rights reserved. (LICENSE-SKADI)";

    public Bitmap? GetToolbarIcon()
    {
        try
        {
            using Stream stream = AssetLoader.Open(new Uri("avares://MacSkua.Skadi/Assets/skadi-icon.png"));
            return new Bitmap(stream);
        }
        catch
        {
            return null;
        }
    }

    public ISkadiRawTcpFlash CreateRawTcpFlashUtil() => new RawTcpFlashUtil();

    public ISkadiAssistController CreateAssistController(
        IScriptInterface bot,
        IScriptManager scriptManager,
        ISkadiRawTcpFlash rawFlash,
        Action<string> logCallback)
    {
        if (rawFlash is not RawTcpFlashUtil concreteFlash)
            throw new ArgumentException("SKADI assist controller requires a RawTcpFlashUtil instance.", nameof(rawFlash));

        return new SkadiAssistControllerAdapter(new SkadiAssistEngine(bot, scriptManager, concreteFlash, logCallback));
    }

    private static readonly bool HostSupportsTelemetry =
        typeof(ISkadiWindow).GetMethod("GetSquadTelemetry") is not null &&
        typeof(ISkadiWindow).GetMethod("DrainTelemetryEvents") is not null;

    public ISkadiWindow CreateWindow(ISkadiHost host)
    {
        RawTcpRunnerWindow window = new(
            openLeadersProvider: host.GetOpenTabUsernames,
            leaderMapProvider: host.TryGetOpenTabMap,
            leaderClassProvider: host.TryGetOpenTabClass,
            firstTabServerProvider: host.TryGetFirstTabServer);
        return HostSupportsTelemetry
            ? CreateTelemetryWindowAdapter(window)
            : new LegacySkadiWindowAdapter(window);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static ISkadiWindow CreateTelemetryWindowAdapter(RawTcpRunnerWindow window)
        => new TelemetrySkadiWindowAdapter(window);

    public SkadiAutopilotConfig LoadAutopilotConfig()
    {
        SkadiSettings settings = SkadiSettings.Load();
        return new SkadiAutopilotConfig(
            AntiCounter: settings.Maid.AntiCounter,
            SmartHeal: settings.Maid.SmartHeal,
            SmartHealThresholdPercent: settings.Maid.SmartHealThresholdPercent,
            EnableDropWhitelist: settings.LootQuest.EnableDropWhitelist,
            DropWhitelistCsv: settings.LootQuest.DropWhitelistCsv ?? string.Empty,
            EnableDropBlacklist: settings.LootQuest.EnableDropBlacklist,
            DropBlacklistCsv: settings.LootQuest.DropBlacklistCsv ?? string.Empty);
    }

    public bool TryResolveNamedSkillPreset(string presetName, out SkadiSkillPreset? preset, out ClassUseMode? useMode)
    {
        if (SkadiAuraSkillCatalog.TryResolveNamedPreset(presetName, out var found, out useMode))
        {
            preset = new SkadiSkillPreset(found.Skills, found.Timeout, found.UseMode);
            return true;
        }

        preset = null;
        useMode = null;
        return false;
    }

    public bool TryGetOptimizedClassSkillPreset(string className, out SkadiSkillPreset? preset)
    {
        if (SkadiAuraSkillCatalog.TryGetOptimizedForClass(className, out var found))
        {
            preset = new SkadiSkillPreset(found.Skills, found.Timeout, found.UseMode);
            return true;
        }

        preset = null;
        return false;
    }

    public bool TryResolveLauncherAutoSkill(
        string currentClass,
        bool skadiOpen,
        string? selectedSkillPreset,
        out SkadiSkillPreset? preset,
        out ClassUseMode? useMode)
    {
        preset = null;
        useMode = null;

        SkadiSettings settings = SkadiSettings.Load();
        bool pinned = settings.PinSkillForLauncherAuto;
        if (!skadiOpen && !pinned)
            return false;

        string chosen = !string.IsNullOrWhiteSpace(selectedSkillPreset)
            ? selectedSkillPreset.Trim()
            : (pinned && !string.IsNullOrWhiteSpace(settings.PinnedLauncherSkillPreset)
                ? settings.PinnedLauncherSkillPreset.Trim()
                : (settings.DefaultSkillPreset ?? string.Empty).Trim());

        if (chosen.StartsWith("CSS ", StringComparison.OrdinalIgnoreCase) &&
            !SkadiAuraSkillCatalog.IsCssClass(currentClass))
        {
            return skadiOpen && TryGetOptimizedClassSkillPreset(currentClass, out preset) && preset is not null;
        }

        if (chosen.StartsWith("AI ", StringComparison.OrdinalIgnoreCase) &&
            !SkadiAuraSkillCatalog.IsArcanaInvoker(currentClass))
        {
            return skadiOpen && TryGetOptimizedClassSkillPreset(currentClass, out preset) && preset is not null;
        }

        if (string.IsNullOrWhiteSpace(chosen) ||
            chosen.Equals(SkadiAuraSkillCatalog.PresetAuto, StringComparison.OrdinalIgnoreCase))
        {
            return TryGetOptimizedClassSkillPreset(currentClass, out preset) && preset is not null;
        }

        if (SkadiAuraSkillCatalog.TryResolveNamedPreset(chosen, out var named, out useMode))
        {
            if (!string.IsNullOrWhiteSpace(named.Skills))
            {
                preset = new SkadiSkillPreset(named.Skills, named.Timeout, named.UseMode);
                return true;
            }
            if (useMode.HasValue)
                return true;
        }

        return skadiOpen && TryGetOptimizedClassSkillPreset(currentClass, out preset) && preset is not null;
    }

    private sealed class SkadiAssistControllerAdapter : ISkadiAssistController
    {
        private readonly SkadiAssistEngine _engine;

        public SkadiAssistControllerAdapter(SkadiAssistEngine engine)
        {
            _engine = engine;
        }

        public bool IsAssistRunning => _engine.IsAssistRunning;
        public string CurrentOwnerName => _engine.CurrentOwner.ToString();
        public string UltraPhaseName => _engine.UltraAssist.CurrentPhase.ToString();
        public string UltraRoleName => _engine.UltraAssist.ActiveRole.ToString();
        public int UltraCounter => _engine.UltraAssist.Strategy.CurrentCounter;
        public string UltraBossName => _engine.UltraAssist.CurrentBossName;
        public int UltraBossHp => _engine.UltraAssist.CurrentBossHp;
        public int UltraBossMaxHp => _engine.UltraAssist.CurrentBossMaxHp;
        public IReadOnlyList<(string Name, int Hp, int MaxHp)> UltraAddStatus => _engine.UltraAssist.CurrentAddStatus;

        public void SetMode(string mode)
        {
            SkadiMode parsed = Enum.TryParse<SkadiMode>(mode, ignoreCase: true, out var m) ? m : SkadiMode.Bot;
            _engine.SetMode(parsed);
        }

        public void SyncQuestFromLeader(string action, int questId)
            => _engine.SyncQuestFromLeader(action, questId);

        public void UpdateLeaderMap(string leader, string fullMap, string cell, string pad, string leaderClass)
            => _engine.UpdateLeaderMap(leader, fullMap, cell, pad, leaderClass);

        private static readonly JsonSerializerOptions CaseInsensitiveJsonOptions = new()
        {
            PropertyNameCaseInsensitive = true
        };

        public void UpdateConfigFromJson(string configJson)
        {
            SkadiAssistConfigPayload? payload = JsonSerializer.Deserialize<SkadiAssistConfigPayload>(
                configJson,
                CaseInsensitiveJsonOptions);
            if (payload is not null)
                _engine.UpdateConfig(payload);
        }

        public void SetPaused(bool paused) => _engine.SetPaused(paused);
        public void Dispose() => _engine.Dispose();
    }

    private class LegacySkadiWindowAdapter : ISkadiWindow
    {
        protected readonly RawTcpRunnerWindow _window;

        public LegacySkadiWindowAdapter(RawTcpRunnerWindow window)
        {
            _window = window;
        }

        public Window Window => _window;
        public Control? LeftDockControl => _window.GetEmbeddedLeftDock();
        public Control? RightDockControl => _window.GetEmbeddedRightDock();
        public string SelectedSkillPreset => _window.SelectedSkillPreset;
        public bool IsSkillPinnedForLauncher => _window.IsSkillPinnedForLauncher;
        public event Action<string, bool>? LauncherSkillPreferenceChanged
        {
            add => _window.LauncherSkillPreferenceChanged += value;
            remove => _window.LauncherSkillPreferenceChanged -= value;
        }
        public string ActiveLeaderUsername => _window.ActiveLeaderUsername;
        public bool HasConfiguredSlots => _window.HasConfiguredSlots;

        public void OnDockVisibilityChanged(bool visible) => _window.OnDockVisibilityChanged(visible);
        public void RestoreStandaloneDocks() => _window.RestoreStandaloneDocks();
        public void RefreshLeaders() => _window.RefreshLeaders();
        public void ForwardLeaderQuestEvents(string leaderName, IReadOnlyList<(string Action, int QuestId)> events)
            => _window.ForwardLeaderQuestEvents(leaderName, events);
        public void ForwardLeaderMap(string leaderName, string fullMap, string cell = "", string pad = "", string leaderClass = "")
            => _window.ForwardLeaderMap(leaderName, fullMap, cell, pad, leaderClass);
        public string GetDiagnosticSummary() => _window.GetDiagnosticSummary();
        public Task StartAllFromHostAsync(bool calledFromLauncherHost = false)
            => _window.StartAllFromHostAsync(calledFromLauncherHost);
        public void StopAllFromHost() => _window.StopAllFromHost();
        public void LoadBotScriptFromHost(string path) => _window.LoadBotScriptFromHost(path);
        public void SetSameRoomFromHost(bool enabled, int roomNumber) => _window.SetSameRoomFromHost(enabled, roomNumber);
        public void Close() => _window.ShutdownAndClose();
    }

    private sealed class TelemetrySkadiWindowAdapter : LegacySkadiWindowAdapter, ISkadiWindow
    {
        public TelemetrySkadiWindowAdapter(RawTcpRunnerWindow window) : base(window)
        {
        }

        public IReadOnlyList<SkadiSlotTelemetry> GetSquadTelemetry() => _window.GetSquadTelemetry();
        public IReadOnlyList<SkadiTelemetryEvent> DrainTelemetryEvents() => _window.DrainTelemetryEvents();
    }
}
