// © 2026 Wstratos & Nguyen Gia Bao. All rights reserved.
// SKADI Assistant — Proprietary (LICENSE-SKADI). Canonical repo: https://github.com/WStratos1101/SKADI

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace MacSkua.Skadi.Flash.Engine;

internal sealed class AqwActionDispatcher
{
    private readonly AqwStateStore _state;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly Action<string> _sendRaw;
    private readonly Action<string> _emitLog;
    private readonly Action<string> _applyLocalPacket;
    private readonly Action _triggerBankLoad;
    private readonly Action _disconnectAsync;
    private readonly Action<string> _connectToServer;

    private int _actionCounter;
    private int _lnkIdCounter;
    private int _gunslingerBurstActive;

    public AqwActionDispatcher(
        AqwStateStore state,
        Func<DateTimeOffset> utcNow,
        Action<string> sendRaw,
        Action<string> emitLog,
        Action<string> applyLocalPacket,
        Action triggerBankLoad,
        Action disconnectAsync,
        Action<string> connectToServer)
    {
        _state = state;
        _utcNow = utcNow;
        _sendRaw = sendRaw;
        _emitLog = emitLog;
        _applyLocalPacket = applyLocalPacket;
        _triggerBankLoad = triggerBankLoad;
        _disconnectAsync = disconnectAsync;
        _connectToServer = connectToServer;
    }

    public int AllocateLinkId(string path)
    {
        int id = Interlocked.Increment(ref _lnkIdCounter);
        lock (_state.SyncRoot)
        {
            if (_state.LnkPaths.Count >= 4096)
            {
                int cutoff = id - 2048;
                foreach (int oldKey in _state.LnkPaths.Keys.Where(k => k < cutoff).ToList())
                    _state.LnkPaths.Remove(oldKey);
            }
            _state.LnkPaths[id] = path;
        }
        return id;
    }

    public void SendTrackedXtPacket(string pkt)
    {
        if (string.IsNullOrWhiteSpace(pkt))
            return;

        if (pkt.Contains("%loadBank%", StringComparison.OrdinalIgnoreCase))
        {
            _triggerBankLoad();
            return;
        }

        long nowMs = _utcNow().ToUnixTimeMilliseconds();
        string[] parts = pkt.Split('%', StringSplitOptions.RemoveEmptyEntries);

        if (parts.Length >= 3 &&
            parts[0].Equals("xt", StringComparison.OrdinalIgnoreCase) &&
            parts[1].Equals("zm", StringComparison.OrdinalIgnoreCase))
        {
            string zmCmd = parts[2];
            switch (zmCmd)
            {
                case "cmd" when parts.Length >= 5:
                {
                    string sub = parts[4];
                    if (sub.Equals("tfer", StringComparison.OrdinalIgnoreCase))
                    {
                        lock (_state.SyncRoot)
                        {
                            _state.MapLoadInProgress = true;
                            _state.MapLoadStartedUtc = _utcNow();
                            _state.AutoAttackActive = false;
                            _state.TargetMonMapId = 0;
                            _state.MarkActionLockUsedLocked("tfer", nowMs);
                        }
                    }
                    else if (sub.Equals("who", StringComparison.OrdinalIgnoreCase))
                    {
                        lock (_state.SyncRoot)
                            _state.MarkActionLockUsedLocked("who", nowMs);
                    }
                    break;
                }

                case "tryQuestComplete":
                {
                    int qid = parts.Length >= 5 && int.TryParse(parts[4], out int parsedQid) ? parsedQid : 0;
                    int turnIns = 1;
                    if (parts.Length >= 8 && int.TryParse(parts[7], out int parsedTurnIns) && parsedTurnIns > 0)
                        turnIns = parsedTurnIns;

                    lock (_state.SyncRoot)
                    {
                        if (qid > 0)
                            _state.PendingQuestTurnIns[qid] = turnIns;
                        _state.MarkActionLockUsedLocked("tryQuestComplete", nowMs);
                    }
                    break;
                }

                case "acceptQuest":
                {
                    int qid = parts.Length >= 5 && int.TryParse(parts[4], out int parsedQid) ? parsedQid : 0;
                    lock (_state.SyncRoot)
                    {
                        if (qid > 0 && _state.QuestTree.TryGetValue(qid, out JObject? q) &&
                            string.IsNullOrEmpty(q["status"]?.Value<string>()))
                        {
                            q["status"] = "p";
                            _state.RecomputeQuestStatusesLocked(_utcNow());
                        }
                        _state.MarkActionLockUsedLocked("acceptQuest", nowMs);
                    }
                    break;
                }

                case "restRequest":
                    lock (_state.SyncRoot)
                        _state.MarkActionLockUsedLocked("rest", nowMs);
                    break;

                case "loadShop":
                case "loadEnhShop":
                case "loadHairShop":
                case "equipItem":
                case "unequipItem":
                case "buyItem":
                case "sellItem":
                case "getMapItem":
                case "doIA":
                case "wearItem":
                case "unwearItem":
                    lock (_state.SyncRoot)
                        _state.MarkActionLockUsedLocked(zmCmd, nowMs);
                    break;

                case "crafting":
                    HandleOutboundCrafting(parts);
                    break;
            }
        }

        _sendRaw(pkt);
    }

    private void HandleOutboundCrafting(string[] parts)
    {
        if (parts.Length < 5)
            return;

        string sub = parts[4];
        if (sub.Equals("alchStart", StringComparison.OrdinalIgnoreCase) ||
            sub.Equals("getAlchWait", StringComparison.OrdinalIgnoreCase))
        {
            _state.LastAlchStartUtc = _utcNow();
            if (sub.Equals("alchStart", StringComparison.OrdinalIgnoreCase) &&
                parts.Length >= 7 &&
                int.TryParse(parts[5], out int r1) &&
                int.TryParse(parts[6], out int r2))
            {
                lock (_state.SyncRoot)
                {
                    _state.PendingCraftInputs.Clear();
                    if (r1 > 0) _state.PendingCraftInputs.Add((r1, 1));
                    if (r2 > 0) _state.PendingCraftInputs.Add((r2, 1));
                    _state.PendingCraftInputs.Add((7132, 1)); // Dragon Runestone catalyst
                }
            }
        }
        else if ((sub.Equals("alchDone", StringComparison.OrdinalIgnoreCase) ||
                  sub.Equals("checkAlchComplete", StringComparison.OrdinalIgnoreCase)) &&
                 _state.LastAlchStartUtc != DateTimeOffset.MinValue)
        {
            double elapsedMs = (_utcNow() - _state.LastAlchStartUtc).TotalMilliseconds;
            if (elapsedMs < 16000.0)
            {
                int waitMs = Math.Min((int)Math.Ceiling(16000.0 - elapsedMs), 4000);
                if (waitMs > 0)
                    Thread.Sleep(waitMs);
            }
        }
    }

    public object? DispatchCall(string function, object[] args)
    {
        switch (function)
        {
            case "isNull":
                return EvaluateIsNull(ArgStr(args, 0));

            case "getGameObject":
            case "getGameObjectS":
                return ResolveGameObjectJson(ArgStr(args, 0));

            case "getGameObjectKey":
                return ResolveGameObjectJson($"{ArgStr(args, 0)}[\"{ArgStr(args, 1)}\"]");

            case "setGameObject":
                SetGameObjectValue(ArgStr(args, 0), args.Length > 1 ? args[1] : null);
                return null;

            case "setGameObjectKey":
                SetGameObjectValue($"{ArgStr(args, 0)}[\"{ArgStr(args, 1)}\"]", args.Length > 2 ? args[2] : null);
                return null;

            case "clickServer":
            {
                string serverName = ArgStr(args, 0);
                if (string.IsNullOrWhiteSpace(serverName))
                    serverName = string.IsNullOrWhiteSpace(_state.ServerName) ? "Twilly" : _state.ServerName;
                if (!string.IsNullOrWhiteSpace(_state.Username) && !string.IsNullOrWhiteSpace(_state.Password))
                {
                    _connectToServer(serverName);
                    return true;
                }
                return false;
            }

            case "connectToServer":
            {
                string serverJson = ArgStr(args, 0);
                string serverName = _state.ServerName;
                try
                {
                    if (!string.IsNullOrWhiteSpace(serverJson))
                    {
                        JObject srvObj = JObject.Parse(serverJson);
                        string? parsed = srvObj["sName"]?.Value<string>() ?? srvObj["Name"]?.Value<string>();
                        if (!string.IsNullOrWhiteSpace(parsed))
                            serverName = parsed;
                    }
                }
                catch { }
                if (string.IsNullOrWhiteSpace(serverName))
                    serverName = "Twilly";
                if (!string.IsNullOrWhiteSpace(_state.Username) && !string.IsNullOrWhiteSpace(_state.Password))
                    _connectToServer(serverName);
                return null;
            }

            case "getArrayObject":
            {
                string path = ArgStr(args, 0);
                int idx = ArgInt(args, 1);
                if (TryGetArrayElementFast(path, idx, out string? elemJson))
                    return elemJson!;

                string? arrJson = ResolveGameObjectJson(path);
                if (!string.IsNullOrEmpty(arrJson))
                {
                    JArray arr = JArray.Parse(arrJson);
                    if (idx >= 0 && idx < arr.Count)
                        return arr[idx].ToString(Formatting.None);
                }
                return "null";
            }

            case "selectArrayObjects":
            {
                string path = ArgStr(args, 0);
                string selector = ArgStr(args, 1);
                if (TrySelectArrayObjectsFast(path, selector, out string? selectedJson))
                    return selectedJson!;

                string? arrJson = ResolveGameObjectJson(path);
                if (!string.IsNullOrEmpty(arrJson))
                {
                    JArray arr = JArray.Parse(arrJson);
                    JArray selected = new(arr.OfType<JObject>().Select(x => x[selector]).Where(v => v is not null));
                    return selected.ToString(Formatting.None);
                }
                return "[]";
            }

            case "equippedItems":
                lock (_state.SyncRoot)
                {
                    return AqwStateStore.SerializeObjectsArray(_state.Inventory.Values.Where(i =>
                        i["bEquip"]?.Value<int>() == 1 || i["bEquip"]?.Value<bool>() == true));
                }

            case "callGameFunction":
            {
                string path = ArgStr(args, 0);
                object[] fnArgs = args.Length > 1 ? args[1..] : Array.Empty<object>();
                return DispatchGameFunction(path, fnArgs);
            }

            case "callGameFunction0":
                return DispatchGameFunction(ArgStr(args, 0), Array.Empty<object>());

            case "lnkCreate":
                return AllocateLinkId(ArgStr(args, 0));

            case "lnkGetValue":
            {
                int id = ArgInt(args, 0);
                string? path;
                lock (_state.SyncRoot) { _state.LnkPaths.TryGetValue(id, out path); }
                return string.IsNullOrEmpty(path) ? "null" : ResolveGameObjectJson(path);
            }

            case "lnkSetValue":
            {
                int id = ArgInt(args, 0);
                string? path;
                lock (_state.SyncRoot) { _state.LnkPaths.TryGetValue(id, out path); }
                if (!string.IsNullOrEmpty(path)) SetGameObjectValue(path, args.Length > 1 ? args[1] : null);
                return null;
            }

            case "lnkGetChild":
            {
                int parentId = ArgInt(args, 0);
                string child = ArgStr(args, 1);
                string childPath;
                lock (_state.SyncRoot)
                {
                    string parentPath = _state.LnkPaths.TryGetValue(parentId, out string? p) && !string.IsNullOrEmpty(p) ? p : string.Empty;
                    childPath = string.IsNullOrEmpty(parentPath) ? child : $"{parentPath}.{child}";
                }
                return AllocateLinkId(childPath);
            }

            case "lnkDeleteChild":
                return null;

            case "lnkGetArray":
            {
                int arrId = ArgInt(args, 0);
                int idx = ArgInt(args, 1);
                string elemPath;
                lock (_state.SyncRoot)
                {
                    string arrPath = _state.LnkPaths.TryGetValue(arrId, out string? p) && !string.IsNullOrEmpty(p) ? p : string.Empty;
                    elemPath = $"{arrPath}[{idx}]";
                }
                return AllocateLinkId(elemPath);
            }

            case "lnkSetArray":
            {
                int arrId = ArgInt(args, 0);
                int idx = ArgInt(args, 1);
                string? arrPath;
                lock (_state.SyncRoot) { _state.LnkPaths.TryGetValue(arrId, out arrPath); }
                if (!string.IsNullOrEmpty(arrPath))
                    SetGameObjectValue($"{arrPath}[{idx}]", args.Length > 2 ? args[2] : null);
                return null;
            }

            case "lnkDestroy":
                lock (_state.SyncRoot) { _state.LnkPaths.Remove(ArgInt(args, 0)); }
                return null;

            case "isTrue":
                return true;
            case "isLoggedIn":
                return _state.IsLoggedIn && _state.IsConnected;
            case "isKicked":
                return _state.IsKicked;
            case "catchPackets":
            case "killLag":
            case "magnetise":
            case "magnetize":
            case "infiniteRange":
            case "skipCutscenes":
            case "disableDeathAd":
            case "hidePlayers":
            case "disableFX":
            case "modEnable":
            case "modDisable":
            case "killLoginModals":
            case "loadPolicyFile":
            case "loadPolicyFiles":
            case "setBackgroundValues":
            case "resetConnectionState":
            case "rejectExcept":
                return true;

            case "gender":
                lock (_state.SyncRoot)
                {
                    string g = (_state.ObjData["strGender"]?.Value<string>() ?? "M").ToUpperInvariant();
                    return JsonConvert.SerializeObject(g);
                }

            case "getLoadouts":
                lock (_state.SyncRoot)
                {
                    JToken? loadouts = _state.ObjData["customs"]?["loadouts"];
                    return loadouts is not null ? loadouts.ToString(Formatting.None) : "{}";
                }

            case "getShopItem":
            {
                string targetName = ArgStr(args, 0);
                lock (_state.SyncRoot)
                {
                    JObject? found = (_state.ShopInfo?["items"] as JArray)?.OfType<JObject>()
                        .FirstOrDefault(i => string.Equals(i["sName"]?.Value<string>(), targetName, StringComparison.OrdinalIgnoreCase));
                    return found is not null ? found.ToString(Formatting.None) : "null";
                }
            }

            case "getShopItemByID":
            {
                int itemId = ArgInt(args, 0);
                int shopItemId = ArgInt(args, 1, -1);
                lock (_state.SyncRoot)
                {
                    JObject? found = (_state.ShopInfo?["items"] as JArray)?.OfType<JObject>()
                        .FirstOrDefault(i => i["ItemID"]?.Value<int>() == itemId && (shopItemId <= 0 || i["ShopItemID"]?.Value<int>() == shopItemId));
                    return found is not null ? found.ToString(Formatting.None) : "null";
                }
            }

            case "getActiveModalMessage":
                return string.Empty;

            case "sendClientPacket":
            {
                string pkt = ArgStr(args, 0);
                if (!string.IsNullOrWhiteSpace(pkt))
                    _applyLocalPacket(pkt);
                return null;
            }

            case "jumpCorrectRoom":
            {
                string cell = ArgStr(args, 0, "Enter");
                string pad = ArgStr(args, 1, "Spawn");
                bool clientOnly = args.Length > 3 && args[3] is bool b && b;
                int rid;
                lock (_state.SyncRoot)
                {
                    if (!string.Equals(_state.Cell, cell, StringComparison.OrdinalIgnoreCase) ||
                        cell.Equals("Enter", StringComparison.OrdinalIgnoreCase))
                    {
                        _state.AutoAttackActive = false;
                        _state.TargetMonMapId = 0;
                    }
                    _state.Cell = cell;
                    _state.Pad = pad;
                    bool isDead = _state.PlayerState == 0 || (_state.MaxHp > 0 && _state.Hp <= 0);
                    if (isDead || cell.Equals("Enter", StringComparison.OrdinalIgnoreCase))
                    {
                        _state.SpawnCell = cell;
                        _state.SpawnPad = pad;
                    }
                    rid = _state.RoomId;
                }
                if (!clientOnly)
                    SendTrackedXtPacket($"%xt%zm%moveToCell%{rid}%{cell}%{pad}%");
                return null;
            }

            case "walkTo":
            {
                int x = ArgInt(args, 0, 500);
                int y = ArgInt(args, 1, 380);
                int spd = ArgInt(args, 2, _state.WalkSpeed);
                int rid;
                lock (_state.SyncRoot)
                {
                    _state.PosX = x;
                    _state.PosY = y;
                    rid = _state.RoomId;
                }
                SendTrackedXtPacket($"%xt%zm%mv%{rid}%{x}%{y}%{spd}%");
                return null;
            }

            case "getMonsters":
                lock (_state.SyncRoot) { return AqwStateStore.SerializeObjectsArray(_state.Monsters.Values); }

            case "availableMonsters":
                lock (_state.SyncRoot)
                {
                    return AqwStateStore.SerializeObjectsArray(_state.Monsters.Values
                        .Where(m => string.Equals(m["strFrame"]?.Value<string>(), _state.Cell, StringComparison.OrdinalIgnoreCase) &&
                                    (m["intHP"]?.Value<int>() ?? 0) > 0 &&
                                    (m["intState"]?.Value<int>() ?? 1) != 0));
                }

            case "getTargetMonster":
                lock (_state.SyncRoot)
                {
                    if (_state.TargetMonMapId > 0 && _state.Monsters.TryGetValue(_state.TargetMonMapId, out JObject? t))
                        return t.ToString(Formatting.None);
                    return "null";
                }

            case "selectMonsterID":
            case "attackMonsterID":
                return TargetAndAttackMonster(ArgInt(args, 0), null, attack: function.StartsWith("attack"));

            case "selectMonsterName":
            case "attackMonsterName":
                return TargetAndAttackMonster(0, ArgStr(args, 0), attack: function.StartsWith("attack"));

            case "attackPlayer":
                return false;

            case "untargetSelf":
            case "world.cancelTarget":
                _state.TargetMonMapId = 0;
                _state.AutoAttackActive = false;
                return null;

            case "canUseSkill":
                return CanUseSkill(ArgInt(args, 0));

            case "useSkill":
                return UseSkill(ArgInt(args, 0));

            case "GetPlayerAura":
            {
                string targetUser = ArgStr(args, 0);
                long nowMs = _utcNow().ToUnixTimeMilliseconds();
                lock (_state.SyncRoot)
                {
                    if (string.IsNullOrWhiteSpace(targetUser) || string.Equals(targetUser, _state.Username, StringComparison.OrdinalIgnoreCase))
                        return AqwStateStore.SerializeActiveAuras(_state.SelfAuras, nowMs);
                    if (_state.UoTree.TryGetValue(targetUser, out JObject? uo))
                    {
                        int entId = uo["entID"]?.Value<int>() ?? 0;
                        if (entId > 0 && _state.OtherPlayerAuras.TryGetValue(entId, out var otherDict))
                            return AqwStateStore.SerializeActiveAuras(otherDict, nowMs);
                    }
                    return "[]";
                }
            }

            case "GetMonsterAuraByID":
            {
                int mapId = ArgInt(args, 0);
                long nowMs = _utcNow().ToUnixTimeMilliseconds();
                lock (_state.SyncRoot)
                    return _state.MonAuras.TryGetValue(mapId, out var dict) ? AqwStateStore.SerializeActiveAuras(dict, nowMs) : "[]";
            }

            case "GetMonsterAuraByName":
            {
                string name = ArgStr(args, 0);
                long nowMs = _utcNow().ToUnixTimeMilliseconds();
                lock (_state.SyncRoot)
                {
                    JObject? m = _state.Monsters.Values.FirstOrDefault(x => string.Equals(x["strMonName"]?.Value<string>(), name, StringComparison.OrdinalIgnoreCase));
                    int id = m?["MonMapID"]?.Value<int>() ?? 0;
                    return id > 0 && _state.MonAuras.TryGetValue(id, out var dict) ? AqwStateStore.SerializeActiveAuras(dict, nowMs) : "[]";
                }
            }

            case "GetAuraSnapshots":
            {
                string subject = ArgStr(args, 0);
                long nowMs = _utcNow().ToUnixTimeMilliseconds();
                lock (_state.SyncRoot)
                {
                    if (subject.Equals("Target", StringComparison.OrdinalIgnoreCase))
                        return _state.TargetMonMapId > 0 && _state.MonAuras.TryGetValue(_state.TargetMonMapId, out var d) ? AqwStateStore.SerializeAuraSnapshots(d, nowMs) : "[]";
                    return AqwStateStore.SerializeAuraSnapshots(_state.SelfAuras, nowMs);
                }
            }

            case "GetAurasValue":
            {
                string subject = ArgStr(args, 0);
                string auraName = ArgStr(args, 1);
                long nowMs = _utcNow().ToUnixTimeMilliseconds();
                lock (_state.SyncRoot)
                {
                    Dictionary<string, JObject>? dict = subject.Equals("Target", StringComparison.OrdinalIgnoreCase)
                        ? (_state.TargetMonMapId > 0 && _state.MonAuras.TryGetValue(_state.TargetMonMapId, out var d) ? d : null)
                        : _state.SelfAuras;
                    if (dict is not null && AqwStateStore.TryGetActiveAura(dict, auraName, nowMs, out JObject? aura))
                        return aura!["val"]?.Value<float>() ?? 1f;
                    return 444f;
                }
            }

            case "HasAnyActiveAura":
            {
                string subject = ArgStr(args, 0);
                string auraNamesCsv = ArgStr(args, 1);
                long nowMs = _utcNow().ToUnixTimeMilliseconds();
                lock (_state.SyncRoot)
                {
                    Dictionary<string, JObject>? dict = subject.Equals("Target", StringComparison.OrdinalIgnoreCase)
                        ? (_state.TargetMonMapId > 0 && _state.MonAuras.TryGetValue(_state.TargetMonMapId, out var d) ? d : null)
                        : _state.SelfAuras;
                    if (dict is null || dict.Count == 0)
                        return false;
                    if (string.IsNullOrWhiteSpace(auraNamesCsv))
                        return AqwStateStore.HasAnyNonExpiredAura(dict, nowMs);
                    foreach (string rawName in auraNamesCsv.Split(',', StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (AqwStateStore.TryGetActiveAura(dict, rawName.Trim(), nowMs, out _))
                            return true;
                    }
                    return false;
                }
            }

            case "getUnmetPurchaseRequirements":
                return EvaluateUnmetPurchaseRequirements(ArgInt(args, 0), ArgInt(args, 1, -1), ArgInt(args, 2, -1));
            case "buyItemByName":
                return BuyShopItem(ArgStr(args, 0), -1, -1, ArgInt(args, 1, -1));
            case "buyItemByID":
                return BuyShopItem(null, ArgInt(args, 0), ArgInt(args, 1, -1), ArgInt(args, 2, -1));
            case "inventoryHasSpaceFor":
                return EvaluateInventoryHasSpaceFor(
                    args.Length > 0 ? args[0] : null,
                    ArgInt(args, 1, 1),
                    args.Length > 2 && bool.TryParse(args[2]?.ToString(), out bool isPurchase) && isPurchase,
                    args.Length > 3 ? args[3] : null);
            case "inventoryBagUsedSlots":
                lock (_state.SyncRoot)
                    return _state.Inventory.Values.Count(i => !AqwStateStore.IsClassItem(i) && !AqwStateStore.IsHouseItem(i) && !AqwStateStore.IsMiscItem(i));
            case "inventoryMiscSlots":
                lock (_state.SyncRoot)
                    return _state.BagSlots > 0 ? _state.BagSlots : 50;
            case "inventoryMiscUsedSlots":
                lock (_state.SyncRoot)
                    return _state.Inventory.Values.Count(AqwStateStore.IsMiscItem);
            case "inventoryPool":
                return AqwStateStore.ResolveInventoryPool(args.FirstOrDefault());
            case "hasInventoryCategories":
                return true;
            case "isFavoriteItem":
                return false;

            default:
                return null;
        }
    }

    private object? DispatchGameFunction(string path, object[] args)
    {
        switch (path)
        {
            case "sfc.sendString":
            {
                string pkt = ArgStr(args, 0);
                if (!string.IsNullOrWhiteSpace(pkt))
                    SendTrackedXtPacket(pkt);
                return null;
            }

            case "sfc.disconnect":
            case "logout":
                _disconnectAsync();
                return null;

            case "login":
            {
                string u = ArgStr(args, 0);
                string p = ArgStr(args, 1);
                if (!string.IsNullOrWhiteSpace(u)) _state.Username = u;
                if (!string.IsNullOrWhiteSpace(p)) _state.Password = p;
                return null;
            }

            case "connectTo":
            {
                string serverName = ArgStr(args, 0);
                if (string.IsNullOrWhiteSpace(serverName))
                    serverName = string.IsNullOrWhiteSpace(_state.ServerName) ? "Twilly" : _state.ServerName;
                if (!string.IsNullOrWhiteSpace(_state.Username) && !string.IsNullOrWhiteSpace(_state.Password))
                    _connectToServer(serverName);
                return null;
            }

            case "world.moveToCell":
            {
                string cell = ArgStr(args, 0, "Enter");
                string pad = ArgStr(args, 1, "Spawn");
                int rid;
                lock (_state.SyncRoot)
                {
                    if (!string.Equals(_state.Cell, cell, StringComparison.OrdinalIgnoreCase) ||
                        cell.Equals("Enter", StringComparison.OrdinalIgnoreCase))
                    {
                        _state.AutoAttackActive = false;
                        _state.TargetMonMapId = 0;
                    }
                    _state.Cell = cell;
                    _state.Pad = pad;
                    bool isDead = _state.PlayerState == 0 || (_state.MaxHp > 0 && _state.Hp <= 0);
                    if (isDead || cell.Equals("Enter", StringComparison.OrdinalIgnoreCase))
                    {
                        _state.SpawnCell = cell;
                        _state.SpawnPad = pad;
                    }
                    rid = _state.RoomId;
                }
                SendTrackedXtPacket($"%xt%zm%moveToCell%{rid}%{cell}%{pad}%");
                return null;
            }

            case "world.goto":
                SendTrackedXtPacket($"%xt%zm%cmd%{_state.RoomId}%goto%{ArgStr(args, 0)}%");
                return null;

            case "world.getMapItem":
                SendTrackedXtPacket($"%xt%zm%getMapItem%{_state.RoomId}%{ArgInt(args, 0)}%");
                return null;

            case "world.reloadCurrentMap":
                if (!string.IsNullOrWhiteSpace(_state.AreaName))
                    SendTrackedXtPacket($"%xt%zm%cmd%{_state.RoomId}%tfer%{_state.Username}%{_state.AreaName}%{_state.Cell}%{_state.Pad}%");
                return null;

            case "world.setSpawnPoint":
                lock (_state.SyncRoot)
                {
                    string argCell = ArgStr(args, 0);
                    string argPad = ArgStr(args, 1);
                    _state.SpawnCell = !string.IsNullOrWhiteSpace(argCell) ? argCell : _state.Cell;
                    _state.SpawnPad = !string.IsNullOrWhiteSpace(argPad) ? argPad : _state.Pad;
                }
                return null;

            case "world.rest":
                SendTrackedXtPacket("%xt%zm%restRequest%1%%");
                return null;

            case "world.resPlayer":
                SendTrackedXtPacket($"%xt%zm%resPlayerTimed%{_state.RoomId}%{_state.Uid}%");
                return null;

            case "world.cancelTarget":
                _state.TargetMonMapId = 0;
                _state.AutoAttackActive = false;
                return null;

            case "world.cancelAutoAttack":
                _state.AutoAttackActive = false;
                return null;

            case "world.approachTarget":
                return null;

            case "loaderInfo.applicationDomain.hasDefinition":
                return ArgStr(args, 0).Equals("InvCat", StringComparison.OrdinalIgnoreCase) ? "true" : "false";

            case "loaderInfo.applicationDomain.getDefinition":
            {
                if (ArgStr(args, 0).Equals("InvCat", StringComparison.OrdinalIgnoreCase))
                {
                    int miscSlots;
                    lock (_state.SyncRoot) { miscSlots = _state.BagSlots > 0 ? _state.BagSlots : 50; }
                    return $"{{\"MISC_SLOTS\":{miscSlots},\"MISC_TYPES\":[\"Item\",\"Note\",\"Quest Item\",\"Resource\"]}}";
                }
                return "null";
            }

            case "world.aggroAllMon":
            {
                int[] ids;
                int rid;
                lock (_state.SyncRoot)
                {
                    ids = _state.Monsters.Values
                        .Where(m => string.Equals(m["strFrame"]?.Value<string>(), _state.Cell, StringComparison.OrdinalIgnoreCase) &&
                                    (m["intHP"]?.Value<int>() ?? 0) > 0)
                        .Select(m => m["MonMapID"]?.Value<int>() ?? 0)
                        .Where(id => id > 0)
                        .ToArray();
                    rid = _state.RoomId;
                }
                if (ids.Length > 0)
                    SendTrackedXtPacket($"%xt%zm%aggroMon%{rid}%{string.Join("%", ids)}%");
                return null;
            }

            case "world.sendEquipItemRequest":
            {
                int itemId = AqwStateStore.ExtractItemIdFromArg(args.FirstOrDefault());
                if (itemId > 0)
                {
                    string? forcedClass = _state.ForcedClassOverride;
                    if (!string.IsNullOrWhiteSpace(forcedClass))
                    {
                        string? blockedClassName = null;
                        lock (_state.SyncRoot)
                        {
                            if (_state.Inventory.TryGetValue(itemId, out JObject? invObj) && AqwStateStore.IsClassItem(invObj))
                            {
                                string reqName = invObj["sName"]?.Value<string>() ?? string.Empty;
                                if (!string.IsNullOrWhiteSpace(reqName) &&
                                    !string.Equals(reqName, forcedClass, StringComparison.OrdinalIgnoreCase))
                                {
                                    blockedClassName = reqName;
                                }
                            }
                        }
                        if (blockedClassName is not null)
                        {
                            _emitLog($"[SKADI] Class override '{forcedClass}' active — keeping user class instead of '{blockedClassName}'.");
                            return null;
                        }
                    }
                    SendTrackedXtPacket($"%xt%zm%equipItem%{_state.RoomId}%{itemId}%");
                }
                return null;
            }

            case "world.equipUseableItem":
            {
                int itemId = AqwStateStore.ExtractItemIdFromArg(args.FirstOrDefault());
                string? sLink = null, sMeta = null, sName = null;
                int rid;
                long nowMs = _utcNow().ToUnixTimeMilliseconds();
                lock (_state.SyncRoot)
                {
                    rid = _state.RoomId;
                    if (itemId > 0 && _state.Inventory.TryGetValue(itemId, out JObject? inv))
                    {
                        sLink = inv["sLink"]?.Value<string>();
                        sMeta = inv["sMeta"]?.Value<string>();
                        sName = inv["sName"]?.Value<string>();
                        foreach (JObject other in _state.Inventory.Values)
                        {
                            string ol = other["sLink"]?.Value<string>() ?? string.Empty;
                            if (ol is "scroll" or "tonic" or "elixir" or "potion")
                                other["bEquip"] = other["ItemID"]?.Value<int>() == itemId ? 1 : 0;
                        }
                        inv["bEquip"] = 1;
                        _state.EquippedConsumableItemId = itemId;

                        while (_state.ActiveSkills.Count <= 5)
                            _state.ActiveSkills.Add(new JObject { ["ref"] = $"a{_state.ActiveSkills.Count}", ["isOK"] = true, ["cd"] = 2000, ["mp"] = 0, ["tgt"] = "h", ["ts"] = 0 });

                        bool isHostile = string.Equals(sLink, "scroll", StringComparison.OrdinalIgnoreCase) &&
                            ((sName?.Contains("Enrage", StringComparison.OrdinalIgnoreCase) ?? false) ||
                             (sName?.Contains("Decay", StringComparison.OrdinalIgnoreCase) ?? false));
                        bool isSelf = sLink is "tonic" or "elixir" or "potion";

                        JObject slot5 = _state.ActiveSkills[5] as JObject ?? new JObject();
                        slot5["ref"] = "i1";
                        slot5["isOK"] = true;
                        slot5["mp"] = 0;
                        slot5["sArg1"] = itemId.ToString(CultureInfo.InvariantCulture);
                        if (!string.IsNullOrEmpty(sName))
                            slot5["nam"] = sName;
                        if (isHostile)
                        {
                            slot5["tgt"] = "h";
                            slot5["tgtMax"] = 1;
                        }
                        else if (isSelf)
                        {
                            slot5["tgt"] = "s";
                            slot5["tgtMax"] = 1;
                        }
                        _state.ActiveSkills[5] = slot5;

                        if (!string.IsNullOrWhiteSpace(sLink) && !string.IsNullOrWhiteSpace(sMeta))
                        {
                            _state.LockdownPots = true;
                            _state.LockdownPotsTsMs = nowMs;
                        }
                    }
                }
                if (!string.IsNullOrWhiteSpace(sLink) && !string.IsNullOrWhiteSpace(sMeta))
                    SendTrackedXtPacket(itemId > 0
                        ? $"%xt%zm%geia%{rid}%{sLink}%{sMeta}%{itemId}%"
                        : $"%xt%zm%geia%{rid}%{sLink}%{sMeta}%");
                else if (itemId > 0)
                    SendTrackedXtPacket($"%xt%zm%equipItem%{rid}%{itemId}%");
                return null;
            }

            case "world.myAvatar.isEmailVerified":
                lock (_state.SyncRoot)
                    return (_state.ObjData["intActivationFlag"]?.Value<int>() ?? 5) == 5;

            case "world.toggleQuestLog":
            case "world.toggleMonsters":
            case "world.myAvatar.loadMovieAtES":
                return null;

            case "world.toggleBank":
                _triggerBankLoad();
                return null;

            case "world.sendLoadShopRequest":
            {
                bool needCombatExit = false;
                int rid;
                lock (_state.SyncRoot)
                {
                    rid = _state.RoomId;
                    if (_state.PlayerState == 2 &&
                        !string.Equals(_state.Cell, "Enter", StringComparison.OrdinalIgnoreCase))
                    {
                        needCombatExit = true;
                        _state.Cell = "Enter";
                        _state.Pad = "Spawn";
                        _state.PlayerState = 1;
                        _state.TargetMonMapId = 0;
                        _state.AutoAttackActive = false;
                    }
                }
                if (needCombatExit)
                {
                    SendTrackedXtPacket($"%xt%zm%moveToCell%{rid}%Enter%Spawn%");
                    Thread.Sleep(250);
                }
                SendTrackedXtPacket($"%xt%zm%loadShop%{rid}%{ArgInt(args, 0)}%");
                return null;
            }

            case "world.sendBuyItemRequestWithQuantity":
            case "world.sendBuyItemRequest":
            {
                object? itemArg = args.FirstOrDefault();
                int itemId = AqwStateStore.ExtractIntPropFromArg(itemArg, "ItemID", 0);
                int shopItemId = AqwStateStore.ExtractIntPropFromArg(itemArg, "ShopItemID", -1);
                int qty = AqwStateStore.ExtractIntPropFromArg(itemArg, "iQty", -1);
                if (qty <= 0) qty = AqwStateStore.ExtractIntPropFromArg(itemArg, "Qty", 1);
                int explicitShopId = AqwStateStore.ExtractIntPropFromArg(itemArg, "ShopID", 0);
                string? itemName = AqwStateStore.ExtractStrPropFromArg(itemArg, "sName");
                if (args.Length > 1 && int.TryParse(args[1]?.ToString(), out int argQty) && argQty > 0)
                    qty = argQty;
                BuyShopItem(itemName, itemId, shopItemId, qty, explicitShopId);
                return null;
            }

            case "world.sendLoadHairShopRequest":
                SendTrackedXtPacket($"%xt%zm%loadHairShop%{_state.RoomId}%{ArgInt(args, 0)}%");
                return null;

            case "world.showQuests":
            {
                string csv = ArgStr(args, 0);
                if (!string.IsNullOrWhiteSpace(csv))
                {
                    string pctIds = string.Join("%", csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                    SendTrackedXtPacket($"%xt%zm%getQuests%{_state.RoomId}%{pctIds}%");
                }
                return null;
            }

            case "world.acceptQuest":
                SendTrackedXtPacket($"%xt%zm%acceptQuest%{_state.RoomId}%{ArgInt(args, 0)}%");
                return null;

            case "world.tryQuestComplete":
            {
                int qid = ArgInt(args, 0);
                int itemId = ArgInt(args, 1, -1);
                string itemPart = itemId > 0 ? itemId.ToString(CultureInfo.InvariantCulture) : "-1";
                string specialStr = args.Length > 2 && args[2] is bool sb && sb ? "true" : "false";
                int turnIns = ArgInt(args, 3, 1);
                if (turnIns < 1) turnIns = 1;
                SendTrackedXtPacket($"%xt%zm%tryQuestComplete%{_state.RoomId}%{qid}%{itemPart}%{specialStr}%{turnIns}%wvz%");
                return null;
            }

            case "world.isQuestInProgress":
            {
                int qid = ArgInt(args, 0);
                lock (_state.SyncRoot)
                {
                    if (!_state.QuestTree.TryGetValue(qid, out JObject? q))
                        return false;
                    string? st = q["status"]?.Value<string>();
                    return string.Equals(st, "p", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(st, "c", StringComparison.OrdinalIgnoreCase);
                }
            }

            case "world.getQuestValue":
                lock (_state.SyncRoot)
                    return _state.GetQuestValueLocked(ArgInt(args, 0, -1));

            case "world.getAchievement":
                lock (_state.SyncRoot)
                    return _state.GetAchievementLocked(ArgStr(args, 0), ArgInt(args, 1, -1));

            case "world.myAvatar.getRep":
                lock (_state.SyncRoot)
                    return _state.GetFactionRepLocked(ArgInt(args, 0));

            case "world.myAvatar.getCPByID":
                lock (_state.SyncRoot)
                    return _state.GetClassPointsByIdLocked(ArgInt(args, 0, 0));

            case "world.myAvatar.pMC.artLoaded":
                return true;

            case "world.maximumQuestTurnIns":
            {
                object? qArg = args.FirstOrDefault();
                int qid = AqwStateStore.ExtractIntPropFromArg(qArg, "QuestID", 0);
                if (qid <= 0) qid = AqwStateStore.ExtractIntPropFromArg(qArg, "ID", ArgInt(args, 0, 0));
                lock (_state.SyncRoot)
                    return _state.GetMaximumQuestTurnInsLocked(qid);
            }

            case "world.maximumShopBuys":
                lock (_state.SyncRoot)
                    return _state.GetMaximumShopBuysLocked(args.FirstOrDefault());

            case "world.abandonQuest":
            {
                int qid = ArgInt(args, 0);
                if (qid > 0)
                {
                    lock (_state.SyncRoot)
                    {
                        if (_state.QuestTree.TryGetValue(qid, out JObject? q))
                            q["status"] = null;
                    }
                    SendTrackedXtPacket($"%xt%zm%abandonQuest%{_state.RoomId}%{qid}%");
                }
                return null;
            }

            case "world.loadMap":
            {
                string map = ArgStr(args, 0);
                if (!string.IsNullOrWhiteSpace(map))
                    SendTrackedXtPacket($"%xt%zm%cmd%{_state.RoomId}%tfer%{_state.Username}%{map}%Enter%Spawn%");
                return null;
            }

            case "world.loadHouseInventory":
            {
                bool needsSync;
                int rid, uid;
                lock (_state.SyncRoot)
                {
                    needsSync = _state.HouseItems.Count == 0 && _state.Uid > 0;
                    rid = _state.RoomId;
                    uid = _state.Uid;
                }
                if (needsSync)
                    SendTrackedXtPacket($"%xt%zm%retrieveInventory%{rid}%{uid}%");
                return null;
            }

            case "toggleItemEquip":
            {
                int itemId = AqwStateStore.ExtractItemIdFromArg(args.FirstOrDefault());
                if (itemId > 0)
                {
                    bool isEquipped = false;
                    int rid;
                    lock (_state.SyncRoot)
                    {
                        isEquipped = _state.IsItemEquippedLocked(itemId);
                        rid = _state.RoomId;
                    }
                    SendTrackedXtPacket($"%xt%zm%{(isEquipped ? "unequipItem" : "equipItem")}%{rid}%{itemId}%");
                }
                return null;
            }

            default:
                return null;
        }
    }

    public bool TargetAndAttackMonster(int monMapId, string? name, bool attack)
    {
        int resolvedId = 0;
        lock (_state.SyncRoot)
        {
            if (monMapId > 0)
            {
                JObject? byId = _state.Monsters.Values
                    .Where(m =>
                        string.Equals(m["strFrame"]?.Value<string>(), _state.Cell, StringComparison.OrdinalIgnoreCase) &&
                        (m["intHP"]?.Value<int>() ?? 0) > 0 &&
                        (m["intState"]?.Value<int>() ?? 1) != 0 &&
                        ((m["MonMapID"]?.Value<int>() ?? 0) == monMapId || (m["MonID"]?.Value<int>() ?? 0) == monMapId))
                    .OrderBy(m => m["intHP"]?.Value<int>() ?? int.MaxValue)
                    .ThenBy(m => m["MonMapID"]?.Value<int>() ?? 0)
                    .FirstOrDefault();
                resolvedId = byId?["MonMapID"]?.Value<int>() ?? 0;
            }
            else if (!string.IsNullOrWhiteSpace(name))
            {
                bool wildcard = name == "*";
                string trimmedName = name.Trim();
                JObject? match = _state.Monsters.Values
                    .Where(m =>
                        string.Equals(m["strFrame"]?.Value<string>(), _state.Cell, StringComparison.OrdinalIgnoreCase) &&
                        (m["intHP"]?.Value<int>() ?? 0) > 0 &&
                        (m["intState"]?.Value<int>() ?? 1) != 0 &&
                        (wildcard || (m["strMonName"]?.Value<string>()?.Contains(trimmedName, StringComparison.OrdinalIgnoreCase) ?? false)))
                    .OrderBy(m => !wildcard && string.Equals(m["strMonName"]?.Value<string>()?.Trim(), trimmedName, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                    .ThenBy(m => m["intHP"]?.Value<int>() ?? int.MaxValue)
                    .ThenBy(m => m["MonMapID"]?.Value<int>() ?? 0)
                    .FirstOrDefault();
                resolvedId = match?["MonMapID"]?.Value<int>() ?? 0;
            }
        }

        if (resolvedId <= 0)
            return false;

        _state.TargetMonMapId = resolvedId;
        if (attack)
        {
            _state.AutoAttackActive = true;
            UseSkill(0);
        }
        return true;
    }

    public bool CanUseSkill(int index)
    {
        lock (_state.SyncRoot)
        {
            if (_state.PlayerState == 0 || (_state.MaxHp > 0 && _state.Hp <= 0))
                return false;
            if (index < 0 || index >= _state.ActiveSkills.Count || _state.ActiveSkills[index] is not JObject sk)
                return false;
            if (sk["skillLock"]?.Value<bool>() == true || sk["lock"]?.Value<bool>() == true)
                return false;
            if (!_state.IsSkillUnlockedLocked(index, sk))
                return false;

            DateTimeOffset now = _utcNow();
            long nowMs = now.ToUnixTimeMilliseconds();
            if (_state.IsSelfIncapacitatedLocked(nowMs))
                return false;

            if (index == 5 && _state.LockdownPots)
            {
                if (nowMs - _state.LockdownPotsTsMs > 5000)
                    _state.LockdownPots = false;
                else
                    return false;
            }

            int rawCd = sk["OldCD"]?.Value<int>() ?? sk["cd"]?.Value<int>() ?? 2000;
            double effectiveCd = _state.GetEffectiveCooldownMsLocked(rawCd);
            if (index is >= 1 and <= 4)
            {
                double effectiveGcd = Math.Max(250.0, Math.Min(_state.GetGcdMsLocked(), effectiveCd));
                if ((now - _state.LastGcdUtc).TotalMilliseconds < effectiveGcd)
                    return false;
            }

            int baseMpCost = sk["mp"]?.Value<int>() ?? 0;
            int effectiveMpCost = (int)Math.Round(baseMpCost * _state.GetManaCostMultiplierLocked());
            bool freeGunslingerShot = index == 0 && AqwStateStore.TryGetActiveAura(_state.SelfAuras, "Gunslinger Stance", nowMs, out _);
            if (!freeGunslingerShot && _state.MaxMp > 0 && _state.Mp < effectiveMpCost)
                return false;

            long lastTs = sk["ts"]?.Value<long>() ?? 0;
            if ((nowMs - lastTs) < effectiveCd)
                return false;
            if (sk["OldCD"] is not null)
                sk.Remove("OldCD");

            string tgt = sk["tgt"]?.Value<string>() ?? "h";
            string nam = sk["nam"]?.Value<string>() ?? string.Empty;
            bool isHostile = tgt.Equals("h", StringComparison.OrdinalIgnoreCase) ||
                (index == 5 && (nam.Contains("Enrage", StringComparison.OrdinalIgnoreCase) || nam.Contains("Decay", StringComparison.OrdinalIgnoreCase)));
            if (isHostile && !_state.HasAnyLivingMonsterInCurrentCellLocked())
                return false;

            return true;
        }
    }

    public bool UseSkill(int index)
    {
        string actionPayload;
        int consumableItemId = 0;

        lock (_state.SyncRoot)
        {
            if (_state.PlayerState == 0 || (_state.MaxHp > 0 && _state.Hp <= 0))
                return false;
            if (index < 0 || index >= _state.ActiveSkills.Count || _state.ActiveSkills[index] is not JObject sk)
                return false;
            if (sk["skillLock"]?.Value<bool>() == true || sk["lock"]?.Value<bool>() == true)
                return false;
            if (!_state.IsSkillUnlockedLocked(index, sk))
                return false;

            DateTimeOffset now = _utcNow();
            long nowMs = now.ToUnixTimeMilliseconds();
            if (_state.IsSelfIncapacitatedLocked(nowMs))
                return false;

            if (index == 5 && _state.LockdownPots)
            {
                if (nowMs - _state.LockdownPotsTsMs > 5000)
                    _state.LockdownPots = false;
                else
                    return false;
            }

            int rawCd = sk["OldCD"]?.Value<int>() ?? sk["cd"]?.Value<int>() ?? 2000;
            double effectiveCd = _state.GetEffectiveCooldownMsLocked(rawCd);
            if (index is >= 1 and <= 4)
            {
                double effectiveGcd = Math.Max(250.0, Math.Min(_state.GetGcdMsLocked(), effectiveCd));
                if ((now - _state.LastGcdUtc).TotalMilliseconds < effectiveGcd)
                    return false;
            }

            long lastTs = sk["ts"]?.Value<long>() ?? 0;
            if ((nowMs - lastTs) < effectiveCd)
                return false;
            if (sk["OldCD"] is not null)
                sk.Remove("OldCD");

            int baseMpCost = sk["mp"]?.Value<int>() ?? 0;
            int effectiveMpCost = (int)Math.Round(baseMpCost * _state.GetManaCostMultiplierLocked());
            bool freeGunslingerShot = index == 0 && AqwStateStore.TryGetActiveAura(_state.SelfAuras, "Gunslinger Stance", nowMs, out _);
            if (!freeGunslingerShot && _state.MaxMp > 0 && _state.Mp < effectiveMpCost)
                return false;

            string skillRef = sk["ref"]?.Value<string>() ?? (index == 0 ? "aa" : index == 5 ? "i1" : $"a{index}");
            string tgt = sk["tgt"]?.Value<string>() ?? "h";
            string nam = sk["nam"]?.Value<string>() ?? string.Empty;
            int tgtMax = sk["tgtMax"]?.Value<int>() ?? (tgt.Equals("f", StringComparison.OrdinalIgnoreCase) ? 6 : 1);
            if (tgtMax < 1) tgtMax = 1;

            if (index == 5)
            {
                consumableItemId = _state.EquippedConsumableItemId;
                if (consumableItemId <= 0)
                {
                    JObject? eqCons = _state.Inventory.Values.FirstOrDefault(item =>
                        (item["bEquip"]?.Value<int>() ?? 0) == 1 &&
                        (item["sLink"]?.Value<string>() is "scroll" or "tonic" or "elixir" or "potion"));
                    consumableItemId = eqCons?["ItemID"]?.Value<int>() ?? 0;
                }
            }

            bool isScrollHostile = index == 5 &&
                (nam.Contains("Enrage", StringComparison.OrdinalIgnoreCase) ||
                 nam.Contains("Decay", StringComparison.OrdinalIgnoreCase) ||
                 tgt.Equals("h", StringComparison.OrdinalIgnoreCase) ||
                 _state.Inventory.Values.Any(item =>
                     (item["bEquip"]?.Value<int>() ?? 0) == 1 &&
                     string.Equals(item["sLink"]?.Value<string>(), "scroll", StringComparison.OrdinalIgnoreCase) &&
                     (string.Equals(item["sName"]?.Value<string>(), "Scroll of Enrage", StringComparison.OrdinalIgnoreCase) ||
                      string.Equals(item["sName"]?.Value<string>(), "Scroll of Decay", StringComparison.OrdinalIgnoreCase))));

            bool isSelfConsumable = index == 5 && !isScrollHostile &&
                consumableItemId > 0 &&
                _state.Inventory.TryGetValue(consumableItemId, out JObject? eqConsumableObj) &&
                (eqConsumableObj["sLink"]?.Value<string>() is "tonic" or "elixir" or "potion");

            if (!isScrollHostile && (isSelfConsumable || tgt.Equals("s", StringComparison.OrdinalIgnoreCase)))
            {
                actionPayload = $"{skillRef}>p:{_state.Uid}";
            }
            else if (!isScrollHostile && tgt.Equals("f", StringComparison.OrdinalIgnoreCase))
            {
                List<int> friendlyIds = new();
                if (_state.Uid > 0)
                    friendlyIds.Add(_state.Uid);

                if (tgtMax > 1)
                {
                    var teammates = _state.UoTree.Values
                        .Where(uo =>
                        {
                            int eid = uo["entID"]?.Value<int>() ?? 0;
                            if (eid <= 0 || eid == _state.Uid) return false;
                            string frame = uo["strFrame"]?.Value<string>() ?? string.Empty;
                            if (!string.IsNullOrEmpty(frame) && !string.Equals(frame, _state.Cell, StringComparison.OrdinalIgnoreCase))
                                return false;
                            int st = uo["intState"]?.Value<int>() ?? 1;
                            int hp = uo["intHP"]?.Value<int>() ?? 1;
                            return st != 0 && hp > 0;
                        })
                        .OrderBy(uo =>
                        {
                            double hp = uo["intHP"]?.Value<double>() ?? 100.0;
                            double maxHp = Math.Max(1.0, uo["intHPMax"]?.Value<double>() ?? 100.0);
                            return hp / maxHp;
                        })
                        .Select(uo => uo["entID"]!.Value<int>())
                        .Distinct();

                    foreach (int tid in teammates)
                    {
                        if (friendlyIds.Count >= tgtMax) break;
                        friendlyIds.Add(tid);
                    }
                }

                if (friendlyIds.Count == 0)
                    return false;

                actionPayload = string.Join(",", friendlyIds.Select(id => $"{skillRef}>p:{id}"));
            }
            else
            {
                int primaryMonId = _state.TargetMonMapId;
                if (primaryMonId <= 0 ||
                    !_state.Monsters.TryGetValue(primaryMonId, out JObject? primaryMon) ||
                    !string.Equals(primaryMon["strFrame"]?.Value<string>(), _state.Cell, StringComparison.OrdinalIgnoreCase) ||
                    (primaryMon["intHP"]?.Value<int>() ?? 0) <= 0)
                {
                    JObject? fallbackMon = _state.Monsters.Values.FirstOrDefault(m =>
                        string.Equals(m["strFrame"]?.Value<string>(), _state.Cell, StringComparison.OrdinalIgnoreCase) &&
                        (m["intHP"]?.Value<int>() ?? 0) > 0 &&
                        (m["intState"]?.Value<int>() ?? 1) != 0);
                    primaryMonId = fallbackMon?["MonMapID"]?.Value<int>() ?? 0;
                    if (primaryMonId <= 0)
                        return false;
                    _state.TargetMonMapId = primaryMonId;
                }

                List<int> hostileIds = new() { primaryMonId };
                if (tgtMax > 1 && !isScrollHostile)
                {
                    foreach (JObject m in _state.Monsters.Values)
                    {
                        if (hostileIds.Count >= tgtMax) break;
                        int mid = m["MonMapID"]?.Value<int>() ?? 0;
                        if (mid <= 0 || mid == primaryMonId) continue;
                        if (!string.Equals(m["strFrame"]?.Value<string>(), _state.Cell, StringComparison.OrdinalIgnoreCase)) continue;
                        if ((m["intHP"]?.Value<int>() ?? 0) <= 0 || (m["intState"]?.Value<int>() ?? 1) == 0) continue;
                        hostileIds.Add(mid);
                    }
                }

                actionPayload = string.Join(",", hostileIds.Select(id => $"{skillRef}>m:{id}"));
            }

            sk["ts"] = nowMs;
            if (index is >= 1 and <= 4)
                _state.LastGcdUtc = now;
        }

        int actId = (Interlocked.Increment(ref _actionCounter) - 1) % 251;
        if (actId < 0) actId += 251;
        string garPacket = (index == 5 && consumableItemId > 0)
            ? $"%xt%zm%gar%1%{actId}%{actionPayload}%{consumableItemId}%wvz%"
            : $"%xt%zm%gar%1%{actId}%{actionPayload}%wvz%";
        _sendRaw(garPacket);

        if (index == 5 && consumableItemId > 0)
        {
            lock (_state.SyncRoot)
                _state.ConsumeInventoryItemLocked(consumableItemId, 1, includeTemp: false, includeHouse: false);
        }

        if (index == 0)
        {
            bool inGunslinger;
            lock (_state.SyncRoot)
                inGunslinger = AqwStateStore.TryGetActiveAura(_state.SelfAuras, "Gunslinger Stance", _utcNow().ToUnixTimeMilliseconds(), out _);
            if (inGunslinger)
                TriggerGunslingerRapidFireIfNeeded();
        }
        return true;
    }

    private void TriggerGunslingerRapidFireIfNeeded()
    {
        if (Interlocked.CompareExchange(ref _gunslingerBurstActive, 1, 0) != 0)
            return;

        _ = Task.Run(async () =>
        {
            try
            {
                DateTimeOffset deadline = DateTimeOffset.UtcNow.AddMilliseconds(2100);
                while (DateTimeOffset.UtcNow < deadline && _state.IsLoggedIn)
                {
                    bool stillInStance;
                    int monId;
                    double shotDelayMs;
                    lock (_state.SyncRoot)
                    {
                        stillInStance = AqwStateStore.TryGetActiveAura(_state.SelfAuras, "Gunslinger Stance", _utcNow().ToUnixTimeMilliseconds(), out _);
                        monId = _state.TargetMonMapId;
                        int rawCd = _state.ActiveSkills.Count > 0 && _state.ActiveSkills[0] is JObject sk0
                            ? (sk0["cd"]?.Value<int>() ?? 200)
                            : 200;
                        shotDelayMs = Math.Max(95.0, _state.GetEffectiveCooldownMsLocked(rawCd) + 4.0);
                    }
                    if (!stillInStance || monId <= 0)
                        break;

                    await Task.Delay((int)shotDelayMs).ConfigureAwait(false);
                    UseSkill(0);
                }
            }
            catch { }
            finally
            {
                Interlocked.Exchange(ref _gunslingerBurstActive, 0);
            }
        });
    }

    private JObject? FindBestShopItemLocked(JArray shopItems, string? name, int itemId, int shopItemId, int quantity)
    {
        if (shopItemId > 0)
        {
            JObject? exact = shopItems.OfType<JObject>().FirstOrDefault(i =>
                i["ShopItemID"]?.Value<int>() == shopItemId && (itemId <= 0 || i["ItemID"]?.Value<int>() == itemId));
            if (exact is not null)
                return exact;
        }

        List<JObject> candidates = shopItems.OfType<JObject>().Where(i =>
            (itemId > 0 && i["ItemID"]?.Value<int>() == itemId)
            || (!string.IsNullOrWhiteSpace(name) && string.Equals(i["sName"]?.Value<string>(), name, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        if (candidates.Count <= 1)
            return candidates.FirstOrDefault();

        JObject? bestAffordableExact = null;
        JObject? bestAffordableAny = null;
        JObject? singleUnitFallback = null;

        foreach (JObject cand in candidates)
        {
            int bundle = Math.Max(1, cand["iQty"]?.Value<int>() ?? 1);
            if (bundle == 1 && singleUnitFallback is null)
                singleUnitFallback = cand;

            if (!HasShopMaterialsLocked(cand, quantity))
                continue;

            bool exactBundle = quantity <= 0 || (quantity % bundle == 0);
            if (exactBundle && (bestAffordableExact is null || bundle == 1))
                bestAffordableExact = cand;

            if (bestAffordableAny is null || bundle == 1)
                bestAffordableAny = cand;
        }

        return bestAffordableExact ?? bestAffordableAny ?? singleUnitFallback ?? candidates[0];
    }

    private bool HasShopMaterialsLocked(JObject item, int quantity)
    {
        int bundle = Math.Max(1, item["iQty"]?.Value<int>() ?? 1);
        int purchased = quantity <= 0 ? bundle : quantity;
        int bundles = Math.Max(1, purchased / bundle);

        JArray? turnInArr = item["turnIn"] as JArray ?? item["turnin"] as JArray;
        if (turnInArr is not null)
        {
            foreach (JToken tok in turnInArr)
            {
                if (tok is not JObject mat) continue;
                int matId = mat["ItemID"]?.Value<int>() ?? 0;
                int matQty = mat["iQty"]?.Value<int>() ?? 0;
                if (matId <= 0 || matQty <= 0) continue;
                if (_state.GetOwnedQuantityLocked(matId) < matQty * bundles)
                    return false;
            }
        }

        int tokId = item["TokID"]?.Value<int>() ?? 0;
        int tokQty = item["TokQty"]?.Value<int>() ?? 0;
        if (tokId > 0 && tokQty > 0 && _state.GetOwnedQuantityLocked(tokId) < tokQty * bundles)
            return false;

        int cost = item["iCost"]?.Value<int>() ?? 0;
        if (cost > 0)
        {
            bool isCoins = item["bCoins"]?.Value<int>() == 1 || item["bCoins"]?.Value<bool>() == true;
            if (isCoins && _state.Coins < cost * bundles) return false;
            if (!isCoins && _state.Gold < cost * bundles) return false;
        }

        return true;
    }

    private string EvaluateUnmetPurchaseRequirements(int itemId, int shopItemId, int quantity)
    {
        List<string> missing = new();
        lock (_state.SyncRoot)
        {
            JObject? item = _state.ShopInfo?["items"] is JArray shopItems
                ? FindBestShopItemLocked(shopItems, null, itemId, shopItemId, quantity)
                : null;

            if (item is null)
                return JsonConvert.SerializeObject(new[] { "Item is not in the loaded shop." });

            int bundle = Math.Max(1, item["iQty"]?.Value<int>() ?? 1);
            int purchased = quantity == -1 ? bundle : quantity;
            if (purchased <= 0)
                return JsonConvert.SerializeObject(new[] { "Purchase quantity must be positive." });

            int qsIndex = item["iQSindex"]?.Value<int>() ?? -1;
            int qsValue = item["iQSvalue"]?.Value<int>() ?? 0;
            if (qsIndex >= 0 && _state.GetQuestValueLocked(qsIndex) < qsValue)
                missing.Add("Quest requirement not met.");

            int bundles = Math.Max(1, purchased / bundle);
            Dictionary<int, int> required = new();
            Dictionary<int, string> names = new();

            JArray? turnInArr = item["turnIn"] as JArray ?? item["turnin"] as JArray;
            if (turnInArr is not null)
            {
                foreach (JToken tok in turnInArr)
                {
                    if (tok is not JObject mat) continue;
                    int matId = mat["ItemID"]?.Value<int>() ?? 0;
                    int matQty = mat["iQty"]?.Value<int>() ?? 0;
                    if (matId <= 0 || matQty <= 0) continue;
                    required[matId] = required.GetValueOrDefault(matId) + matQty * bundles;
                    string? matName = mat["sName"]?.Value<string>();
                    if (!string.IsNullOrWhiteSpace(matName))
                        names[matId] = matName;
                }
            }

            int tokId = item["TokID"]?.Value<int>() ?? 0;
            int tokQty = item["TokQty"]?.Value<int>() ?? 0;
            if (tokId > 0 && tokQty > 0)
            {
                required[tokId] = required.GetValueOrDefault(tokId) + tokQty * bundles;
                string? tokName = item["TokName"]?.Value<string>();
                if (!string.IsNullOrWhiteSpace(tokName))
                    names[tokId] = tokName;
            }

            foreach ((int reqId, int reqQty) in required)
            {
                int have = _state.Inventory.TryGetValue(reqId, out JObject? owned)
                    ? (owned["iQty"]?.Value<int>() ?? 0)
                    : 0;
                if (have < reqQty)
                {
                    string reqName = names.TryGetValue(reqId, out string? n) && !string.IsNullOrWhiteSpace(n)
                        ? n
                        : (owned?["sName"]?.Value<string>() ?? $"Item #{reqId}");
                    missing.Add($"Missing {reqQty - have} x {reqName} in inventory.");
                }
            }
        }
        return JsonConvert.SerializeObject(missing);
    }

    private bool EvaluateInventoryHasSpaceFor(object? itemArg, int quantity = 1, bool purchase = false, object? outgoingArg = null)
    {
        int itemId = AqwStateStore.ExtractIntPropFromArg(itemArg, "ItemID", 0);
        string? itemName = AqwStateStore.ExtractStrPropFromArg(itemArg, "sName");
        string pool = AqwStateStore.ResolveInventoryPool(itemArg);

        lock (_state.SyncRoot)
        {
            if (pool == "class")
                return true;

            JObject? existing = itemId > 0 && _state.Inventory.TryGetValue(itemId, out JObject? byId)
                ? byId
                : (!string.IsNullOrWhiteSpace(itemName)
                    ? _state.Inventory.Values.FirstOrDefault(i => string.Equals(i["sName"]?.Value<string>(), itemName, StringComparison.OrdinalIgnoreCase))
                    : null);
            if (existing is not null)
            {
                int qty = existing["iQty"]?.Value<int>() ?? 1;
                int maxStk = existing["iStk"]?.Value<int>() ?? 1;
                if (maxStk > 1 && qty < maxStk)
                    return true;
            }

            if (pool == "house")
                return _state.HouseItems.Count < (_state.HouseSlots > 0 ? _state.HouseSlots : 20);

            int freed = 0;
            if (outgoingArg is not null && AqwStateStore.ResolveInventoryPool(outgoingArg) == pool)
                freed++;

            if (purchase && existing is null && itemId > 0 && _state.ShopInfo?["items"] is JArray shopItems)
            {
                JObject? shopMatch = shopItems.OfType<JObject>().FirstOrDefault(i => i["ItemID"]?.Value<int>() == itemId);
                if (shopMatch is not null)
                {
                    int bundle = Math.Max(1, shopMatch["iQty"]?.Value<int>() ?? 1);
                    int bundles = Math.Max(1, (quantity <= 0 ? bundle : quantity) / bundle);
                    int tokId = shopMatch["TokID"]?.Value<int>() ?? 0;
                    int tokNeed = (shopMatch["TokQty"]?.Value<int>() ?? 0) * bundles;
                    bool tokSeen = false;

                    JArray? turnIns = shopMatch["turnIn"] as JArray ?? shopMatch["turnin"] as JArray;
                    if (turnIns is not null)
                    {
                        foreach (JToken tok in turnIns)
                        {
                            if (tok is not JObject mat) continue;
                            int matId = mat["ItemID"]?.Value<int>() ?? 0;
                            int reqQty = (mat["iQty"]?.Value<int>() ?? 0) * bundles;
                            if (matId <= 0 || reqQty <= 0) continue;
                            if (tokId > 0 && matId == tokId)
                            {
                                tokSeen = true;
                                reqQty += tokNeed;
                            }
                            if (matId != AqwStateStore.KeptAtZeroItemId &&
                                _state.Inventory.TryGetValue(matId, out JObject? owned) &&
                                AqwStateStore.ResolveInventoryPool(owned) == pool &&
                                (string.Equals(owned["sES"]?.Value<string>(), "ar", StringComparison.OrdinalIgnoreCase) ||
                                 (owned["iQty"]?.Value<int>() ?? 0) <= reqQty))
                            {
                                freed++;
                            }
                        }
                    }

                    if (tokId > 0 && tokNeed > 0 && !tokSeen && tokId != AqwStateStore.KeptAtZeroItemId &&
                        _state.Inventory.TryGetValue(tokId, out JObject? ownedTok) &&
                        AqwStateStore.ResolveInventoryPool(ownedTok) == pool &&
                        (ownedTok["iQty"]?.Value<int>() ?? 0) <= tokNeed)
                    {
                        freed++;
                    }
                }
            }

            int bagSlots = _state.BagSlots > 0 ? _state.BagSlots : 50;
            if (pool == "misc")
                return (_state.Inventory.Values.Count(AqwStateStore.IsMiscItem) - freed) < bagSlots;

            int bagUsed = _state.Inventory.Values.Count(i => !AqwStateStore.IsClassItem(i) && !AqwStateStore.IsHouseItem(i) && !AqwStateStore.IsMiscItem(i));
            return (bagUsed - freed) < bagSlots;
        }
    }

    private bool BuyShopItem(string? name, int itemId, int shopItemId, int quantity, int explicitShopId = 0)
    {
        int resolvedShopId = explicitShopId;
        int resolvedItemId = itemId;
        int resolvedShopItemId = shopItemId;
        int resolvedQty = quantity <= 0 ? 1 : quantity;
        int rid;

        lock (_state.SyncRoot)
        {
            rid = _state.RoomId;
            if (_state.ShopInfo is not null)
            {
                if (resolvedShopId <= 0)
                    resolvedShopId = _state.ShopInfo["ShopID"]?.Value<int>() ?? 0;
                if (_state.ShopInfo["items"] is JArray items)
                {
                    JObject? match = FindBestShopItemLocked(items, name, resolvedItemId, resolvedShopItemId, quantity);
                    if (match is not null)
                    {
                        resolvedItemId = match["ItemID"]?.Value<int>() ?? resolvedItemId;
                        resolvedShopItemId = match["ShopItemID"]?.Value<int>() ?? resolvedShopItemId;
                    }
                }
            }
        }

        if (resolvedShopId <= 0 || resolvedItemId <= 0 || resolvedShopItemId <= 0)
            return false;

        SendTrackedXtPacket($"%xt%zm%buyItem%{rid}%{resolvedItemId}%{resolvedShopId}%{resolvedShopItemId}%{resolvedQty}%");
        return true;
    }

    private bool EvaluateIsNull(string path)
    {
        return path switch
        {
            "world" or "world.myAvatar" or "sfc" => !_state.IsLoggedIn,
            "mcConnDetail.stage" => string.IsNullOrEmpty(_state.LastConnectError),
            "mcLogin.sl" or "mcLogin.sl.iList" => _state.IsLoggedIn,
            "world.shopinfo" => _state.ShopInfo is null,
            "world.myAvatar.target" => _state.TargetMonMapId <= 0,
            _ => string.IsNullOrEmpty(ResolveGameObjectJson(path)) || ResolveGameObjectJson(path) == "null"
        };
    }

    private string? ResolveGameObjectJson(string path)
    {
        lock (_state.SyncRoot)
        {
            if (path.StartsWith("world.lock.", StringComparison.Ordinal))
            {
                string lockAction = path["world.lock.".Length..];
                return _state.GetActionLockJsonLocked(lockAction);
            }

            if (path.StartsWith("litePreference.data.", StringComparison.Ordinal))
            {
                return _state.LitePrefs.TryGetValue(path, out object? v)
                    ? JsonConvert.SerializeObject(v)
                    : "false";
            }

            if (path.StartsWith("world.uoTree[", StringComparison.Ordinal))
            {
                Match m = Regex.Match(path, @"^world\.uoTree\[(?:""([^""]+)""|'([^']+)'|([^\]]+))\](?:\.(.+))?$");
                if (m.Success)
                {
                    string uoKey = m.Groups[1].Success ? m.Groups[1].Value
                        : (m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value);
                    if (_state.UoTree.TryGetValue(uoKey, out JObject? uo))
                        return ResolveNestedJsonToken(uo, m.Groups[4].Success ? m.Groups[4].Value : null);
                }
                return "null";
            }

            if (path.StartsWith("world.uoTree.", StringComparison.Ordinal))
            {
                string rest = path["world.uoTree.".Length..];
                int dot = rest.IndexOf('.');
                string uoKey = dot < 0 ? rest : rest[..dot];
                string? subPath = dot < 0 ? null : rest[(dot + 1)..];
                if (!string.IsNullOrWhiteSpace(uoKey) && _state.UoTree.TryGetValue(uoKey, out JObject? uo))
                    return ResolveNestedJsonToken(uo, subPath);
                return "null";
            }

            if (path.StartsWith("world.actions.active[", StringComparison.Ordinal))
            {
                int close = path.IndexOf(']');
                if (close > "world.actions.active[".Length &&
                    int.TryParse(path.AsSpan("world.actions.active[".Length, close - "world.actions.active[".Length), out int skIdx))
                {
                    if (skIdx >= 0 && skIdx < _state.ActiveSkills.Count && _state.ActiveSkills[skIdx] is JObject skObj)
                    {
                        string? sub = close + 1 < path.Length ? path[(close + 1)..].TrimStart('.') : null;
                        if (string.Equals(sub, "isOK", StringComparison.OrdinalIgnoreCase))
                        {
                            if (!_state.IsSkillUnlockedLocked(skIdx, skObj))
                                return "false";
                            long nowMs = _utcNow().ToUnixTimeMilliseconds();
                            int cd = skObj["OldCD"]?.Value<int>() ?? skObj["cd"]?.Value<int>() ?? 2000;
                            double effCd = _state.GetEffectiveCooldownMsLocked(cd);
                            long lastTs = skObj["ts"]?.Value<long>() ?? 0;
                            return ((nowMs - lastTs) >= effCd && !_state.IsSelfIncapacitatedLocked(nowMs)) ? "true" : "false";
                        }
                        return ResolveNestedJsonToken(skObj, sub);
                    }
                }
                return "null";
            }

            if (path.StartsWith("world.myAvatar.objData.", StringComparison.Ordinal) &&
                path is "world.myAvatar.objData.iBoostG"
                    or "world.myAvatar.objData.iBoostCP"
                    or "world.myAvatar.objData.iBoostRep"
                    or "world.myAvatar.objData.iBoostXP")
            {
                string boostField = path["world.myAvatar.objData.".Length..];
                return (_state.ObjData[boostField]?.Value<int>() ?? 0).ToString(CultureInfo.InvariantCulture);
            }

            bool online = _state.IsLoggedIn && _state.IsConnected;
            return path switch
            {
                "sfc.isConnected" => _state.IsConnected ? "true" : "false",
                "sfc.myUserName" or "world.strUsername" or "world.myAvatar.objData.strUsername" or "loginInfo.strUsername"
                    => online ? JsonConvert.SerializeObject(_state.Username) : (!string.IsNullOrEmpty(_state.Username) && path == "loginInfo.strUsername" ? JsonConvert.SerializeObject(_state.Username) : "\"\""),
                "loginInfo.strPassword" => JsonConvert.SerializeObject(_state.Password),
                "objLogin.iUpgDays" => _state.UpgDays.ToString(CultureInfo.InvariantCulture),
                "serverIP" => JsonConvert.SerializeObject(_state.ServerIp),
                "objServerInfo.sName" or "world.objServerInfo.sName" or "world.rootClass.objServerInfo.sName" => JsonConvert.SerializeObject(_state.ServerName),
                "serialCmd.servers" => AqwStateStore.SerializeObjectsArray(_state.Servers),
                "world.strMapName" => JsonConvert.SerializeObject(_state.MapName),
                "world.strAreaName" or "ui.mcInterface.areaList.title.t1.text" => JsonConvert.SerializeObject(_state.AreaName),
                "world.strMapFileName" or "sFilePath" or "world.ldr_map.contentLoaderInfo.url" => JsonConvert.SerializeObject(_state.MapFileName),
                "world.partyMembers" => "[]",
                "world.partyOwner" => "\"\"",
                "world.partyID" => "-1",
                "ui.mcInterface.mcGold.strGold.text" => JsonConvert.SerializeObject(_state.Gold.ToString("N0", CultureInfo.InvariantCulture)),
                "ui.monsterIcon.redX.visible" => "false",
                "world.curRoom" => _state.RoomId.ToString(CultureInfo.InvariantCulture),
                "world.mapLoadInProgress" => _state.IsMapLoadInProgressLocked(_utcNow()) ? "true" : "false",
                "world.strFrame" => JsonConvert.SerializeObject(_state.Cell),
                "world.strPad" => JsonConvert.SerializeObject(_state.Pad),
                "world.spawnPoint.strFrame" => JsonConvert.SerializeObject(_state.SpawnCell),
                "world.spawnPoint.strPad" => JsonConvert.SerializeObject(_state.SpawnPad),
                "world.WALKSPEED" => _state.WalkSpeed.ToString(CultureInfo.InvariantCulture),
                "world.SCALE" => "1",
                "world.GCDTS" => _state.LastGcdUtc == DateTimeOffset.MinValue ? "0" : _state.LastGcdUtc.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture),
                "world.GCD" => ((int)Math.Round(_state.GetGcdMsLocked())).ToString(CultureInfo.InvariantCulture),
                "world.areaUsers" => JsonConvert.SerializeObject(_state.UoTree.Keys.ToList()),
                "world.areaUsers.length" => _state.UoTree.Count.ToString(CultureInfo.InvariantCulture),
                "world.uoTree" => AqwStateStore.SerializeObjectMap(_state.UoTree, lowercaseKeys: true),
                "world.players" => SerializeWorldPlayersForPartyRulesLocked(),
                "world.map.currentScene.labels" => new JArray(_state.MapCells.Select(c => new JObject { ["name"] = c })).ToString(Formatting.None),
                "world.myAvatar.uid" => _state.Uid.ToString(CultureInfo.InvariantCulture),
                "world.myAvatar.dataLeaf" => new JObject
                {
                    ["intHP"] = online ? _state.Hp : 0,
                    ["intHPMax"] = _state.MaxHp,
                    ["intMP"] = _state.Mp,
                    ["intMPMax"] = _state.MaxMp,
                    ["intLevel"] = _state.Level,
                    ["intState"] = online ? _state.PlayerState : 0,
                    ["afk"] = _state.Afk,
                    ["sta"] = _state.Sta
                }.ToString(Formatting.None),
                "world.myAvatar.dataLeaf.intHP" or "world.myAvatar.objData.intHP" => online ? _state.Hp.ToString(CultureInfo.InvariantCulture) : "0",
                "world.myAvatar.dataLeaf.intHPMax" or "world.myAvatar.objData.intHPMax" => _state.MaxHp.ToString(CultureInfo.InvariantCulture),
                "world.myAvatar.dataLeaf.intMP" or "world.myAvatar.objData.intMP" => _state.Mp.ToString(CultureInfo.InvariantCulture),
                "world.myAvatar.dataLeaf.intMPMax" or "world.myAvatar.objData.intMPMax" => _state.MaxMp.ToString(CultureInfo.InvariantCulture),
                "world.myAvatar.dataLeaf.intLevel" => _state.Level.ToString(CultureInfo.InvariantCulture),
                "world.myAvatar.objData.intLevel" => (_state.ClientSpoofedLevel > 0 ? _state.ClientSpoofedLevel : _state.Level).ToString(CultureInfo.InvariantCulture),
                "world.myAvatar.dataLeaf.intState" => online ? _state.PlayerState.ToString(CultureInfo.InvariantCulture) : "0",
                "world.myAvatar.dataLeaf.afk" => _state.Afk ? "true" : "false",
                "world.myAvatar.dataLeaf.sta" => _state.Sta.ToString(Formatting.None),
                "world.myAvatar.objData.intGold" => _state.Gold.ToString(CultureInfo.InvariantCulture),
                "world.myAvatar.objData.intCoins" => _state.Coins.ToString(CultureInfo.InvariantCulture),
                "world.myAvatar.objData.intExp" => _state.Exp.ToString(CultureInfo.InvariantCulture),
                "world.myAvatar.objData.intExpToLevel" => _state.ExpToLevel.ToString(CultureInfo.InvariantCulture),
                "world.myAvatar.objData.iBagSlots" => _state.BagSlots.ToString(CultureInfo.InvariantCulture),
                "world.myAvatar.objData.iBankSlots" => _state.BankSlots.ToString(CultureInfo.InvariantCulture),
                "world.myAvatar.objData.iHouseSlots" => _state.HouseSlots.ToString(CultureInfo.InvariantCulture),
                "world.myAvatar.objData.iUpgDays" => _state.UpgDays.ToString(CultureInfo.InvariantCulture),
                "world.myAvatar.objData.intAccessLevel" => _state.AccessLevel.ToString(CultureInfo.InvariantCulture),
                "world.myAvatar.objData.iCurCP" => _state.CurCp.ToString(CultureInfo.InvariantCulture),
                "world.myAvatar.objData.iCPToRank" => _state.CpToRank.ToString(CultureInfo.InvariantCulture),
                "world.myAvatar.objData.iRank" => _state.ClassRank.ToString(CultureInfo.InvariantCulture),
                "world.myAvatar.objData.strClassName" => JsonConvert.SerializeObject(_state.ClassName),
                "world.myAvatar.objData.guild.Name" => JsonConvert.SerializeObject(_state.GuildName),
                "world.myAvatar.pMC.x" => _state.PosX.ToString(CultureInfo.InvariantCulture),
                "world.myAvatar.pMC.y" => _state.PosY.ToString(CultureInfo.InvariantCulture),
                "world.myAvatar.items" => AqwStateStore.SerializeObjectsArray(_state.Inventory.Values),
                "world.myAvatar.items.length" => _state.Inventory.Count.ToString(CultureInfo.InvariantCulture),
                "world.myAvatar.houseitems" => AqwStateStore.SerializeObjectsArray(_state.HouseItems.Values),
                "world.myAvatar.houseitems.length" => _state.HouseItems.Count.ToString(CultureInfo.InvariantCulture),
                "world.myAvatar.tempitems" => AqwStateStore.SerializeObjectsArray(_state.TempItems.Values),
                "world.myAvatar.factions" => AqwStateStore.SerializeObjectsArray(_state.Factions),
                "world.bankinfo.items" => AqwStateStore.SerializeObjectsArray(_state.BankItems.Values),
                "world.myAvatar.iBankCount" => _state.BankItems.Count.ToString(CultureInfo.InvariantCulture),
                "world.actions.active" => _state.ActiveSkills.ToString(Formatting.None),
                "world.actions.active.length" => _state.ActiveSkills.Count.ToString(CultureInfo.InvariantCulture),
                "world.questTree" => SerializeQuestTreeLocked(),
                "world.shopinfo.items" => (_state.ShopInfo?["items"] as JArray)?.ToString(Formatting.None) ?? "[]",
                "world.shopinfo.ShopID" => (_state.ShopInfo?["ShopID"]?.Value<int>() ?? 0).ToString(CultureInfo.InvariantCulture),
                "world.shopinfo.sName" => JsonConvert.SerializeObject(_state.ShopInfo?["sName"]?.Value<string>() ?? string.Empty),
                "world.myAvatar.target.dataLeaf.intHP" or "world.myAvatar.target.objData.intHP" => GetTargetFieldLocked("intHP", "0"),
                "world.myAvatar.target.dataLeaf.intHPMax" or "world.myAvatar.target.objData.intHPMax" => GetTargetFieldLocked("intHPMax", "0"),
                "world.myAvatar.target.dataLeaf.strMonName" or "world.myAvatar.target.objData.strMonName" => GetTargetFieldLocked("strMonName", "\"\""),
                "world.myAvatar.target.dataLeaf.MonMapID" or "world.myAvatar.target.objData.MonMapID" => GetTargetFieldLocked("MonMapID", "0"),
                "world.myAvatar.target.dataLeaf.MonID" or "world.myAvatar.target.objData.MonID" => GetTargetFieldLocked("MonID", "0"),
                "world.myAvatar.target.dataLeaf.intState" or "world.myAvatar.target.objData.intState" => GetTargetFieldLocked("intState", "0"),
                "world.myAvatar.target.dataLeaf.strFrame" or "world.myAvatar.target.objData.strFrame" => GetTargetFieldLocked("strFrame", "\"\""),
                "world.myAvatar.target.dataLeaf.iLvl" or "world.myAvatar.target.objData.iLvl" => GetTargetFieldLocked("iLvl", "0"),
                "mcLogin.visible" => _state.IsLoggedIn ? "false" : "true",
                "mcLogin.sl.iList.numChildren" => _state.IsLoggedIn ? "0" : "13",
                "mcConnDetail.txtDetail.text" => JsonConvert.SerializeObject(_state.LastConnectError),
                "ui.mcPopup.currentLabel" => "\"\"",
                "world.ui.mcDropMenu.numChildren" => "0",
                "stage.frameRate" => "1",
                "stage.quality" => "\"LOW\"",
                _ when path.StartsWith("world.myAvatar.objData.", StringComparison.Ordinal)
                    => ResolveNestedJsonToken(_state.ObjData, path["world.myAvatar.objData.".Length..]),
                _ when path.StartsWith("world.shopinfo.", StringComparison.Ordinal) && _state.ShopInfo is not null
                    => ResolveNestedJsonToken(_state.ShopInfo, path["world.shopinfo.".Length..]),
                _ => null
            };
        }
    }

    private bool TryGetArrayElementFast(string path, int index, out string? elementJson)
    {
        elementJson = null;
        if (index < 0) return false;

        lock (_state.SyncRoot)
        {
            IEnumerable<JObject>? seq = TryResolveDirectObjectSequenceLocked(path);
            if (seq is null) return false;

            int i = 0;
            foreach (JObject obj in seq)
            {
                if (i == index)
                {
                    elementJson = obj.ToString(Formatting.None);
                    return true;
                }
                i++;
            }
            elementJson = "null";
            return true;
        }
    }

    private bool TrySelectArrayObjectsFast(string path, string selector, out string? selectedJson)
    {
        selectedJson = null;
        if (string.IsNullOrEmpty(selector)) return false;

        lock (_state.SyncRoot)
        {
            IEnumerable<JObject>? seq = TryResolveDirectObjectSequenceLocked(path);
            if (seq is null) return false;

            using StringWriter sw = new();
            using JsonTextWriter jw = new(sw) { Formatting = Formatting.None };
            jw.WriteStartArray();
            foreach (JObject obj in seq)
            {
                JToken? tok = obj[selector];
                if (tok is not null) tok.WriteTo(jw);
                else jw.WriteNull();
            }
            jw.WriteEndArray();
            selectedJson = sw.ToString();
            return true;
        }
    }

    private IEnumerable<JObject>? TryResolveDirectObjectSequenceLocked(string path) => path switch
    {
        "world.myAvatar.items" => _state.Inventory.Values,
        "world.myAvatar.houseitems" => _state.HouseItems.Values,
        "world.myAvatar.tempitems" => _state.TempItems.Values,
        "world.bankinfo.items" => _state.BankItems.Values,
        "world.myAvatar.factions" => _state.Factions,
        "world.shopinfo.items" => (_state.ShopInfo?["items"] as JArray)?.OfType<JObject>() ?? Enumerable.Empty<JObject>(),
        "world.actions.active" => _state.ActiveSkills.OfType<JObject>(),
        "serialCmd.servers" => _state.Servers,
        _ => null
    };

    private string SerializeWorldPlayersForPartyRulesLocked()
    {
        using StringWriter sw = new();
        using JsonTextWriter jw = new(sw) { Formatting = Formatting.None };
        jw.WriteStartArray();
        foreach (JObject uo in _state.UoTree.Values)
        {
            jw.WriteStartObject();
            jw.WritePropertyName("strFrame");
            jw.WriteValue(uo["strFrame"]?.Value<string>() ?? _state.Cell);
            jw.WritePropertyName("dataLeaf");
            jw.WriteStartObject();
            jw.WritePropertyName("intHP");
            jw.WriteValue(uo["intHP"]?.Value<int>() ?? 0);
            jw.WritePropertyName("intHPMax");
            jw.WriteValue(uo["intHPMax"]?.Value<int>() ?? 0);
            jw.WriteEndObject();
            jw.WriteEndObject();
        }
        jw.WriteEndArray();
        return sw.ToString();
    }

    private string SerializeQuestTreeLocked()
    {
        _state.RecomputeQuestStatusesLocked(_utcNow());
        return AqwStateStore.SerializeIntObjectMap(_state.QuestTree);
    }

    private string GetTargetFieldLocked(string field, string fallback)
    {
        if (_state.TargetMonMapId > 0 && _state.Monsters.TryGetValue(_state.TargetMonMapId, out JObject? m) && m[field] is not null)
            return JsonConvert.SerializeObject(m[field]);
        return fallback;
    }

    private void SetGameObjectValue(string path, object? value)
    {
        lock (_state.SyncRoot)
        {
            if (path.StartsWith("litePreference.data.", StringComparison.Ordinal))
                _state.LitePrefs[path] = value;
            else if (path == "world.WALKSPEED" && value is not null && int.TryParse(value.ToString(), out int ws))
                _state.WalkSpeed = ws;
        }
    }

    private static string ResolveNestedJsonToken(JObject root, string? subPath)
    {
        if (string.IsNullOrWhiteSpace(subPath))
            return root.ToString(Formatting.None);

        JToken? cur = root;
        foreach (string seg in subPath.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            if (cur is not JObject obj)
                return "null";

            JToken? next = obj[seg];
            if (next is null)
            {
                JProperty? prop = obj.Properties()
                    .FirstOrDefault(p => string.Equals(p.Name, seg, StringComparison.OrdinalIgnoreCase));
                next = prop?.Value;
            }
            if (next is null)
                return "null";
            cur = next;
        }

        return JsonConvert.SerializeObject(cur);
    }

    private static string ArgStr(object[] args, int idx, string def = "") =>
        idx >= 0 && idx < args.Length && args[idx] is not null ? args[idx].ToString() ?? def : def;

    private static int ArgInt(object[] args, int idx, int def = 0) =>
        idx >= 0 && idx < args.Length && args[idx] is not null && int.TryParse(args[idx].ToString(), out int v) ? v : def;
}
