// © 2026 Wstratos & Nguyen Gia Bao. All rights reserved.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace MacSkua.Skadi.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SkadiMode
{
    Bot,
    Assist
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SkadiLayoutMode
{
    CompactDock,
    CommandDeck
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SkadiAssistPreset
{
    Follow,
    Leech,
    Ultra
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SkadiUltraBoss
{
    UltraSpeaker,
    UltraEzrajal,
    UltraWarden,
    UltraEngineer,
    UltraTyndarius,
    UltraDrago,
    UltraNulgath,
    UltraDage,
    UltraDarkon,
    ChampionDrakath,
    UltraGramiel,
    ALL
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SkadiUltraRole
{
    Auto,
    LR,
    AP,
    LOO,
    DPS
}

public sealed class SkadiUltraSettings
{
    public SkadiUltraBoss Boss { get; set; } = SkadiUltraBoss.UltraSpeaker;
    public int RoomNumber { get; set; } = 9999;
    public bool AutoAcceptQuest { get; set; } = true;
    public bool AutoBoostAndEnhance { get; set; } = true;
    public int AutoSpendGoldThreshold { get; set; } = 30_000_000;
    public bool AllowUltraPrepPopup { get; set; } = true;
    public SkadiUltraRole DefaultRole { get; set; } = SkadiUltraRole.Auto;
    public int ExpectedSquadSize { get; set; } = 4;

    public string AllQueueSessionId { get; set; } = string.Empty;

    public bool IsAllReplayMode { get; set; }
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SkadiSlotRole
{
    Auto,
    DPS,
    Heal,
    Leech
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SkadiParkMode
{
    Stay,
    Whitemap,
    House
}

public sealed class SkadiFollowSettings
{
    public bool CopyWalk { get; set; } = true;
    public bool PassiveAttack { get; set; } = false;
    public bool AlwaysGoto { get; set; } = true;
    public SkadiParkMode ParkMode { get; set; } = SkadiParkMode.Stay;
    public bool AutoRelogin { get; set; } = true;
}

public sealed class SkadiMaidSettings
{
    public bool AntiCounter { get; set; } = true;
    public bool SmartHeal { get; set; } = true;
    public int SmartHealThresholdPercent { get; set; } = 65;
    public bool LeaderChatCommands { get; set; } = true;
    public bool AutoClassFromCbo { get; set; } = false;
    public bool AutoSelectBestClass { get; set; } = false;
    public bool AutoEquipBoostGear { get; set; } = false;
}

public sealed class SkadiLootQuestSettings
{
    public bool QuestSync { get; set; } = true;
    public bool AcceptACDrops { get; set; } = false;
    public bool AcceptAllDrops { get; set; } = false;
    public bool EnableDropWhitelist { get; set; } = false;
    public string DropWhitelistCsv { get; set; } = string.Empty;
    public bool EnableDropBlacklist { get; set; } = false;
    public string DropBlacklistCsv { get; set; } = string.Empty;

    public static string[] SplitCsv(string? csv)
    {
        if (string.IsNullOrWhiteSpace(csv))
            return Array.Empty<string>();
        string[] raw = csv.Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
        List<string> cleaned = new(raw.Length);
        foreach (string item in raw)
        {
            string trimmed = item.Trim();
            if (!string.IsNullOrWhiteSpace(trimmed))
                cleaned.Add(trimmed);
        }
        return cleaned.ToArray();
    }
}

public sealed class SkadiSlotOverride
{
    public SkadiSlotRole Role { get; set; } = SkadiSlotRole.Auto;
    public SkadiUltraRole UltraRole { get; set; } = SkadiUltraRole.Auto;
    public string CustomClass { get; set; } = string.Empty;
    public string CustomSkillPreset { get; set; } = string.Empty;
}

public sealed class SkadiSettings
{
    public SkadiMode Mode { get; set; } = SkadiMode.Bot;
    public SkadiLayoutMode LayoutMode { get; set; } = SkadiLayoutMode.CompactDock;
    public string Server { get; set; } = "Auto";
    public string Leader { get; set; } = string.Empty;
    public SkadiAssistPreset AssistPreset { get; set; } = SkadiAssistPreset.Follow;
    public string DefaultClassOverride { get; set; } = string.Empty;
    public string DefaultSkillPreset { get; set; } = "Auto (Optimized)";
    public bool PinSkillForLauncherAuto { get; set; } = false;
    public string PinnedLauncherSkillPreset { get; set; } = string.Empty;

    public SkadiFollowSettings Follow { get; set; } = new();
    public SkadiMaidSettings Maid { get; set; } = new();
    public SkadiLootQuestSettings LootQuest { get; set; } = new();
    public SkadiUltraSettings Ultra { get; set; } = new();

    public Dictionary<string, SkadiSlotOverride> SlotOverrides { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> SquadAccounts { get; set; } = new();

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static string DefaultFilePath => OperatingSystem.IsMacOS()
        ? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Library", "Application Support", "MacSkua", "skadi_settings.json")
        : Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "MacSkua", "skadi_settings.json");

    public SkadiSlotOverride GetOrCreateSlotOverride(string username)
    {
        if (string.IsNullOrWhiteSpace(username))
            return new SkadiSlotOverride();

        if (!SlotOverrides.TryGetValue(username, out SkadiSlotOverride? ov) || ov is null)
        {
            ov = new SkadiSlotOverride();
            SlotOverrides[username] = ov;
        }
        return ov;
    }

    public static SkadiSettings Load(string? path = null)
    {
        string target = string.IsNullOrWhiteSpace(path) ? DefaultFilePath : path;
        try
        {
            if (File.Exists(target))
            {
                string json = File.ReadAllText(target);
                JsonNode? rootNode = JsonNode.Parse(json);
                if (rootNode is JsonObject rootObj &&
                    rootObj.TryGetPropertyValue(nameof(AssistPreset), out JsonNode? apNode) &&
                    apNode is JsonValue apVal &&
                    apVal.TryGetValue<string>(out string? rawPreset) &&
                    !string.IsNullOrWhiteSpace(rawPreset))
                {
                    if (!rawPreset.Equals("Follow", StringComparison.OrdinalIgnoreCase) &&
                        !rawPreset.Equals("Leech", StringComparison.OrdinalIgnoreCase) &&
                        !rawPreset.Equals("Ultra", StringComparison.OrdinalIgnoreCase))
                    {
                        rootObj[nameof(AssistPreset)] = "Follow";
                        json = rootObj.ToJsonString();
                    }
                }

                SkadiSettings? loaded = JsonSerializer.Deserialize<SkadiSettings>(json, SerializerOptions);
                if (loaded is not null)
                {
                    loaded.Follow ??= new SkadiFollowSettings();
                    loaded.Maid ??= new SkadiMaidSettings();
                    loaded.LootQuest ??= new SkadiLootQuestSettings();
                    loaded.Ultra ??= new SkadiUltraSettings();
                    loaded.Ultra.RoomNumber = Math.Clamp(loaded.Ultra.RoomNumber, 1, 999999);
                    loaded.Ultra.ExpectedSquadSize = Math.Clamp(loaded.Ultra.ExpectedSquadSize, 1, 7);
                    loaded.Ultra.AllQueueSessionId = string.Empty;
                    loaded.Ultra.IsAllReplayMode = false;
                    loaded.SlotOverrides = new Dictionary<string, SkadiSlotOverride>(
                        loaded.SlotOverrides ?? new(),
                        StringComparer.OrdinalIgnoreCase);
                    loaded.SquadAccounts = (loaded.SquadAccounts ?? new List<string>())
                        .Where(u => !string.IsNullOrWhiteSpace(u))
                        .Select(u => u.Trim())
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .Take(7)
                        .ToList();
                    loaded.Maid.SmartHealThresholdPercent = Math.Clamp(loaded.Maid.SmartHealThresholdPercent, 15, 95);
                    return loaded;
                }
            }
        }
        catch { }

        return new SkadiSettings();
    }

    public void Save(string? path = null)
    {
        string target = string.IsNullOrWhiteSpace(path) ? DefaultFilePath : path;
        try
        {
            string? dir = Path.GetDirectoryName(target);
            if (!string.IsNullOrWhiteSpace(dir))
                Directory.CreateDirectory(dir);
            string prevSessionId = Ultra.AllQueueSessionId;
            bool prevReplayMode = Ultra.IsAllReplayMode;
            string json;
            try
            {
                Ultra.AllQueueSessionId = string.Empty;
                Ultra.IsAllReplayMode = false;
                json = JsonSerializer.Serialize(this, SerializerOptions);
            }
            finally
            {
                Ultra.AllQueueSessionId = prevSessionId;
                Ultra.IsAllReplayMode = prevReplayMode;
            }
            string tmp = $"{target}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
            try
            {
                if (!OperatingSystem.IsWindows())
                {
                    FileStreamOptions fsOptions = new()
                    {
                        Mode = FileMode.Create,
                        Access = FileAccess.Write,
                        UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
                    };
                    using FileStream fs = new(tmp, fsOptions);
                    using StreamWriter sw = new(fs, new System.Text.UTF8Encoding(false));
                    sw.Write(json);
                    sw.Flush();
                    fs.Flush(true);
                }
                else
                {
                    File.WriteAllText(tmp, json);
                }
                File.Move(tmp, target, overwrite: true);
                if (!OperatingSystem.IsWindows())
                {
                    try { File.SetUnixFileMode(target, UnixFileMode.UserRead | UnixFileMode.UserWrite); } catch { }
                }
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }
        catch { }
    }
}

public sealed class SkadiAssistConfigPayload
{
    public SkadiMode Mode { get; set; } = SkadiMode.Bot;
    public string Server { get; set; } = "Twilly";
    public string Leader { get; set; } = string.Empty;
    public string LeaderFullMap { get; set; } = string.Empty;
    public string LeaderCell { get; set; } = string.Empty;
    public string LeaderPad { get; set; } = string.Empty;
    public string LeaderClass { get; set; } = string.Empty;
    public SkadiAssistPreset Preset { get; set; } = SkadiAssistPreset.Follow;
    public SkadiSlotRole SlotRole { get; set; } = SkadiSlotRole.Auto;
    public SkadiUltraRole AssignedUltraRole { get; set; } = SkadiUltraRole.Auto;
    public int SquadIndex { get; set; }
    public int SquadCount { get; set; } = 1;
    public string CustomClass { get; set; } = string.Empty;
    public string CustomSkillPreset { get; set; } = string.Empty;
    public SkadiFollowSettings Follow { get; set; } = new();
    public SkadiMaidSettings Maid { get; set; } = new();
    public SkadiLootQuestSettings LootQuest { get; set; } = new();
    public SkadiUltraSettings Ultra { get; set; } = new();
}
