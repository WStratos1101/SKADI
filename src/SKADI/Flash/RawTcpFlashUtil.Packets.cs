// © 2026 Wstratos & Nguyen Gia Bao. All rights reserved.
// SKADI Assistant — Proprietary (LICENSE-SKADI). Canonical repo: https://github.com/WStratos1101/SKADI

using MacSkua.Skadi.Flash.Protocol;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Skua.App.Avalonia.Bridges.Skadi;
using Skua.App.Avalonia.Flash;
using Skua.Core.Flash;
using Skua.Core.Interfaces;
using Skua.Core.Utils;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace MacSkua.Skadi.Flash;

public sealed partial class RawTcpFlashUtil
{
    private void OnInboundPacket(DecodedPacket packet)
    {
        JObject? parsedJsonDataObj = null;
        try
        {
            if (packet.Kind == PacketKind.JsonExt)
            {
                parsedJsonDataObj = ApplyJsonPacket(packet.Content);
            }
            else if (packet.Kind == PacketKind.StringExt)
            {
                ApplyStringPacket(packet.Content);
            }
            else if (packet.Kind == PacketKind.Raw && packet.Content.Length > 0 && packet.Content[0] == 'Z')
            {
                EmitLog($"[Codec] Failed to unpack Z-packet (rawLen={packet.RawByteLength}, strLen={packet.Content.Length}).");
            }
        }
        catch (Exception ex)
        {
            EmitLog($"[PacketErr] {packet.Command}: {ex.GetType().Name}: {ex.Message}");
        }

        if (!string.IsNullOrEmpty(packet.Content))
        {
            try { RawPacketReceived?.Invoke(packet.Content); } catch { }
        }

        RaiseFlashCall("packetFromServer", packet.Content);

        if (packet.Kind == PacketKind.JsonExt)
        {
            try
            {
                JObject? dataObj = parsedJsonDataObj;
                if (dataObj is null)
                {
                    JObject root = JObject.Parse(packet.Content);
                    dataObj = root["b"]?["o"] as JObject;
                }
                if (dataObj is not null)
                {
                    JObject pextEnvelope = new()
                    {
                        ["params"] = new JObject
                        {
                            ["type"] = "json",
                            ["dataObj"] = dataObj
                        }
                    };
                    RaiseFlashCall("pext", pextEnvelope.ToString(Formatting.None));
                }
            }
            catch { }
        }
        else if (packet.Kind == PacketKind.StringExt)
        {
            try
            {
                string[] parts = packet.Content.Split('%', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 3 && parts[0] == "xt")
                {
                    JArray dataArr = new() { parts[1] };
                    for (int i = 3; i < parts.Length; i++)
                        dataArr.Add(parts[i]);

                    JObject pextEnvelope = new()
                    {
                        ["params"] = new JObject
                        {
                            ["type"] = "str",
                            ["dataObj"] = dataArr
                        }
                    };
                    RaiseFlashCall("pext", pextEnvelope.ToString(Formatting.None));
                }
            }
            catch { }
        }
    }

    private void ApplyStringPacket(string content)
    {
        string[] parts = content.Split('%', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || parts[0] != "xt")
            return;

        string cmd = parts[1];
        switch (cmd)
        {
            case "loginResponse":
                if (parts.Length >= 4 && (parts[3].Equals("true", StringComparison.OrdinalIgnoreCase) || parts[3] == "1"))
                {
                    lock (_stateLock)
                    {
                        if (parts.Length >= 5 && int.TryParse(parts[4], out int uid) && uid > 0)
                            _uid = uid;
                        if (parts.Length >= 6 && !string.IsNullOrWhiteSpace(parts[5]))
                            _username = parts[5];
                    }
                }
                break;

            case "uotls":
                if (parts.Length >= 5)
                {
                    string user = parts[3];
                    ApplyUotlsString(user, parts[4]);
                }
                break;

            case "server":
            case "warning":
                if (parts.Length >= 4)
                {
                    string text = parts[3];
                    if (text.Contains("Character load complete", StringComparison.OrdinalIgnoreCase))
                        _inventoryLoaded = true;
                    if (text.Contains("disconnected", StringComparison.OrdinalIgnoreCase) ||
                        text.Contains("kicked", StringComparison.OrdinalIgnoreCase))
                        _isKicked = true;
                    if (text.Contains("do not have", StringComparison.OrdinalIgnoreCase) ||
                        text.Contains("don't have", StringComparison.OrdinalIgnoreCase) ||
                        text.Contains("insufficient", StringComparison.OrdinalIgnoreCase))
                        RequestInventoryResyncIfNeeded($"server warning: {text}");
                }
                break;

            case "exitArea":
                if (parts.Length >= 4)
                {
                    lock (_stateLock)
                    {
                        _uoTree.Remove(parts[3]);
                    }
                }
                break;
        }
    }

    private void ApplyUotlsString(string user, string kvList)
    {
        bool isSelf = string.Equals(user, _username, StringComparison.OrdinalIgnoreCase);
        lock (_stateLock)
        {
            bool wasDead = isSelf && (_playerState == 0 || (_maxHp > 0 && _hp <= 0));
            if (!_uoTree.TryGetValue(user, out JObject? uo))
            {
                uo = new JObject { ["uoName"] = user.ToLowerInvariant() };
                _uoTree[user] = uo;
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
                    case "intHP" when int.TryParse(v, out int hp): _hp = hp; break;
                    case "intHPMax" when int.TryParse(v, out int hpMax): _maxHp = hpMax; break;
                    case "intMP" when int.TryParse(v, out int mp): _mp = mp; break;
                    case "intMPMax" when int.TryParse(v, out int mpMax): _maxMp = mpMax; break;
                    case "intState" when int.TryParse(v, out int st): _playerState = st; break;
                    case "intLevel" when int.TryParse(v, out int lvl): _level = lvl; break;
                    case "strFrame": _cell = v; break;
                    case "strPad": _pad = v; break;
                    case "tx" when int.TryParse(v, out int tx): _posX = tx; break;
                    case "ty" when int.TryParse(v, out int ty): _posY = ty; break;
                    case "afk" when bool.TryParse(v, out bool afk): _afk = afk; break;
                }
            }

            if (wasDead && _playerState != 0 && (_maxHp <= 0 || _hp > 0))
                _pendingRespawnMove = true;
        }
    }

    private JObject? ApplyJsonPacket(string json)
    {
        JObject root = JObject.Parse(json);
        if (root["b"]?["o"] is not JObject o)
            return null;

        int r = root["b"]?["r"]?.Value<int>() ?? 0;
        if (r > 0)
            _roomId = r;

        string cmd = o["cmd"]?.Value<string>() ?? string.Empty;
        switch (cmd)
        {
            case "initUserData":
            case "initUserDatas":
                ParseInitUserData(o);
                break;
            case "loadInventoryBig":
            case "loadInventory":
                ParseLoadInventory(o);
                break;
            case "loadBank":
                ParseLoadBank(o);
                break;
            case "bankToInv":
                ParseBankTransfer(o, toInv: true);
                break;
            case "bankFromInv":
                ParseBankTransfer(o, toInv: false);
                break;
            case "bankSwap":
            case "bankSwapInv":
                ParseBankSwap(o);
                break;
            case "serverUseItem":
                ParseServerUseItem(o);
                break;
            case "moveToArea":
                ParseMoveToArea(o);
                break;
            case "ct":
                ParseCombatTick(o);
                break;
            case "sar":
            case "sars":
                ParseSarPacket(o);
                break;
            case "respawnMon":
                ParseRespawnMon(o);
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
            case "equipItem":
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
                ParseAddItems(o);
                break;
            case "buyItem":
                ParseBuyItem(o);
                break;
            case "sellItem":
                ParseSellItem(o);
                break;
            case "removeItem":
            case "deleteItem":
                ParseRemoveItem(o);
                break;
            case "enhanceItemShop":
            case "enhanceItemLocal":
                ParseEnhanceItem(o);
                break;
            case "getQuests":
            case "getQuests2":
                ParseGetQuests(o);
                break;
            case "forceEquipItem":
                ParseEquipItem(o);
                break;
            case "forceAddItem":
                ParseAddItems(o);
                break;
            case "removeTempItem":
                ParseRemoveTempItem(o);
                break;
            case "acceptQuest":
                ParseAcceptQuest(o);
                break;
            case "ccqr":
                ParseCompleteQuest(o);
                break;
            case "updateQuest":
                ParseUpdateQuest(o);
                break;
            case "setAchievement":
                ParseSetAchievement(o);
                break;
            case "loadShop":
                lock (_stateLock)
                {
                    _shopInfo = o["shopinfo"] as JObject ?? o;
                }
                break;
            case "crafting":
                ParseCrafting(o);
                break;
            case "addGoldExp":
                lock (_stateLock)
                {
                    if (o["intGold"] is not null) _gold += o["intGold"]!.Value<int>();
                    if (o["intExp"] is not null) _exp += o["intExp"]!.Value<int>();
                }
                break;
        }
        return o;
    }

    private void ParseStatUpdate(JObject o)
    {
        if (o["sta"] is not JObject staObj)
            return;

        lock (_stateLock)
        {
            foreach (JProperty sp in staObj.Properties())
                _sta[sp.Name] = sp.Value.DeepClone();
            if (staObj["$tha"] is not null)
                _haste = staObj["$tha"]!.Value<double>();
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

        lock (_stateLock)
        {
            foreach ((int entryUid, JObject data) in entries)
            {
                string? unm = data["strUsername"]?.Value<string>();
                if (!string.IsNullOrWhiteSpace(unm))
                {
                    if (!_uoTree.TryGetValue(unm, out JObject? uo))
                    {
                        uo = new JObject { ["uoName"] = unm.ToLowerInvariant(), ["strFrame"] = _cell, ["intState"] = 1 };
                        _uoTree[unm] = uo;
                    }
                    if (entryUid > 0) uo["entID"] = entryUid;
                    if (data["intHP"] is not null) uo["intHP"] = data["intHP"]!.DeepClone();
                    if (data["intHPMax"] is not null) uo["intHPMax"] = data["intHPMax"]!.DeepClone();
                    if (data["intLevel"] is not null) uo["intLevel"] = data["intLevel"]!.DeepClone();
                }

                bool isSelf = (entryUid > 0 && _uid > 0 && entryUid == _uid) ||
                              string.Equals(unm, _username, StringComparison.OrdinalIgnoreCase);
                if (!isSelf)
                    continue;

                if (entryUid > 0) _uid = entryUid;
                int parsedCharId = data["CharID"]?.Value<int>() ?? 0;
                if (parsedCharId > 0) _charId = parsedCharId;
                _objData = (JObject)data.DeepClone();
                _username = unm ?? _username;
                _hp = data["intHP"]?.Value<int>() ?? _hp;
                _maxHp = data["intHPMax"]?.Value<int>() ?? _maxHp;
                _mp = data["intMP"]?.Value<int>() ?? _mp;
                _maxMp = data["intMPMax"]?.Value<int>() ?? _maxMp;
                _level = data["intLevel"]?.Value<int>() ?? _level;
                _gold = data["intGold"]?.Value<int>() ?? _gold;
                _coins = data["intCoins"]?.Value<int>() ?? _coins;
                _exp = data["intExp"]?.Value<int>() ?? _exp;
                _expToLevel = data["intExpToLevel"]?.Value<int>() ?? _expToLevel;
                _bagSlots = data["iBagSlots"]?.Value<int>() ?? _bagSlots;
                _bankSlots = data["iBankSlots"]?.Value<int>() ?? _bankSlots;
                _houseSlots = data["iHouseSlots"]?.Value<int>() ?? _houseSlots;
                _upgDays = data["iUpgDays"]?.Value<int>() ?? _upgDays;
                _accessLevel = data["intAccessLevel"]?.Value<int>() ?? _accessLevel;
                _curCp = data["iCurCP"]?.Value<int>() ?? _curCp;
                _cpToRank = data["iCPToRank"]?.Value<int>() ?? _cpToRank;
                _classRank = data["iRank"]?.Value<int>() ?? _classRank;
                _className = data["strClassName"]?.Value<string>() ?? _className;
                _guildName = data["guild"]?["Name"]?.Value<string>() ?? _guildName;
                _strQuests = BuildCombinedQuestString(data, _strQuests);
                _ia0 = data["ia0"]?.Value<long>() ?? _ia0;
                _ia1 = data["ia1"]?.Value<long>() ?? _ia1;
                _id0 = data["id0"]?.Value<long>() ?? _id0;
            }
        }
    }

    private void ParseLoadInventory(JObject o)
    {
        lock (_stateLock)
        {
            _inventoryLoaded = true;
            if (o["items"] is JArray items)
            {
                _inventory.Clear();
                foreach (JToken tok in items)
                {
                    if (tok is not JObject item) continue;
                    int id = item["ItemID"]?.Value<int>() ?? 0;
                    if (id <= 0) continue;
                    _inventory[id] = (JObject)item.DeepClone();
                    if (string.Equals(item["sType"]?.Value<string>(), "Class", StringComparison.OrdinalIgnoreCase) &&
                        (item["bEquip"]?.Value<int>() == 1 || item["bEquip"]?.Value<bool>() == true))
                    {
                        string? cn = item["sName"]?.Value<string>();
                        if (!string.IsNullOrWhiteSpace(cn))
                            _className = cn;
                    }
                }
            }
            if (o["hitems"] is JArray hitems)
            {
                _houseItems.Clear();
                foreach (JToken tok in hitems)
                {
                    if (tok is not JObject item) continue;
                    int id = item["ItemID"]?.Value<int>() ?? 0;
                    if (id > 0) _houseItems[id] = (JObject)item.DeepClone();
                }
            }
            if (o["factions"] is JArray facs)
            {
                _factions.Clear();
                foreach (JToken tok in facs)
                {
                    if (tok is not JObject f) continue;
                    JObject clone = (JObject)f.DeepClone();
                    EnrichFactionRankFields(clone);
                    _factions.Add(clone);
                }
            }
            RecomputeQuestStatusesLocked();
        }
    }

    private void TriggerBankLoadFireAndForget()
    {
        _ = Task.Run(() => LoadBankViaHttpAsync(_sessionCts?.Token ?? CancellationToken.None), CancellationToken.None);
    }

    private async Task LoadBankViaHttpAsync(CancellationToken ct)
    {
        if (_charId <= 0 || string.IsNullOrWhiteSpace(_sToken))
            return;

        DateTimeOffset now = DateTimeOffset.UtcNow;
        lock (_stateLock)
        {
            if ((now - _lastBankLoadUtc).TotalMilliseconds < 2500.0)
                return;
            _lastBankLoadUtc = now;
        }

        if (Interlocked.CompareExchange(ref _bankLoadInFlight, 1, 0) != 0)
            return;

        try
        {
            using AqwHttpClient http = new();
            (bool ok, string body, string? err) = await http.GetBankJsonAsync(_charId, _sToken, ct).ConfigureAwait(false);
            if (!ok || string.IsNullOrWhiteSpace(body))
            {
                EmitLog($"[BankSync] HTTP bank load failed: {err ?? "empty response"}");
                return;
            }

            JToken parsed = JToken.Parse(body);
            IEnumerable<JObject>? items = parsed switch
            {
                JArray arr => arr.OfType<JObject>(),
                JObject obj when obj["bank"] is JArray bArr => bArr.OfType<JObject>(),
                JObject obj when obj["items"] is JArray iArr => iArr.OfType<JObject>(),
                JObject obj => obj.Properties().Select(p => p.Value).OfType<JObject>(),
                _ => null
            };

            if (items is null)
            {
                EmitLog($"[BankSync] Unexpected HTTP bank payload type: {parsed.Type}");
                return;
            }

            int loadedCount;
            lock (_stateLock)
            {
                _bankItems.Clear();
                foreach (JObject item in items)
                {
                    int id = item["ItemID"]?.Value<int>() ?? 0;
                    if (id > 0) _bankItems[id] = (JObject)item.DeepClone();
                }
                loadedCount = _bankItems.Count;
            }

            EmitLog($"[BankSync] Loaded {loadedCount} bank items via HTTP API.");
            RaiseFlashCall("pext", "{\"params\":{\"type\":\"json\",\"dataObj\":{\"cmd\":\"loadBank\"}}}");
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            EmitLog($"[BankSync] HTTP bank load error: {ex.Message}");
        }
        finally
        {
            Interlocked.Exchange(ref _bankLoadInFlight, 0);
        }
    }

    private void ParseLoadBank(JObject o)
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
            EmitLog($"[BankSync] loadBank received with unexpected format: {keys}");
            return;
        }

        int loadedCount;
        lock (_stateLock)
        {
            _bankItems.Clear();
            foreach (JObject item in items)
            {
                int id = item["ItemID"]?.Value<int>() ?? 0;
                if (id > 0) _bankItems[id] = (JObject)item.DeepClone();
            }
            loadedCount = _bankItems.Count;
        }
        EmitLog($"[BankSync] Loaded {loadedCount} bank items.");
    }

    private void ParseBankTransfer(JObject o, bool toInv)
    {
        if (o["bitSuccess"]?.Value<int>() == 0 || o["bSuccess"]?.Value<int>() == 0)
        {
            RequestInventoryResyncIfNeeded(toInv ? "bankToInv rejected" : "bankFromInv rejected");
            return;
        }
        int id = o["ItemID"]?.Value<int>() ?? 0;
        if (id <= 0) return;
        JObject? movedToBank = null;
        int movedToBankQty = 0;
        lock (_stateLock)
        {
            if (toInv)
            {
                if (_bankItems.Remove(id, out JObject? item))
                {
                    bool isHouse = item["bHouse"]?.Value<int>() == 1 || item["bHouse"]?.Value<bool>() == true;
                    (isHouse ? _houseItems : _inventory)[id] = item;
                }
            }
            else
            {
                if (_inventory.Remove(id, out JObject? item) || _houseItems.Remove(id, out item))
                {
                    _bankItems[id] = item;
                    movedToBank = (JObject)item.DeepClone();
                    movedToBankQty = item["iQty"]?.Value<int>() ?? 1;
                    if (_equippedConsumableItemId == id)
                        _equippedConsumableItemId = 0;
                }
            }
        }

        if (movedToBank is not null)
        {
            try
            {
                var bankItem = movedToBank.ToObject<Skua.Core.Models.Items.ItemBase>();
                if (bankItem is not null)
                {
                    CommunityToolkit.Mvvm.Messaging.StrongReferenceMessenger.Default.Send<Skua.Core.Messaging.ItemAddedToBankMessage, int>(
                        new(bankItem, movedToBankQty),
                        (int)Skua.Core.Messaging.MessageChannels.GameEvents);
                }
            }
            catch { }
        }
    }

    private void ParseBankSwap(JObject o)
    {
        if (o["bitSuccess"]?.Value<int>() == 0 || o["bSuccess"]?.Value<int>() == 0)
        {
            RequestInventoryResyncIfNeeded("bankSwap rejected");
            return;
        }
        int invId = o["invItemID"]?.Value<int>() ?? o["InvItemID"]?.Value<int>()
            ?? o["invItem"]?["ItemID"]?.Value<int>() ?? 0;
        int bankId = o["bankItemID"]?.Value<int>() ?? o["BankItemID"]?.Value<int>()
            ?? o["bankItem"]?["ItemID"]?.Value<int>() ?? 0;
        if (invId <= 0 || bankId <= 0) return;
        lock (_stateLock)
        {
            JObject? fromInv = null;
            if (!_inventory.Remove(invId, out fromInv))
                _houseItems.Remove(invId, out fromInv);
            _bankItems.Remove(bankId, out JObject? fromBank);

            if (fromInv is not null)
            {
                _bankItems[invId] = fromInv;
                if (_equippedConsumableItemId == invId)
                    _equippedConsumableItemId = 0;
            }
            if (fromBank is not null)
            {
                bool isHouse = fromBank["bHouse"]?.Value<int>() == 1 || fromBank["bHouse"]?.Value<bool>() == true;
                (isHouse ? _houseItems : _inventory)[bankId] = fromBank;
            }
        }
    }

    private void ParseMoveToArea(JObject o)
    {
        lock (_stateLock)
        {
            _mapLoadInProgress = false;
            _mapName = o["strMapName"]?.Value<string>() ?? _mapName;
            _areaName = o["areaName"]?.Value<string>() ?? _mapName;
            string? mapFileStr = o["strMapFileName"]?.Value<string>();
            if (!string.IsNullOrWhiteSpace(mapFileStr))
                _mapFileName = mapFileStr;
            int areaId = o["areaId"]?.Value<int>() ?? 0;
            if (areaId > 0) _roomId = areaId;

            _monsters.Clear();
            _monAuras.Clear();
            _otherPlayerAuras.Clear();
            _uoTree.Clear();
            _mapCells.Clear();
            _mapCells.Add("Enter");
            _spawnCell = "Enter";
            _spawnPad = "Spawn";
            _pendingRespawnMove = false;
            _targetMonMapId = 0;
            _autoAttackActive = false;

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
                    if (!string.IsNullOrWhiteSpace(frame) && !_mapCells.Contains(frame, StringComparer.OrdinalIgnoreCase))
                        _mapCells.Add(frame);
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
                    _monsters[mapId] = merged;
                }
            }

            if (o["uoBranch"] is JArray uos)
            {
                foreach (JToken tok in uos)
                {
                    if (tok is not JObject uo) continue;
                    string uoName = uo["uoName"]?.Value<string>() ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(uoName)) continue;

                    _uoTree[uoName] = (JObject)uo.DeepClone();
                    if (string.Equals(uoName, _username, StringComparison.OrdinalIgnoreCase))
                    {
                        _hp = uo["intHP"]?.Value<int>() ?? _hp;
                        _maxHp = uo["intHPMax"]?.Value<int>() ?? _maxHp;
                        _mp = uo["intMP"]?.Value<int>() ?? _mp;
                        _maxMp = uo["intMPMax"]?.Value<int>() ?? _maxMp;
                        _playerState = uo["intState"]?.Value<int>() ?? _playerState;
                        _level = uo["intLevel"]?.Value<int>() ?? _level;
                        _cell = uo["strFrame"]?.Value<string>() ?? _cell;
                        _pad = uo["strPad"]?.Value<string>() ?? _pad;
                        _posX = uo["tx"]?.Value<int>() ?? _posX;
                        _posY = uo["ty"]?.Value<int>() ?? _posY;
                        _afk = uo["afk"]?.Value<bool>() ?? _afk;
                        int entId = uo["entID"]?.Value<int>() ?? 0;
                        if (entId > 0) _uid = entId;
                    }
                }
            }
        }

        string? mapFile = o["strMapFileName"]?.Value<string>()
            ?? o["sFileName"]?.Value<string>()
            ?? o["strFileName"]?.Value<string>();
        string joinedMap = o["strMapName"]?.Value<string>() ?? _mapName;
        if (!string.IsNullOrWhiteSpace(mapFile) && !string.IsNullOrWhiteSpace(joinedMap))
            _ = EnrichMapCellsFromSwfAsync(mapFile, joinedMap);
    }

    private async Task EnrichMapCellsFromSwfAsync(string mapFile, string expectedMapName)
    {
        try
        {
            CancellationToken ct = _sessionCts?.Token ?? CancellationToken.None;
            string[] labels = await SwfMapCellsProvider.GetLabelsAsync(mapFile, ct).ConfigureAwait(false);
            if (labels.Length == 0)
                return;

            lock (_stateLock)
            {
                if (!string.Equals(_mapName, expectedMapName, StringComparison.OrdinalIgnoreCase))
                    return;

                foreach (string label in labels)
                {
                    if (!string.IsNullOrWhiteSpace(label) && !_mapCells.Contains(label, StringComparer.OrdinalIgnoreCase))
                        _mapCells.Add(label);
                }
            }
        }
        catch
        {
        }
    }

    private void ParseCombatTick(JObject o)
    {
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        lock (_stateLock)
        {
            if (o["p"] is JObject pObj)
            {
                foreach (JProperty prop in pObj.Properties())
                {
                    if (prop.Value is not JObject pVal) continue;
                    if (_uoTree.TryGetValue(prop.Name, out JObject? uo))
                    {
                        foreach (JProperty fp in pVal.Properties())
                            uo[fp.Name] = fp.Value.DeepClone();
                    }

                    if (!string.Equals(prop.Name, _username, StringComparison.OrdinalIgnoreCase))
                        continue;

                    bool wasDead = _playerState == 0 || (_maxHp > 0 && _hp <= 0);
                    if (pVal["intHP"] is not null) _hp = pVal["intHP"]!.Value<int>();
                    if (pVal["intHPMax"] is not null) _maxHp = pVal["intHPMax"]!.Value<int>();
                    if (pVal["intMP"] is not null) _mp = pVal["intMP"]!.Value<int>();
                    if (pVal["intMPMax"] is not null) _maxMp = pVal["intMPMax"]!.Value<int>();
                    if (pVal["intState"] is not null) _playerState = pVal["intState"]!.Value<int>();
                    bool isNowAlive = _playerState != 0 && (_maxHp <= 0 || _hp > 0);
                    if (!wasDead && !isNowAlive)
                        ClearShortCombatSelfAurasLocked();
                    if (wasDead && isNowAlive)
                        _pendingRespawnMove = true;
                    if (pVal["sta"] is JObject staObj)
                    {
                        foreach (JProperty sp in staObj.Properties())
                            _sta[sp.Name] = sp.Value.DeepClone();
                        if (staObj["$tha"] is not null)
                            _haste = staObj["$tha"]!.Value<double>();
                    }
                }
            }

            if (o["m"] is JObject mObj)
            {
                foreach (JProperty prop in mObj.Properties())
                {
                    if (!int.TryParse(prop.Name, out int mapId) || prop.Value is not JObject mVal)
                        continue;
                    if (!_monsters.TryGetValue(mapId, out JObject? mon))
                    {
                        mon = new JObject { ["MonMapID"] = mapId, ["strMonName"] = $"Monster#{mapId}" };
                        _monsters[mapId] = mon;
                    }
                    foreach (JProperty mp in mVal.Properties())
                        mon[mp.Name] = mp.Value.DeepClone();
                }
            }

            if (o["a"] is JArray aArr)
            {
                foreach (JToken tok in aArr)
                {
                    if (tok is not JObject entry) continue;
                    string aCmd = entry["cmd"]?.Value<string>() ?? string.Empty;
                    string tInf = entry["tInf"]?.Value<string>() ?? string.Empty;
                    bool isSelf = tInf.Equals($"p:{_uid}", StringComparison.OrdinalIgnoreCase);
                    int otherPlayerUid = 0;
                    bool isOtherPlayer = !isSelf && tInf.StartsWith("p:", StringComparison.OrdinalIgnoreCase) && int.TryParse(tInf[2..], out otherPlayerUid) && otherPlayerUid > 0;
                    int monId = 0;
                    bool isMon = tInf.StartsWith("m:", StringComparison.OrdinalIgnoreCase) && int.TryParse(tInf[2..], out monId);

                    Dictionary<string, JObject>? dict = null;
                    if (isSelf)
                        dict = _selfAuras;
                    else if (isOtherPlayer)
                    {
                        if (!_otherPlayerAuras.TryGetValue(otherPlayerUid, out dict))
                        {
                            dict = new Dictionary<string, JObject>(StringComparer.OrdinalIgnoreCase);
                            _otherPlayerAuras[otherPlayerUid] = dict;
                        }
                    }
                    else if (isMon)
                    {
                        if (!_monAuras.TryGetValue(monId, out dict))
                        {
                            dict = new Dictionary<string, JObject>(StringComparer.OrdinalIgnoreCase);
                            _monAuras[monId] = dict;
                        }
                    }
                    if (dict is null) continue;

                    IEnumerable<JObject> auraObjs = entry["auras"] is JArray list
                        ? list.OfType<JObject>()
                        : (entry["aura"] is JObject single ? [single] : Array.Empty<JObject>());

                    foreach (JObject a in auraObjs)
                    {
                        string nam = a["nam"]?.Value<string>() ?? string.Empty;
                        if (string.IsNullOrWhiteSpace(nam)) continue;

                        if (aCmd == "aura-")
                        {
                            dict.Remove(nam);
                            continue;
                        }

                        if (aCmd == "aura--")
                        {
                            if (dict.TryGetValue(nam, out JObject? cur) && !IsAuraExpired(cur, nowMs))
                            {
                                int nextStk = (a["stk"] is JToken decStkTok && decStkTok.Type is JTokenType.Integer or JTokenType.Float)
                                    ? (int)Math.Round(decStkTok.Value<double>())
                                    : (GetAuraStackCount(cur) - 1);
                                float curVal = cur["val"]?.Value<float>() ?? 1f;
                                float decVal = a["val"]?.Value<float>() ?? 1f;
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

                        bool hasExplicitStk = a["stk"] is JToken explicitStkTok &&
                            explicitStkTok.Type is JTokenType.Integer or JTokenType.Float &&
                            explicitStkTok.Value<double>() > 0;
                        bool hasPrev = dict.TryGetValue(nam, out JObject? prev) && !IsAuraExpired(prev, nowMs);

                        if (hasExplicitStk)
                        {
                            clone["_stk"] = Math.Max(1, (int)Math.Round(a["stk"]!.Value<double>()));
                        }
                        else if (aCmd == "aura++")
                        {
                            clone["_stk"] = hasPrev ? (GetAuraStackCount(prev!) + 1) : 1;
                            float addVal = clone["val"]?.Value<float>() ?? 1f;
                            if (addVal <= 0f) addVal = 1f;
                            if (hasPrev)
                            {
                                float prevVal = prev!["val"]?.Value<float>() ?? 1f;
                                clone["val"] = prevVal + addVal;
                            }
                            else
                            {
                                clone["val"] = addVal;
                            }
                        }
                        else if (a["isNew"]?.Value<bool>() == false && hasPrev)
                        {
                            clone["_stk"] = GetAuraStackCount(prev!);
                        }
                        else
                        {
                            clone["_stk"] = 1;
                        }

                        dict[nam] = clone;
                    }
                }
            }
        }
    }

    private void ParseUotlsJson(JObject o)
    {
        string unm = o["unm"]?.Value<string>() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(unm) || o["o"] is not JObject uObj)
            return;

        bool isSelf = string.Equals(unm, _username, StringComparison.OrdinalIgnoreCase);
        lock (_stateLock)
        {
            if (!_uoTree.TryGetValue(unm, out JObject? uo))
            {
                uo = new JObject { ["uoName"] = unm.ToLowerInvariant() };
                _uoTree[unm] = uo;
            }
            foreach (JProperty p in uObj.Properties())
                uo[p.Name] = p.Value.DeepClone();

            if (!isSelf) return;
            bool wasDead = _playerState == 0 || (_maxHp > 0 && _hp <= 0);
            if (uObj["intHP"] is not null) _hp = uObj["intHP"]!.Value<int>();
            if (uObj["intHPMax"] is not null) _maxHp = uObj["intHPMax"]!.Value<int>();
            if (uObj["intMP"] is not null) _mp = uObj["intMP"]!.Value<int>();
            if (uObj["intMPMax"] is not null) _maxMp = uObj["intMPMax"]!.Value<int>();
            if (uObj["intState"] is not null) _playerState = uObj["intState"]!.Value<int>();
            if (uObj["strFrame"] is not null) _cell = uObj["strFrame"]!.Value<string>() ?? _cell;
            if (uObj["strPad"] is not null) _pad = uObj["strPad"]!.Value<string>() ?? _pad;
            if (uObj["afk"] is not null) _afk = uObj["afk"]!.Value<bool>();
            bool isNowAlive = _playerState != 0 && (_maxHp <= 0 || _hp > 0);
            if (!wasDead && !isNowAlive)
                ClearShortCombatSelfAurasLocked();
            if (wasDead && isNowAlive)
                _pendingRespawnMove = true;
        }
    }

    private void ParseMonsterUpdate(JObject o)
    {
        int id = o["id"]?.Value<int>() ?? 0;
        if (id <= 0 || o["o"] is not JObject mObj) return;
        lock (_stateLock)
        {
            if (!_monsters.TryGetValue(id, out JObject? mon))
            {
                mon = new JObject { ["MonMapID"] = id, ["strMonName"] = $"Monster#{id}" };
                _monsters[id] = mon;
            }
            foreach (JProperty p in mObj.Properties())
                mon[p.Name] = p.Value.DeepClone();
        }
    }

    private void ParseRespawnMon(JObject o)
    {
        int monMapId = o["MonMapID"]?.Value<int>() ?? o["monMapID"]?.Value<int>() ?? o["id"]?.Value<int>() ?? 0;
        if (monMapId <= 0)
            return;
        int hp = o["intHP"]?.Value<int>() ?? 0;
        lock (_stateLock)
        {
            if (_monsters.TryGetValue(monMapId, out JObject? mon))
            {
                int maxHp = mon["intHPMax"]?.Value<int>() ?? 1000;
                mon["intHP"] = hp > 0 ? hp : maxHp;
                mon["intState"] = 1;
                if (_monAuras.TryGetValue(monMapId, out var auras))
                    auras.Clear();
            }
        }
    }

    private void ParseSarPacket(JObject o)
    {
        JArray? actions = o["a"] as JArray ?? o["sara"] as JArray;
        if (actions is null || actions.Count == 0)
            return;

        lock (_stateLock)
        {
            foreach (JObject act in actions.OfType<JObject>())
            {
                string? tInf = act["tInf"]?.Value<string>();
                if (string.IsNullOrWhiteSpace(tInf) || !tInf.StartsWith("m:", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!int.TryParse(tInf.AsSpan(2), out int monMapId))
                    continue;
                if (!_monsters.TryGetValue(monMapId, out JObject? mon))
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
        lock (_stateLock)
        {
            _activeSkills = (JArray)active.DeepClone();
            foreach (JObject sk in _activeSkills.OfType<JObject>())
            {
                sk["isOK"] = true;
                sk["ts"] = 0;
            }
        }
    }

    private void ParseSeia(JObject o)
    {
        JObject sk = o["o"] as JObject ?? o;
        lock (_stateLock)
        {
            while (_activeSkills.Count <= 5)
                _activeSkills.Add(new JObject { ["ref"] = $"a{_activeSkills.Count}", ["isOK"] = true, ["cd"] = 2000, ["mp"] = 0, ["tgt"] = "h" });

            JObject slot5 = (JObject)sk.DeepClone();
            slot5["ref"] = "i1";
            slot5["isOK"] = true;
            slot5["ts"] = 0;
            _activeSkills[5] = slot5;
        }
    }

    private void ParseEquipItem(JObject o)
    {
        int id = o["ItemID"]?.Value<int>() ?? 0;
        int uid = o["uid"]?.Value<int>() ?? 0;
        if (id <= 0 || (uid > 0 && _uid > 0 && uid != _uid)) return;

        lock (_stateLock)
        {
            if (!_inventory.TryGetValue(id, out JObject? target)) return;
            string sType = target["sType"]?.Value<string>() ?? string.Empty;
            string sES = target["sES"]?.Value<string>() ?? o["strES"]?.Value<string>() ?? string.Empty;

            foreach (JObject inv in _inventory.Values)
            {
                if ((!string.IsNullOrEmpty(sES) && string.Equals(inv["sES"]?.Value<string>(), sES, StringComparison.OrdinalIgnoreCase)) ||
                    (string.Equals(sType, "Class", StringComparison.OrdinalIgnoreCase) && string.Equals(inv["sType"]?.Value<string>(), "Class", StringComparison.OrdinalIgnoreCase)))
                {
                    inv["bEquip"] = inv["ItemID"]?.Value<int>() == id ? 1 : 0;
                }
            }
            target["bEquip"] = 1;
            if (string.Equals(sType, "Class", StringComparison.OrdinalIgnoreCase))
                _className = target["sName"]?.Value<string>() ?? _className;
        }
    }

    private void ParseUnequipItem(JObject o)
    {
        int id = o["ItemID"]?.Value<int>() ?? 0;
        if (id <= 0) return;
        lock (_stateLock)
        {
            if (_inventory.TryGetValue(id, out JObject? target))
                target["bEquip"] = 0;
        }
    }

    private void UpsertInventoryItemLocked(int id, JObject itemData, bool isTemp, bool isHouse, int? qtyOverride = null)
    {
        if (id <= 0) return;
        Dictionary<int, JObject> target = isTemp ? _tempItems : (isHouse ? _houseItems : _inventory);
        if (target.TryGetValue(id, out JObject? existing))
        {
            int nowQty = qtyOverride
                ?? itemData["iQtyNow"]?.Value<int>()
                ?? ((existing["iQty"]?.Value<int>() ?? 0) + (itemData["iQty"]?.Value<int>() ?? 1));
            if (nowQty <= 0)
            {
                target.Remove(id);
                if (!isTemp && !isHouse && _equippedConsumableItemId == id)
                    _equippedConsumableItemId = 0;
            }
            else
            {
                existing["iQty"] = nowQty;
            }
        }
        else
        {
            int initQty = qtyOverride ?? itemData["iQtyNow"]?.Value<int>() ?? itemData["iQty"]?.Value<int>() ?? 1;
            if (initQty <= 0) return;
            JObject clone = (JObject)itemData.DeepClone();
            clone["ItemID"] = id;
            clone["iQty"] = initQty;
            target[id] = clone;
        }
    }

    private void ConsumeInventoryItemLocked(int itemId, int qty, bool includeTemp = true, bool includeHouse = false)
    {
        if (itemId <= 0 || qty <= 0) return;

        if (_inventory.TryGetValue(itemId, out JObject? inv))
        {
            int rem = (inv["iQty"]?.Value<int>() ?? 1) - qty;
            if (rem <= 0)
            {
                _inventory.Remove(itemId);
                if (_equippedConsumableItemId == itemId)
                    _equippedConsumableItemId = 0;
            }
            else
            {
                inv["iQty"] = rem;
            }
            return;
        }

        if (includeTemp && _tempItems.TryGetValue(itemId, out JObject? tmp))
        {
            int rem = (tmp["iQty"]?.Value<int>() ?? 1) - qty;
            if (rem <= 0) _tempItems.Remove(itemId);
            else tmp["iQty"] = rem;
            return;
        }

        if (includeHouse && _houseItems.TryGetValue(itemId, out JObject? house))
        {
            int rem = (house["iQty"]?.Value<int>() ?? 1) - qty;
            if (rem <= 0) _houseItems.Remove(itemId);
            else house["iQty"] = rem;
        }
    }

    private void ConsumeByCharItemIdLocked(int charItemId, int qty)
    {
        if (charItemId <= 0) return;
        foreach (Dictionary<int, JObject> bucket in new[] { _inventory, _houseItems })
        {
            JObject? match = bucket.Values.FirstOrDefault(i => i["CharItemID"]?.Value<int>() == charItemId);
            if (match is null) continue;
            int id = match["ItemID"]?.Value<int>() ?? 0;
            int dec = qty > 0 ? qty : (match["iQty"]?.Value<int>() ?? 1);
            int rem = (match["iQty"]?.Value<int>() ?? 1) - dec;
            if (rem <= 0)
            {
                bucket.Remove(id);
                if (ReferenceEquals(bucket, _inventory) && _equippedConsumableItemId == id)
                    _equippedConsumableItemId = 0;
            }
            else
            {
                match["iQty"] = rem;
            }
            return;
        }
    }

    private void RequestInventoryResyncIfNeeded(string reason)
    {
        if (!_isLoggedIn || _uid <= 0)
            return;

        DateTimeOffset now = DateTimeOffset.UtcNow;
        lock (_stateLock)
        {
            if ((now - _lastInventoryResyncUtc).TotalMilliseconds < 3000.0)
                return;
            _lastInventoryResyncUtc = now;
        }

        EmitLog($"[InventorySync] Resyncing inventory from server ({reason})...");
        SendRawFireAndForget($"%xt%zm%retrieveInventory%{_roomId}%{_uid}%");
    }

    private void TryAutoRecoverBuyItemRejection(int rejItemId, string serverMsg)
    {
        if (!_isLoggedIn || _uid <= 0)
            return;

        DateTimeOffset now = DateTimeOffset.UtcNow;
        lock (_stateLock)
        {
            if ((now - _lastShopAutoFixUtc).TotalMilliseconds < 3500.0)
                return;
            _lastShopAutoFixUtc = now;
        }

        string lower = serverMsg.ToLowerInvariant();

        if (lower.Contains("full") || lower.Contains("space") || lower.Contains("slot") || lower.Contains("room"))
        {
            bool isHouseFull = lower.Contains("house");
            List<(int itemId, int charItemId, string name)> toBank = new();

            lock (_stateLock)
            {
                HashSet<int> protectedIds = new();
                if (rejItemId > 0) protectedIds.Add(rejItemId);
                if (_shopInfo?["items"] is JArray shopItems)
                {
                    foreach (JObject si in shopItems.OfType<JObject>())
                    {
                        JArray? turnIns = si["turnIn"] as JArray ?? si["turnin"] as JArray;
                        if (turnIns is not null)
                        {
                            foreach (JObject mat in turnIns.OfType<JObject>())
                            {
                                int mid = mat["ItemID"]?.Value<int>() ?? 0;
                                if (mid > 0) protectedIds.Add(mid);
                            }
                        }
                        int tokId = si["TokID"]?.Value<int>() ?? 0;
                        if (tokId > 0) protectedIds.Add(tokId);
                    }
                }

                IEnumerable<JObject> source = isHouseFull ? _houseItems.Values : _inventory.Values;
                foreach (JObject it in source)
                {
                    if (toBank.Count >= 2) break;
                    int id = it["ItemID"]?.Value<int>() ?? 0;
                    int charItemId = it["CharItemID"]?.Value<int>() ?? 0;
                    if (id <= 0 || charItemId <= 0 || protectedIds.Contains(id)) continue;

                    bool isAc = (it["bCoins"]?.Value<int>() ?? 0) == 1 || it["bCoins"]?.Value<bool>() == true;
                    bool isEquipped = (it["bEquip"]?.Value<int>() ?? 0) == 1 || it["bEquip"]?.Value<bool>() == true;
                    if (!isAc || isEquipped) continue;

                    if (!isHouseFull && (IsClassItem(it) || IsHouseItem(it) || IsMiscItem(it)))
                        continue;

                    string name = it["sName"]?.Value<string>() ?? $"Item#{id}";
                    toBank.Add((id, charItemId, name));
                }
            }

            if (toBank.Count > 0)
            {
                foreach ((int id, int charItemId, string name) in toBank)
                {
                    EmitLog($"[ShopAutoFix] {(isHouseFull ? "House" : "Bag")} full -> auto-banking AC item '{name}' (free storage)...");
                    SendRawFireAndForget($"%xt%zm%bankFromInv%{_roomId}%{id}%{charItemId}%");
                }
            }
            else
            {
                EmitLog("[ShopAutoFix] Inventory full, but no unequipped free-storage AC items found to auto-bank.");
            }
            return;
        }

        if (lower.Contains("already") || lower.Contains("bank") || lower.Contains("cannot have more") || lower.Contains("max"))
        {
            EmitLog("[ShopAutoFix] Item already owned / in bank -> syncing Bank via HTTP API...");
            TriggerBankLoadFireAndForget();
            return;
        }

        if (lower.Contains("quest") || lower.Contains("complete") || lower.Contains("unlock") || lower.Contains("require"))
        {
            EmitLog("[ShopAutoFix] Quest/requirement mismatch -> resyncing user quest state (retrieveUserDatas)...");
            SendRawFireAndForget($"%xt%zm%retrieveUserDatas%{_roomId}%{_uid}%");
            return;
        }

        int shopId;
        lock (_stateLock)
        {
            shopId = _shopInfo?["ShopID"]?.Value<int>() ?? 0;
        }
        if (shopId > 0)
        {
            EmitLog($"[ShopAutoFix] Reloading shop {shopId} after rejection...");
            SendRawFireAndForget($"%xt%zm%loadShop%{_roomId}%{shopId}%");
        }
    }

    private void ParseDropItem(JObject o)
    {
        if (o["items"] is not JObject itemsObj)
            return;

        lock (_stateLock)
        {
            foreach (JProperty prop in itemsObj.Properties())
            {
                if (prop.Value is not JObject it) continue;
                int id = it["ItemID"]?.Value<int>() ?? (int.TryParse(prop.Name, out int pId) ? pId : 0);
                if (id > 0)
                {
                    if (_knownDropItems.Count >= 256 && !_knownDropItems.ContainsKey(id))
                        _knownDropItems.Clear();
                    _knownDropItems[id] = (JObject)it.DeepClone();
                }
            }
        }
    }

    private void ParseAddItems(JObject o)
    {
        if (o["bSuccess"]?.Value<int>() == 0 || o["bitSuccess"]?.Value<int>() == 0)
            return;

        lock (_stateLock)
        {
            if (o["items"] is JObject itemsObj)
            {
                foreach (JProperty prop in itemsObj.Properties())
                {
                    if (prop.Value is not JObject it) continue;
                    int id = it["ItemID"]?.Value<int>() ?? (int.TryParse(prop.Name, out int pId) ? pId : 0);
                    if (id <= 0) continue;
                    bool isTemp = it["bTemp"]?.Value<int>() == 1 || it["bTemp"]?.Value<bool>() == true;
                    bool isHouse = it["bHouse"]?.Value<int>() == 1 || it["bHouse"]?.Value<bool>() == true;
                    UpsertInventoryItemLocked(id, it, isTemp, isHouse);
                }
            }
            else if (o["ItemID"] is not null)
            {
                int id = o["ItemID"]!.Value<int>();
                JObject merged = o;
                if (_knownDropItems.TryGetValue(id, out JObject? cachedDrop) &&
                    string.IsNullOrWhiteSpace(o["sName"]?.Value<string>()))
                {
                    merged = (JObject)cachedDrop.DeepClone();
                    foreach (JProperty prop in o.Properties())
                        merged[prop.Name] = prop.Value.DeepClone();
                }

                bool isBank = merged["bBank"]?.Value<int>() == 1 || merged["bBank"]?.Value<bool>() == true;
                bool isTemp = merged["bTemp"]?.Value<int>() == 1 || merged["bTemp"]?.Value<bool>() == true;
                bool isHouse = merged["bHouse"]?.Value<int>() == 1 || merged["bHouse"]?.Value<bool>() == true;
                if (isBank && !isTemp)
                {
                    int addQty = merged["iQtyNow"]?.Value<int>() ?? merged["iQty"]?.Value<int>() ?? 1;
                    if (_bankItems.TryGetValue(id, out JObject? existingBank))
                    {
                        existingBank["iQty"] = merged["iQtyNow"]?.Value<int>()
                            ?? ((existingBank["iQty"]?.Value<int>() ?? 0) + (merged["iQty"]?.Value<int>() ?? 1));
                    }
                    else if (addQty > 0)
                    {
                        JObject clone = (JObject)merged.DeepClone();
                        clone["ItemID"] = id;
                        clone["iQty"] = addQty;
                        _bankItems[id] = clone;
                    }
                }
                else
                {
                    UpsertInventoryItemLocked(id, merged, isTemp, isHouse);
                }
            }

            _questRejectCounts.Clear();
            _questDesyncCooldownUntil.Clear();
            RecomputeQuestStatusesLocked();
        }
    }

    private void ParseBuyItem(JObject o)
    {
        bool ok = o["bitSuccess"]?.Value<int>() == 1 || o["bSuccess"]?.Value<int>() == 1;
        if (!ok)
        {
            string serverMsg = o["strMessage"]?.Value<string>()?.Trim() ?? string.Empty;
            int rejItemId = o["ItemID"]?.Value<int>() ?? 0;
            EmitLog(string.IsNullOrEmpty(serverMsg)
                ? $"[Shop] buyItem rejected (ItemID={rejItemId}, no server message)"
                : $"[Shop] buyItem rejected (ItemID={rejItemId}): {serverMsg}");
            TryAutoRecoverBuyItemRejection(rejItemId, serverMsg);
            RequestInventoryResyncIfNeeded("buyItem rejected");
            return;
        }
        int id = o["ItemID"]?.Value<int>() ?? 0;
        int qty = Math.Max(1, o["iQty"]?.Value<int>() ?? 1);
        int shopItemId = o["ShopItemID"]?.Value<int>() ?? 0;
        lock (_stateLock)
        {
            JObject? shopMatch = null;
            if (_shopInfo?["items"] is JArray shopItems)
            {
                if (shopItemId > 0)
                    shopMatch = shopItems.OfType<JObject>().FirstOrDefault(i => i["ShopItemID"]?.Value<int>() == shopItemId);
                shopMatch ??= shopItems.OfType<JObject>().FirstOrDefault(i => i["ItemID"]?.Value<int>() == id);
            }

            bool isHouse = (shopMatch?["bHouse"]?.Value<int>() == 1 || shopMatch?["bHouse"]?.Value<bool>() == true) ||
                           (o["bHouse"]?.Value<int>() == 1 || o["bHouse"]?.Value<bool>() == true);
            Dictionary<int, JObject> target = isHouse ? _houseItems : _inventory;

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
                        int reqQty = Math.Max(1, req["iQty"]?.Value<int>() ?? 1);
                        if (reqId > 0)
                            ConsumeInventoryItemLocked(reqId, reqQty * bundles, includeTemp: true, includeHouse: true);
                    }
                }

                int tokId = shopMatch["TokID"]?.Value<int>() ?? 0;
                int tokQty = shopMatch["TokQty"]?.Value<int>() ?? 0;
                if (tokId > 0 && tokQty > 0)
                    ConsumeInventoryItemLocked(tokId, tokQty * bundles, includeTemp: true, includeHouse: true);

                int cost = shopMatch["iCost"]?.Value<int>() ?? 0;
                if (cost > 0)
                {
                    bool isCoins = shopMatch["bCoins"]?.Value<int>() == 1 || shopMatch["bCoins"]?.Value<bool>() == true;
                    if (isCoins) _coins = Math.Max(0, _coins - cost * bundles);
                    else _gold = Math.Max(0, _gold - cost * bundles);
                }
            }
        }
    }

    private void ParseSellItem(JObject o)
    {
        int charItemId = o["CharItemID"]?.Value<int>() ?? 0;
        int qty = o["iQty"]?.Value<int>() ?? 0;
        lock (_stateLock)
        {
            if (o["intAmount"] is not null)
            {
                if (o["bCoins"]?.Value<int>() == 1) _coins += o["intAmount"]!.Value<int>();
                else _gold += o["intAmount"]!.Value<int>();
            }
            ConsumeByCharItemIdLocked(charItemId, qty);
        }
    }

    private void ParseRemoveItem(JObject o)
    {
        int id = o["ItemID"]?.Value<int>() ?? 0;
        int charItemId = o["CharItemID"]?.Value<int>() ?? 0;
        int qty = o["iQty"]?.Value<int>() ?? 1;
        lock (_stateLock)
        {
            if (charItemId > 0)
                ConsumeByCharItemIdLocked(charItemId, qty);
            else if (id > 0)
                ConsumeInventoryItemLocked(id, qty, includeTemp: true, includeHouse: true);
        }
    }

    private void ParseRemoveTempItem(JObject o)
    {
        int id = o["ItemID"]?.Value<int>() ?? 0;
        int qty = o["iQty"]?.Value<int>() ?? 1;
        if (id <= 0) return;
        lock (_stateLock)
        {
            if (_tempItems.TryGetValue(id, out JObject? tmp))
            {
                int rem = (tmp["iQty"]?.Value<int>() ?? 1) - Math.Max(1, qty);
                if (rem <= 0) _tempItems.Remove(id);
                else tmp["iQty"] = rem;
            }
            RecomputeQuestStatusesLocked();
        }
    }

    private void ParseServerUseItem(JObject o)
    {
        if (o["bSuccess"]?.Value<int>() == 0 || o["bitSuccess"]?.Value<int>() == 0)
            return;

        lock (_stateLock)
        {
            foreach (string boostKey in new[] { "iBoostG", "iBoostCP", "iBoostRep", "iBoostXP" })
            {
                if (o[boostKey] is not null)
                    _objData[boostKey] = o[boostKey]!.DeepClone();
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
                    _objData[mappedField] = secs;
            }

            int itemId = o["ItemID"]?.Value<int>() ?? 0;
            if (itemId > 0 && op != "-")
                ConsumeInventoryItemLocked(itemId, 1, includeTemp: false, includeHouse: false);
        }
    }

    private void ParseEnhanceItem(JObject o)
    {
        bool ok = o["bitSuccess"]?.Value<int>() == 1 || o["bSuccess"]?.Value<int>() == 1;
        if (!ok) return;
        int id = o["ItemID"]?.Value<int>() ?? 0;
        int charItemId = o["CharItemID"]?.Value<int>() ?? 0;
        lock (_stateLock)
        {
            JObject? target = id > 0 && _inventory.TryGetValue(id, out JObject? byId)
                ? byId
                : (charItemId > 0 ? _inventory.Values.FirstOrDefault(i => i["CharItemID"]?.Value<int>() == charItemId) : null);
            if (target is null) return;
            foreach (string field in new[] { "EnhID", "EnhPatternID", "EnhLvl", "EnhRty", "EnhDPS", "iEnh" })
            {
                if (o[field] is not null)
                    target[field] = o[field]!.DeepClone();
            }
        }
    }

    private void ParseCrafting(JObject o)
    {
        bool ok = o["bSuccess"]?.Value<int>() == 1 || o["bitSuccess"]?.Value<int>() == 1;
        string sMsg = o["sMsg"]?.Value<string>() ?? string.Empty;

        if (!ok)
        {
            lock (_stateLock)
                _pendingCraftInputs.Clear();
            if (sMsg.Contains("do not have", StringComparison.OrdinalIgnoreCase) ||
                sMsg.Contains("don't have", StringComparison.OrdinalIgnoreCase) ||
                sMsg.Contains("required", StringComparison.OrdinalIgnoreCase) ||
                sMsg.Contains("Rune", StringComparison.OrdinalIgnoreCase))
            {
                RequestInventoryResyncIfNeeded($"crafting rejected: {sMsg}");
            }
            return;
        }

        if (sMsg.Contains("Ready", StringComparison.OrdinalIgnoreCase))
        {
            _lastAlchStartUtc = DateTimeOffset.UtcNow;
            return;
        }

        lock (_stateLock)
        {
            foreach ((int inputId, int inputQty) in _pendingCraftInputs)
                ConsumeInventoryItemLocked(inputId, inputQty, includeTemp: true, includeHouse: false);
            _pendingCraftInputs.Clear();

            if (o["oItems"] is JObject outItems)
            {
                foreach (JProperty prop in outItems.Properties())
                {
                    if (prop.Value is not JObject it) continue;
                    int id = it["ItemID"]?.Value<int>() ?? (int.TryParse(prop.Name, out int pId) ? pId : 0);
                    if (id > 0)
                        UpsertInventoryItemLocked(id, it, isTemp: false, isHouse: false);
                }
            }
        }
    }

    private void ParseGetQuests(JObject o)
    {
        if (o["quests"] is not JObject qObj) return;
        lock (_stateLock)
        {
            foreach (JProperty prop in qObj.Properties())
            {
                if (prop.Value is JObject q && int.TryParse(prop.Name, out int qid))
                {
                    string? prevStatus = _questTree.TryGetValue(qid, out JObject? existing)
                        ? existing["status"]?.Value<string>()
                        : null;
                    JObject clone = (JObject)q.DeepClone();
                    if (string.IsNullOrEmpty(clone["status"]?.Value<string>()) && !string.IsNullOrEmpty(prevStatus))
                        clone["status"] = prevStatus;
                    _questTree[qid] = clone;
                }
            }
            RecomputeQuestStatusesLocked();
        }
    }

    private void ParseAcceptQuest(JObject o)
    {
        if (o["bSuccess"]?.Value<int>() == 0 || o["bitSuccess"]?.Value<int>() == 0)
            return;
        int qid = o["QuestID"]?.Value<int>() ?? 0;
        if (qid <= 0) return;
        lock (_stateLock)
        {
            if (!_questTree.TryGetValue(qid, out JObject? q))
            {
                q = new JObject { ["QuestID"] = qid };
                _questTree[qid] = q;
            }
            q["status"] = "p";
            RecomputeQuestStatusesLocked();
        }
    }

    private void RecomputeQuestStatusesLocked()
    {
        foreach (JObject q in _questTree.Values)
        {
            string? st = q["status"]?.Value<string>();
            if (!string.Equals(st, "p", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(st, "c", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            int qid = q["QuestID"]?.Value<int>() ?? 0;
            if (qid > 0 && _questDesyncCooldownUntil.TryGetValue(qid, out DateTimeOffset cooldownUntil))
            {
                if (UtcNowProvider() < cooldownUntil)
                {
                    q["status"] = "p";
                    continue;
                }
                _questDesyncCooldownUntil.Remove(qid);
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

            if (allMet && q["oReqd"] is JObject acceptReqs)
            {
                foreach (JProperty prop in acceptReqs.Properties())
                {
                    if (prop.Value is not JObject req) continue;
                    int reqId = req["ItemID"]?.Value<int>() ?? (int.TryParse(prop.Name, out int parsedId) ? parsedId : 0);
                    int reqQty = Math.Max(1, req["iQty"]?.Value<int>() ?? 1);
                    if (reqId <= 0) continue;
                    if (GetOwnedQuantityForQuestLocked(reqId) < reqQty)
                    {
                        allMet = false;
                        break;
                    }
                }
            }

            q["status"] = allMet ? "c" : "p";
        }
    }

    private int GetOwnedQuantityForQuestLocked(int itemId)
    {
        int total = 0;
        if (_inventory.TryGetValue(itemId, out JObject? inv))
            total += inv["iQty"]?.Value<int>() ?? 1;
        if (_tempItems.TryGetValue(itemId, out JObject? tmp))
            total += tmp["iQty"]?.Value<int>() ?? 1;
        return total;
    }

    private void ParseCompleteQuest(JObject o)
    {
        int qid = o["QuestID"]?.Value<int>() ?? 0;
        if (o["bSuccess"]?.Value<int>() == 0 || o["bitSuccess"]?.Value<int>() == 0)
        {
            int rejectCount = 0;
            if (qid > 0)
            {
                lock (_stateLock)
                {
                    _pendingQuestTurnIns.Remove(qid);
                    rejectCount = _questRejectCounts.TryGetValue(qid, out int prev) ? prev + 1 : 1;
                    _questRejectCounts[qid] = rejectCount;
                    if (rejectCount >= 2)
                    {
                        _questDesyncCooldownUntil[qid] = UtcNowProvider().AddSeconds(8);
                        _questRejectCounts[qid] = 0;
                        if (_questTree.TryGetValue(qid, out JObject? qObj))
                            qObj["status"] = "p";
                    }
                }
            }
            string msg = o["sMsg"]?.Value<string>() ?? string.Empty;
            if (rejectCount >= 2)
                EmitLog($"[QuestDesync] Quest #{qid} turn-in rejected x{rejectCount} ({(string.IsNullOrWhiteSpace(msg) ? "desync" : msg)}) - 8s cooldown & inventory resync.");
            else if (!string.IsNullOrWhiteSpace(msg))
                EmitLog($"[Quest] ccqr rejected: {msg}");
            RequestInventoryResyncIfNeeded("ccqr rejected");
            return;
        }
        lock (_stateLock)
        {
            if (qid > 0)
            {
                _questRejectCounts.Remove(qid);
                _questDesyncCooldownUntil.Remove(qid);
            }
            int turnIns = _pendingQuestTurnIns.Remove(qid, out int pendingCount) ? Math.Max(1, pendingCount) : 1;
            if (qid > 0 && _questTree.TryGetValue(qid, out JObject? q))
            {
                q["status"] = null;
                string qField = q["sField"]?.Value<string>() ?? string.Empty;
                int qIndex = q["iIndex"]?.Value<int>() ?? -1;
                if (!string.IsNullOrWhiteSpace(qField) && qIndex >= 0 && qIndex < 63)
                {
                    long curMask = qField switch
                    {
                        "ia0" => _ia0,
                        "ia1" => _ia1,
                        "id0" => _id0,
                        _ => _objData[qField]?.Value<long>() ?? 0
                    };
                    long nextMask = curMask | (1L << qIndex);
                    if (qField == "ia0") _ia0 = nextMask;
                    else if (qField == "ia1") _ia1 = nextMask;
                    else if (qField == "id0") _id0 = nextMask;
                    _objData[qField] = nextMask;
                }
                int qSlot = q["iSlot"]?.Value<int>() ?? -1;
                int qVal = q["iValue"]?.Value<int>() ?? 0;
                if (qSlot >= 0 && qVal > 0)
                {
                    if (_strQuests.Length <= qSlot)
                        _strQuests = _strQuests.PadRight(qSlot + 1, '0');
                    int curVal = FromBase36Char(_strQuests[qSlot]);
                    if (qVal > curVal)
                    {
                        char[] chars = _strQuests.ToCharArray();
                        chars[qSlot] = ToBase36Char(qVal);
                        _strQuests = new string(chars);
                    }
                }
                if (q["turnin"] is JArray reqs)
                {
                    foreach (JToken tok in reqs)
                    {
                        if (tok is not JObject req) continue;
                        int reqId = req["ItemID"]?.Value<int>() ?? 0;
                        int reqQty = Math.Max(1, req["iQty"]?.Value<int>() ?? 1);
                        if (reqId > 0)
                            ConsumeInventoryItemLocked(reqId, reqQty * turnIns, includeTemp: true, includeHouse: false);
                    }
                }
            }
            RecomputeQuestStatusesLocked();
        }
    }

    private void ParseUpdateQuest(JObject o)
    {
        int idx = o["iIndex"]?.Value<int>() ?? -1;
        int val = o["iValue"]?.Value<int>() ?? 0;
        if (idx < 0) return;
        lock (_stateLock)
        {
            char encoded = ToBase36Char(val);
            if (_strQuests.Length <= idx)
                _strQuests = _strQuests.PadRight(idx + 1, '0');
            char[] chars = _strQuests.ToCharArray();
            chars[idx] = encoded;
            _strQuests = new string(chars);
        }
    }

    private void ParseSetAchievement(JObject o)
    {
        string field = o["field"]?.Value<string>() ?? o["sField"]?.Value<string>() ?? string.Empty;
        int idx = o["id"]?.Value<int>() ?? o["index"]?.Value<int>() ?? o["iIndex"]?.Value<int>() ?? -1;
        int val = o["value"]?.Value<int>() ?? o["iValue"]?.Value<int>() ?? 1;
        if (string.IsNullOrWhiteSpace(field) || idx < 0 || idx >= 63)
            return;

        lock (_stateLock)
        {
            long current = field switch
            {
                "ia0" => _ia0,
                "ia1" => _ia1,
                "id0" => _id0,
                _ => _objData[field]?.Value<long>() ?? 0
            };

            long bit = 1L << idx;
            long updated = val > 0 ? (current | bit) : (current & ~bit);

            switch (field)
            {
                case "ia0": _ia0 = updated; break;
                case "ia1": _ia1 = updated; break;
                case "id0": _id0 = updated; break;
            }
            _objData[field] = updated;
        }
    }

    private static string BuildCombinedQuestString(JObject data, string fallback)
    {
        string[] keys = ["strQuests", "strQuests2", "strQuests3", "strQuests4", "strQuests5", "strQuests6", "strQuests7"];
        if (!keys.Any(k => data[k] is not null))
            return fallback;

        System.Text.StringBuilder sb = new(700);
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

    private static readonly int[] FactionRankThresholds =
        [0, 900, 3600, 10000, 22500, 44100, 78400, 129600, 202500, 302500];

    private static void EnrichFactionRankFields(JObject f)
    {
        int totalRep = 0;
        if (f["iRep"] is JToken repTok)
            int.TryParse(repTok.ToString(), out totalRep);

        int rank = 1;
        for (int r = FactionRankThresholds.Length; r >= 1; r--)
        {
            if (totalRep >= FactionRankThresholds[r - 1])
            {
                rank = r;
                break;
            }
        }

        int curBase = FactionRankThresholds[rank - 1];
        int nextReq = rank < FactionRankThresholds.Length
            ? FactionRankThresholds[rank] - curBase
            : 0;
        int spillRep = rank < FactionRankThresholds.Length
            ? Math.Max(0, totalRep - curBase)
            : 0;

        f["iRank"] = rank;
        f["iSpillRep"] = spillRep;
        f["iRepToRank"] = nextReq;
    }

    private static bool IsClassItem(JObject item) =>
        string.Equals(item["sType"]?.Value<string>(), "Class", StringComparison.OrdinalIgnoreCase);

    private static bool IsHouseItem(JObject item)
    {
        string? type = item["sType"]?.Value<string>();
        return (item["bHouse"]?.Value<int>() ?? 0) == 1
            || type is "House" or "Wall Item" or "Floor Item" or "Guild";
    }

    private static bool IsMiscItem(JObject item)
    {
        string? type = item["sType"]?.Value<string>();
        if (type is not ("Item" or "Resource" or "Quest Item"))
            return false;
        if (type == "Item")
        {
            string? meta = item["sMeta"]?.Value<string>();
            if (!string.IsNullOrWhiteSpace(meta) && Regex.IsMatch(meta, @"^\s*[0-9]+\s*$"))
                return false; // Consumables (Scroll/Tonic/Elixir/Potion) count in bag, not misc
        }
        return true;
    }

}
