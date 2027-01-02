// © 2026 Wstratos & Nguyen Gia Bao. All rights reserved.
// SKADI Assistant — Proprietary (LICENSE-SKADI). Canonical repo: https://github.com/WStratos1101/SKADI

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace MacSkua.Skadi.Flash.Engine;

internal sealed class AqwStateStore
{
    public const long AuraExpiryGraceMs = 350L;
    public const int MaxQuestTurnInsCap = 250;
    public const int MaxShopBuysCap = 100_000;
    public const int KeptAtZeroItemId = 45739;

    public static readonly int[] RankThresholds =
        [0, 900, 3600, 10000, 22500, 44100, 78400, 129600, 202500, 302500];

    private static readonly IReadOnlyDictionary<string, long> OfficialLockCooldownsMs =
        new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase)
        {
            ["loadShop"] = 3000,
            ["loadEnhShop"] = 3000,
            ["loadHairShop"] = 3000,
            ["equipItem"] = 1500,
            ["unequipItem"] = 1500,
            ["buyItem"] = 1000,
            ["sellItem"] = 1000,
            ["getMapItem"] = 1000,
            ["tryQuestComplete"] = 1250,
            ["acceptQuest"] = 1000,
            ["doIA"] = 1000,
            ["rest"] = 1900,
            ["who"] = 3000,
            ["tfer"] = 3000,
            ["wearItem"] = 1500,
            ["unwearItem"] = 1500,
            ["addLoadout"] = 1500,
            ["removeLoadout"] = 1500,
            ["wearLoadout"] = 3000,
            ["equipLoadout"] = 3000,
            ["friendshipTalk"] = 1000,
            ["friendshipChoice"] = 1000,
            ["friendshipInfo"] = 1500,
            ["friendshipGift"] = 1500,
            ["friendshipStats"] = 3000,
            ["dungeonQueue"] = 5000,
            ["dungeonRejoin"] = 5000,
            ["dungeonMTC"] = 1000,
        };

    private static readonly HashSet<string> MiscItemTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "Item", "Note", "Quest Item", "Resource"
    };

    private static readonly Regex NumericMetaRegex = new(@"^\s*\d+\s*$", RegexOptions.Compiled);

    public object SyncRoot { get; } = new();

    public Dictionary<string, object?> LitePrefs { get; } = new(StringComparer.OrdinalIgnoreCase);

    public Dictionary<int, JObject> QuestTree { get; } = new();
    public Dictionary<int, JObject> Monsters { get; } = new();
    public Dictionary<string, JObject> UoTree { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<int, JObject> Inventory { get; } = new();
    public Dictionary<int, JObject> HouseItems { get; } = new();
    public Dictionary<int, JObject> TempItems { get; } = new();
    public Dictionary<int, JObject> BankItems { get; } = new();
    public Dictionary<int, JObject> KnownDropItems { get; } = new();
    public Dictionary<string, JObject> SelfAuras { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<int, Dictionary<string, JObject>> OtherPlayerAuras { get; } = new();
    public Dictionary<int, Dictionary<string, JObject>> MonAuras { get; } = new();
    public List<JObject> Factions { get; } = new();
    public List<JObject> Servers { get; } = new();
    public List<string> MapCells { get; } = new() { "Enter", "Boss" };
    public Dictionary<int, string> LnkPaths { get; } = new();
    public Dictionary<string, long> ActionLockTimestampsMs { get; } = new(StringComparer.OrdinalIgnoreCase);

    public List<(int ItemId, int Qty)> PendingCraftInputs { get; } = new();
    public Dictionary<int, int> PendingQuestTurnIns { get; } = new();
    public Dictionary<int, int> QuestRejectCounts { get; } = new();
    public Dictionary<int, int> QuestBackoffTier { get; } = new();
    public Dictionary<int, DateTimeOffset> QuestDesyncCooldownUntil { get; } = new();
    public HashSet<int> QuestForceSingleTurnIn { get; } = new();
    public Dictionary<int, (int Qty, DateTimeOffset AtUtc)> ServerTurnInDeductions { get; } = new();
    public Dictionary<int, (int Qty, DateTimeOffset AtUtc)> OptimisticDeductions { get; } = new();

    public DateTimeOffset LastGcdUtc = DateTimeOffset.MinValue;
    public DateTimeOffset DeadSinceUtc = DateTimeOffset.MinValue;
    public DateTimeOffset LastRespawnSentUtc = DateTimeOffset.MinValue;
    public DateTimeOffset LastAlchStartUtc = DateTimeOffset.MinValue;
    public DateTimeOffset LastInventoryResyncUtc = DateTimeOffset.MinValue;
    public DateTimeOffset LastShopAutoFixUtc = DateTimeOffset.MinValue;
    public DateTimeOffset LastBankLoadUtc = DateTimeOffset.MinValue;
    public DateTimeOffset MapLoadStartedUtc = DateTimeOffset.MinValue;

    public volatile bool IsInitialized;
    public volatile bool IsConnected;
    public volatile bool IsLoggedIn;
    public volatile bool InventoryLoaded;
    public volatile bool MapLoadInProgress;
    public volatile bool IsKicked;
    public volatile int TargetMonMapId;
    public volatile int EquippedConsumableItemId;
    public volatile bool AutoAttackActive;
    public volatile bool PendingRespawnMove;
    public volatile string? ForcedClassOverride;

    public int Uid;
    public int CharId;
    public string Token = string.Empty;
    public string Username = string.Empty;
    public string Password = string.Empty;
    public string ServerIp = string.Empty;
    public string ServerName = string.Empty;
    public int RoomId = 1;
    public string MapName = string.Empty;
    public string AreaName = string.Empty;
    public string MapFileName = string.Empty;
    public string Cell = "Enter";
    public string Pad = "Spawn";
    public string SpawnCell = "Enter";
    public string SpawnPad = "Spawn";
    public int PosX = 500;
    public int PosY = 380;
    public int WalkSpeed = 8;
    public int Hp = 1000;
    public int MaxHp = 1000;
    public int Mp = 100;
    public int MaxMp = 100;
    public int Level = 1;
    public int ClientSpoofedLevel;
    public string LastConnectError = string.Empty;
    public int PlayerState = 1; // 0=dead, 1=idle, 2=combat
    public bool Afk;
    public double Haste;
    public double ManaCostMultiplier = 1.0; // $cmc (default 1.0)
    public int Gold;
    public int Coins;
    public int Exp;
    public int ExpToLevel = 100;
    public int BagSlots = 50;
    public int BankSlots = 50;
    public int HouseSlots = 20;
    public int UpgDays = -1;
    public int AccessLevel = 1;
    public int TotalCp;
    public int CurCp;
    public int CpToRank = 100;
    public int ClassRank = 1;
    public string ClassName = string.Empty;
    public string GuildName = string.Empty;
    public string StrQuests = string.Empty;
    public long Ia0;
    public long Ia1;
    public long Id0;
    public JObject ObjData = new();
    public JObject Sta = new() { ["$tha"] = 0.0, ["$cmc"] = 1.0 };
    public JArray ActiveSkills = CreateDefaultSkillsArray();
    public JObject? ShopInfo;
    public bool LockdownPots;
    public long LockdownPotsTsMs;

    public bool IsWorldLoaded =>
        IsLoggedIn && IsConnected && InventoryLoaded &&
        !string.IsNullOrEmpty(MapName) && !string.IsNullOrEmpty(Username);

    public void ResetSessionStateLocked()
    {
        QuestTree.Clear();
        Monsters.Clear();
        UoTree.Clear();
        Inventory.Clear();
        HouseItems.Clear();
        TempItems.Clear();
        BankItems.Clear();
        KnownDropItems.Clear();
        SelfAuras.Clear();
        OtherPlayerAuras.Clear();
        MonAuras.Clear();
        Factions.Clear();
        LnkPaths.Clear();
        ActionLockTimestampsMs.Clear();
        PendingCraftInputs.Clear();
        PendingQuestTurnIns.Clear();
        QuestRejectCounts.Clear();
        QuestBackoffTier.Clear();
        QuestDesyncCooldownUntil.Clear();
        QuestForceSingleTurnIn.Clear();
        ServerTurnInDeductions.Clear();
        OptimisticDeductions.Clear();
        MapCells.Clear();
        MapCells.Add("Enter");
        ShopInfo = null;
        ObjData = new JObject();
        Sta = new JObject { ["$tha"] = 0.0, ["$cmc"] = 1.0 };
        ActiveSkills = CreateDefaultSkillsArray();
        RoomId = 1;
        MapName = string.Empty;
        AreaName = string.Empty;
        MapFileName = string.Empty;
        Cell = "Enter";
        Pad = "Spawn";
        SpawnCell = "Enter";
        SpawnPad = "Spawn";
        PendingRespawnMove = false;
        Hp = 1000;
        MaxHp = 1000;
        Mp = 100;
        MaxMp = 100;
        PlayerState = 1;
        Afk = false;
        Haste = 0.0;
        ManaCostMultiplier = 1.0;
        TargetMonMapId = 0;
        EquippedConsumableItemId = 0;
        AutoAttackActive = false;
        MapLoadInProgress = false;
        MapLoadStartedUtc = DateTimeOffset.MinValue;
        ClientSpoofedLevel = 0;
        LastConnectError = string.Empty;
        InventoryLoaded = false;
        IsKicked = false;
        LockdownPots = false;
        LockdownPotsTsMs = 0;
        LastGcdUtc = DateTimeOffset.MinValue;
        DeadSinceUtc = DateTimeOffset.MinValue;
        LastRespawnSentUtc = DateTimeOffset.MinValue;
        LastAlchStartUtc = DateTimeOffset.MinValue;
        LastInventoryResyncUtc = DateTimeOffset.MinValue;
        LastShopAutoFixUtc = DateTimeOffset.MinValue;
        LastBankLoadUtc = DateTimeOffset.MinValue;
    }

    public static JArray CreateDefaultSkillsArray() => new()
    {
        new JObject { ["ref"] = "aa", ["nam"] = "Auto Attack", ["cd"] = 2000, ["mp"] = 0, ["tgt"] = "h", ["isOK"] = true, ["ts"] = 0, ["auto"] = true },
        new JObject { ["ref"] = "a1", ["nam"] = "Skill 1", ["cd"] = 3000, ["mp"] = 10, ["tgt"] = "h", ["isOK"] = true, ["ts"] = 0 },
        new JObject { ["ref"] = "a2", ["nam"] = "Skill 2", ["cd"] = 6000, ["mp"] = 15, ["tgt"] = "h", ["isOK"] = true, ["ts"] = 0 },
        new JObject { ["ref"] = "a3", ["nam"] = "Skill 3", ["cd"] = 8000, ["mp"] = 20, ["tgt"] = "h", ["isOK"] = true, ["ts"] = 0 },
        new JObject { ["ref"] = "a4", ["nam"] = "Skill 4", ["cd"] = 12000, ["mp"] = 25, ["tgt"] = "h", ["isOK"] = true, ["ts"] = 0 },
        new JObject { ["ref"] = "i1", ["nam"] = "Potions", ["cd"] = 10000, ["mp"] = 0, ["tgt"] = "f", ["isOK"] = true, ["ts"] = 0 }
    };

    public void MarkActionLockUsedLocked(string actionName, long nowMs)
    {
        if (string.IsNullOrWhiteSpace(actionName))
            return;
        ActionLockTimestampsMs[actionName] = nowMs;
    }

    public string GetActionLockJsonLocked(string actionName)
    {
        long cd = OfficialLockCooldownsMs.TryGetValue(actionName, out long officialCd) ? officialCd : 1000;
        long ts = ActionLockTimestampsMs.TryGetValue(actionName, out long lastTs) ? lastTs : 0;
        return $"{{\"ts\":{ts},\"cd\":{cd}}}";
    }

    public double GetGcdMsLocked() =>
        1500.0 * (1.0 - Math.Clamp(Haste, -1.0, 0.5));

    public double GetEffectiveCooldownMsLocked(int rawCdMs) =>
        rawCdMs * (1.0 - Math.Clamp(Haste, -1.0, 0.5));

    public double GetManaCostMultiplierLocked()
    {
        if (double.IsNaN(ManaCostMultiplier) || double.IsInfinity(ManaCostMultiplier))
            return 1.0;
        return Math.Max(0.0, ManaCostMultiplier);
    }

    public string? GetIncapacitatingAuraReasonLocked(long nowMs)
    {
        foreach (JObject a in SelfAuras.Values)
        {
            string? rawCat = a["cat"]?.Value<string>();
            if (string.IsNullOrWhiteSpace(rawCat))
                continue;

            string cat = Regex.Replace(rawCat, @"\s+", "").ToLowerInvariant();
            if (cat is not ("stun" or "stone" or "paralyze" or "disable" or "disabled"))
                continue;

            string nam = a["nam"]?.Value<string>() ?? string.Empty;
            if (nam.Equals("Rounds Empty", StringComparison.OrdinalIgnoreCase))
                continue;

            int dur = a["dur"]?.Value<int>() ?? 0;
            long ts = a["ts"]?.Value<long>() ?? 0;
            if (dur <= 0 || ts == 0 || (nowMs - ts) < (dur * 1000L))
                return $"{nam}:{cat}";
        }
        return null;
    }

    public bool IsSelfIncapacitatedLocked(long nowMs) =>
        GetIncapacitatingAuraReasonLocked(nowMs) is not null;

    public bool HasAnyLivingMonsterInCurrentCellLocked()
    {
        if (TargetMonMapId > 0 &&
            Monsters.TryGetValue(TargetMonMapId, out JObject? primary) &&
            string.Equals(primary["strFrame"]?.Value<string>(), Cell, StringComparison.OrdinalIgnoreCase) &&
            (primary["intHP"]?.Value<int>() ?? 0) > 0 &&
            (primary["intState"]?.Value<int>() ?? 1) != 0)
        {
            return true;
        }

        foreach (JObject m in Monsters.Values)
        {
            if (string.Equals(m["strFrame"]?.Value<string>(), Cell, StringComparison.OrdinalIgnoreCase) &&
                (m["intHP"]?.Value<int>() ?? 0) > 0 &&
                (m["intState"]?.Value<int>() ?? 1) != 0)
            {
                return true;
            }
        }
        return false;
    }

    public void ClearShortCombatSelfAurasLocked(bool preservePersistent = true)
    {
        List<string> toRemove = new();
        foreach (KeyValuePair<string, JObject> kv in SelfAuras)
        {
            bool persist = kv.Value["persist"]?.Value<bool>() == true;
            if (preservePersistent && persist)
                continue;
            int dur = kv.Value["dur"]?.Value<int>() ?? 0;
            string? potType = kv.Value["potionType"]?.Value<string>();
            if (dur > 0 && dur <= 120 && string.IsNullOrWhiteSpace(potType))
                toRemove.Add(kv.Key);
        }
        foreach (string key in toRemove)
            SelfAuras.Remove(key);
    }

    public void ClearAllNonPersistentSelfAurasLocked()
    {
        List<string> toRemove = new();
        foreach (KeyValuePair<string, JObject> kv in SelfAuras)
        {
            if (kv.Value["persist"]?.Value<bool>() == true)
                continue;
            toRemove.Add(kv.Key);
        }
        foreach (string key in toRemove)
            SelfAuras.Remove(key);
    }

    public static (int Rank, int SpillPoints, int PointsToNextRank) ComputeRankProgress(int totalPoints)
    {
        int clamped = Math.Max(0, totalPoints);
        int rank = 1;
        for (int r = RankThresholds.Length; r >= 1; r--)
        {
            if (clamped >= RankThresholds[r - 1])
            {
                rank = r;
                break;
            }
        }

        int curBase = RankThresholds[rank - 1];
        int nextReq = rank < RankThresholds.Length
            ? RankThresholds[rank] - curBase
            : 0;
        int spill = Math.Max(0, clamped - curBase);
        return (rank, spill, nextReq);
    }

    public static void EnrichFactionRankFields(JObject f)
    {
        int totalRep = 0;
        if (f["iRep"] is JToken repTok && int.TryParse(repTok.ToString(), out int parsedRep))
            totalRep = parsedRep;

        (int rank, int spill, int nextReq) = ComputeRankProgress(totalRep);
        f["iRep"] = totalRep;
        f["iRank"] = rank;
        f["iSpillRep"] = spill;
        f["iRepToRank"] = nextReq;
    }

    public static int GetRequiredClassRankForSkillSlot(int index) => index switch
    {
        2 => 2,
        3 => 3,
        4 => 5,
        _ => 1
    };

    public bool IsSkillUnlockedLocked(int index, JObject sk)
    {
        if (index is >= 1 and <= 4 && ClassRank < GetRequiredClassRankForSkillSlot(index))
            return false;
        if (sk["isOK"] is JToken okTok && okTok.Type == JTokenType.Boolean && !okTok.Value<bool>())
            return false;
        return true;
    }

    public bool IsMapLoadInProgressLocked(DateTimeOffset now)
    {
        if (!MapLoadInProgress)
            return false;
        if (MapLoadStartedUtc != DateTimeOffset.MinValue && (now - MapLoadStartedUtc).TotalSeconds >= 8.0)
        {
            MapLoadInProgress = false;
            MapLoadStartedUtc = DateTimeOffset.MinValue;
            return false;
        }
        return true;
    }

    public void UpdateClassRankLocked()
    {
        (int rank, int curCp, int cpToRank) = ComputeRankProgress(TotalCp);
        ClassRank = rank;
        CurCp = curCp;
        CpToRank = cpToRank;
        ObjData["iCP"] = TotalCp;
        ObjData["iCurCP"] = curCp;
        ObjData["iCPToRank"] = cpToRank;
        ObjData["iRank"] = rank;

        for (int i = 1; i <= 4 && i < ActiveSkills.Count; i++)
        {
            if (ActiveSkills[i] is JObject sk && sk["lock"]?.Value<bool>() != true)
                sk["isOK"] = rank >= GetRequiredClassRankForSkillSlot(i);
        }

        JObject? eqClass = null;
        if (!string.IsNullOrWhiteSpace(ClassName))
        {
            eqClass = Inventory.Values.FirstOrDefault(i =>
                (string.Equals(i["sES"]?.Value<string>(), "ar", StringComparison.OrdinalIgnoreCase) ||
                 IsClassItem(i)) &&
                string.Equals(i["sName"]?.Value<string>(), ClassName, StringComparison.OrdinalIgnoreCase));
        }
        eqClass ??= Inventory.Values.FirstOrDefault(i =>
            (i["bEquip"]?.Value<int>() == 1 || i["bEquip"]?.Value<bool>() == true) &&
            (string.Equals(i["sES"]?.Value<string>(), "ar", StringComparison.OrdinalIgnoreCase) ||
             IsClassItem(i)));
        if (eqClass is not null)
            eqClass["iQty"] = TotalCp;
    }

    public void AddFactionRepLocked(int factionId, int deltaRep, string? factionName = null)
    {
        if (factionId <= 0)
            return;

        JObject? fac = Factions.FirstOrDefault(f => f["FactionID"]?.Value<int>() == factionId);
        if (fac is null)
        {
            fac = new JObject
            {
                ["FactionID"] = factionId,
                ["sName"] = factionName ?? $"Faction#{factionId}",
                ["iRep"] = Math.Max(0, deltaRep)
            };
            EnrichFactionRankFields(fac);
            Factions.Add(fac);
        }
        else
        {
            int cur = fac["iRep"]?.Value<int>() ?? 0;
            fac["iRep"] = Math.Max(0, cur + deltaRep);
            EnrichFactionRankFields(fac);
        }
    }

    public static bool IsClassItem(JObject item) =>
        string.Equals(item["sType"]?.Value<string>(), "Class", StringComparison.OrdinalIgnoreCase);

    public static bool IsHouseItem(JObject item)
    {
        string? type = item["sType"]?.Value<string>();
        return (item["bHouse"]?.Value<int>() ?? 0) == 1
            || item["bHouse"]?.Value<bool>() == true
            || type is "House" or "Wall Item" or "Floor Item" or "Guild";
    }

    public static bool IsMiscItem(JObject item)
    {
        string? type = item["sType"]?.Value<string>();
        if (string.IsNullOrEmpty(type) || !MiscItemTypes.Contains(type))
            return false;
        if (type.Equals("Item", StringComparison.OrdinalIgnoreCase))
        {
            string? meta = item["sMeta"]?.Value<string>();
            if (!string.IsNullOrWhiteSpace(meta) && NumericMetaRegex.IsMatch(meta))
                return false; // Consumables with numeric sMeta count in bag, matching InvCat.as
        }
        return true;
    }

    public static string ResolveInventoryPool(object? itemArg)
    {
        if (itemArg is null)
            return "bag";
        int bHouse = ExtractIntPropFromArg(itemArg, "bHouse", 0);
        string? itemType = ExtractStrPropFromArg(itemArg, "sType");
        if (bHouse == 1 || itemType is "House" or "Wall Item" or "Floor Item" or "Guild")
            return "house";
        if (string.Equals(itemType, "Class", StringComparison.OrdinalIgnoreCase))
            return "class";
        string? itemMeta = ExtractStrPropFromArg(itemArg, "sMeta");
        bool isMisc = !string.IsNullOrEmpty(itemType) && MiscItemTypes.Contains(itemType) &&
                      !(itemType.Equals("Item", StringComparison.OrdinalIgnoreCase) &&
                        !string.IsNullOrWhiteSpace(itemMeta) &&
                        NumericMetaRegex.IsMatch(itemMeta));
        return isMisc ? "misc" : "bag";
    }

    public int GetOwnedQuantityLocked(int itemId)
    {
        int total = 0;
        if (Inventory.TryGetValue(itemId, out JObject? inv))
            total += inv["iQty"]?.Value<int>() ?? 1;
        if (TempItems.TryGetValue(itemId, out JObject? tmp))
            total += tmp["iQty"]?.Value<int>() ?? 1;
        if (HouseItems.TryGetValue(itemId, out JObject? house))
            total += house["iQty"]?.Value<int>() ?? 1;
        return total;
    }

    public int GetOwnedQuantityForQuestLocked(int itemId)
    {
        int total = 0;
        if (Inventory.TryGetValue(itemId, out JObject? inv))
            total += inv["iQty"]?.Value<int>() ?? 1;
        if (TempItems.TryGetValue(itemId, out JObject? tmp))
            total += tmp["iQty"]?.Value<int>() ?? 1;
        return total;
    }

    public bool IsItemEquippedLocked(int itemId)
    {
        if (itemId <= 0)
            return false;
        return Inventory.TryGetValue(itemId, out JObject? inv) &&
               (inv["bEquip"]?.Value<int>() == 1 || inv["bEquip"]?.Value<bool>() == true);
    }

    public void UpsertInventoryItemLocked(int id, JObject itemData, bool isTemp, bool isHouse, int? qtyOverride = null)
    {
        if (id <= 0) return;
        Dictionary<int, JObject> target = isTemp ? TempItems : (isHouse ? HouseItems : Inventory);
        if (target.TryGetValue(id, out JObject? existing))
        {
            int nowQty = qtyOverride
                ?? itemData["iQtyNow"]?.Value<int>()
                ?? ((existing["iQty"]?.Value<int>() ?? 0) + (itemData["iQty"]?.Value<int>() ?? 1));
            int maxStack = itemData["iStk"]?.Value<int>() ?? existing["iStk"]?.Value<int>() ?? 0;
            if (isTemp && maxStack > 0 && nowQty > maxStack)
                nowQty = maxStack;
            if (nowQty <= 0)
            {
                target.Remove(id);
                if (!isTemp && !isHouse && EquippedConsumableItemId == id)
                    EquippedConsumableItemId = 0;
            }
            else
            {
                existing["iQty"] = nowQty;
            }
        }
        else
        {
            int initQty = qtyOverride ?? itemData["iQtyNow"]?.Value<int>() ?? itemData["iQty"]?.Value<int>() ?? 1;
            int maxStack = itemData["iStk"]?.Value<int>() ?? 0;
            if (isTemp && maxStack > 0 && initQty > maxStack)
                initQty = maxStack;
            if (initQty <= 0) return;
            JObject clone = (JObject)itemData.DeepClone();
            clone["ItemID"] = id;
            clone["iQty"] = initQty;
            target[id] = clone;
        }
    }

    public void ConsumeInventoryItemLocked(int itemId, int qty, bool includeTemp = true, bool includeHouse = false)
    {
        if (itemId <= 0 || qty <= 0) return;

        if (Inventory.TryGetValue(itemId, out JObject? inv))
        {
            bool isArmor = string.Equals(inv["sES"]?.Value<string>(), "ar", StringComparison.OrdinalIgnoreCase);
            int rem = (inv["iQty"]?.Value<int>() ?? 1) - qty;
            if (isArmor || rem <= 0)
            {
                Inventory.Remove(itemId);
                if (EquippedConsumableItemId == itemId)
                    EquippedConsumableItemId = 0;
            }
            else
            {
                inv["iQty"] = rem;
            }
            return;
        }

        if (includeTemp && TempItems.TryGetValue(itemId, out JObject? tmp))
        {
            int rem = (tmp["iQty"]?.Value<int>() ?? 1) - qty;
            if (rem <= 0) TempItems.Remove(itemId);
            else tmp["iQty"] = rem;
            return;
        }

        if (includeHouse && HouseItems.TryGetValue(itemId, out JObject? house))
        {
            int rem = (house["iQty"]?.Value<int>() ?? 1) - qty;
            if (rem <= 0) HouseItems.Remove(itemId);
            else house["iQty"] = rem;
        }
    }

    public void RestoreInventoryItemQtyLocked(int itemId, int deltaQty)
    {
        if (itemId <= 0 || deltaQty <= 0) return;
        if (Inventory.TryGetValue(itemId, out JObject? inv))
            inv["iQty"] = (inv["iQty"]?.Value<int>() ?? 0) + deltaQty;
        else if (TempItems.TryGetValue(itemId, out JObject? tmp))
            tmp["iQty"] = (tmp["iQty"]?.Value<int>() ?? 0) + deltaQty;
        else if (HouseItems.TryGetValue(itemId, out JObject? house))
            house["iQty"] = (house["iQty"]?.Value<int>() ?? 0) + deltaQty;
    }

    public void ConsumeByCharItemIdLocked(int charItemId, int qty, int? qtyNow = null, bool inBank = false)
    {
        if (charItemId <= 0) return;
        Dictionary<int, JObject>[] buckets = inBank
            ? [BankItems]
            : [Inventory, HouseItems];

        foreach (Dictionary<int, JObject> bucket in buckets)
        {
            JObject? match = bucket.Values.FirstOrDefault(i => i["CharItemID"]?.Value<int>() == charItemId);
            if (match is null) continue;
            int id = match["ItemID"]?.Value<int>() ?? 0;
            bool isArmor = string.Equals(match["sES"]?.Value<string>(), "ar", StringComparison.OrdinalIgnoreCase);
            int dec = qty > 0 ? qty : (match["iQty"]?.Value<int>() ?? 1);
            int rem = qtyNow ?? ((match["iQty"]?.Value<int>() ?? 1) - dec);
            if (isArmor || rem <= 0)
            {
                bucket.Remove(id);
                if (ReferenceEquals(bucket, Inventory) && EquippedConsumableItemId == id)
                    EquippedConsumableItemId = 0;
            }
            else
            {
                match["iQty"] = rem;
            }
            return;
        }
    }

    public void PruneStaleDeductionMarkersLocked(DateTimeOffset now)
    {
        const double WindowSeconds = 4.0;
        if (ServerTurnInDeductions.Count > 0)
        {
            foreach (int k in ServerTurnInDeductions.Where(kv => (now - kv.Value.AtUtc).TotalSeconds > WindowSeconds).Select(kv => kv.Key).ToList())
                ServerTurnInDeductions.Remove(k);
        }
        if (OptimisticDeductions.Count > 0)
        {
            foreach (int k in OptimisticDeductions.Where(kv => (now - kv.Value.AtUtc).TotalSeconds > WindowSeconds).Select(kv => kv.Key).ToList())
                OptimisticDeductions.Remove(k);
        }
    }

    public int GetQuestValueLocked(int slot)
    {
        if (slot < 0 || slot >= StrQuests.Length) return 0;
        return FromBase36Char(StrQuests[slot]);
    }

    public int GetAchievementLocked(string field, int idx)
    {
        if (string.IsNullOrWhiteSpace(field) || idx < 0 || idx >= 63) return 0;
        long mask = field switch
        {
            "ia0" => Ia0,
            "ia1" => Ia1,
            "id0" => Id0,
            _ => ObjData[field]?.Value<long>() ?? 0
        };
        return (mask & (1L << idx)) != 0 ? 1 : 0;
    }

    public int GetClassPointsByIdLocked(int classItemId)
    {
        if (classItemId <= 0)
            return CurCp;
        if (Inventory.TryGetValue(classItemId, out JObject? clsItem) ||
            BankItems.TryGetValue(classItemId, out clsItem))
        {
            if (clsItem["bEquip"]?.Value<int>() == 1)
                return Math.Max(TotalCp, Math.Max(CurCp, clsItem["iQty"]?.Value<int>() ?? 0));
            return clsItem["iQty"]?.Value<int>() ?? 0;
        }
        return 0;
    }

    public int GetFactionRepLocked(int facId)
    {
        JObject? f = Factions.FirstOrDefault(x => x["FactionID"]?.Value<int>() == facId);
        return f?["iRep"]?.Value<int>() ?? 0;
    }

    public string GetQuestValidationErrorLocked(JObject q)
    {
        string? sField = q["sField"]?.Value<string>();
        int iIndex = q["iIndex"]?.Value<int>() ?? -1;
        if (!string.IsNullOrWhiteSpace(sField) && iIndex >= 0 && GetAchievementLocked(sField, iIndex) != 0)
            return "Daily/Weekly/Monthly quest already completed.";

        if ((q["bUpg"]?.Value<int>() == 1 || q["bUpg"]?.Value<bool>() == true) && UpgDays < 0)
            return "Upgrade is required for this quest!";

        int iSlot = q["iSlot"]?.Value<int>() ?? -1;
        int iValue = q["iValue"]?.Value<int>() ?? 0;
        if (iSlot >= 0 && iValue > 0 && GetQuestValueLocked(iSlot) < iValue - 1)
            return "Quest has not been unlocked!";

        int iLvl = q["iLvl"]?.Value<int>() ?? 0;
        if (iLvl > Level)
            return $"Unlocks at Level {iLvl}.";

        int iClass = q["iClass"]?.Value<int>() ?? 0;
        int iReqCp = q["iReqCP"]?.Value<int>() ?? 0;
        if (iClass > 0 && GetClassPointsByIdLocked(iClass) < iReqCp)
            return "Class rank requirement not met.";

        int factionId = q["FactionID"]?.Value<int>() ?? 0;
        int iReqRep = q["iReqRep"]?.Value<int>() ?? 0;
        if (factionId > 1 && GetFactionRepLocked(factionId) < iReqRep)
            return "Reputation requirement not met.";

        if (q["reqd"] is JArray reqdArr && reqdArr.Count > 0)
        {
            foreach (JObject req in reqdArr.OfType<JObject>())
            {
                int reqId = req["ItemID"]?.Value<int>() ?? 0;
                int reqQty = Math.Max(1, req["iQty"]?.Value<int>() ?? 1);
                if (reqId > 0 && GetOwnedQuantityForQuestLocked(reqId) < reqQty)
                    return "Required accept item missing.";
            }
        }
        else if (q["oReqd"] is JObject oReqd)
        {
            foreach (JProperty prop in oReqd.Properties())
            {
                if (prop.Value is not JObject req) continue;
                int reqId = req["ItemID"]?.Value<int>() ?? (int.TryParse(prop.Name, out int pid) ? pid : 0);
                int reqQty = Math.Max(1, req["iQty"]?.Value<int>() ?? 1);
                if (reqId > 0 && GetOwnedQuantityForQuestLocked(reqId) < reqQty)
                    return "Required accept item missing.";
            }
        }

        return string.Empty;
    }

    public bool IsReacceptEnabledLocked()
    {
        if (!LitePrefs.TryGetValue("litePreference.data.bReaccept", out object? val) || val is null)
            return false;
        if (val is bool b) return b;
        string s = val.ToString()?.Trim() ?? string.Empty;
        return s.Equals("true", StringComparison.OrdinalIgnoreCase) || s == "1";
    }

    public void RecomputeQuestStatusesLocked(DateTimeOffset now)
    {
        foreach (JObject q in QuestTree.Values)
        {
            string? st = q["status"]?.Value<string>();
            if (!string.Equals(st, "p", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(st, "c", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            int qid = q["QuestID"]?.Value<int>() ?? 0;
            if (qid > 0 && QuestDesyncCooldownUntil.TryGetValue(qid, out DateTimeOffset cooldownUntil))
            {
                if (now < cooldownUntil)
                {
                    q["status"] = "p";
                    continue;
                }
                QuestDesyncCooldownUntil.Remove(qid);
            }

            if (q["turnin"] is not JArray turnins)
            {
                q["status"] = "p";
                continue;
            }

            bool allMet = true;
            foreach (JToken tok in turnins)
            {
                if (tok is not JObject req) continue;
                int reqId = req["ItemID"]?.Value<int>() ?? 0;
                int reqQty = Math.Max(1, req["iQty"]?.Value<int>() ?? 1);
                if (reqId <= 0) continue;
                if (GetOwnedQuantityForQuestLocked(reqId) < reqQty)
                {
                    allMet = false;
                    break;
                }
            }

            q["status"] = allMet ? "c" : "p";
        }
    }

    public int GetMaximumQuestTurnInsLocked(int qid)
    {
        if (qid <= 0 || !QuestTree.TryGetValue(qid, out JObject? q))
            return 0;

        bool bOnce = q["bOnce"]?.Value<int>() == 1 || q["bOnce"]?.Value<bool>() == true;
        string? sField = q["sField"]?.Value<string>();
        bool singleOnly = bOnce || !string.IsNullOrWhiteSpace(sField) || QuestForceSingleTurnIn.Contains(qid);

        if (q["turnin"] is JArray reqs && reqs.Count > 0)
        {
            int maxTurnIns = int.MaxValue;
            foreach (JObject req in reqs.OfType<JObject>())
            {
                int reqId = req["ItemID"]?.Value<int>() ?? 0;
                int reqQty = Math.Max(1, req["iQty"]?.Value<int>() ?? 1);
                if (reqId <= 0) continue;

                if (IsItemEquippedLocked(reqId))
                    return 0; // World.as:12543 "Cannot turn in equipped item(s)!"

                int owned = GetOwnedQuantityForQuestLocked(reqId);
                if (owned < reqQty)
                    return 0;

                maxTurnIns = Math.Min(maxTurnIns, owned / reqQty);
            }

            if (maxTurnIns == int.MaxValue)
                return 1;

            int capped = Math.Min(Math.Max(0, maxTurnIns), MaxQuestTurnInsCap);
            return singleOnly ? Math.Min(1, capped) : capped;
        }

        return 1;
    }

    public void ClearQuestDesyncForItemsLocked(HashSet<int> addedItemIds, bool onlyIfUnmet = false)
    {
        if (addedItemIds.Count == 0)
            return;

        foreach (KeyValuePair<int, JObject> kv in QuestTree)
        {
            int qid = kv.Key;
            if (!QuestRejectCounts.ContainsKey(qid) &&
                !QuestDesyncCooldownUntil.ContainsKey(qid) &&
                !QuestBackoffTier.ContainsKey(qid))
            {
                continue;
            }

            if (kv.Value["turnin"] is not JArray turnins)
                continue;

            bool touchesQuest = false;
            bool allMet = true;
            foreach (JObject req in turnins.OfType<JObject>())
            {
                int reqId = req["ItemID"]?.Value<int>() ?? 0;
                int reqQty = Math.Max(1, req["iQty"]?.Value<int>() ?? 1);
                if (reqId <= 0) continue;
                if (addedItemIds.Contains(reqId))
                    touchesQuest = true;
                if (GetOwnedQuantityForQuestLocked(reqId) < reqQty)
                    allMet = false;
            }

            if (touchesQuest && (!onlyIfUnmet ? allMet : !allMet))
            {
                QuestRejectCounts.Remove(qid);
                QuestDesyncCooldownUntil.Remove(qid);
                QuestBackoffTier.Remove(qid);
            }
        }
    }

    public int GetMaximumShopBuysLocked(object? itemArg)
    {
        int itemId = ExtractIntPropFromArg(itemArg, "ItemID", 0);
        JObject? item = null;
        if (itemArg is JObject jo)
            item = jo;
        else if (itemId > 0 && ShopInfo?["items"] is JArray shopItems)
            item = shopItems.OfType<JObject>().FirstOrDefault(i => i["ItemID"]?.Value<int>() == itemId);

        int maxStack = item?["iStk"]?.Value<int>() ?? ExtractIntPropFromArg(itemArg, "iStk", 100);
        if (maxStack <= 0) maxStack = 100;
        string? sEs = item?["sES"]?.Value<string>() ?? ExtractStrPropFromArg(itemArg, "sES");
        if (string.Equals(sEs, "ar", StringComparison.OrdinalIgnoreCase))
            return 1;

        int owned = itemId > 0 && Inventory.TryGetValue(itemId, out JObject? inv)
            ? inv["iQty"]?.Value<int>() ?? 0
            : 0;
        int stackRoom = maxStack - owned;
        if (stackRoom < 1)
            return 0;

        int limit = stackRoom;
        if (item is not null)
        {
            int bundle = Math.Max(1, item["iQty"]?.Value<int>() ?? 1);
            int cost = item["iCost"]?.Value<int>() ?? 0;
            if (cost > 0)
            {
                bool isCoins = item["bCoins"]?.Value<int>() == 1 || item["bCoins"]?.Value<bool>() == true;
                int affordable = (isCoins ? Coins : Gold) / cost;
                limit = Math.Min(limit, affordable);
            }

            JArray? turnIns = item["turnIn"] as JArray ?? item["turnin"] as JArray;
            if (turnIns is not null && turnIns.Count > 0)
            {
                int matBundles = int.MaxValue;
                foreach (JObject mat in turnIns.OfType<JObject>())
                {
                    int matId = mat["ItemID"]?.Value<int>() ?? 0;
                    int matQty = Math.Max(1, mat["iQty"]?.Value<int>() ?? 1);
                    if (matId <= 0) continue;
                    int have = Inventory.TryGetValue(matId, out JObject? mInv) ? (mInv["iQty"]?.Value<int>() ?? 0) : 0;
                    if (have < matQty)
                        return 0;
                    matBundles = Math.Min(matBundles, have / matQty);
                }
                if (matBundles != int.MaxValue)
                    limit = Math.Min(limit, (int)Math.Min((long)matBundles * bundle, MaxShopBuysCap));
            }

            int tokId = item["TokID"]?.Value<int>() ?? 0;
            int tokQty = item["TokQty"]?.Value<int>() ?? 0;
            if (tokId > 0 && tokQty > 0)
            {
                int tokHave = Inventory.TryGetValue(tokId, out JObject? tInv) ? (tInv["iQty"]?.Value<int>() ?? 0) : 0;
                int tokBundles = tokHave / tokQty;
                limit = Math.Min(limit, (int)Math.Min((long)tokBundles * bundle, MaxShopBuysCap));
            }
        }

        limit = Math.Min(limit, MaxShopBuysCap);
        return Math.Max(0, Math.Min(limit, stackRoom));
    }

    public static string BuildCombinedQuestString(JObject data, string fallback)
    {
        string[] keys = ["strQuests", "strQuests2", "strQuests3", "strQuests4", "strQuests5", "strQuests6", "strQuests7"];
        if (!keys.Any(k => data[k] is not null))
            return fallback;

        StringBuilder sb = new(700);
        for (int i = 0; i < keys.Length; i++)
        {
            string chunk = data[keys[i]]?.Value<string>() ?? string.Empty;
            if (chunk.Length == 0 && i > 0)
                chunk = new string('0', 100);
            else if (chunk.Length < 100 && i < keys.Length - 1)
                chunk = chunk.PadRight(100, '0');
            sb.Append(chunk);
        }
        return sb.ToString();
    }

    public static int FromBase36Char(char c) =>
        c is >= '0' and <= '9' ? c - '0'
        : c is >= 'a' and <= 'z' ? c - 'a' + 10
        : c is >= 'A' and <= 'Z' ? c - 'A' + 10
        : 0;

    public static char ToBase36Char(int val) =>
        val is >= 0 and <= 9 ? (char)('0' + val)
        : val is >= 10 and <= 35 ? (char)('a' + (val - 10))
        : '0';

    public static bool IsAuraExpired(JObject a, long nowMs)
    {
        int dur = a["dur"]?.Value<int>() ?? 0;
        long ts = a["ts"]?.Value<long>() ?? 0;
        return dur > 0 && ts > 0 && (nowMs - ts) >= (dur * 1000L + AuraExpiryGraceMs);
    }

    public static bool TryGetActiveAura(Dictionary<string, JObject> dict, string auraName, long nowMs, out JObject? aura)
    {
        aura = null;
        if (string.IsNullOrWhiteSpace(auraName) || !dict.TryGetValue(auraName, out JObject? a))
            return false;
        if (IsAuraExpired(a, nowMs))
            return false;
        aura = a;
        return true;
    }

    public static bool HasAnyNonExpiredAura(Dictionary<string, JObject> dict, long nowMs)
    {
        foreach (JObject a in dict.Values)
        {
            if (!IsAuraExpired(a, nowMs))
                return true;
        }
        return false;
    }

    public static int GetAuraStackCount(JObject a)
    {
        if (a["_stk"] is JToken s1 && s1.Type is JTokenType.Integer or JTokenType.Float)
            return Math.Max(1, (int)Math.Round(s1.Value<double>()));
        if (a["stk"] is JToken s2 && s2.Type is JTokenType.Integer or JTokenType.Float)
            return Math.Max(1, (int)Math.Round(s2.Value<double>()));
        return 1;
    }

    public static string SerializeActiveAuras(Dictionary<string, JObject> dict, long nowMs)
    {
        JArray arr = new();
        foreach (JObject a in dict.Values)
        {
            if (!IsAuraExpired(a, nowMs))
                arr.Add(a.DeepClone());
        }
        return arr.ToString(Formatting.None);
    }

    public static string SerializeAuraSnapshots(Dictionary<string, JObject> dict, long nowMs)
    {
        JArray arr = new();
        foreach (JObject a in dict.Values)
        {
            if (IsAuraExpired(a, nowMs))
                continue;

            int dur = a["dur"]?.Value<int>() ?? 0;
            long ts = a["ts"]?.Value<long>() ?? 0;
            double remaining = dur > 0 && ts > 0
                ? Math.Max(0.0, dur - (nowMs - ts) / 1000.0)
                : 0.0;
            int stacks = GetAuraStackCount(a);
            arr.Add(new JObject
            {
                ["nam"] = a["nam"]?.Value<string>() ?? string.Empty,
                ["n"] = stacks,
                ["dur"] = (double)dur,
                ["remaining"] = remaining,
                ["persist"] = a["persist"]?.Value<bool>() == true || dur <= 0,
                ["icon"] = a["icon"]?.Value<string>() ?? string.Empty,
                ["desc"] = a["desc"]?.Value<string>() ?? string.Empty
            });
        }
        return arr.ToString(Formatting.None);
    }

    public static string SerializeObjectsArray(IEnumerable<JObject> items)
    {
        using StringWriter sw = new();
        using JsonTextWriter jw = new(sw) { Formatting = Formatting.None };
        jw.WriteStartArray();
        foreach (JObject obj in items)
            obj.WriteTo(jw);
        jw.WriteEndArray();
        return sw.ToString();
    }

    public static string SerializeObjectMap(Dictionary<string, JObject> map, bool lowercaseKeys)
    {
        using StringWriter sw = new();
        using JsonTextWriter jw = new(sw) { Formatting = Formatting.None };
        jw.WriteStartObject();
        foreach (KeyValuePair<string, JObject> kv in map)
        {
            jw.WritePropertyName(lowercaseKeys ? kv.Key.ToLowerInvariant() : kv.Key);
            kv.Value.WriteTo(jw);
        }
        jw.WriteEndObject();
        return sw.ToString();
    }

    public static string SerializeIntObjectMap(Dictionary<int, JObject> map)
    {
        using StringWriter sw = new();
        using JsonTextWriter jw = new(sw) { Formatting = Formatting.None };
        jw.WriteStartObject();
        foreach (KeyValuePair<int, JObject> kv in map)
        {
            jw.WritePropertyName(kv.Key.ToString(CultureInfo.InvariantCulture));
            kv.Value.WriteTo(jw);
        }
        jw.WriteEndObject();
        return sw.ToString();
    }

    public static int ExtractItemIdFromArg(object? arg)
    {
        if (arg is null) return 0;
        if (arg is int i) return i;
        int propId = ExtractIntPropFromArg(arg, "ItemID", 0);
        if (propId > 0) return propId;
        string s = arg.ToString() ?? string.Empty;
        return int.TryParse(s, out int parsed) ? parsed : 0;
    }

    public static int ExtractIntPropFromArg(object? arg, string propName, int fallback)
    {
        if (arg is null) return fallback;
        if (arg is IDictionary<string, object> expando && expando.TryGetValue(propName, out object? v) && v is not null)
        {
            if (int.TryParse(v.ToString(), out int ev))
                return ev;
        }
        if (arg is JObject jo && jo[propName] is not null)
        {
            try { return jo[propName]!.Value<int>(); } catch { }
        }
        string s = arg.ToString() ?? string.Empty;
        Match m = Regex.Match(s, $@"""{Regex.Escape(propName)}""\s*:\s*(-?\d+)");
        return m.Success && int.TryParse(m.Groups[1].Value, out int jid) ? jid : fallback;
    }

    public static string? ExtractStrPropFromArg(object? arg, string propName)
    {
        if (arg is null) return null;
        if (arg is IDictionary<string, object> expando && expando.TryGetValue(propName, out object? v) && v is not null)
            return v.ToString();
        if (arg is JObject jo && jo[propName] is not null)
            return jo[propName]!.Value<string>();
        string s = arg.ToString() ?? string.Empty;
        Match m = Regex.Match(s, $@"""{Regex.Escape(propName)}""\s*:\s*""([^""]*)""");
        return m.Success ? m.Groups[1].Value : null;
    }
}
