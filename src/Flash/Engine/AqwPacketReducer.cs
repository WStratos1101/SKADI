// © 2026 Wstratos & Nguyen Gia Bao. All rights reserved.
// SKADI Assistant — Proprietary (LICENSE-SKADI). Canonical repo: https://github.com/WStratos1101/SKADI

using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;

namespace MacSkua.Skadi.Flash.Engine;

internal enum ReducerEffectKind
{
    SendPacket,
    EmitLog,
    RequestInventoryResync,
    TriggerBankLoad,
    BuyItemRejected,
    NotifyItemAddedToBank,
    EnrichMapCells
}

internal sealed record ReducerEffect(
    ReducerEffectKind Kind,
    string? Text = null,
    int IntArg = 0,
    string? Text2 = null,
    JObject? JsonPayload = null);

internal sealed class AqwPacketReducer
{
    private readonly AqwStateStore _state;
    private readonly Func<DateTimeOffset> _utcNow;

    public AqwPacketReducer(AqwStateStore state, Func<DateTimeOffset> utcNow)
    {
        _state = state;
        _utcNow = utcNow;
    }

    public List<ReducerEffect> ApplyStringPacket(string content)
    {
        List<ReducerEffect> effects = new();
        string[] parts = content.Split('%', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || parts[0] != "xt")
            return effects;

        string cmd = parts[1];
        switch (cmd)
        {
            case "loginResponse":
                if (parts.Length >= 4 && (parts[3].Equals("true", StringComparison.OrdinalIgnoreCase) || parts[3] == "1"))
                {
                    lock (_state.SyncRoot)
                    {
                        if (parts.Length >= 5 && int.TryParse(parts[4], out int uid) && uid > 0)
                            _state.Uid = uid;
                        if (parts.Length >= 6 && !string.IsNullOrWhiteSpace(parts[5]))
                            _state.Username = parts[5];
                    }
                }
                break;

            case "uotls":
                if (parts.Length >= 5)
                    ApplyUotlsString(parts[3], parts[4]);
                break;

            case "mtls":
                if (parts.Length >= 5 && int.TryParse(parts[3], out int monMapId) && monMapId > 0)
                    ApplyMtlsString(monMapId, parts[4]);
                break;

            case "respawnMon":
                if (parts.Length >= 4)
                    ApplyRespawnMonString(parts[3]);
                break;

            case "resTimed":
                ApplyResTimedString(parts, effects);
                break;

            case "server":
            case "warning":
                if (parts.Length >= 4)
                {
                    string text = parts[3];
                    if (text.Contains("Character load complete", StringComparison.OrdinalIgnoreCase))
                        _state.InventoryLoaded = true;
                    if (text.Contains("disconnected", StringComparison.OrdinalIgnoreCase) ||
                        text.Contains("kicked", StringComparison.OrdinalIgnoreCase))
                        _state.IsKicked = true;
                    if (string.Equals(cmd, "warning", StringComparison.OrdinalIgnoreCase) &&
                        _state.MapLoadInProgress &&
                        !text.Contains("joining", StringComparison.OrdinalIgnoreCase) &&
                        !text.Contains("loading", StringComparison.OrdinalIgnoreCase))
                    {
                        lock (_state.SyncRoot)
                        {
                            _state.MapLoadInProgress = false;
                            _state.MapLoadStartedUtc = DateTimeOffset.MinValue;
                        }
                    }
                    if (text.Contains("do not have", StringComparison.OrdinalIgnoreCase) ||
                        text.Contains("don't have", StringComparison.OrdinalIgnoreCase) ||
                        text.Contains("insufficient", StringComparison.OrdinalIgnoreCase))
                        effects.Add(new ReducerEffect(ReducerEffectKind.RequestInventoryResync, $"server warning: {text}"));
                }
                break;

            case "exitArea":
                if (parts.Length >= 4)
                {
                    lock (_state.SyncRoot)
                    {
                        if (parts.Length >= 5 && !string.IsNullOrWhiteSpace(parts[4]))
                            _state.UoTree.Remove(parts[4]);

                        if (int.TryParse(parts[3], out int leavingUid) && leavingUid > 0)
                        {
                            _state.OtherPlayerAuras.Remove(leavingUid);
                            string? keyByUid = _state.UoTree
                                .FirstOrDefault(kv => kv.Value["entID"]?.Value<int>() == leavingUid).Key;
                            if (!string.IsNullOrEmpty(keyByUid))
                                _state.UoTree.Remove(keyByUid);
                        }
                        else if (parts.Length == 4)
                        {
                            _state.UoTree.Remove(parts[3]);
                        }
                    }
                }
                break;
        }

        return effects;
    }

    public (JObject? DataObj, List<ReducerEffect> Effects) ApplyJsonPacket(string json, bool isLocalClientPacket = false)
    {
        List<ReducerEffect> effects = new();
        JObject root = JObject.Parse(json);
        if (root["b"]?["o"] is not JObject o)
            return (null, effects);

        int r = root["b"]?["r"]?.Value<int>() ?? 0;
        if (r > 0)
            _state.RoomId = r;

        string cmd = o["cmd"]?.Value<string>() ?? string.Empty;
        switch (cmd)
        {
            case "initUserData":
            case "initUserDatas":
                ParseInitUserData(o);
                break;
            case "loadInventoryBig":
            case "loadInventory":
            case "initInventory":
                ParseLoadInventory(o);
                break;
            case "loadHouseInventory":
                ParseLoadHouseInventory(o);
                break;
            case "loadFactions":
                ParseLoadFactions(o);
                break;
            case "addFaction":
                ParseAddFaction(o);
                break;
            case "buyBagSlots":
                ParseBuySlots(o, isBank: false);
                break;
            case "buyBankSlots":
                ParseBuySlots(o, isBank: true);
                break;
            case "loadBank":
                ParseLoadBank(o, effects);
                break;
            case "bankToInv":
                ParseBankTransfer(o, toInv: true, effects);
                break;
            case "bankFromInv":
                ParseBankTransfer(o, toInv: false, effects);
                break;
            case "bankSwap":
            case "bankSwapInv":
                ParseBankSwap(o, effects);
                break;
            case "xpboost":
                ParseNamedBoost(o, "iBoostXP");
                break;
            case "gboost":
                ParseNamedBoost(o, "iBoostG");
                break;
            case "repboost":
                ParseNamedBoost(o, "iBoostRep");
                break;
            case "cpboost":
                ParseNamedBoost(o, "iBoostCP");
                break;
            case "serverUseItem":
                ParseServerUseItem(o);
                break;
            case "moveToArea":
                ParseMoveToArea(o, effects);
                break;
            case "ct":
                ParseCombatTick(o);
                break;
            case "aura+":
            case "aura*":
            case "aura-":
            case "aura--":
            case "aura++":
            case "aura+p":
            case "aura=":
                ParseTopLevelAuraEvent(cmd, o);
                break;
            case "clearAuras":
                lock (_state.SyncRoot)
                    _state.ClearAllNonPersistentSelfAurasLocked();
                break;
            case "auSnap":
                ParseAuraSnapshot(o);
                break;
            case "sar":
            case "sars":
                ParseSarPacket(o);
                break;
            case "respawnMon":
                ParseRespawnMon(o);
                break;
            case "initMonData":
                ParseInitMonData(o);
                break;
            case "stu":
                ParseStatUpdate(o);
                break;
            case "uotls":
                ParseUotlsJson(o);
                break;
            case "mtls":
                ParseMonsterUpdate(o);
                break;
            case "sAct":
                ParseSkillActions(o);
                break;
            case "seia":
                ParseSeia(o);
                break;
            case "updateClass":
                ParseUpdateClass(o);
                break;
            case "equipItem":
            case "forceEquipItem":
                ParseEquipItem(o);
                break;
            case "unequipItem":
                ParseUnequipItem(o);
                break;
            case "dropItem":
                ParseDropItem(o);
                break;
            case "addItems":
            case "getDrop":
            case "forceAddItem":
                ParseAddItems(o);
                break;
            case "turnIn":
                ParseTurnIn(o);
                break;
            case "buyItem":
                ParseBuyItem(o, effects);
                break;
            case "sellItem":
                ParseSellItem(o);
                break;
            case "removeItem":
            case "deleteItem":
                ParseRemoveItem(o);
                break;
            case "removeTempItem":
                ParseRemoveTempItem(o);
                break;
            case "enhanceItemShop":
            case "enhanceItemLocal":
                ParseEnhanceItem(o);
                break;
            case "getQuests":
            case "getQuests2":
                ParseGetQuests(o);
                break;
            case "acceptQuest":
                ParseAcceptQuest(o, effects);
                break;
            case "ccqr":
                ParseCompleteQuest(o, effects);
                break;
            case "updateQuest":
                ParseUpdateQuest(o);
                break;
            case "setAchievement":
                ParseSetAchievement(o);
                break;
            case "loadShop":
                lock (_state.SyncRoot)
                    _state.ShopInfo = o["shopinfo"] as JObject ?? o;
                break;
            case "crafting":
                ParseCrafting(o, effects);
                break;
            case "addGoldExp":
                ParseAddGoldExp(o);
                break;
            case "levelUp":
                ParseLevelUp(o, isLocalClientPacket);
                break;
        }

        return (o, effects);
    }

    private void ApplyUotlsString(string user, string kvList)
    {
        bool isSelf = string.Equals(user, _state.Username, StringComparison.OrdinalIgnoreCase);
        lock (_state.SyncRoot)
        {
            bool wasDead = isSelf && (_state.PlayerState == 0 || (_state.MaxHp > 0 && _state.Hp <= 0));
            if (!_state.UoTree.TryGetValue(user, out JObject? uo))
            {
                uo = new JObject { ["uoName"] = user.ToLowerInvariant() };
                _state.UoTree[user] = uo;
            }

            foreach (string pair in kvList.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                int colon = pair.IndexOf(':');
                if (colon <= 0) continue;
                string k = pair[..colon].Trim();
                string v = pair[(colon + 1)..].Trim();

                if (int.TryParse(v, out int iv))
                    uo[k] = iv;
                else if (bool.TryParse(v, out bool bv))
                    uo[k] = bv;
                else
                    uo[k] = v;

                if (!isSelf) continue;

                switch (k)
                {
                    case "intHP" when int.TryParse(v, out int hp): _state.Hp = hp; break;
                    case "intHPMax" when int.TryParse(v, out int hpMax): _state.MaxHp = hpMax; break;
                    case "intMP" when int.TryParse(v, out int mp): _state.Mp = mp; break;
                    case "intMPMax" when int.TryParse(v, out int mpMax): _state.MaxMp = mpMax; break;
                    case "intState" when int.TryParse(v, out int st): _state.PlayerState = st; break;
                    case "intLevel" when int.TryParse(v, out int lvl): _state.Level = lvl; break;
                    case "strFrame": _state.Cell = v; break;
                    case "strPad": _state.Pad = v; break;
                    case "tx" when int.TryParse(v, out int tx): _state.PosX = tx; break;
                    case "ty" when int.TryParse(v, out int ty): _state.PosY = ty; break;
                    case "afk" when bool.TryParse(v, out bool afk): _state.Afk = afk; break;
                }
            }

            bool isNowAlive = _state.PlayerState != 0 && (_state.MaxHp <= 0 || _state.Hp > 0);
            if (isSelf && !wasDead && !isNowAlive)
                _state.ClearShortCombatSelfAurasLocked();
            if (wasDead && isNowAlive)
                _state.PendingRespawnMove = true;
        }
    }

    private void ApplyMtlsString(int monMapId, string kvList)
    {
        lock (_state.SyncRoot)
        {
            if (!_state.Monsters.TryGetValue(monMapId, out JObject? mon))
            {
                mon = new JObject { ["MonMapID"] = monMapId, ["strMonName"] = $"Monster#{monMapId}" };
                _state.Monsters[monMapId] = mon;
            }

            foreach (string pair in kvList.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                int colon = pair.IndexOf(':');
                if (colon <= 0) continue;
                string k = pair[..colon].Trim();
                string v = pair[(colon + 1)..].Trim();

                if (int.TryParse(v, out int iv))
                    mon[k] = iv;
                else if (bool.TryParse(v, out bool bv))
                    mon[k] = bv;
                else
                    mon[k] = v;
            }
        }
    }

    private void ApplyRespawnMonString(string monIdsCsv)
    {
        lock (_state.SyncRoot)
        {
            foreach (string rawId in monIdsCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!int.TryParse(rawId, out int monMapId) || monMapId <= 0)
                    continue;
                if (_state.Monsters.TryGetValue(monMapId, out JObject? mon))
                {
                    int maxHp = mon["intHPMax"]?.Value<int>() ?? 1000;
                    mon["intHP"] = maxHp;
                    mon["intState"] = 1;
                    if (_state.MonAuras.TryGetValue(monMapId, out var auras))
                        auras.Clear();
                }
            }
        }
    }

    private void ApplyResTimedString(string[] parts, List<ReducerEffect> effects)
    {
        string targetCell;
        string targetPad;
        int rid;
        lock (_state.SyncRoot)
        {
            targetCell = parts.Length >= 5 && !string.IsNullOrWhiteSpace(parts[3])
                ? parts[3]
                : (string.IsNullOrWhiteSpace(_state.SpawnCell) ? "Enter" : _state.SpawnCell);
            targetPad = parts.Length >= 5 && !string.IsNullOrWhiteSpace(parts[4])
                ? parts[4]
                : (string.IsNullOrWhiteSpace(_state.SpawnPad) ? "Spawn" : _state.SpawnPad);
            _state.Cell = targetCell;
            _state.Pad = targetPad;
            _state.PendingRespawnMove = false;
            _state.AutoAttackActive = false;
            _state.TargetMonMapId = 0;
            rid = _state.RoomId > 0 ? _state.RoomId : 1;
        }
        effects.Add(new ReducerEffect(ReducerEffectKind.SendPacket, $"%xt%zm%moveToCell%{rid}%{targetCell}%{targetPad}%"));
    }

    private void ParseStatUpdate(JObject o)
    {
        if (o["sta"] is not JObject staObj)
            return;

        lock (_state.SyncRoot)
        {
            foreach (JProperty sp in staObj.Properties())
                _state.Sta[sp.Name] = sp.Value.DeepClone();
            if (staObj["$tha"] is not null)
                _state.Haste = staObj["$tha"]!.Value<double>();
            if (staObj["$cmc"] is not null)
                _state.ManaCostMultiplier = staObj["$cmc"]!.Value<double>();
        }
    }

    private void ParseInitUserData(JObject o)
    {
        List<(int Uid, JObject Data)> entries = new();
        if (o["data"] is JObject singleData)
        {
            int singleUid = o["uid"]?.Value<int>() ?? singleData["uid"]?.Value<int>() ?? 0;
            entries.Add((singleUid, singleData));
        }
        if (o["a"] is JArray arr)
        {
            foreach (JToken tok in arr)
            {
                if (tok is JObject entry && entry["data"] is JObject d)
                    entries.Add((entry["uid"]?.Value<int>() ?? 0, d));
            }
        }
        if (entries.Count == 0) return;

        lock (_state.SyncRoot)
        {
            foreach ((int entryUid, JObject data) in entries)
            {
                string? unm = data["strUsername"]?.Value<string>();
                if (!string.IsNullOrWhiteSpace(unm))
                {
                    if (!_state.UoTree.TryGetValue(unm, out JObject? uo))
                    {
                        uo = new JObject { ["uoName"] = unm.ToLowerInvariant(), ["strFrame"] = _state.Cell, ["intState"] = 1 };
                        _state.UoTree[unm] = uo;
                    }
                    if (entryUid > 0) uo["entID"] = entryUid;
                    if (data["intHP"] is not null) uo["intHP"] = data["intHP"]!.DeepClone();
                    if (data["intHPMax"] is not null) uo["intHPMax"] = data["intHPMax"]!.DeepClone();
                    if (data["intLevel"] is not null) uo["intLevel"] = data["intLevel"]!.DeepClone();
                }

                bool isSelf = (entryUid > 0 && _state.Uid > 0 && entryUid == _state.Uid) ||
                              string.Equals(unm, _state.Username, StringComparison.OrdinalIgnoreCase);
                if (!isSelf)
                    continue;

                if (entryUid > 0) _state.Uid = entryUid;
                int parsedCharId = data["CharID"]?.Value<int>() ?? 0;
                if (parsedCharId > 0) _state.CharId = parsedCharId;
                _state.ObjData = (JObject)data.DeepClone();
                _state.Username = unm ?? _state.Username;
                _state.Hp = data["intHP"]?.Value<int>() ?? _state.Hp;
                _state.MaxHp = data["intHPMax"]?.Value<int>() ?? _state.MaxHp;
                _state.Mp = data["intMP"]?.Value<int>() ?? _state.Mp;
                _state.MaxMp = data["intMPMax"]?.Value<int>() ?? _state.MaxMp;
                _state.Level = data["intLevel"]?.Value<int>() ?? _state.Level;
                _state.Gold = data["intGold"]?.Value<int>() ?? _state.Gold;
                _state.Coins = data["intCoins"]?.Value<int>() ?? _state.Coins;
                _state.Exp = data["intExp"]?.Value<int>() ?? _state.Exp;
                _state.ExpToLevel = data["intExpToLevel"]?.Value<int>() ?? _state.ExpToLevel;
                _state.BagSlots = data["iBagSlots"]?.Value<int>() ?? _state.BagSlots;
                _state.BankSlots = data["iBankSlots"]?.Value<int>() ?? _state.BankSlots;
                _state.HouseSlots = data["iHouseSlots"]?.Value<int>() ?? _state.HouseSlots;
                _state.UpgDays = data["iUpgDays"]?.Value<int>() ?? _state.UpgDays;
                _state.AccessLevel = data["intAccessLevel"]?.Value<int>() ?? _state.AccessLevel;
                if (data["iCP"] is not null)
                {
                    _state.TotalCp = data["iCP"]!.Value<int>();
                    _state.UpdateClassRankLocked();
                }
                else
                {
                    _state.CurCp = data["iCurCP"]?.Value<int>() ?? _state.CurCp;
                    _state.CpToRank = data["iCPToRank"]?.Value<int>() ?? _state.CpToRank;
                    _state.ClassRank = data["iRank"]?.Value<int>() ?? _state.ClassRank;
                }
                _state.ClassName = data["strClassName"]?.Value<string>() ?? _state.ClassName;
                _state.GuildName = data["guild"]?["Name"]?.Value<string>() ?? _state.GuildName;
                _state.StrQuests = AqwStateStore.BuildCombinedQuestString(data, _state.StrQuests);
                _state.Ia0 = data["ia0"]?.Value<long>() ?? _state.Ia0;
                _state.Ia1 = data["ia1"]?.Value<long>() ?? _state.Ia1;
                _state.Id0 = data["id0"]?.Value<long>() ?? _state.Id0;
            }
        }
    }

    private void ParseLoadInventory(JObject o)
    {
        lock (_state.SyncRoot)
        {
            _state.InventoryLoaded = true;
            HashSet<int> changedItemIds = new();
            if (o["items"] is JArray items)
            {
                Dictionary<int, int> prevQtys = new(_state.Inventory.Count);
                foreach (KeyValuePair<int, JObject> kv in _state.Inventory)
                    prevQtys[kv.Key] = kv.Value["iQty"]?.Value<int>() ?? 0;

                _state.Inventory.Clear();
                foreach (JToken tok in items)
                {
                    if (tok is not JObject item) continue;
                    int id = item["ItemID"]?.Value<int>() ?? 0;
                    if (id <= 0) continue;
                    JObject clone = (JObject)item.DeepClone();
                    _state.Inventory[id] = clone;

                    int newQty = clone["iQty"]?.Value<int>() ?? 0;
                    if (!prevQtys.TryGetValue(id, out int oldQty) || oldQty != newQty)
                        changedItemIds.Add(id);
                    prevQtys.Remove(id);

                    if (AqwStateStore.IsClassItem(item) &&
                        (item["bEquip"]?.Value<int>() == 1 || item["bEquip"]?.Value<bool>() == true))
                    {
                        string? cn = item["sName"]?.Value<string>();
                        if (!string.IsNullOrWhiteSpace(cn))
                            _state.ClassName = cn;
                    }
                }

                foreach (int removedId in prevQtys.Keys)
                    changedItemIds.Add(removedId);
            }
            if (o["hitems"] is JArray hitems)
            {
                _state.HouseItems.Clear();
                foreach (JToken tok in hitems)
                {
                    if (tok is not JObject item) continue;
                    int id = item["ItemID"]?.Value<int>() ?? 0;
                    if (id > 0) _state.HouseItems[id] = (JObject)item.DeepClone();
                }
            }
            if (o["factions"] is JArray facs)
            {
                _state.Factions.Clear();
                foreach (JToken tok in facs)
                {
                    if (tok is not JObject f) continue;
                    JObject clone = (JObject)f.DeepClone();
                    AqwStateStore.EnrichFactionRankFields(clone);
                    _state.Factions.Add(clone);
                }
            }

            _state.ClearQuestDesyncForItemsLocked(changedItemIds, onlyIfUnmet: true);
            _state.RecomputeQuestStatusesLocked(_utcNow());
        }
    }

    private void ParseLoadHouseInventory(JObject o)
    {
        if (o["items"] is not JArray items)
            return;
        lock (_state.SyncRoot)
        {
            _state.HouseItems.Clear();
            foreach (JToken tok in items)
            {
                if (tok is not JObject item) continue;
                int id = item["ItemID"]?.Value<int>() ?? 0;
                if (id > 0) _state.HouseItems[id] = (JObject)item.DeepClone();
            }
        }
    }

    private void ParseLoadFactions(JObject o)
    {
        if (o["factions"] is not JArray facs)
            return;
        lock (_state.SyncRoot)
        {
            _state.Factions.Clear();
            foreach (JToken tok in facs)
            {
                if (tok is not JObject f) continue;
                JObject clone = (JObject)f.DeepClone();
                AqwStateStore.EnrichFactionRankFields(clone);
                _state.Factions.Add(clone);
            }
        }
    }

    private void ParseAddFaction(JObject o)
    {
        if (o["faction"] is not JObject fac)
            return;
        lock (_state.SyncRoot)
        {
            JObject clone = (JObject)fac.DeepClone();
            AqwStateStore.EnrichFactionRankFields(clone);
            int fid = clone["FactionID"]?.Value<int>() ?? 0;
            if (fid > 0)
            {
                int idx = _state.Factions.FindIndex(x => x["FactionID"]?.Value<int>() == fid);
                if (idx >= 0) _state.Factions[idx] = clone;
                else _state.Factions.Add(clone);
            }
            else
            {
                _state.Factions.Add(clone);
            }
        }
    }

    private void ParseBuySlots(JObject o, bool isBank)
    {
        if (o["bitSuccess"]?.Value<int>() != 1 && o["bSuccess"]?.Value<int>() != 1)
            return;
        int slots = o["iSlots"]?.Value<int>() ?? 0;
        if (slots <= 0) return;
        lock (_state.SyncRoot)
        {
            if (isBank) _state.BankSlots += slots;
            else _state.BagSlots += slots;
            _state.Coins = Math.Max(0, _state.Coins - slots * 200);
        }
    }

    private void ParseLoadBank(JObject o, List<ReducerEffect> effects)
    {
        IEnumerable<JObject>? items = null;
        if (o["bank"] is JArray bankArr)
            items = bankArr.OfType<JObject>();
        else if (o["bank"] is JObject bankObj && bankObj["items"] is JArray nestedArr)
            items = nestedArr.OfType<JObject>();
        else if (o["items"] is JArray itemsArr)
            items = itemsArr.OfType<JObject>();
        else if (o["bank"] is JObject bankMap)
            items = bankMap.Properties().Select(p => p.Value).OfType<JObject>();

        if (items is null)
        {
            string keys = string.Join(",", o.Properties().Select(p => $"{p.Name}:{p.Value.Type}"));
            effects.Add(new ReducerEffect(ReducerEffectKind.EmitLog, $"[BankSync] loadBank received with unexpected format: {keys}"));
            return;
        }

        int loadedCount;
        lock (_state.SyncRoot)
        {
            _state.BankItems.Clear();
            foreach (JObject item in items)
            {
                int id = item["ItemID"]?.Value<int>() ?? 0;
                if (id > 0) _state.BankItems[id] = (JObject)item.DeepClone();
            }
            loadedCount = _state.BankItems.Count;
        }
        effects.Add(new ReducerEffect(ReducerEffectKind.EmitLog, $"[BankSync] Loaded {loadedCount} bank items."));
    }

    private void ParseBankTransfer(JObject o, bool toInv, List<ReducerEffect> effects)
    {
        if (o["bitSuccess"]?.Value<int>() == 0 || o["bSuccess"]?.Value<int>() == 0)
        {
            effects.Add(new ReducerEffect(ReducerEffectKind.RequestInventoryResync, toInv ? "bankToInv rejected" : "bankFromInv rejected"));
            return;
        }
        int id = o["ItemID"]?.Value<int>() ?? 0;
        if (id <= 0) return;

        JObject? movedToBank = null;
        int movedToBankQty = 0;
        lock (_state.SyncRoot)
        {
            if (toInv)
            {
                if (_state.BankItems.Remove(id, out JObject? item))
                {
                    bool isHouse = AqwStateStore.IsHouseItem(item);
                    (isHouse ? _state.HouseItems : _state.Inventory)[id] = item;
                }
            }
            else
            {
                if (_state.Inventory.Remove(id, out JObject? item) || _state.HouseItems.Remove(id, out item))
                {
                    _state.BankItems[id] = item;
                    movedToBank = (JObject)item.DeepClone();
                    movedToBankQty = item["iQty"]?.Value<int>() ?? 1;
                    if (_state.EquippedConsumableItemId == id)
                        _state.EquippedConsumableItemId = 0;
                }
            }
            _state.RecomputeQuestStatusesLocked(_utcNow());
        }

        if (movedToBank is not null)
            effects.Add(new ReducerEffect(ReducerEffectKind.NotifyItemAddedToBank, IntArg: movedToBankQty, JsonPayload: movedToBank));
    }

    private void ParseBankSwap(JObject o, List<ReducerEffect> effects)
    {
        if (o["bitSuccess"]?.Value<int>() == 0 || o["bSuccess"]?.Value<int>() == 0)
        {
            effects.Add(new ReducerEffect(ReducerEffectKind.RequestInventoryResync, "bankSwap rejected"));
            return;
        }
        int invId = o["invItemID"]?.Value<int>() ?? o["InvItemID"]?.Value<int>()
            ?? o["invItem"]?["ItemID"]?.Value<int>() ?? 0;
        int bankId = o["bankItemID"]?.Value<int>() ?? o["BankItemID"]?.Value<int>()
            ?? o["bankItem"]?["ItemID"]?.Value<int>() ?? 0;
        if (invId <= 0 || bankId <= 0) return;

        lock (_state.SyncRoot)
        {
            if (!_state.Inventory.Remove(invId, out JObject? fromInv))
                _state.HouseItems.Remove(invId, out fromInv);
            _state.BankItems.Remove(bankId, out JObject? fromBank);

            if (fromInv is not null)
            {
                _state.BankItems[invId] = fromInv;
                if (_state.EquippedConsumableItemId == invId)
                    _state.EquippedConsumableItemId = 0;
            }
            if (fromBank is not null)
            {
                bool isHouse = AqwStateStore.IsHouseItem(fromBank);
                (isHouse ? _state.HouseItems : _state.Inventory)[bankId] = fromBank;
            }
            _state.RecomputeQuestStatusesLocked(_utcNow());
        }
    }

    private void ParseMoveToArea(JObject o, List<ReducerEffect> effects)
    {
        string? mapFile;
        string joinedMap;
        lock (_state.SyncRoot)
        {
            string prevMap = _state.MapName;
            _state.MapLoadInProgress = false;
            _state.MapLoadStartedUtc = DateTimeOffset.MinValue;
            _state.MapName = o["strMapName"]?.Value<string>() ?? _state.MapName;
            if (!string.Equals(prevMap, _state.MapName, StringComparison.OrdinalIgnoreCase))
                _state.ClientSpoofedLevel = 0;
            _state.AreaName = o["areaName"]?.Value<string>() ?? _state.MapName;
            string? mapFileStr = o["strMapFileName"]?.Value<string>();
            if (!string.IsNullOrWhiteSpace(mapFileStr))
                _state.MapFileName = mapFileStr;
            int areaId = o["areaId"]?.Value<int>() ?? 0;
            if (areaId > 0) _state.RoomId = areaId;

            _state.Monsters.Clear();
            _state.MonAuras.Clear();
            _state.OtherPlayerAuras.Clear();
            _state.UoTree.Clear();
            _state.MapCells.Clear();
            _state.MapCells.Add("Enter");
            _state.SpawnCell = "Enter";
            _state.SpawnPad = "Spawn";
            _state.PendingRespawnMove = false;
            _state.TargetMonMapId = 0;
            _state.AutoAttackActive = false;

            Dictionary<int, JObject> monDefs = new();
            if (o["mondef"] is JArray defs)
            {
                foreach (JToken tok in defs)
                {
                    if (tok is JObject d && d["MonID"] is not null)
                        monDefs[d["MonID"]!.Value<int>()] = d;
                }
            }

            Dictionary<int, (int MonId, string Frame)> monMaps = new();
            if (o["monmap"] is JArray maps)
            {
                foreach (JToken tok in maps)
                {
                    if (tok is not JObject mm) continue;
                    int mapId = mm["MonMapID"]?.Value<int>() ?? 0;
                    int monId = mm["MonID"]?.Value<int>() ?? 0;
                    string frame = mm["strFrame"]?.Value<string>() ?? "Enter";
                    if (mapId > 0) monMaps[mapId] = (monId, frame);
                    if (!string.IsNullOrWhiteSpace(frame) && !_state.MapCells.Contains(frame, StringComparer.OrdinalIgnoreCase))
                        _state.MapCells.Add(frame);
                }
            }

            if (o["monBranch"] is JArray branches)
            {
                foreach (JToken tok in branches)
                {
                    if (tok is not JObject mb) continue;
                    int mapId = mb["MonMapID"]?.Value<int>() ?? 0;
                    if (mapId <= 0) continue;

                    (int monId, string frame) = monMaps.TryGetValue(mapId, out var mm)
                        ? mm
                        : (mb["MonID"]?.Value<int>() ?? 0, mb["strFrame"]?.Value<string>() ?? "Enter");

                    JObject merged = new();
                    if (monDefs.TryGetValue(monId, out JObject? def))
                    {
                        foreach (JProperty prop in def.Properties())
                            merged[prop.Name] = prop.Value.DeepClone();
                    }
                    foreach (JProperty prop in mb.Properties())
                        merged[prop.Name] = prop.Value.DeepClone();

                    merged["MonMapID"] = mapId;
                    merged["MonID"] = monId;
                    merged["strFrame"] = frame;
                    _state.Monsters[mapId] = merged;
                }
            }

            if (o["uoBranch"] is JArray uos)
            {
                foreach (JToken tok in uos)
                {
                    if (tok is not JObject uo) continue;
                    string uoName = uo["uoName"]?.Value<string>() ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(uoName)) continue;

                    _state.UoTree[uoName] = (JObject)uo.DeepClone();
                    if (string.Equals(uoName, _state.Username, StringComparison.OrdinalIgnoreCase))
                    {
                        _state.Hp = uo["intHP"]?.Value<int>() ?? _state.Hp;
                        _state.MaxHp = uo["intHPMax"]?.Value<int>() ?? _state.MaxHp;
                        _state.Mp = uo["intMP"]?.Value<int>() ?? _state.Mp;
                        _state.MaxMp = uo["intMPMax"]?.Value<int>() ?? _state.MaxMp;
                        _state.PlayerState = uo["intState"]?.Value<int>() ?? _state.PlayerState;
                        _state.Level = uo["intLevel"]?.Value<int>() ?? _state.Level;
                        _state.Cell = uo["strFrame"]?.Value<string>() ?? _state.Cell;
                        _state.Pad = uo["strPad"]?.Value<string>() ?? _state.Pad;
                        _state.PosX = uo["tx"]?.Value<int>() ?? _state.PosX;
                        _state.PosY = uo["ty"]?.Value<int>() ?? _state.PosY;
                        _state.Afk = uo["afk"]?.Value<bool>() ?? _state.Afk;
                        int entId = uo["entID"]?.Value<int>() ?? 0;
                        if (entId > 0) _state.Uid = entId;
                    }
                }
            }

            mapFile = o["strMapFileName"]?.Value<string>()
                ?? o["sFileName"]?.Value<string>()
                ?? o["strFileName"]?.Value<string>();
            joinedMap = o["strMapName"]?.Value<string>() ?? _state.MapName;
        }

        if (!string.IsNullOrWhiteSpace(mapFile) && !string.IsNullOrWhiteSpace(joinedMap))
            effects.Add(new ReducerEffect(ReducerEffectKind.EnrichMapCells, Text: mapFile, Text2: joinedMap));
    }

    private void ParseCombatTick(JObject o)
    {
        long nowMs = _utcNow().ToUnixTimeMilliseconds();
        lock (_state.SyncRoot)
        {
            if (o["p"] is JObject pObj)
            {
                foreach (JProperty prop in pObj.Properties())
                {
                    if (prop.Value is not JObject pVal) continue;
                    if (_state.UoTree.TryGetValue(prop.Name, out JObject? uo))
                    {
                        foreach (JProperty fp in pVal.Properties())
                            uo[fp.Name] = fp.Value.DeepClone();
                    }

                    if (!string.Equals(prop.Name, _state.Username, StringComparison.OrdinalIgnoreCase))
                        continue;

                    bool wasDead = _state.PlayerState == 0 || (_state.MaxHp > 0 && _state.Hp <= 0);
                    if (pVal["intHP"] is not null) _state.Hp = pVal["intHP"]!.Value<int>();
                    if (pVal["intHPMax"] is not null) _state.MaxHp = pVal["intHPMax"]!.Value<int>();
                    if (pVal["intMP"] is not null) _state.Mp = pVal["intMP"]!.Value<int>();
                    if (pVal["intMPMax"] is not null) _state.MaxMp = pVal["intMPMax"]!.Value<int>();
                    if (pVal["intState"] is not null) _state.PlayerState = pVal["intState"]!.Value<int>();
                    bool isNowAlive = _state.PlayerState != 0 && (_state.MaxHp <= 0 || _state.Hp > 0);
                    if (!wasDead && !isNowAlive)
                        _state.ClearShortCombatSelfAurasLocked();
                    if (wasDead && isNowAlive)
                        _state.PendingRespawnMove = true;
                    if (pVal["sta"] is JObject staObj)
                    {
                        foreach (JProperty sp in staObj.Properties())
                            _state.Sta[sp.Name] = sp.Value.DeepClone();
                        if (staObj["$tha"] is not null)
                            _state.Haste = staObj["$tha"]!.Value<double>();
                        if (staObj["$cmc"] is not null)
                            _state.ManaCostMultiplier = staObj["$cmc"]!.Value<double>();
                    }
                }
            }

            if (o["m"] is JObject mObj)
            {
                foreach (JProperty prop in mObj.Properties())
                {
                    if (!int.TryParse(prop.Name, out int mapId) || prop.Value is not JObject mVal)
                        continue;
                    if (!_state.Monsters.TryGetValue(mapId, out JObject? mon))
                    {
                        mon = new JObject { ["MonMapID"] = mapId, ["strMonName"] = $"Monster#{mapId}" };
                        _state.Monsters[mapId] = mon;
                    }
                    foreach (JProperty mp in mVal.Properties())
                        mon[mp.Name] = mp.Value.DeepClone();
                }
            }

            if (o["a"] is JArray aArr)
            {
                foreach (JToken tok in aArr)
                {
                    if (tok is JObject entry)
                        ApplySingleAuraEntryLocked(entry["cmd"]?.Value<string>() ?? string.Empty, entry, nowMs);
                }
            }
        }
    }

    private void ParseTopLevelAuraEvent(string cmd, JObject entry)
    {
        long nowMs = _utcNow().ToUnixTimeMilliseconds();
        lock (_state.SyncRoot)
            ApplySingleAuraEntryLocked(cmd, entry, nowMs);
    }

    private void ApplySingleAuraEntryLocked(string aCmd, JObject entry, long nowMs)
    {
        string tInf = entry["tInf"]?.Value<string>() ?? string.Empty;
        bool isSelf = tInf.Equals($"p:{_state.Uid}", StringComparison.OrdinalIgnoreCase);
        int otherPlayerUid = 0;
        bool isOtherPlayer = !isSelf && tInf.StartsWith("p:", StringComparison.OrdinalIgnoreCase)
            && int.TryParse(tInf[2..], out otherPlayerUid) && otherPlayerUid > 0;
        int monId = 0;
        bool isMon = tInf.StartsWith("m:", StringComparison.OrdinalIgnoreCase) && int.TryParse(tInf[2..], out monId);

        Dictionary<string, JObject>? dict = null;
        if (isSelf)
            dict = _state.SelfAuras;
        else if (isOtherPlayer)
        {
            if (!_state.OtherPlayerAuras.TryGetValue(otherPlayerUid, out dict))
            {
                dict = new Dictionary<string, JObject>(StringComparer.OrdinalIgnoreCase);
                _state.OtherPlayerAuras[otherPlayerUid] = dict;
            }
        }
        else if (isMon)
        {
            if (!_state.MonAuras.TryGetValue(monId, out dict))
            {
                dict = new Dictionary<string, JObject>(StringComparer.OrdinalIgnoreCase);
                _state.MonAuras[monId] = dict;
            }
        }
        if (dict is null) return;

        IEnumerable<JObject> auraObjs = entry["auras"] is JArray list
            ? list.OfType<JObject>()
            : (entry["aura"] is JObject single ? [single] : Array.Empty<JObject>());

        foreach (JObject a in auraObjs)
        {
            string nam = a["nam"]?.Value<string>() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(nam)) continue;

            if (aCmd == "aura=")
            {
                if (dict.TryGetValue(nam, out JObject? existing) && a["stk"] is JToken eqStk &&
                    eqStk.Type is JTokenType.Integer or JTokenType.Float)
                {
                    existing["_stk"] = Math.Max(1, (int)Math.Round(eqStk.Value<double>()));
                }
                continue;
            }

            if (aCmd == "aura-")
            {
                if (a["stk"] is JToken remStk && remStk.Type is JTokenType.Integer or JTokenType.Float &&
                    remStk.Value<double>() > 0 && dict.TryGetValue(nam, out JObject? curRem))
                {
                    curRem["_stk"] = (int)Math.Round(remStk.Value<double>());
                    curRem["ts"] = nowMs;
                }
                else
                {
                    dict.Remove(nam);
                }
                continue;
            }

            if (aCmd == "aura--")
            {
                if (dict.TryGetValue(nam, out JObject? cur) && !AqwStateStore.IsAuraExpired(cur, nowMs))
                {
                    int nextStk = (a["stk"] is JToken decStkTok && decStkTok.Type is JTokenType.Integer or JTokenType.Float)
                        ? (int)Math.Round(decStkTok.Value<double>())
                        : (AqwStateStore.GetAuraStackCount(cur) - 1);
                    float curVal = TryGetFloat(cur["val"], 1f);
                    float decVal = TryGetFloat(a["val"], 1f);
                    if (decVal <= 0f) decVal = 1f;
                    float nextVal = curVal - decVal;
                    if (nextStk <= 0)
                        dict.Remove(nam);
                    else
                    {
                        cur["_stk"] = nextStk;
                        cur["ts"] = nowMs;
                        if (nextVal > 0f)
                            cur["val"] = nextVal;
                    }
                }
                else
                {
                    dict.Remove(nam);
                }
                continue;
            }

            JObject clone = (JObject)a.DeepClone();
            clone["ts"] = nowMs;
            clone["cLeaf"] = "cycle_";
            if (aCmd == "aura+p")
                clone["persist"] = true;

            bool hasExplicitStk = a["stk"] is JToken explicitStkTok &&
                explicitStkTok.Type is JTokenType.Integer or JTokenType.Float &&
                explicitStkTok.Value<double>() > 0;
            bool hasPrev = dict.TryGetValue(nam, out JObject? prev) && !AqwStateStore.IsAuraExpired(prev, nowMs);

            if (hasExplicitStk)
            {
                clone["_stk"] = Math.Max(1, (int)Math.Round(a["stk"]!.Value<double>()));
            }
            else if (aCmd == "aura++")
            {
                clone["_stk"] = hasPrev ? (AqwStateStore.GetAuraStackCount(prev!) + 1) : 1;
                if (IsNumericToken(clone["val"]))
                {
                    float addVal = TryGetFloat(clone["val"], 1f);
                    if (addVal <= 0f) addVal = 1f;
                    if (hasPrev && IsNumericToken(prev!["val"]))
                    {
                        float prevVal = TryGetFloat(prev!["val"], 1f);
                        clone["val"] = prevVal + addVal;
                    }
                    else
                    {
                        clone["val"] = addVal;
                    }
                }
            }
            else if (a["isNew"]?.Value<bool>() == false && hasPrev)
            {
                clone["_stk"] = AqwStateStore.GetAuraStackCount(prev!);
            }
            else
            {
                clone["_stk"] = 1;
            }

            dict[nam] = clone;
        }
    }

    private static bool IsNumericToken(JToken? tok) =>
        tok is not null && (tok.Type is JTokenType.Integer or JTokenType.Float ||
            (tok.Type == JTokenType.String && float.TryParse(tok.Value<string>(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _)));

    private static float TryGetFloat(JToken? tok, float fallback)
    {
        if (tok is null)
            return fallback;
        if (tok.Type is JTokenType.Integer or JTokenType.Float)
            return tok.Value<float>();
        if (tok.Type == JTokenType.String &&
            float.TryParse(tok.Value<string>(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float parsed))
            return parsed;
        return fallback;
    }

    private void ParseAuraSnapshot(JObject o)
    {
        string unm = o["unm"]?.Value<string>() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(unm) || o["au"] is not JArray auArr)
            return;

        long nowMs = _utcNow().ToUnixTimeMilliseconds();
        JObject? descMap = o["auDesc"] as JObject;

        lock (_state.SyncRoot)
        {
            Dictionary<string, JObject>? dict = null;
            if (string.Equals(unm, _state.Username, StringComparison.OrdinalIgnoreCase))
            {
                dict = _state.SelfAuras;
            }
            else if (_state.UoTree.TryGetValue(unm, out JObject? uo))
            {
                int eid = uo["entID"]?.Value<int>() ?? 0;
                if (eid > 0)
                {
                    if (!_state.OtherPlayerAuras.TryGetValue(eid, out dict))
                    {
                        dict = new Dictionary<string, JObject>(StringComparer.OrdinalIgnoreCase);
                        _state.OtherPlayerAuras[eid] = dict;
                    }
                }
            }

            if (dict is null)
                return;

            dict.Clear();
            foreach (JToken tok in auArr)
            {
                if (tok is not JArray item || item.Count < 5)
                    continue;
                string nam = item[0]?.Value<string>() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(nam))
                    continue;

                string icon = item[1]?.Value<string>() ?? string.Empty;
                double remDur = item[2]?.Value<double>() ?? 0;
                int stk = Math.Max(1, item[3]?.Value<int>() ?? 1);
                bool persist = (item[4]?.Value<int>() ?? 0) == 1;
                string desc = descMap?[nam]?.Value<string>() ?? string.Empty;

                dict[nam] = new JObject
                {
                    ["nam"] = nam,
                    ["icon"] = icon,
                    ["dur"] = (int)Math.Ceiling(Math.Max(0, remDur)),
                    ["ts"] = remDur > 0 ? nowMs : 0,
                    ["_stk"] = stk,
                    ["stk"] = stk,
                    ["val"] = 1.0,
                    ["persist"] = persist,
                    ["desc"] = desc,
                    ["cLeaf"] = "cycle_"
                };
            }
        }
    }

    private void ParseUotlsJson(JObject o)
    {
        string unm = o["unm"]?.Value<string>() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(unm) || o["o"] is not JObject uObj)
            return;

        bool isSelf = string.Equals(unm, _state.Username, StringComparison.OrdinalIgnoreCase);
        lock (_state.SyncRoot)
        {
            if (!_state.UoTree.TryGetValue(unm, out JObject? uo))
            {
                uo = new JObject { ["uoName"] = unm.ToLowerInvariant() };
                _state.UoTree[unm] = uo;
            }
            foreach (JProperty p in uObj.Properties())
                uo[p.Name] = p.Value.DeepClone();

            if (!isSelf) return;
            bool wasDead = _state.PlayerState == 0 || (_state.MaxHp > 0 && _state.Hp <= 0);
            if (uObj["intHP"] is not null) _state.Hp = uObj["intHP"]!.Value<int>();
            if (uObj["intHPMax"] is not null) _state.MaxHp = uObj["intHPMax"]!.Value<int>();
            if (uObj["intMP"] is not null) _state.Mp = uObj["intMP"]!.Value<int>();
            if (uObj["intMPMax"] is not null) _state.MaxMp = uObj["intMPMax"]!.Value<int>();
            if (uObj["intState"] is not null) _state.PlayerState = uObj["intState"]!.Value<int>();
            if (uObj["strFrame"] is not null) _state.Cell = uObj["strFrame"]!.Value<string>() ?? _state.Cell;
            if (uObj["strPad"] is not null) _state.Pad = uObj["strPad"]!.Value<string>() ?? _state.Pad;
            if (uObj["afk"] is not null) _state.Afk = uObj["afk"]!.Value<bool>();
            bool isNowAlive = _state.PlayerState != 0 && (_state.MaxHp <= 0 || _state.Hp > 0);
            if (!wasDead && !isNowAlive)
                _state.ClearShortCombatSelfAurasLocked();
            if (wasDead && isNowAlive)
                _state.PendingRespawnMove = true;
        }
    }

    private void ParseMonsterUpdate(JObject o)
    {
        int id = o["id"]?.Value<int>() ?? 0;
        if (id <= 0 || o["o"] is not JObject mObj) return;
        lock (_state.SyncRoot)
        {
            if (!_state.Monsters.TryGetValue(id, out JObject? mon))
            {
                mon = new JObject { ["MonMapID"] = id, ["strMonName"] = $"Monster#{id}" };
                _state.Monsters[id] = mon;
            }
            foreach (JProperty p in mObj.Properties())
                mon[p.Name] = p.Value.DeepClone();
        }
    }

    private void ParseInitMonData(JObject o)
    {
        if (o["mon"] is not JObject monMap)
            return;
        lock (_state.SyncRoot)
        {
            foreach (JProperty prop in monMap.Properties())
            {
                if (prop.Value is not JObject mVal) continue;
                int id = mVal["MonMapID"]?.Value<int>() ?? (int.TryParse(prop.Name, out int pid) ? pid : 0);
                if (id <= 0) continue;
                if (!_state.Monsters.TryGetValue(id, out JObject? mon))
                {
                    mon = new JObject { ["MonMapID"] = id };
                    _state.Monsters[id] = mon;
                }
                foreach (JProperty mp in mVal.Properties())
                    mon[mp.Name] = mp.Value.DeepClone();
            }
        }
    }

    private void ParseRespawnMon(JObject o)
    {
        int monMapId = o["MonMapID"]?.Value<int>() ?? o["monMapID"]?.Value<int>() ?? o["id"]?.Value<int>() ?? 0;
        if (monMapId <= 0)
            return;
        int hp = o["intHP"]?.Value<int>() ?? 0;
        lock (_state.SyncRoot)
        {
            if (_state.Monsters.TryGetValue(monMapId, out JObject? mon))
            {
                int maxHp = mon["intHPMax"]?.Value<int>() ?? 1000;
                mon["intHP"] = hp > 0 ? hp : maxHp;
                mon["intState"] = 1;
                if (_state.MonAuras.TryGetValue(monMapId, out var auras))
                    auras.Clear();
            }
        }
    }

    private void ParseSarPacket(JObject o)
    {
        JArray? actions = o["a"] as JArray ?? o["sara"] as JArray;
        if (actions is null || actions.Count == 0)
            return;

        lock (_state.SyncRoot)
        {
            foreach (JObject act in actions.OfType<JObject>())
            {
                string? tInf = act["tInf"]?.Value<string>();
                if (string.IsNullOrWhiteSpace(tInf) || !tInf.StartsWith("m:", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!int.TryParse(tInf.AsSpan(2), out int monMapId))
                    continue;
                if (!_state.Monsters.TryGetValue(monMapId, out JObject? mon))
                    continue;

                if (act["hp"] is not null)
                {
                    int newHp = Math.Max(0, act["hp"]!.Value<int>());
                    mon["intHP"] = newHp;
                    mon["intState"] = newHp > 0 ? 1 : 0;
                }
                else if (act["dmg"] is not null)
                {
                    int curHp = mon["intHP"]?.Value<int>() ?? 0;
                    int dmg = act["dmg"]!.Value<int>();
                    int newHp = Math.Max(0, curHp - dmg);
                    mon["intHP"] = newHp;
                    if (newHp == 0)
                        mon["intState"] = 0;
                }
            }
        }
    }

    private void ParseSkillActions(JObject o)
    {
        if (o["actions"]?["active"] is not JArray active)
            return;

        lock (_state.SyncRoot)
        {
            JObject? preservedSlot5 = null;
            foreach (JObject existing in _state.ActiveSkills.OfType<JObject>())
            {
                if (string.Equals(existing["ref"]?.Value<string>(), "i1", StringComparison.OrdinalIgnoreCase))
                {
                    preservedSlot5 = (JObject)existing.DeepClone();
                    preservedSlot5["ts"] = 0;
                    preservedSlot5.Remove("OldCD");
                    break;
                }
            }

            JArray nextSkills = new();
            for (int i = 0; i < 5; i++)
            {
                JObject? src = i < active.Count ? active[i] as JObject : null;
                if (src is not null)
                {
                    JObject clone = (JObject)src.DeepClone();
                    if (i is >= 1 and <= 4 && _state.ClassRank < AqwStateStore.GetRequiredClassRankForSkillSlot(i))
                        clone["isOK"] = false;
                    else
                        clone["isOK"] ??= true;
                    clone["ts"] = 0;
                    clone["lock"] = false;
                    nextSkills.Add(clone);
                }
                else
                {
                    bool unlocked = i is < 1 or > 4 || _state.ClassRank >= AqwStateStore.GetRequiredClassRankForSkillSlot(i);
                    nextSkills.Add(new JObject { ["ref"] = i == 0 ? "aa" : $"a{i}", ["isOK"] = unlocked, ["cd"] = 2000, ["mp"] = 0, ["tgt"] = "h", ["ts"] = 0 });
                }
            }

            JObject? incomingSlot5 = active.OfType<JObject>()
                .FirstOrDefault(x => string.Equals(x["ref"]?.Value<string>(), "i1", StringComparison.OrdinalIgnoreCase));

            JObject slot5 = preservedSlot5
                ?? (incomingSlot5 is not null ? (JObject)incomingSlot5.DeepClone() : new JObject { ["ref"] = "i1", ["nam"] = "Potions", ["cd"] = 10000, ["mp"] = 0, ["tgt"] = "f" });
            slot5["ref"] = "i1";
            slot5["isOK"] = true;
            slot5["ts"] = 0;
            nextSkills.Add(slot5);

            _state.ActiveSkills = nextSkills;
            _state.LockdownPots = false;
        }
    }

    private void ParseSeia(JObject o)
    {
        JObject sk = o["o"] as JObject ?? o;
        bool ok = o["iRes"] is null || o["iRes"]!.Value<int>() == 1;
        long nowMs = _utcNow().ToUnixTimeMilliseconds();

        lock (_state.SyncRoot)
        {
            _state.LockdownPots = false;
            if (!ok)
                return;

            while (_state.ActiveSkills.Count <= 5)
                _state.ActiveSkills.Add(new JObject { ["ref"] = $"a{_state.ActiveSkills.Count}", ["isOK"] = true, ["cd"] = 2000, ["mp"] = 0, ["tgt"] = "h", ["ts"] = 0 });

            JObject slot5 = _state.ActiveSkills[5] as JObject ?? new JObject { ["ref"] = "i1", ["ts"] = 0, ["cd"] = 10000 };
            slot5.Remove("tgtMax");
            slot5.Remove("tgtMin");
            slot5.Remove("auras");

            long lastTs = slot5["ts"]?.Value<long>() ?? 0;
            int prevCd = slot5["OldCD"]?.Value<int>() ?? slot5["cd"]?.Value<int>() ?? 0;
            double effPrevCd = _state.GetEffectiveCooldownMsLocked(prevCd);
            bool stillOnCooldown = lastTs > 0 && prevCd > 0 && (nowMs - lastTs) < effPrevCd;

            if (stillOnCooldown)
            {
                if (slot5["OldCD"] is null && slot5["cd"] is not null)
                    slot5["OldCD"] = slot5["cd"]!.DeepClone();
            }
            else
            {
                slot5["ts"] = 0;
                slot5.Remove("OldCD");
            }

            foreach (JProperty prop in sk.Properties())
            {
                if (prop.Name is "ref" or "typ")
                    continue;
                if (prop.Name == "nam" && !string.IsNullOrWhiteSpace(slot5["nam"]?.Value<string>()) && string.IsNullOrWhiteSpace(prop.Value?.Value<string>()))
                    continue;
                slot5[prop.Name] = prop.Value.DeepClone();
            }

            slot5["ref"] = "i1";
            slot5["isOK"] = true;
            _state.ActiveSkills[5] = slot5;
        }
    }

    private void ParseUpdateClass(JObject o)
    {
        int uid = o["uid"]?.Value<int>() ?? 0;
        if (uid > 0 && _state.Uid > 0 && uid != _state.Uid)
            return;

        lock (_state.SyncRoot)
        {
            string? clsName = o["sClassName"]?.Value<string>();
            if (!string.IsNullOrWhiteSpace(clsName))
            {
                _state.ClassName = clsName;
                _state.ObjData["strClassName"] = clsName;
            }
            if (o["iCP"] is not null)
            {
                _state.TotalCp = o["iCP"]!.Value<int>();
                _state.UpdateClassRankLocked();
            }
            if (o["sClassCat"] is not null)
                _state.ObjData["sClassCat"] = o["sClassCat"]!.DeepClone();
        }
    }

    private void ParseEquipItem(JObject o)
    {
        int id = o["ItemID"]?.Value<int>() ?? 0;
        int uid = o["uid"]?.Value<int>() ?? 0;
        if (id <= 0 || (uid > 0 && _state.Uid > 0 && uid != _state.Uid)) return;

        lock (_state.SyncRoot)
        {
            if (!_state.Inventory.TryGetValue(id, out JObject? target)) return;
            string sType = target["sType"]?.Value<string>() ?? string.Empty;
            string sES = target["sES"]?.Value<string>() ?? o["strES"]?.Value<string>() ?? string.Empty;

            foreach (JObject inv in _state.Inventory.Values)
            {
                if ((!string.IsNullOrEmpty(sES) && string.Equals(inv["sES"]?.Value<string>(), sES, StringComparison.OrdinalIgnoreCase)) ||
                    (string.Equals(sType, "Class", StringComparison.OrdinalIgnoreCase) && AqwStateStore.IsClassItem(inv)))
                {
                    inv["bEquip"] = inv["ItemID"]?.Value<int>() == id ? 1 : 0;
                }
            }
            target["bEquip"] = 1;
            if (string.Equals(sType, "Class", StringComparison.OrdinalIgnoreCase))
            {
                _state.ClassName = target["sName"]?.Value<string>() ?? _state.ClassName;
                if (target["iQty"] is JToken cpTok && int.TryParse(cpTok.ToString(), out int classCp))
                {
                    _state.TotalCp = Math.Max(0, classCp);
                    _state.UpdateClassRankLocked();
                }
            }
        }
    }

    private void ParseUnequipItem(JObject o)
    {
        int id = o["ItemID"]?.Value<int>() ?? 0;
        if (id <= 0) return;
        lock (_state.SyncRoot)
        {
            if (_state.Inventory.TryGetValue(id, out JObject? target))
                target["bEquip"] = 0;
        }
    }

    private void ParseDropItem(JObject o)
    {
        if (o["items"] is not JObject itemsObj)
            return;

        lock (_state.SyncRoot)
        {
            HashSet<int>? addedTempIds = null;
            foreach (JProperty prop in itemsObj.Properties())
            {
                if (prop.Value is not JObject it) continue;
                int id = it["ItemID"]?.Value<int>() ?? (int.TryParse(prop.Name, out int pId) ? pId : 0);
                if (id <= 0) continue;

                if (_state.KnownDropItems.Count >= 256 && !_state.KnownDropItems.ContainsKey(id))
                    _state.KnownDropItems.Clear();
                _state.KnownDropItems[id] = (JObject)it.DeepClone();

                bool isTemp = it["bTemp"]?.Value<int>() == 1 || it["bTemp"]?.Value<bool>() == true;
                if (isTemp)
                {
                    _state.UpsertInventoryItemLocked(id, it, isTemp: true, isHouse: false);
                    addedTempIds ??= new HashSet<int>();
                    addedTempIds.Add(id);
                }
            }

            if (addedTempIds is { Count: > 0 })
            {
                _state.ClearQuestDesyncForItemsLocked(addedTempIds);
                _state.RecomputeQuestStatusesLocked(_utcNow());
            }
        }
    }

    private void ParseAddItems(JObject o)
    {
        if (o["bSuccess"]?.Value<int>() == 0 || o["bitSuccess"]?.Value<int>() == 0)
            return;

        lock (_state.SyncRoot)
        {
            HashSet<int> addedItemIds = new();

            if (o["items"] is JObject itemsObj)
            {
                foreach (JProperty prop in itemsObj.Properties())
                {
                    if (prop.Value is not JObject it) continue;
                    int id = it["ItemID"]?.Value<int>() ?? (int.TryParse(prop.Name, out int pId) ? pId : 0);
                    if (id <= 0) continue;
                    addedItemIds.Add(id);
                    bool isTemp = it["bTemp"]?.Value<int>() == 1 ||
                        it["bTemp"]?.Value<bool>() == true ||
                        (it["bTemp"] is null && _state.TempItems.ContainsKey(id) && !_state.Inventory.ContainsKey(id));
                    bool isHouse = AqwStateStore.IsHouseItem(it);
                    _state.UpsertInventoryItemLocked(id, it, isTemp, isHouse);
                }
            }
            else if (o["ItemID"] is not null)
            {
                int id = o["ItemID"]!.Value<int>();
                if (id > 0) addedItemIds.Add(id);
                JObject merged = o;
                if (_state.KnownDropItems.TryGetValue(id, out JObject? cachedDrop) &&
                    string.IsNullOrWhiteSpace(o["sName"]?.Value<string>()))
                {
                    merged = (JObject)cachedDrop.DeepClone();
                    foreach (JProperty prop in o.Properties())
                        merged[prop.Name] = prop.Value.DeepClone();
                }

                bool isBank = merged["bBank"]?.Value<int>() == 1 || merged["bBank"]?.Value<bool>() == true;
                bool isTemp = merged["bTemp"]?.Value<int>() == 1 || merged["bTemp"]?.Value<bool>() == true;
                bool isHouse = AqwStateStore.IsHouseItem(merged);
                if (isBank && !isTemp)
                {
                    int addQty = merged["iQtyNow"]?.Value<int>() ?? merged["iQty"]?.Value<int>() ?? 1;
                    if (_state.BankItems.TryGetValue(id, out JObject? existingBank))
                    {
                        existingBank["iQty"] = merged["iQtyNow"]?.Value<int>()
                            ?? ((existingBank["iQty"]?.Value<int>() ?? 0) + (merged["iQty"]?.Value<int>() ?? 1));
                    }
                    else if (addQty > 0)
                    {
                        JObject clone = (JObject)merged.DeepClone();
                        clone["ItemID"] = id;
                        clone["iQty"] = addQty;
                        _state.BankItems[id] = clone;
                    }
                }
                else
                {
                    _state.UpsertInventoryItemLocked(id, merged, isTemp, isHouse);
                }
            }

            _state.ClearQuestDesyncForItemsLocked(addedItemIds);
            _state.RecomputeQuestStatusesLocked(_utcNow());
        }
    }

    private void ParseTurnIn(JObject o)
    {
        string? sItems = o["sItems"]?.Value<string>();
        if (string.IsNullOrWhiteSpace(sItems) || sItems.Length < 3)
            return;

        DateTimeOffset now = _utcNow();
        lock (_state.SyncRoot)
        {
            _state.PruneStaleDeductionMarkersLocked(now);
            foreach (string entry in sItems.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                int colon = entry.IndexOf(':');
                if (colon <= 0) continue;
                if (!int.TryParse(entry[..colon], out int itemId) || itemId <= 0) continue;
                if (!int.TryParse(entry[(colon + 1)..], out int serverQty) || serverQty <= 0) continue;

                int alreadyDeducted = 0;
                if (_state.OptimisticDeductions.TryGetValue(itemId, out var opt) &&
                    (now - opt.AtUtc).TotalSeconds <= 4.0)
                {
                    alreadyDeducted = opt.Qty;
                    _state.OptimisticDeductions.Remove(itemId);
                }

                int delta = serverQty - alreadyDeducted;
                if (delta > 0)
                    _state.ConsumeInventoryItemLocked(itemId, delta, includeTemp: true, includeHouse: true);
                else if (delta < 0)
                    _state.RestoreInventoryItemQtyLocked(itemId, -delta);

                _state.ServerTurnInDeductions[itemId] = (serverQty, now);
            }

            _state.RecomputeQuestStatusesLocked(now);
        }
    }

    private void ParseBuyItem(JObject o, List<ReducerEffect> effects)
    {
        bool ok = o["bitSuccess"]?.Value<int>() == 1 || o["bSuccess"]?.Value<int>() == 1;
        if (!ok)
        {
            string serverMsg = o["strMessage"]?.Value<string>()?.Trim()
                ?? o["msg"]?.Value<string>()?.Trim()
                ?? string.Empty;
            int rejItemId = o["ItemID"]?.Value<int>() ?? 0;
            effects.Add(new ReducerEffect(
                ReducerEffectKind.EmitLog,
                string.IsNullOrEmpty(serverMsg)
                    ? $"[Shop] buyItem rejected (ItemID={rejItemId}, no server message)"
                    : $"[Shop] buyItem rejected (ItemID={rejItemId}): {serverMsg}"));
            effects.Add(new ReducerEffect(ReducerEffectKind.BuyItemRejected, Text: serverMsg, IntArg: rejItemId));
            effects.Add(new ReducerEffect(ReducerEffectKind.RequestInventoryResync, "buyItem rejected"));
            return;
        }

        int id = o["ItemID"]?.Value<int>() ?? 0;
        int qty = Math.Max(1, o["iQty"]?.Value<int>() ?? 1);
        int shopItemId = o["ShopItemID"]?.Value<int>() ?? 0;
        DateTimeOffset now = _utcNow();

        lock (_state.SyncRoot)
        {
            _state.PruneStaleDeductionMarkersLocked(now);
            JObject? shopMatch = null;
            if (_state.ShopInfo?["items"] is JArray shopItems)
            {
                if (shopItemId > 0)
                    shopMatch = shopItems.OfType<JObject>().FirstOrDefault(i => i["ShopItemID"]?.Value<int>() == shopItemId);
                shopMatch ??= shopItems.OfType<JObject>().FirstOrDefault(i => i["ItemID"]?.Value<int>() == id);
            }

            bool isHouse = (shopMatch is not null && AqwStateStore.IsHouseItem(shopMatch)) ||
                           AqwStateStore.IsHouseItem(o);
            Dictionary<int, JObject> target = isHouse ? _state.HouseItems : _state.Inventory;

            bool isVirtual = o["virtual"]?.Value<bool>() == true;
            if (!isVirtual)
            {
                if (target.TryGetValue(id, out JObject? existing))
                {
                    existing["iQty"] = o["iQtyNow"]?.Value<int>() ?? ((existing["iQty"]?.Value<int>() ?? 0) + qty);
                }
                else if (shopMatch is not null)
                {
                    JObject clone = (JObject)shopMatch.DeepClone();
                    clone["CharItemID"] = o["CharItemID"] ?? 0;
                    clone["iQty"] = o["iQtyNow"]?.Value<int>() ?? qty;
                    clone["bEquip"] = 0;
                    target[id] = clone;
                }
            }

            if (shopMatch is not null)
            {
                int bundle = Math.Max(1, shopMatch["iQty"]?.Value<int>() ?? 1);
                int bundles = bundle > 1 ? Math.Max(1, qty / bundle) : qty;

                JArray? turnIns = shopMatch["turnIn"] as JArray ?? shopMatch["turnin"] as JArray;
                if (turnIns is not null)
                {
                    foreach (JToken tok in turnIns)
                    {
                        if (tok is not JObject req) continue;
                        int reqId = req["ItemID"]?.Value<int>() ?? 0;
                        int reqQty = Math.Max(1, req["iQty"]?.Value<int>() ?? 1) * bundles;
                        if (reqId <= 0) continue;

                        if (_state.ServerTurnInDeductions.TryGetValue(reqId, out var srvDed) &&
                            (now - srvDed.AtUtc).TotalSeconds <= 4.0)
                        {
                            _state.ServerTurnInDeductions.Remove(reqId);
                            continue;
                        }

                        _state.ConsumeInventoryItemLocked(reqId, reqQty, includeTemp: true, includeHouse: true);
                        _state.OptimisticDeductions[reqId] = (reqQty, now);
                    }
                }

                int tokId = shopMatch["TokID"]?.Value<int>() ?? 0;
                int tokQty = shopMatch["TokQty"]?.Value<int>() ?? 0;
                if (tokId > 0 && tokQty > 0)
                {
                    int totalTok = tokQty * bundles;
                    if (_state.ServerTurnInDeductions.TryGetValue(tokId, out var srvTok) &&
                        (now - srvTok.AtUtc).TotalSeconds <= 4.0)
                    {
                        _state.ServerTurnInDeductions.Remove(tokId);
                    }
                    else
                    {
                        _state.ConsumeInventoryItemLocked(tokId, totalTok, includeTemp: true, includeHouse: true);
                        _state.OptimisticDeductions[tokId] = (totalTok, now);
                    }
                }

                int cost = shopMatch["iCost"]?.Value<int>() ?? 0;
                if (cost > 0)
                {
                    bool isCoins = shopMatch["bCoins"]?.Value<int>() == 1 || shopMatch["bCoins"]?.Value<bool>() == true;
                    if (isCoins) _state.Coins = Math.Max(0, _state.Coins - cost * bundles);
                    else _state.Gold = Math.Max(0, _state.Gold - cost * bundles);
                }
            }

            _state.RecomputeQuestStatusesLocked(now);
        }
    }

    private void ParseSellItem(JObject o)
    {
        int charItemId = o["CharItemID"]?.Value<int>() ?? 0;
        int qty = o["iQty"]?.Value<int>() ?? 0;
        lock (_state.SyncRoot)
        {
            if (o["intAmount"] is not null)
            {
                if (o["bCoins"]?.Value<int>() == 1) _state.Coins += o["intAmount"]!.Value<int>();
                else if (_state.Gold < 100_000_000) _state.Gold += o["intAmount"]!.Value<int>();
            }
            _state.ConsumeByCharItemIdLocked(charItemId, qty);
            _state.RecomputeQuestStatusesLocked(_utcNow());
        }
    }

    private void ParseRemoveItem(JObject o)
    {
        int id = o["ItemID"]?.Value<int>() ?? 0;
        int charItemId = o["CharItemID"]?.Value<int>() ?? 0;
        int qty = o["iQty"]?.Value<int>() ?? 1;
        int? qtyNow = o["iQtyNow"]?.Value<int>();
        bool isBank = o["bBank"]?.Value<int>() == 1 || o["bBank"]?.Value<bool>() == true;

        lock (_state.SyncRoot)
        {
            if (isBank)
            {
                if (charItemId > 0)
                {
                    _state.ConsumeByCharItemIdLocked(charItemId, qty, qtyNow, inBank: true);
                }
                else if (id > 0 && _state.BankItems.TryGetValue(id, out JObject? bItem))
                {
                    int rem = qtyNow ?? ((bItem["iQty"]?.Value<int>() ?? 1) - Math.Max(1, qty));
                    if (rem <= 0) _state.BankItems.Remove(id);
                    else bItem["iQty"] = rem;
                }
            }
            else if (charItemId > 0)
            {
                _state.ConsumeByCharItemIdLocked(charItemId, qty, qtyNow, inBank: false);
            }
            else if (id > 0)
            {
                if (qtyNow.HasValue)
                {
                    if (_state.Inventory.TryGetValue(id, out JObject? inv))
                    {
                        if (qtyNow.Value <= 0) _state.Inventory.Remove(id);
                        else inv["iQty"] = qtyNow.Value;
                    }
                    else if (_state.HouseItems.TryGetValue(id, out JObject? h))
                    {
                        if (qtyNow.Value <= 0) _state.HouseItems.Remove(id);
                        else h["iQty"] = qtyNow.Value;
                    }
                }
                else
                {
                    _state.ConsumeInventoryItemLocked(id, qty, includeTemp: true, includeHouse: true);
                }
            }

            _state.RecomputeQuestStatusesLocked(_utcNow());
        }
    }

    private void ParseRemoveTempItem(JObject o)
    {
        int id = o["ItemID"]?.Value<int>() ?? 0;
        int qty = o["iQty"]?.Value<int>() ?? 1;
        if (id <= 0) return;
        lock (_state.SyncRoot)
        {
            if (_state.TempItems.TryGetValue(id, out JObject? tmp))
            {
                int rem = (tmp["iQty"]?.Value<int>() ?? 1) - Math.Max(1, qty);
                if (rem <= 0) _state.TempItems.Remove(id);
                else tmp["iQty"] = rem;
            }
            _state.RecomputeQuestStatusesLocked(_utcNow());
        }
    }

    private void ParseNamedBoost(JObject o, string objDataField)
    {
        string op = o["op"]?.Value<string>() ?? o["sOp"]?.Value<string>() ?? "+";
        lock (_state.SyncRoot)
        {
            if (op == "-")
                _state.ObjData.Remove(objDataField);
            else
                _state.ObjData[objDataField] = o["iSecsLeft"]?.Value<int>() ?? o["iSecs"]?.Value<int>() ?? 3600;
        }
    }

    private void ParseServerUseItem(JObject o)
    {
        if (o["bSuccess"]?.Value<int>() == 0 || o["bitSuccess"]?.Value<int>() == 0)
            return;

        lock (_state.SyncRoot)
        {
            foreach (string boostKey in new[] { "iBoostG", "iBoostCP", "iBoostRep", "iBoostXP" })
            {
                if (o[boostKey] is not null)
                    _state.ObjData[boostKey] = o[boostKey]!.DeepClone();
            }

            string op = o["sOp"]?.Value<string>() ?? o["op"]?.Value<string>() ?? string.Empty;
            if (o["sType"] is JToken stTok && stTok.Type == JTokenType.String)
            {
                string boostType = stTok.Value<string>() ?? string.Empty;
                int secs = o["iSecs"]?.Value<int>() ?? o["iSecsLeft"]?.Value<int>() ?? (op == "-" ? 0 : 3600);
                string? mappedField = boostType.ToLowerInvariant() switch
                {
                    "gold" or "g" => "iBoostG",
                    "cp" or "class" => "iBoostCP",
                    "rep" or "reputation" => "iBoostRep",
                    "xp" or "exp" => "iBoostXP",
                    _ => null
                };
                if (mappedField is not null)
                    _state.ObjData[mappedField] = secs;
            }

            int itemId = o["ItemID"]?.Value<int>() ?? 0;
            if (itemId > 0 && op != "-")
                _state.ConsumeInventoryItemLocked(itemId, 1, includeTemp: false, includeHouse: false);
        }
    }

    private void ParseEnhanceItem(JObject o)
    {
        if (o["bitSuccess"]?.Value<int>() == 0 || o["bSuccess"]?.Value<int>() == 0)
            return;

        lock (_state.SyncRoot)
        {
            if (o["iCost"] is not null)
            {
                int cost = o["iCost"]!.Value<int>();
                if (cost > 0)
                    _state.Gold = Math.Max(0, _state.Gold - cost);
            }

            HashSet<int> targetItemIds = new();
            if (o["ItemIDs"] is JArray idArr)
            {
                foreach (JToken tok in idArr)
                {
                    if (int.TryParse(tok.ToString(), out int tid) && tid > 0)
                        targetItemIds.Add(tid);
                }
            }
            int singleId = o["ItemID"]?.Value<int>() ?? 0;
            if (singleId > 0) targetItemIds.Add(singleId);

            int charItemId = o["CharItemID"]?.Value<int>() ?? 0;
            List<JObject> targets = new();
            foreach (int tid in targetItemIds)
            {
                if (_state.Inventory.TryGetValue(tid, out JObject? invItem))
                    targets.Add(invItem);
            }
            if (targets.Count == 0 && charItemId > 0)
            {
                JObject? byChar = _state.Inventory.Values.FirstOrDefault(i => i["CharItemID"]?.Value<int>() == charItemId);
                if (byChar is not null)
                    targets.Add(byChar);
            }

            foreach (JObject target in targets)
            {
                if (o["EnhID"] is not null)
                {
                    target["EnhID"] = o["EnhID"]!.DeepClone();
                    target["iEnh"] = o["EnhID"]!.DeepClone();
                }
                else if (o["iEnh"] is not null)
                {
                    target["iEnh"] = o["iEnh"]!.DeepClone();
                }

                if (o["EnhPID"] is not null)
                    target["EnhPatternID"] = o["EnhPID"]!.DeepClone();
                else if (o["EnhPatternID"] is not null)
                    target["EnhPatternID"] = o["EnhPatternID"]!.DeepClone();

                foreach (string field in new[] { "EnhLvl", "EnhRty", "EnhDPS", "EnhRng", "ProcID" })
                {
                    if (o[field] is not null)
                        target[field] = o[field]!.DeepClone();
                }
            }
        }
    }

    private void ParseCrafting(JObject o, List<ReducerEffect> effects)
    {
        bool ok = o["bSuccess"]?.Value<int>() == 1 || o["bitSuccess"]?.Value<int>() == 1;
        string sMsg = o["sMsg"]?.Value<string>() ?? o["msg"]?.Value<string>() ?? string.Empty;

        if (!ok)
        {
            lock (_state.SyncRoot)
                _state.PendingCraftInputs.Clear();
            if (sMsg.Contains("do not have", StringComparison.OrdinalIgnoreCase) ||
                sMsg.Contains("don't have", StringComparison.OrdinalIgnoreCase) ||
                sMsg.Contains("required", StringComparison.OrdinalIgnoreCase) ||
                sMsg.Contains("Rune", StringComparison.OrdinalIgnoreCase))
            {
                effects.Add(new ReducerEffect(ReducerEffectKind.RequestInventoryResync, $"crafting rejected: {sMsg}"));
            }
            return;
        }

        if (sMsg.Contains("Ready", StringComparison.OrdinalIgnoreCase))
        {
            _state.LastAlchStartUtc = _utcNow();
            return;
        }

        lock (_state.SyncRoot)
        {
            foreach ((int inputId, int inputQty) in _state.PendingCraftInputs)
                _state.ConsumeInventoryItemLocked(inputId, inputQty, includeTemp: true, includeHouse: false);
            _state.PendingCraftInputs.Clear();

            if (o["oItems"] is JObject outItems)
            {
                foreach (JProperty prop in outItems.Properties())
                {
                    if (prop.Value is not JObject it) continue;
                    int id = it["ItemID"]?.Value<int>() ?? (int.TryParse(prop.Name, out int pId) ? pId : 0);
                    if (id > 0)
                        _state.UpsertInventoryItemLocked(id, it, isTemp: false, isHouse: false);
                }
            }
        }
    }

    private void ParseGetQuests(JObject o)
    {
        if (o["quests"] is not JObject qObj) return;
        lock (_state.SyncRoot)
        {
            foreach (JProperty prop in qObj.Properties())
            {
                if (prop.Value is JObject q && int.TryParse(prop.Name, out int qid))
                {
                    string? prevStatus = _state.QuestTree.TryGetValue(qid, out JObject? existing)
                        ? existing["status"]?.Value<string>()
                        : null;
                    JObject clone = (JObject)q.DeepClone();
                    if (string.IsNullOrEmpty(clone["status"]?.Value<string>()) && !string.IsNullOrEmpty(prevStatus))
                        clone["status"] = prevStatus;
                    _state.QuestTree[qid] = clone;
                }
            }
            _state.RecomputeQuestStatusesLocked(_utcNow());
        }
    }

    private void ParseAcceptQuest(JObject o, List<ReducerEffect> effects)
    {
        int qid = o["QuestID"]?.Value<int>() ?? 0;
        if (o["bSuccess"]?.Value<int>() == 0 || o["bitSuccess"]?.Value<int>() == 0)
        {
            if (qid > 0)
            {
                lock (_state.SyncRoot)
                {
                    if (_state.QuestTree.TryGetValue(qid, out JObject? qObj))
                        qObj["status"] = null;
                }
            }
            string errMsg = o["msg"]?.Value<string>() ?? o["sMsg"]?.Value<string>() ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(errMsg))
                effects.Add(new ReducerEffect(ReducerEffectKind.EmitLog, $"[Quest] acceptQuest #{qid} rejected: {errMsg}"));
            return;
        }

        if (qid <= 0) return;
        lock (_state.SyncRoot)
        {
            if (!_state.QuestTree.TryGetValue(qid, out JObject? q))
            {
                q = new JObject { ["QuestID"] = qid };
                _state.QuestTree[qid] = q;
            }
            q["status"] = "p";
            _state.RecomputeQuestStatusesLocked(_utcNow());
        }
    }

    private void ParseCompleteQuest(JObject o, List<ReducerEffect> effects)
    {
        int qid = o["QuestID"]?.Value<int>() ?? 0;
        DateTimeOffset now = _utcNow();

        if (o["bSuccess"]?.Value<int>() == 0 || o["bitSuccess"]?.Value<int>() == 0)
        {
            string msg = o["msg"]?.Value<string>()
                ?? o["strMessage"]?.Value<string>()
                ?? o["sMsg"]?.Value<string>()
                ?? string.Empty;

            bool isPermanentLock =
                msg.Contains("Missing Badge", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("already completed", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("one time", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("daily", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("weekly", StringComparison.OrdinalIgnoreCase);

            if (isPermanentLock && qid > 0)
            {
                lock (_state.SyncRoot)
                {
                    _state.PendingQuestTurnIns.Remove(qid);
                    _state.QuestRejectCounts.Remove(qid);
                    _state.QuestBackoffTier.Remove(qid);
                    _state.QuestDesyncCooldownUntil.Remove(qid);
                    if (_state.QuestTree.TryGetValue(qid, out JObject? lockedQ))
                        lockedQ["status"] = null;
                }
                effects.Add(new ReducerEffect(ReducerEffectKind.EmitLog, $"[Quest] ccqr #{qid} locked ({msg}) - cleared active status."));
                return;
            }

            int rejectCount = 0;
            int attemptedTurnIns = 1;
            int cooldownSec = 8;

            if (qid > 0)
            {
                lock (_state.SyncRoot)
                {
                    if (_state.PendingQuestTurnIns.Remove(qid, out int pending))
                        attemptedTurnIns = Math.Max(1, pending);

                    if (attemptedTurnIns > 1)
                        _state.QuestForceSingleTurnIn.Add(qid);

                    rejectCount = _state.QuestRejectCounts.TryGetValue(qid, out int prev) ? prev + 1 : 1;
                    _state.QuestRejectCounts[qid] = rejectCount;

                    if (rejectCount >= 2)
                    {
                        int tier = _state.QuestBackoffTier.TryGetValue(qid, out int prevTier) ? prevTier + 1 : 0;
                        _state.QuestBackoffTier[qid] = Math.Min(tier, 2);
                        cooldownSec = tier switch { 0 => 8, 1 => 20, _ => 45 };
                        _state.QuestDesyncCooldownUntil[qid] = now.AddSeconds(cooldownSec);
                        _state.QuestRejectCounts[qid] = 0;
                        if (_state.QuestTree.TryGetValue(qid, out JObject? qObj))
                            qObj["status"] = "p";
                    }

                    if (_state.QuestTree.TryGetValue(qid, out JObject? rejectedQuest) &&
                        rejectedQuest["turnin"] is JArray rejectedTurnins)
                    {
                        bool clampedTemp = false;
                        foreach (JObject req in rejectedTurnins.OfType<JObject>())
                        {
                            int reqId = req["ItemID"]?.Value<int>() ?? 0;
                            int reqQty = Math.Max(1, req["iQty"]?.Value<int>() ?? 1);
                            if (reqId > 0 && _state.TempItems.TryGetValue(reqId, out JObject? tempItem))
                            {
                                int curQty = tempItem["iQty"]?.Value<int>() ?? 0;
                                int targetQty = rejectCount >= 2 ? 0 : Math.Min(curQty, Math.Max(0, reqQty - 1));
                                if (targetQty < curQty)
                                {
                                    if (targetQty <= 0)
                                        _state.TempItems.Remove(reqId);
                                    else
                                        tempItem["iQty"] = targetQty;
                                    clampedTemp = true;
                                }
                            }
                        }
                        if (clampedTemp)
                            _state.RecomputeQuestStatusesLocked(now);
                    }
                }
            }

            if (rejectCount >= 2)
                effects.Add(new ReducerEffect(ReducerEffectKind.EmitLog, $"[QuestDesync] Quest #{qid} turn-in (x{attemptedTurnIns}) rejected x{rejectCount} ({(string.IsNullOrWhiteSpace(msg) ? "desync" : msg)}) - {cooldownSec}s cooldown & inventory resync."));
            else
                effects.Add(new ReducerEffect(ReducerEffectKind.EmitLog, $"[Quest] ccqr #{qid} (x{attemptedTurnIns}) rejected: {(string.IsNullOrWhiteSpace(msg) ? "no server message" : msg)}"));

            effects.Add(new ReducerEffect(ReducerEffectKind.RequestInventoryResync, "ccqr rejected"));
            return;
        }

        string? autoReacceptPacket = null;
        lock (_state.SyncRoot)
        {
            _state.PruneStaleDeductionMarkersLocked(now);
            if (qid > 0)
            {
                _state.QuestRejectCounts.Remove(qid);
                _state.QuestBackoffTier.Remove(qid);
                _state.QuestDesyncCooldownUntil.Remove(qid);
                _state.QuestForceSingleTurnIn.Remove(qid);
            }

            int turnIns = _state.PendingQuestTurnIns.Remove(qid, out int pendingCount) ? Math.Max(1, pendingCount) : 1;
            if (qid > 0 && _state.QuestTree.TryGetValue(qid, out JObject? q))
            {
                q["status"] = null;
                string qField = q["sField"]?.Value<string>() ?? string.Empty;
                int qIndex = q["iIndex"]?.Value<int>() ?? -1;
                if (!string.IsNullOrWhiteSpace(qField) && qIndex >= 0 && qIndex < 63)
                {
                    long curMask = qField switch
                    {
                        "ia0" => _state.Ia0,
                        "ia1" => _state.Ia1,
                        "id0" => _state.Id0,
                        _ => _state.ObjData[qField]?.Value<long>() ?? 0
                    };
                    long nextMask = curMask | (1L << qIndex);
                    if (qField == "ia0") _state.Ia0 = nextMask;
                    else if (qField == "ia1") _state.Ia1 = nextMask;
                    else if (qField == "id0") _state.Id0 = nextMask;
                    _state.ObjData[qField] = nextMask;
                }

                int qSlot = q["iSlot"]?.Value<int>() ?? -1;
                int qVal = q["iValue"]?.Value<int>() ?? 0;
                if (qSlot >= 0 && qVal > 0)
                {
                    if (_state.StrQuests.Length <= qSlot)
                        _state.StrQuests = _state.StrQuests.PadRight(qSlot + 1, '0');
                    int curVal = AqwStateStore.FromBase36Char(_state.StrQuests[qSlot]);
                    if (qVal > curVal)
                    {
                        char[] chars = _state.StrQuests.ToCharArray();
                        chars[qSlot] = AqwStateStore.ToBase36Char(qVal);
                        _state.StrQuests = new string(chars);
                    }
                }

                if (q["turnin"] is JArray reqs)
                {
                    foreach (JToken tok in reqs)
                    {
                        if (tok is not JObject req) continue;
                        int reqId = req["ItemID"]?.Value<int>() ?? 0;
                        int reqQty = Math.Max(1, req["iQty"]?.Value<int>() ?? 1) * turnIns;
                        if (reqId <= 0) continue;

                        if (_state.ServerTurnInDeductions.TryGetValue(reqId, out var srvDed) &&
                            (now - srvDed.AtUtc).TotalSeconds <= 4.0)
                        {
                            _state.ServerTurnInDeductions.Remove(reqId);
                            continue;
                        }

                        _state.ConsumeInventoryItemLocked(reqId, reqQty, includeTemp: true, includeHouse: false);
                        _state.OptimisticDeductions[reqId] = (reqQty, now);
                    }
                }

                bool isOnce = q["bOnce"]?.Value<int>() > 0 || q["bOnce"]?.Value<bool>() == true;
                if (_state.IsReacceptEnabledLocked() && !isOnce && string.IsNullOrEmpty(_state.GetQuestValidationErrorLocked(q)))
                {
                    q["status"] = "p";
                    int rid = _state.RoomId > 0 ? _state.RoomId : 1;
                    _state.MarkActionLockUsedLocked("acceptQuest", now.ToUnixTimeMilliseconds());
                    autoReacceptPacket = $"%xt%zm%acceptQuest%{rid}%{qid}%";
                }
            }

            _state.RecomputeQuestStatusesLocked(now);
        }

        if (!string.IsNullOrEmpty(autoReacceptPacket))
            effects.Add(new ReducerEffect(ReducerEffectKind.SendPacket, autoReacceptPacket));
    }

    private void ParseUpdateQuest(JObject o)
    {
        int idx = o["iIndex"]?.Value<int>() ?? -1;
        int val = o["iValue"]?.Value<int>() ?? 0;
        if (idx < 0) return;
        lock (_state.SyncRoot)
        {
            char encoded = AqwStateStore.ToBase36Char(val);
            if (_state.StrQuests.Length <= idx)
                _state.StrQuests = _state.StrQuests.PadRight(idx + 1, '0');
            char[] chars = _state.StrQuests.ToCharArray();
            chars[idx] = encoded;
            _state.StrQuests = new string(chars);
        }
    }

    private void ParseSetAchievement(JObject o)
    {
        string field = o["field"]?.Value<string>() ?? o["sField"]?.Value<string>() ?? string.Empty;
        int idx = o["id"]?.Value<int>() ?? o["index"]?.Value<int>() ?? o["iIndex"]?.Value<int>() ?? -1;
        int val = o["value"]?.Value<int>() ?? o["iValue"]?.Value<int>() ?? 1;
        if (string.IsNullOrWhiteSpace(field) || idx < 0 || idx >= 63)
            return;

        lock (_state.SyncRoot)
        {
            long current = field switch
            {
                "ia0" => _state.Ia0,
                "ia1" => _state.Ia1,
                "id0" => _state.Id0,
                _ => _state.ObjData[field]?.Value<long>() ?? 0
            };

            long bit = 1L << idx;
            long updated = val > 0 ? (current | bit) : (current & ~bit);

            switch (field)
            {
                case "ia0": _state.Ia0 = updated; break;
                case "ia1": _state.Ia1 = updated; break;
                case "id0": _state.Id0 = updated; break;
            }
            _state.ObjData[field] = updated;
        }
    }

    private void ParseAddGoldExp(JObject o)
    {
        lock (_state.SyncRoot)
        {
            if (o["intGold"] is not null)
            {
                int deltaGold = o["intGold"]!.Value<int>();
                if (deltaGold > 0) _state.Gold += deltaGold;
            }
            if (o["intExp"] is not null)
            {
                int deltaExp = o["intExp"]!.Value<int>();
                if (deltaExp > 0) _state.Exp += deltaExp;
            }
            if (o["iCP"] is not null)
            {
                int deltaCp = o["iCP"]!.Value<int>();
                if (deltaCp != 0)
                {
                    _state.TotalCp = Math.Max(0, _state.TotalCp + deltaCp);
                    _state.UpdateClassRankLocked();
                }
            }
            if (o["FactionID"] is not null && o["iRep"] is not null)
            {
                int fid = o["FactionID"]!.Value<int>();
                int deltaRep = o["iRep"]!.Value<int>();
                string? fName = o["sFaction"]?.Value<string>();
                if (fid > 0 && deltaRep != 0)
                    _state.AddFactionRepLocked(fid, deltaRep, fName);
            }
        }
    }

    private void ParseLevelUp(JObject o, bool isLocalClientPacket)
    {
        lock (_state.SyncRoot)
        {
            if (isLocalClientPacket)
            {
                if (o["intLevel"] is not null)
                    _state.ClientSpoofedLevel = o["intLevel"]!.Value<int>();
                return;
            }

            if (o["intLevel"] is not null) _state.Level = o["intLevel"]!.Value<int>();
            if (o["intExpToLevel"] is not null) _state.ExpToLevel = o["intExpToLevel"]!.Value<int>();
            if (o["xp"] is not null) _state.Exp = o["xp"]!.Value<int>();
            _state.ClientSpoofedLevel = 0;
        }
    }
}
