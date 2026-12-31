// © 2026 Wstratos & Nguyen Gia Bao. All rights reserved.

using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Material.Icons;
using MacSkua.Skadi.Models;
using MacSkua.Skadi.Services;
using Skua.App.Avalonia.Services;
using System;
using System.Text;
using System.Threading;

namespace MacSkua.Skadi.Views;

public partial class RawTcpSlotItem : ObservableObject
{
    private static readonly IBrush StateRunningBrush = new SolidColorBrush(Color.Parse("#34D399")).ToImmutable();
    private static readonly IBrush StateOnlineBrush = new SolidColorBrush(Color.Parse("#60A5FA")).ToImmutable();
    private static readonly IBrush StateAssistBrush = new SolidColorBrush(Color.Parse("#A78BFA")).ToImmutable();
    private static readonly IBrush StateConnectingBrush = new SolidColorBrush(Color.Parse("#FBBF24")).ToImmutable();
    private static readonly IBrush StateErrorBrush = new SolidColorBrush(Color.Parse("#F87171")).ToImmutable();
    private static readonly IBrush StateIdleBrush = new SolidColorBrush(Color.Parse("#3F4451")).ToImmutable();

    private static readonly IBrush HpHighBrush = new SolidColorBrush(Color.Parse("#34D399")).ToImmutable();
    private static readonly IBrush HpMidBrush = new SolidColorBrush(Color.Parse("#FBBF24")).ToImmutable();
    private static readonly IBrush HpLowBrush = new SolidColorBrush(Color.Parse("#F43F5E")).ToImmutable();

    private static readonly IBrush BadgeSupportBg = new SolidColorBrush(Color.Parse("#292112")).ToImmutable();
    private static readonly IBrush BadgeSupportBorder = new SolidColorBrush(Color.Parse("#5A441A")).ToImmutable();
    private static readonly IBrush BadgeSupportFg = new SolidColorBrush(Color.Parse("#FCD34D")).ToImmutable();

    private static readonly IBrush BadgeTankBg = new SolidColorBrush(Color.Parse("#122133")).ToImmutable();
    private static readonly IBrush BadgeTankBorder = new SolidColorBrush(Color.Parse("#1F3B5C")).ToImmutable();
    private static readonly IBrush BadgeTankFg = new SolidColorBrush(Color.Parse("#7DD3FC")).ToImmutable();

    private static readonly IBrush BadgeDpsBg = new SolidColorBrush(Color.Parse("#2C1219")).ToImmutable();
    private static readonly IBrush BadgeDpsBorder = new SolidColorBrush(Color.Parse("#631E30")).ToImmutable();
    private static readonly IBrush BadgeDpsFg = new SolidColorBrush(Color.Parse("#FDA4AF")).ToImmutable();

    private static readonly IBrush BadgeNeutralBg = new SolidColorBrush(Color.Parse("#191C24")).ToImmutable();
    private static readonly IBrush BadgeNeutralBorder = new SolidColorBrush(Color.Parse("#282D3A")).ToImmutable();
    private static readonly IBrush BadgeNeutralFg = new SolidColorBrush(Color.Parse("#CBD5E1")).ToImmutable();

    public Guid SlotId { get; } = Guid.NewGuid();
    private readonly object _logLock = new();
    public StringBuilder LogBuffer { get; } = new();

    public CancellationTokenSource? RunCts { get; set; }
    public System.Diagnostics.Process? BackendProcess { get; set; }
#if !IS_WINDOWS
    internal PersistentBackendClient RpcClient { get; } = new();
#endif
    public int BackendPort { get; set; }
    public bool BackendConnected { get; set; }
    public bool ScriptRunning { get; set; }
    public bool AssistActive { get; set; }
    public string ScriptName { get; set; } = string.Empty;
    public string Cell { get; set; } = string.Empty;
    public string AssistLabel { get; set; } = string.Empty;
    public int Hp { get; set; }
    public int MaxHp { get; set; }
    public bool LastLoggedIn { get; set; }
    public int DeathCount { get; set; }
    public int DisconnectCount { get; set; }
    public DateTime ConnectedUtc { get; set; } = DateTime.MinValue;
    public double GcMb { get; set; }

    [ObservableProperty] private int _slotIndex = 1;
    [ObservableProperty] private string _username = string.Empty;
    [ObservableProperty] private string _password = string.Empty;
    [ObservableProperty] private string _displayName = string.Empty;
    [ObservableProperty] private SkadiSlotRole _slotRole = SkadiSlotRole.Auto;
    [ObservableProperty] private SkadiUltraRole _ultraRole = SkadiUltraRole.Auto;
    [ObservableProperty] private SkadiUltraRole _effectiveUltraRole = SkadiUltraRole.Auto;
    [ObservableProperty] private bool _isUltraMode;
    [ObservableProperty] private string _customClass = string.Empty;
    [ObservableProperty] private string _activeClassName = string.Empty;
    [ObservableProperty] private string _statusText = "Idle";
    [ObservableProperty] private string _mapText = "-";
    [ObservableProperty] private string _hpText = "-";
    [ObservableProperty] private double _hpPercent;
    [ObservableProperty] private bool _hasHpBar;
    [ObservableProperty] private IBrush _hpBarBrush = HpHighBrush;
    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private IBrush _statusBrush = StateIdleBrush;

    public string SlotIndexText => $"{SlotIndex:00}";
    public string HeaderName => string.IsNullOrWhiteSpace(DisplayName) ? Username : DisplayName;

    public string BadgeText
    {
        get
        {
            string cls = !string.IsNullOrWhiteSpace(ActiveClassName)
                ? AbbreviateClass(ActiveClassName)
                : (!string.IsNullOrWhiteSpace(CustomClass) ? AbbreviateClass(CustomClass) : string.Empty);

            string roleTag = IsUltraMode
                ? (EffectiveUltraRole != SkadiUltraRole.Auto
                    ? EffectiveUltraRole.ToString()
                    : (UltraRole != SkadiUltraRole.Auto ? UltraRole.ToString() : "Auto"))
                : (SlotRole == SkadiSlotRole.Auto ? string.Empty : SlotRole.ToString());

            if (!string.IsNullOrWhiteSpace(cls) && !string.IsNullOrWhiteSpace(roleTag))
                return $"{cls} · {roleTag}";
            if (!string.IsNullOrWhiteSpace(cls))
                return cls;
            if (!string.IsNullOrWhiteSpace(roleTag))
                return roleTag;
            return string.Empty;
        }
    }

    public bool HasBadge => !string.IsNullOrWhiteSpace(BadgeText);

    private string ResolveBadgeCategory()
    {
        if (IsUltraMode)
        {
            SkadiUltraRole eff = EffectiveUltraRole != SkadiUltraRole.Auto ? EffectiveUltraRole : UltraRole;
            if (eff == SkadiUltraRole.LOO) return "support";
            if (eff == SkadiUltraRole.AP) return "tank";
            if (eff is SkadiUltraRole.LR or SkadiUltraRole.DPS) return "dps";
        }

        if (SlotRole == SkadiSlotRole.Heal) return "support";
        if (SlotRole == SkadiSlotRole.DPS) return "dps";
        if (SlotRole == SkadiSlotRole.Leech) return "neutral";

        string rawCls = (!string.IsNullOrWhiteSpace(ActiveClassName) ? ActiveClassName : CustomClass).Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(rawCls))
            return "neutral";

        if (rawCls.Contains("lord of order") || rawCls == "loo" ||
            rawCls.Contains("stonecrusher") || rawCls == "sc" ||
            rawCls.Contains("frostval") || rawCls == "fb" ||
            rawCls.Contains("lightcaster") || rawCls == "lc")
            return "support";

        if (rawCls.Contains("archpaladin") || rawCls == "ap" ||
            rawCls.Contains("chaos avenger") || rawCls == "cav" ||
            rawCls.Contains("verus doomknight") || rawCls == "vdk")
            return "tank";

        if (rawCls.Contains("void highlord") || rawCls == "vhl" ||
            rawCls.Contains("legion revenant") || rawCls == "lr" ||
            rawCls.Contains("chrono") || rawCls == "css" || rawCls == "csh" || rawCls == "qcm" ||
            rawCls.Contains("arcana invoker") || rawCls == "ai" ||
            rawCls.Contains("archmage") || rawCls == "am" ||
            rawCls.Contains("dragon of time") || rawCls == "dot" ||
            rawCls.Contains("king's echo") || rawCls == "ke" ||
            rawCls.Contains("yami") || rawCls.Contains("shadowweaver"))
            return "dps";

        return "neutral";
    }

    public IBrush BadgeBackground => ResolveBadgeCategory() switch
    {
        "support" => BadgeSupportBg,
        "tank" => BadgeTankBg,
        "dps" => BadgeDpsBg,
        _ => BadgeNeutralBg
    };

    public IBrush BadgeBorderBrush => ResolveBadgeCategory() switch
    {
        "support" => BadgeSupportBorder,
        "tank" => BadgeTankBorder,
        "dps" => BadgeDpsBorder,
        _ => BadgeNeutralBorder
    };

    public IBrush BadgeForeground => ResolveBadgeCategory() switch
    {
        "support" => BadgeSupportFg,
        "tank" => BadgeTankFg,
        "dps" => BadgeDpsFg,
        _ => BadgeNeutralFg
    };

    public MaterialIconKind ActionIconKind => IsRunning ? MaterialIconKind.Stop : MaterialIconKind.Play;

    partial void OnSlotIndexChanged(int value) => OnPropertyChanged(nameof(SlotIndexText));
    partial void OnDisplayNameChanged(string value) => OnPropertyChanged(nameof(HeaderName));
    partial void OnUsernameChanged(string value) => OnPropertyChanged(nameof(HeaderName));
    partial void OnIsRunningChanged(bool value) => OnPropertyChanged(nameof(ActionIconKind));

    partial void OnHpTextChanged(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            HasHpBar = false;
            HpPercent = 0;
            return;
        }

        int slash = value.IndexOf('/');
        if (slash > 0 &&
            int.TryParse(value.AsSpan(0, slash).Trim(), out int cur) &&
            int.TryParse(value.AsSpan(slash + 1).Trim(), out int max) &&
            max > 0)
        {
            double pct = Math.Clamp((double)cur * 100.0 / max, 0.0, 100.0);
            HpPercent = pct;
            HasHpBar = true;
            HpBarBrush = pct >= 60.0 ? HpHighBrush : (pct >= 30.0 ? HpMidBrush : HpLowBrush);
        }
        else
        {
            HasHpBar = false;
            HpPercent = 0;
        }
    }

    private void NotifyBadgeChanged()
    {
        OnPropertyChanged(nameof(BadgeText));
        OnPropertyChanged(nameof(HasBadge));
        OnPropertyChanged(nameof(BadgeBackground));
        OnPropertyChanged(nameof(BadgeBorderBrush));
        OnPropertyChanged(nameof(BadgeForeground));
    }

    partial void OnSlotRoleChanged(SkadiSlotRole value) => NotifyBadgeChanged();
    partial void OnUltraRoleChanged(SkadiUltraRole value) => NotifyBadgeChanged();
    partial void OnEffectiveUltraRoleChanged(SkadiUltraRole value) => NotifyBadgeChanged();
    partial void OnIsUltraModeChanged(bool value) => NotifyBadgeChanged();
    partial void OnCustomClassChanged(string value) => NotifyBadgeChanged();
    partial void OnActiveClassNameChanged(string value) => NotifyBadgeChanged();

    public static string AbbreviateClass(string className)
    {
        string trimmed = className.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return string.Empty;

        return trimmed.ToLowerInvariant() switch
        {
            "lord of order" => "LoO",
            "archpaladin" => "AP",
            "stonecrusher" => "SC",
            "verus doomknight" => "VDK",
            "legion revenant" => "LR",
            "chaos avenger" => "CAV",
            "void highlord" => "VHL",
            "archmage" => "AM",
            "dragon of time" => "DoT",
            "lightcaster" => "LC",
            "frostval barbarian" => "FB",
            "quantum chronomancer" => "QCM",
            "king's echo" => "KE",
            "arcana invoker" => "AI",
            "chrono shadowslayer" => "CSS",
            "chrono shadowhunter" => "CSH",
            "yami no ronin" => "YnR",
            "shadowweaver of time" => "SWoT",
            _ => trimmed.Length <= 10 ? trimmed : trimmed[..10]
        };
    }

    public void SetState(string stateKind, string statusLabel)
    {
        StatusText = statusLabel;
        StatusBrush = stateKind switch
        {
            "running" => StateRunningBrush,
            "online" => StateOnlineBrush,
            "assist" => StateAssistBrush,
            "connecting" => StateConnectingBrush,
            "error" => StateErrorBrush,
            _ => StateIdleBrush
        };
    }

    public void AppendLog(string line)
    {
        lock (_logLock)
        {
            if (LogBuffer.Length > 24_000)
            {
                int cut = LogBuffer.Length - 16_000;
                int nl = -1;
                for (int i = cut; i < LogBuffer.Length; i++)
                {
                    if (LogBuffer[i] == '\n') { nl = i + 1; break; }
                }
                LogBuffer.Remove(0, nl > 0 ? nl : cut);
            }
            LogBuffer.AppendLine(line);
        }
    }

    public string GetLogSnapshot()
    {
        lock (_logLock)
        {
            return LogBuffer.ToString();
        }
    }

    public void ClearLog()
    {
        lock (_logLock)
        {
            LogBuffer.Clear();
        }
    }
}
