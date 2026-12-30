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
    public string? Call(string function, params object[] args)
    {
        return Call<string>(function, args);
    }

    public T? Call<T>(string function, params object[] args)
    {
        try
        {
            object? res = Call(function, typeof(T), args);
            if (res is T typed) return typed;
            if (res is null) return default;
            if (typeof(T) == typeof(string)) return (T)(object)res.ToString()!;
            return JsonConvert.DeserializeObject<T>(res.ToString()!);
        }
        catch
        {
            return default;
        }
    }

    public object? Call(string function, Type type, params object[] args)
    {
        object? result = DispatchCall(function, args);
        return ConvertResult(result, type);
    }

    public object FromFlashXml(XElement el) => el.Value;

    public IFlashObject<T> CreateFlashObject<T>(string path)
    {
        int id = Interlocked.Increment(ref _lnkIdCounter);
        lock (_stateLock)
        {
            if (_lnkPaths.Count >= 4096)
            {
                int cutoff = id - 2048;
                foreach (int oldKey in _lnkPaths.Keys.Where(k => k < cutoff).ToList())
                    _lnkPaths.Remove(oldKey);
            }
            _lnkPaths[id] = path;
        }
        return new FlashObject<T>(id, this);
    }

    private object? DispatchCall(string function, object[] args)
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
                    serverName = string.IsNullOrWhiteSpace(_serverName) ? "Twilly" : _serverName;
                if (!string.IsNullOrWhiteSpace(_username) && !string.IsNullOrWhiteSpace(_password))
                {
                    _ = Task.Run(() => ConnectAsync(_username, _password, serverName, ct: CancellationToken.None));
                    return true;
                }
                return false;
            }

            case "connectToServer":
            {
                string serverJson = ArgStr(args, 0);
                string serverName = _serverName;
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
                if (!string.IsNullOrWhiteSpace(_username) && !string.IsNullOrWhiteSpace(_password))
                    _ = Task.Run(() => ConnectAsync(_username, _password, serverName, ct: CancellationToken.None));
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
            {
                lock (_stateLock)
                {
                    return SerializeObjectsArray(_inventory.Values.Where(i =>
                        i["bEquip"]?.Value<int>() == 1 || i["bEquip"]?.Value<bool>() == true));
                }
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
            {
                int id = Interlocked.Increment(ref _lnkIdCounter);
                lock (_stateLock) { _lnkPaths[id] = ArgStr(args, 0); }
                return id;
            }
            case "lnkGetValue":
            {
                int id = ArgInt(args, 0);
                string? path;
                lock (_stateLock) { _lnkPaths.TryGetValue(id, out path); }
                return string.IsNullOrEmpty(path) ? "null" : ResolveGameObjectJson(path);
            }
            case "lnkSetValue":
            {
                int id = ArgInt(args, 0);
                string? path;
                lock (_stateLock) { _lnkPaths.TryGetValue(id, out path); }
                if (!string.IsNullOrEmpty(path)) SetGameObjectValue(path, args.Length > 1 ? args[1] : null);
                return null;
            }
            case "lnkGetChild":
            {
                int parentId = ArgInt(args, 0);
                string child = ArgStr(args, 1);
                int childId = Interlocked.Increment(ref _lnkIdCounter);
                lock (_stateLock)
                {
                    string parentPath = _lnkPaths.TryGetValue(parentId, out string? p) && !string.IsNullOrEmpty(p) ? p : string.Empty;
                    _lnkPaths[childId] = string.IsNullOrEmpty(parentPath) ? child : $"{parentPath}.{child}";
                }
                return childId;
            }
            case "lnkDeleteChild":
                return null;
            case "lnkGetArray":
            {
                int arrId = ArgInt(args, 0);
                int idx = ArgInt(args, 1);
                int elemId = Interlocked.Increment(ref _lnkIdCounter);
                lock (_stateLock)
                {
                    string arrPath = _lnkPaths.TryGetValue(arrId, out string? p) && !string.IsNullOrEmpty(p) ? p : string.Empty;
                    _lnkPaths[elemId] = $"{arrPath}[{idx}]";
                }
                return elemId;
            }
            case "lnkSetArray":
            {
                int arrId = ArgInt(args, 0);
                int idx = ArgInt(args, 1);
                string? arrPath;
                lock (_stateLock) { _lnkPaths.TryGetValue(arrId, out arrPath); }
                if (!string.IsNullOrEmpty(arrPath))
                    SetGameObjectValue($"{arrPath}[{idx}]", args.Length > 2 ? args[2] : null);
                return null;
            }
            case "lnkDestroy":
                lock (_stateLock) { _lnkPaths.Remove(ArgInt(args, 0)); }
                return null;

            case "isTrue":
                return true;
            case "isLoggedIn":
                return _isLoggedIn && IsConnected;
            case "isKicked":
                return _isKicked;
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
                lock (_stateLock)
                {
                    string g = (_objData["strGender"]?.Value<string>() ?? "M").ToUpperInvariant();
                    return JsonConvert.SerializeObject(g);
                }
            case "getLoadouts":
                lock (_stateLock)
                {
                    JToken? loadouts = _objData["customs"]?["loadouts"];
                    return loadouts is not null ? loadouts.ToString(Formatting.None) : "{}";
                }
            case "getShopItem":
            {
                string targetName = ArgStr(args, 0);
                lock (_stateLock)
                {
                    JObject? found = (_shopInfo?["items"] as JArray)?.OfType<JObject>()
                        .FirstOrDefault(i => string.Equals(i["sName"]?.Value<string>(), targetName, StringComparison.OrdinalIgnoreCase));
                    return found is not null ? found.ToString(Formatting.None) : "null";
                }
            }
            case "getShopItemByID":
            {
                int itemId = ArgInt(args, 0);
                int shopItemId = ArgInt(args, 1, -1);
                lock (_stateLock)
                {
                    JObject? found = (_shopInfo?["items"] as JArray)?.OfType<JObject>()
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
                {
                    if (pkt.TrimStart().StartsWith('{'))
                        ApplyJsonPacket(pkt);
                    else
                        ApplyStringPacket(pkt);
                }
                return null;
            }

            case "jumpCorrectRoom":
            {
                string cell = ArgStr(args, 0, "Enter");
                string pad = ArgStr(args, 1, "Spawn");
                bool clientOnly = args.Length > 3 && args[3] is bool b && b;
                lock (_stateLock)
                {
                    if (!string.Equals(_cell, cell, StringComparison.OrdinalIgnoreCase) ||
                        cell.Equals("Enter", StringComparison.OrdinalIgnoreCase))
                    {
                        _autoAttackActive = false;
                        _targetMonMapId = 0;
                    }
                    _cell = cell;
                    _pad = pad;
                    bool isDead = _playerState == 0 || (_maxHp > 0 && _hp <= 0);
                    if (isDead || cell.Equals("Enter", StringComparison.OrdinalIgnoreCase))
                    {
                        _spawnCell = cell;
                        _spawnPad = pad;
                    }
                }
                if (!clientOnly)
                    SendRawFireAndForget($"%xt%zm%moveToCell%{_roomId}%{cell}%{pad}%");
                return null;
            }
            case "walkTo":
            {
                int x = ArgInt(args, 0, 500);
                int y = ArgInt(args, 1, 380);
                int spd = ArgInt(args, 2, _walkSpeed);
                lock (_stateLock) { _posX = x; _posY = y; }
                SendRawFireAndForget($"%xt%zm%mv%{_roomId}%{x}%{y}%{spd}%");
                return null;
            }

            case "getMonsters":
                lock (_stateLock) { return SerializeObjectsArray(_monsters.Values); }

            case "availableMonsters":
                lock (_stateLock)
                {
                    return SerializeObjectsArray(_monsters.Values
                        .Where(m => string.Equals(m["strFrame"]?.Value<string>(), _cell, StringComparison.OrdinalIgnoreCase) &&
                                    (m["intHP"]?.Value<int>() ?? 0) > 0 &&
                                    (m["intState"]?.Value<int>() ?? 1) != 0));
                }

            case "getTargetMonster":
                lock (_stateLock)
                {
                    if (_targetMonMapId > 0 && _monsters.TryGetValue(_targetMonMapId, out JObject? t))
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
                _targetMonMapId = 0;
                _autoAttackActive = false;
                return null;

            case "canUseSkill":
                return CanUseSkill(ArgInt(args, 0));

            case "useSkill":
                return UseSkill(ArgInt(args, 0));

            case "GetPlayerAura":
            {
                string targetUser = ArgStr(args, 0);
                lock (_stateLock)
                {
                    if (string.IsNullOrWhiteSpace(targetUser) || string.Equals(targetUser, _username, StringComparison.OrdinalIgnoreCase))
                        return SerializeActiveAuras(_selfAuras);
                    if (_uoTree.TryGetValue(targetUser, out JObject? uo))
                    {
                        int entId = uo["entID"]?.Value<int>() ?? 0;
                        if (entId > 0 && _otherPlayerAuras.TryGetValue(entId, out var otherDict))
                            return SerializeActiveAuras(otherDict);
                    }
                    return "[]";
                }
            }
            case "GetMonsterAuraByID":
            {
                int mapId = ArgInt(args, 0);
                lock (_stateLock)
                {
                    return _monAuras.TryGetValue(mapId, out var dict) ? SerializeActiveAuras(dict) : "[]";
                }
            }
            case "GetMonsterAuraByName":
            {
                string name = ArgStr(args, 0);
                lock (_stateLock)
                {
                    JObject? m = _monsters.Values.FirstOrDefault(x => string.Equals(x["strMonName"]?.Value<string>(), name, StringComparison.OrdinalIgnoreCase));
                    int id = m?["MonMapID"]?.Value<int>() ?? 0;
                    return id > 0 && _monAuras.TryGetValue(id, out var dict) ? SerializeActiveAuras(dict) : "[]";
                }
            }
            case "GetAuraSnapshots":
            {
                string subject = ArgStr(args, 0);
                lock (_stateLock)
                {
                    if (subject.Equals("Target", StringComparison.OrdinalIgnoreCase))
                        return _targetMonMapId > 0 && _monAuras.TryGetValue(_targetMonMapId, out var d) ? SerializeAuraSnapshots(d) : "[]";
                    return SerializeAuraSnapshots(_selfAuras);
                }
            }
            case "GetAurasValue":
            {
                string subject = ArgStr(args, 0);
                string auraName = ArgStr(args, 1);
                lock (_stateLock)
                {
                    Dictionary<string, JObject>? dict = subject.Equals("Target", StringComparison.OrdinalIgnoreCase)
                        ? (_targetMonMapId > 0 && _monAuras.TryGetValue(_targetMonMapId, out var d) ? d : null)
                        : _selfAuras;
                    if (dict is not null && TryGetActiveAura(dict, auraName, out JObject? aura))
                        return aura!["val"]?.Value<float>() ?? 1f;
                    return 444f;
                }
            }
            case "HasAnyActiveAura":
            {
                string subject = ArgStr(args, 0);
                string auraNamesCsv = ArgStr(args, 1);
                lock (_stateLock)
                {
                    Dictionary<string, JObject>? dict = subject.Equals("Target", StringComparison.OrdinalIgnoreCase)
                        ? (_targetMonMapId > 0 && _monAuras.TryGetValue(_targetMonMapId, out var d) ? d : null)
                        : _selfAuras;
                    if (dict is null || dict.Count == 0)
                        return false;
                    if (string.IsNullOrWhiteSpace(auraNamesCsv))
                        return HasAnyNonExpiredAura(dict);
                    foreach (string rawName in auraNamesCsv.Split(',', StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (TryGetActiveAura(dict, rawName.Trim(), out _))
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
                lock (_stateLock)
                {
                    return _inventory.Values.Count(i => !IsClassItem(i) && !IsHouseItem(i) && !IsMiscItem(i));
                }
            case "inventoryMiscSlots":
                lock (_stateLock) { return Math.Max(120, _bagSlots); }
            case "inventoryMiscUsedSlots":
                lock (_stateLock)
                {
                    return _inventory.Values.Count(IsMiscItem);
                }
            case "inventoryPool":
                return ResolveInventoryPool(args.FirstOrDefault());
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
                {
                    if (pkt.Contains("%loadBank%", StringComparison.OrdinalIgnoreCase))
                    {
                        TriggerBankLoadFireAndForget();
                        return null;
                    }
                    if (pkt.Contains("%tfer%", StringComparison.Ordinal))
                    {
                        _mapLoadInProgress = true;
                        _autoAttackActive = false;
                        _targetMonMapId = 0;
                    }
                    if (pkt.Contains("%alchStart%", StringComparison.OrdinalIgnoreCase) ||
                        pkt.Contains("%getAlchWait%", StringComparison.OrdinalIgnoreCase))
                    {
                        _lastAlchStartUtc = DateTimeOffset.UtcNow;
                        string[] cp = pkt.Split('%', StringSplitOptions.RemoveEmptyEntries);
                        if (cp.Length >= 7 &&
                            cp[4].Equals("alchStart", StringComparison.OrdinalIgnoreCase) &&
                            int.TryParse(cp[5], out int r1) &&
                            int.TryParse(cp[6], out int r2))
                        {
                            lock (_stateLock)
                            {
                                _pendingCraftInputs.Clear();
                                if (r1 > 0) _pendingCraftInputs.Add((r1, 1));
                                if (r2 > 0) _pendingCraftInputs.Add((r2, 1));
                                _pendingCraftInputs.Add((7132, 1)); // Dragon Runestone catalyst
                            }
                        }
                    }
                    else if ((pkt.Contains("%alchDone%", StringComparison.OrdinalIgnoreCase) ||
                              pkt.Contains("%checkAlchComplete%", StringComparison.OrdinalIgnoreCase)) &&
                             _lastAlchStartUtc != DateTimeOffset.MinValue)
                    {
                        double elapsedMs = (DateTimeOffset.UtcNow - _lastAlchStartUtc).TotalMilliseconds;
                        if (elapsedMs < 16000.0)
                        {
                            int waitMs = Math.Min((int)Math.Ceiling(16000.0 - elapsedMs), 4000);
                            if (waitMs > 0)
                                Thread.Sleep(waitMs);
                        }
                    }
                    SendRawFireAndForget(pkt);
                }
                return null;
            }
            case "sfc.disconnect":
            case "logout":
                _ = DisconnectInternalAsync();
                return null;

            case "login":
            {
                string u = ArgStr(args, 0);
                string p = ArgStr(args, 1);
                if (!string.IsNullOrWhiteSpace(u)) _username = u;
                if (!string.IsNullOrWhiteSpace(p)) _password = p;
                return null;
            }

            case "connectTo":
            {
                string serverName = ArgStr(args, 0);
                if (string.IsNullOrWhiteSpace(serverName))
                    serverName = string.IsNullOrWhiteSpace(_serverName) ? "Twilly" : _serverName;
                if (!string.IsNullOrWhiteSpace(_username) && !string.IsNullOrWhiteSpace(_password))
                    _ = Task.Run(() => ConnectAsync(_username, _password, serverName, ct: CancellationToken.None));
                return null;
            }

            case "world.moveToCell":
            {
                string cell = ArgStr(args, 0, "Enter");
                string pad = ArgStr(args, 1, "Spawn");
                lock (_stateLock)
                {
                    if (!string.Equals(_cell, cell, StringComparison.OrdinalIgnoreCase) ||
                        cell.Equals("Enter", StringComparison.OrdinalIgnoreCase))
                    {
                        _autoAttackActive = false;
                        _targetMonMapId = 0;
                    }
                    _cell = cell;
                    _pad = pad;
                    bool isDead = _playerState == 0 || (_maxHp > 0 && _hp <= 0);
                    if (isDead || cell.Equals("Enter", StringComparison.OrdinalIgnoreCase))
                    {
                        _spawnCell = cell;
                        _spawnPad = pad;
                    }
                }
                SendRawFireAndForget($"%xt%zm%moveToCell%{_roomId}%{cell}%{pad}%");
                return null;
            }
            case "world.goto":
                SendRawFireAndForget($"%xt%zm%cmd%{_roomId}%goto%{ArgStr(args, 0)}%");
                return null;

            case "world.getMapItem":
                SendRawFireAndForget($"%xt%zm%getMapItem%{_roomId}%{ArgInt(args, 0)}%");
                return null;

            case "world.reloadCurrentMap":
                if (!string.IsNullOrWhiteSpace(_areaName))
                    SendRawFireAndForget($"%xt%zm%cmd%{_roomId}%tfer%{_username}%{_areaName}%{_cell}%{_pad}%");
                return null;

            case "world.setSpawnPoint":
                lock (_stateLock)
                {
                    string argCell = ArgStr(args, 0);
                    string argPad = ArgStr(args, 1);
                    _spawnCell = !string.IsNullOrWhiteSpace(argCell) ? argCell : _cell;
                    _spawnPad = !string.IsNullOrWhiteSpace(argPad) ? argPad : _pad;
                }
                return null;

            case "world.rest":
                SendRawFireAndForget("%xt%zm%restRequest%1%%");
                return null;

            case "world.resPlayer":
                SendRawFireAndForget($"%xt%zm%resPlayerTimed%{_roomId}%{_uid}%");
                return null;

            case "world.cancelTarget":
            case "world.cancelAutoAttack":
            case "world.approachTarget":
                if (path == "world.cancelTarget")
                {
                    _targetMonMapId = 0;
                    _autoAttackActive = false;
                }
                else if (path == "world.cancelAutoAttack")
                {
                    _autoAttackActive = false;
                }
                return null;

            case "loaderInfo.applicationDomain.hasDefinition":
            {
                string defName = ArgStr(args, 0);
                return defName.Equals("InvCat", StringComparison.OrdinalIgnoreCase) ? "true" : "false";
            }

            case "loaderInfo.applicationDomain.getDefinition":
            {
                string defName = ArgStr(args, 0);
                if (defName.Equals("InvCat", StringComparison.OrdinalIgnoreCase))
                {
                    int miscSlots;
                    lock (_stateLock) { miscSlots = Math.Max(120, _bagSlots); }
                    return $"{{\"MISC_SLOTS\":{miscSlots},\"MISC_TYPES\":[\"Item\",\"Resource\",\"Quest Item\"]}}";
                }
                return "null";
            }

            case "world.aggroAllMon":
            {
                int[] ids;
                lock (_stateLock)
                {
                    ids = _monsters.Values
                        .Where(m => string.Equals(m["strFrame"]?.Value<string>(), _cell, StringComparison.OrdinalIgnoreCase) &&
                                    (m["intHP"]?.Value<int>() ?? 0) > 0)
                        .Select(m => m["MonMapID"]?.Value<int>() ?? 0)
                        .Where(id => id > 0)
                        .ToArray();
                }
                if (ids.Length > 0)
                    SendRawFireAndForget($"%xt%zm%aggroMon%{_roomId}%{string.Join("%", ids)}%");
                return null;
            }

            case "world.sendEquipItemRequest":
            {
                int itemId = ExtractItemIdFromArg(args.FirstOrDefault());
                if (itemId > 0)
                {
                    string? forcedClass = _forcedClassOverride;
                    if (!string.IsNullOrWhiteSpace(forcedClass))
                    {
                        string? blockedClassName = null;
                        lock (_stateLock)
                        {
                            if (_inventory.TryGetValue(itemId, out JObject? invObj) &&
                                string.Equals(invObj["sType"]?.Value<string>(), "Class", StringComparison.OrdinalIgnoreCase))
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
                            LogEmitted?.Invoke($"[SKADI] Class override '{forcedClass}' active — keeping user class instead of '{blockedClassName}'.");
                            return null;
                        }
                    }
                    SendRawFireAndForget($"%xt%zm%equipItem%{_roomId}%{itemId}%");
                }
                return null;
            }

            case "world.equipUseableItem":
            {
                int itemId = ExtractItemIdFromArg(args.FirstOrDefault());
                string? sLink = null, sMeta = null, sName = null;
                lock (_stateLock)
                {
                    if (itemId > 0 && _inventory.TryGetValue(itemId, out JObject? inv))
                    {
                        sLink = inv["sLink"]?.Value<string>();
                        sMeta = inv["sMeta"]?.Value<string>();
                        sName = inv["sName"]?.Value<string>();
                        foreach (JObject other in _inventory.Values)
                        {
                            string ol = other["sLink"]?.Value<string>() ?? string.Empty;
                            if (ol is "scroll" or "tonic" or "elixir" or "potion")
                                other["bEquip"] = other["ItemID"]?.Value<int>() == itemId ? 1 : 0;
                        }
                        inv["bEquip"] = 1;
                        _equippedConsumableItemId = itemId;

                        while (_activeSkills.Count <= 5)
                            _activeSkills.Add(new JObject { ["ref"] = $"a{_activeSkills.Count}", ["isOK"] = true, ["cd"] = 2000, ["mp"] = 0, ["tgt"] = "h" });

                        bool isHostile = string.Equals(sLink, "scroll", StringComparison.OrdinalIgnoreCase) &&
                            ((sName?.Contains("Enrage", StringComparison.OrdinalIgnoreCase) ?? false) ||
                             (sName?.Contains("Decay", StringComparison.OrdinalIgnoreCase) ?? false));
                        bool isSelf = sLink is "tonic" or "elixir" or "potion";

                        JObject slot5 = _activeSkills[5] as JObject ?? new JObject();
                        slot5["ref"] = "i1";
                        slot5["isOK"] = true;
                        slot5["ts"] = 0;
                        slot5["mp"] = 0;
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
                        _activeSkills[5] = slot5;
                    }
                }
                if (!string.IsNullOrWhiteSpace(sLink) && !string.IsNullOrWhiteSpace(sMeta))
                    SendRawFireAndForget(itemId > 0
                        ? $"%xt%zm%geia%{_roomId}%{sLink}%{sMeta}%{itemId}%"
                        : $"%xt%zm%geia%{_roomId}%{sLink}%{sMeta}%");
                else if (itemId > 0)
                    SendRawFireAndForget($"%xt%zm%equipItem%{_roomId}%{itemId}%");
                return null;
            }

            case "world.myAvatar.isEmailVerified":
                lock (_stateLock)
                {
                    int flag = _objData["intActivationFlag"]?.Value<int>() ?? 5;
                    return flag == 5;
                }

            case "world.toggleQuestLog":
            case "world.toggleMonsters":
            case "world.myAvatar.loadMovieAtES":
                return null;

            case "world.toggleBank":
                TriggerBankLoadFireAndForget();
                return null;

            case "world.sendLoadShopRequest":
                SendRawFireAndForget($"%xt%zm%loadShop%{_roomId}%{ArgInt(args, 0)}%");
                return null;

            case "world.sendBuyItemRequestWithQuantity":
            case "world.sendBuyItemRequest":
            {
                object? itemArg = args.FirstOrDefault();
                int itemId = ExtractIntPropFromArg(itemArg, "ItemID", 0);
                int shopItemId = ExtractIntPropFromArg(itemArg, "ShopItemID", -1);
                int qty = ExtractIntPropFromArg(itemArg, "iQty", -1);
                if (qty <= 0) qty = ExtractIntPropFromArg(itemArg, "Qty", 1);
                int explicitShopId = ExtractIntPropFromArg(itemArg, "ShopID", 0);
                string? itemName = ExtractStrPropFromArg(itemArg, "sName");
                if (args.Length > 1 && int.TryParse(args[1]?.ToString(), out int argQty) && argQty > 0)
                    qty = argQty;
                BuyShopItem(itemName, itemId, shopItemId, qty, explicitShopId);
                return null;
            }

            case "world.sendLoadHairShopRequest":
                SendRawFireAndForget($"%xt%zm%loadHairShop%{_roomId}%{ArgInt(args, 0)}%");
                return null;

            case "world.showQuests":
            {
                string csv = ArgStr(args, 0);
                if (!string.IsNullOrWhiteSpace(csv))
                {
                    string pctIds = string.Join("%", csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                    SendRawFireAndForget($"%xt%zm%getQuests%{_roomId}%{pctIds}%");
                }
                return null;
            }

            case "world.acceptQuest":
                SendRawFireAndForget($"%xt%zm%acceptQuest%{_roomId}%{ArgInt(args, 0)}%");
                return null;

            case "world.tryQuestComplete":
            {
                int qid = ArgInt(args, 0);
                int itemId = ArgInt(args, 1, -1);
                string itemPart = itemId > 0 ? itemId.ToString() : "-1";
                string specialStr = args.Length > 2 && args[2] is bool sb && sb ? "true" : "false";
                int turnIns = ArgInt(args, 3, 1);
                if (turnIns < 1) turnIns = 1;
                lock (_stateLock)
                    _pendingQuestTurnIns[qid] = turnIns;
                SendRawFireAndForget($"%xt%zm%tryQuestComplete%{_roomId}%{qid}%{itemPart}%{specialStr}%{turnIns}%wvz%");
                return null;
            }

            case "world.isQuestInProgress":
            {
                int qid = ArgInt(args, 0);
                lock (_stateLock)
                {
                    if (!_questTree.TryGetValue(qid, out JObject? q))
                        return false;
                    string? st = q["status"]?.Value<string>();
                    return string.Equals(st, "p", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(st, "c", StringComparison.OrdinalIgnoreCase);
                }
            }

            case "world.getQuestValue":
            {
                int slot = ArgInt(args, 0, -1);
                lock (_stateLock)
                {
                    if (slot < 0 || slot >= _strQuests.Length) return 0;
                    return FromBase36Char(_strQuests[slot]);
                }
            }

            case "world.getAchievement":
            {
                string field = ArgStr(args, 0);
                int idx = ArgInt(args, 1, -1);
                if (idx < 0 || idx >= 63) return 0;
                lock (_stateLock)
                {
                    long mask = field switch
                    {
                        "ia0" => _ia0,
                        "ia1" => _ia1,
                        "id0" => _id0,
                        _ => _objData[field]?.Value<long>() ?? 0
                    };
                    return (mask & (1L << idx)) != 0 ? 1 : 0;
                }
            }

            case "world.myAvatar.getRep":
            {
                int facId = ArgInt(args, 0);
                lock (_stateLock)
                {
                    JObject? f = _factions.FirstOrDefault(x => x["FactionID"]?.Value<int>() == facId);
                    return f?["iRep"]?.Value<int>() ?? 0;
                }
            }

            case "world.myAvatar.getCPByID":
            {
                int classItemId = ArgInt(args, 0, 0);
                lock (_stateLock)
                {
                    if (classItemId <= 0)
                        return _curCp;
                    if (_inventory.TryGetValue(classItemId, out JObject? clsItem) ||
                        _bankItems.TryGetValue(classItemId, out clsItem))
                    {
                        if (clsItem["bEquip"]?.Value<int>() == 1)
                            return Math.Max(_curCp, clsItem["iQty"]?.Value<int>() ?? 0);
                        return clsItem["iQty"]?.Value<int>() ?? 0;
                    }
                    return 0;
                }
            }

            case "world.myAvatar.pMC.artLoaded":
                return true;

            case "world.maximumQuestTurnIns":
            {
                object? qArg = args.FirstOrDefault();
                int qid = ExtractIntPropFromArg(qArg, "QuestID", 0);
                if (qid <= 0) qid = ExtractIntPropFromArg(qArg, "ID", ArgInt(args, 0, 0));
                lock (_stateLock)
                {
                    if (qid > 0 && _questTree.TryGetValue(qid, out JObject? q))
                    {
                        bool bOnce = q["bOnce"]?.Value<int>() == 1 || q["bOnce"]?.Value<bool>() == true;
                        string? sField = q["sField"]?.Value<string>();
                        if (bOnce || !string.IsNullOrWhiteSpace(sField))
                            return 1;

                        if (q["turnin"] is JArray reqs && reqs.Count > 0)
                        {
                            int maxTurnIns = int.MaxValue;
                            foreach (JObject req in reqs.OfType<JObject>())
                            {
                                int reqId = req["ItemID"]?.Value<int>() ?? 0;
                                int reqQty = Math.Max(1, req["iQty"]?.Value<int>() ?? 1);
                                if (reqId <= 0) continue;
                                int owned = GetOwnedQuantityForQuestLocked(reqId);
                                maxTurnIns = Math.Min(maxTurnIns, owned / reqQty);
                            }
                            if (maxTurnIns != int.MaxValue)
                                return Math.Max(0, maxTurnIns);
                        }
                        return 1;
                    }
                }
                return 0;
            }

            case "world.maximumShopBuys":
            {
                object? itemArg = args.FirstOrDefault();
                int itemId = ExtractIntPropFromArg(itemArg, "ItemID", 0);
                int maxStack = ExtractIntPropFromArg(itemArg, "iStk", 100);
                if (maxStack <= 0) maxStack = 100;
                lock (_stateLock)
                {
                    int owned = itemId > 0 && _inventory.TryGetValue(itemId, out JObject? inv)
                        ? inv["iQty"]?.Value<int>() ?? 0
                        : 0;
                    return Math.Max(0, maxStack - owned);
                }
            }

            case "world.abandonQuest":
            {
                int qid = ArgInt(args, 0);
                if (qid > 0)
                {
                    lock (_stateLock)
                    {
                        if (_questTree.TryGetValue(qid, out JObject? q))
                            q["status"] = null;
                    }
                    SendRawFireAndForget($"%xt%zm%abandonQuest%{_roomId}%{qid}%");
                }
                return null;
            }

            case "world.loadMap":
            {
                string map = ArgStr(args, 0);
                if (!string.IsNullOrWhiteSpace(map))
                {
                    _mapLoadInProgress = true;
                    _autoAttackActive = false;
                    _targetMonMapId = 0;
                    SendRawFireAndForget($"%xt%zm%cmd%{_roomId}%tfer%{_username}%{map}%Enter%Spawn%");
                }
                return null;
            }

            case "toggleItemEquip":
            {
                int itemId = ExtractItemIdFromArg(args.FirstOrDefault());
                if (itemId > 0)
                {
                    bool isEquipped = false;
                    lock (_stateLock)
                    {
                        if (_inventory.TryGetValue(itemId, out JObject? inv))
                            isEquipped = (inv["bEquip"]?.Value<int>() ?? 0) == 1;
                    }
                    string cmd = isEquipped ? "unequipItem" : "equipItem";
                    SendRawFireAndForget($"%xt%zm%{cmd}%{_roomId}%{itemId}%");
                }
                return null;
            }

            default:
                return null;
        }
    }

    private bool EvaluateIsNull(string path)
    {
        return path switch
        {
            "world" or "world.myAvatar" or "sfc" => !_isLoggedIn,
            "mcConnDetail.stage" => true, // Not showing loading modal
            "mcLogin.sl" or "mcLogin.sl.iList" => _isLoggedIn, // Non-null (ready) when logged out so Auto Re-Login can reconnect
            "world.shopinfo" => _shopInfo is null,
            "world.myAvatar.target" => _targetMonMapId <= 0,
            _ => string.IsNullOrEmpty(ResolveGameObjectJson(path)) || ResolveGameObjectJson(path) == "null"
        };
    }

    private string? ResolveGameObjectJson(string path)
    {
        lock (_stateLock)
        {
            if (path.StartsWith("world.lock.", StringComparison.Ordinal))
            {
                return "{\"ts\":0,\"cd\":0}";
            }

            if (path.StartsWith("litePreference.data.", StringComparison.Ordinal))
            {
                return _litePrefs.TryGetValue(path, out object? v)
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
                    if (_uoTree.TryGetValue(uoKey, out JObject? uo))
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
                if (!string.IsNullOrWhiteSpace(uoKey) && _uoTree.TryGetValue(uoKey, out JObject? uo))
                    return ResolveNestedJsonToken(uo, subPath);
                return "null";
            }

            if (path.StartsWith("world.actions.active[", StringComparison.Ordinal))
            {
                int close = path.IndexOf(']');
                if (close > "world.actions.active[".Length &&
                    int.TryParse(path.AsSpan("world.actions.active[".Length, close - "world.actions.active[".Length), out int skIdx))
                {
                    if (skIdx >= 0 && skIdx < _activeSkills.Count && _activeSkills[skIdx] is JObject skObj)
                    {
                        string? sub = close + 1 < path.Length ? path[(close + 1)..].TrimStart('.') : null;
                        if (string.Equals(sub, "isOK", StringComparison.OrdinalIgnoreCase))
                        {
                            long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                            int cd = skObj["cd"]?.Value<int>() ?? 2000;
                            double effCd = GetEffectiveCooldownMsLocked(skIdx, cd);
                            long lastTs = skObj["ts"]?.Value<long>() ?? 0;
                            return ((nowMs - lastTs) >= effCd && !IsSelfIncapacitatedLocked(nowMs)) ? "true" : "false";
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
                return (_objData[boostField]?.Value<int>() ?? 0).ToString(CultureInfo.InvariantCulture);
            }

            return path switch
            {
                "sfc.isConnected" => IsConnected ? "true" : "false",
                "sfc.myUserName" or "world.strUsername" or "world.myAvatar.objData.strUsername" or "loginInfo.strUsername" => (_isLoggedIn && _isConnected) ? JsonConvert.SerializeObject(_username) : (!string.IsNullOrEmpty(_username) && path == "loginInfo.strUsername" ? JsonConvert.SerializeObject(_username) : "\"\""),
                "loginInfo.strPassword" => JsonConvert.SerializeObject(_password),
                "objLogin.iUpgDays" => _upgDays.ToString(CultureInfo.InvariantCulture),
                "serverIP" => JsonConvert.SerializeObject(_serverIp),
                "objServerInfo.sName" or "world.objServerInfo.sName" or "world.rootClass.objServerInfo.sName" => JsonConvert.SerializeObject(_serverName),
                "serialCmd.servers" => SerializeObjectsArray(_servers),
                "world.strMapName" => JsonConvert.SerializeObject(_mapName),
                "world.strAreaName" or "ui.mcInterface.areaList.title.t1.text" => JsonConvert.SerializeObject(_areaName),
                "world.strMapFileName" or "sFilePath" or "world.ldr_map.contentLoaderInfo.url" => JsonConvert.SerializeObject(_mapFileName),
                "world.partyMembers" => "[]",
                "world.partyOwner" => "\"\"",
                "world.partyID" => "-1",
                "ui.mcInterface.mcGold.strGold.text" => JsonConvert.SerializeObject(_gold.ToString("N0", CultureInfo.InvariantCulture)),
                "ui.monsterIcon.redX.visible" => "false",
                "world.curRoom" => _roomId.ToString(CultureInfo.InvariantCulture),
                "world.mapLoadInProgress" => _mapLoadInProgress ? "true" : "false",
                "world.strFrame" => JsonConvert.SerializeObject(_cell),
                "world.strPad" => JsonConvert.SerializeObject(_pad),
                "world.spawnPoint.strFrame" => JsonConvert.SerializeObject(_spawnCell),
                "world.spawnPoint.strPad" => JsonConvert.SerializeObject(_spawnPad),
                "world.WALKSPEED" => _walkSpeed.ToString(CultureInfo.InvariantCulture),
                "world.SCALE" => "1",
                "world.areaUsers" => JsonConvert.SerializeObject(_uoTree.Keys.ToList()),
                "world.areaUsers.length" => _uoTree.Count.ToString(CultureInfo.InvariantCulture),
                "world.uoTree" => SerializeObjectMap(_uoTree, lowercaseKeys: true),
                "world.players" => SerializeWorldPlayersForPartyRulesLocked(),
                "world.map.currentScene.labels" => new JArray(_mapCells.Select(c => new JObject { ["name"] = c })).ToString(Formatting.None),
                "world.myAvatar.uid" => _uid.ToString(CultureInfo.InvariantCulture),
                "world.myAvatar.dataLeaf" => new JObject
                {
                    ["intHP"] = (_isLoggedIn && _isConnected) ? _hp : 0,
                    ["intHPMax"] = _maxHp,
                    ["intMP"] = _mp,
                    ["intMPMax"] = _maxMp,
                    ["intLevel"] = _level,
                    ["intState"] = (_isLoggedIn && _isConnected) ? _playerState : 0,
                    ["afk"] = _afk,
                    ["sta"] = _sta
                }.ToString(Formatting.None),
                "world.myAvatar.dataLeaf.intHP" or "world.myAvatar.objData.intHP" => (_isLoggedIn && _isConnected) ? _hp.ToString(CultureInfo.InvariantCulture) : "0",
                "world.myAvatar.dataLeaf.intHPMax" or "world.myAvatar.objData.intHPMax" => _maxHp.ToString(CultureInfo.InvariantCulture),
                "world.myAvatar.dataLeaf.intMP" or "world.myAvatar.objData.intMP" => _mp.ToString(CultureInfo.InvariantCulture),
                "world.myAvatar.dataLeaf.intMPMax" or "world.myAvatar.objData.intMPMax" => _maxMp.ToString(CultureInfo.InvariantCulture),
                "world.myAvatar.dataLeaf.intLevel" or "world.myAvatar.objData.intLevel" => _level.ToString(CultureInfo.InvariantCulture),
                "world.myAvatar.dataLeaf.intState" => (_isLoggedIn && _isConnected) ? _playerState.ToString(CultureInfo.InvariantCulture) : "0",
                "world.myAvatar.dataLeaf.afk" => _afk ? "true" : "false",
                "world.myAvatar.dataLeaf.sta" => _sta.ToString(Formatting.None),
                "world.myAvatar.objData.intGold" => _gold.ToString(CultureInfo.InvariantCulture),
                "world.myAvatar.objData.intCoins" => _coins.ToString(CultureInfo.InvariantCulture),
                "world.myAvatar.objData.intExp" => _exp.ToString(CultureInfo.InvariantCulture),
                "world.myAvatar.objData.intExpToLevel" => _expToLevel.ToString(CultureInfo.InvariantCulture),
                "world.myAvatar.objData.iBagSlots" => _bagSlots.ToString(CultureInfo.InvariantCulture),
                "world.myAvatar.objData.iBankSlots" => _bankSlots.ToString(CultureInfo.InvariantCulture),
                "world.myAvatar.objData.iHouseSlots" => _houseSlots.ToString(CultureInfo.InvariantCulture),
                "world.myAvatar.objData.iUpgDays" => _upgDays.ToString(CultureInfo.InvariantCulture),
                "world.myAvatar.objData.intAccessLevel" => _accessLevel.ToString(CultureInfo.InvariantCulture),
                "world.myAvatar.objData.iCurCP" => _curCp.ToString(CultureInfo.InvariantCulture),
                "world.myAvatar.objData.iCPToRank" => _cpToRank.ToString(CultureInfo.InvariantCulture),
                "world.myAvatar.objData.iRank" => _classRank.ToString(CultureInfo.InvariantCulture),
                "world.myAvatar.objData.strClassName" => JsonConvert.SerializeObject(_className),
                "world.myAvatar.objData.guild.Name" => JsonConvert.SerializeObject(_guildName),
                "world.myAvatar.pMC.x" => _posX.ToString(CultureInfo.InvariantCulture),
                "world.myAvatar.pMC.y" => _posY.ToString(CultureInfo.InvariantCulture),
                "world.myAvatar.items" => SerializeObjectsArray(_inventory.Values),
                "world.myAvatar.items.length" => _inventory.Count.ToString(CultureInfo.InvariantCulture),
                "world.myAvatar.houseitems" => SerializeObjectsArray(_houseItems.Values),
                "world.myAvatar.houseitems.length" => _houseItems.Count.ToString(CultureInfo.InvariantCulture),
                "world.myAvatar.tempitems" => SerializeObjectsArray(_tempItems.Values),
                "world.myAvatar.factions" => SerializeObjectsArray(_factions),
                "world.bankinfo.items" => SerializeObjectsArray(_bankItems.Values),
                "world.myAvatar.iBankCount" => _bankItems.Count.ToString(CultureInfo.InvariantCulture),
                "world.actions.active" => _activeSkills.ToString(Formatting.None),
                "world.actions.active.length" => _activeSkills.Count.ToString(CultureInfo.InvariantCulture),
                "world.questTree" => SerializeQuestTreeLocked(),
                "world.shopinfo.items" => (_shopInfo?["items"] as JArray)?.ToString(Formatting.None) ?? "[]",
                "world.shopinfo.ShopID" => (_shopInfo?["ShopID"]?.Value<int>() ?? 0).ToString(CultureInfo.InvariantCulture),
                "world.shopinfo.sName" => JsonConvert.SerializeObject(_shopInfo?["sName"]?.Value<string>() ?? string.Empty),
                "world.myAvatar.target.dataLeaf.intHP" or "world.myAvatar.target.objData.intHP" => GetTargetField("intHP", "0"),
                "world.myAvatar.target.dataLeaf.intHPMax" or "world.myAvatar.target.objData.intHPMax" => GetTargetField("intHPMax", "0"),
                "world.myAvatar.target.dataLeaf.strMonName" or "world.myAvatar.target.objData.strMonName" => GetTargetField("strMonName", "\"\""),
                "world.myAvatar.target.dataLeaf.MonMapID" or "world.myAvatar.target.objData.MonMapID" => GetTargetField("MonMapID", "0"),
                "world.myAvatar.target.dataLeaf.MonID" or "world.myAvatar.target.objData.MonID" => GetTargetField("MonID", "0"),
                "world.myAvatar.target.dataLeaf.intState" or "world.myAvatar.target.objData.intState" => GetTargetField("intState", "0"),
                "world.myAvatar.target.dataLeaf.strFrame" or "world.myAvatar.target.objData.strFrame" => GetTargetField("strFrame", "\"\""),
                "world.myAvatar.target.dataLeaf.iLvl" or "world.myAvatar.target.objData.iLvl" => GetTargetField("iLvl", "0"),
                "mcLogin.visible" => _isLoggedIn ? "false" : "true",
                "mcLogin.sl.iList.numChildren" => _isLoggedIn ? "0" : "13",
                "mcConnDetail.txtDetail.text" => "\"\"",
                "ui.mcPopup.currentLabel" => "\"\"",
                "world.ui.mcDropMenu.numChildren" => "0",
                "stage.frameRate" => "1",
                "stage.quality" => "\"LOW\"",
                _ when path.StartsWith("world.myAvatar.objData.", StringComparison.Ordinal)
                    => ResolveNestedJsonToken(_objData, path["world.myAvatar.objData.".Length..]),
                _ when path.StartsWith("world.shopinfo.", StringComparison.Ordinal) && _shopInfo is not null
                    => ResolveNestedJsonToken(_shopInfo, path["world.shopinfo.".Length..]),
                _ => null
            };
        }
    }

    private bool TryGetArrayElementFast(string path, int index, out string? elementJson)
    {
        elementJson = null;
        if (index < 0)
            return false;

        lock (_stateLock)
        {
            IEnumerable<JObject>? seq = TryResolveDirectObjectSequenceLocked(path);
            if (seq is null)
                return false;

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
        if (string.IsNullOrEmpty(selector))
            return false;

        lock (_stateLock)
        {
            IEnumerable<JObject>? seq = TryResolveDirectObjectSequenceLocked(path);
            if (seq is null)
                return false;

            using StringWriter sw = new();
            using JsonTextWriter jw = new(sw) { Formatting = Formatting.None };
            jw.WriteStartArray();
            foreach (JObject obj in seq)
            {
                JToken? tok = obj[selector];
                if (tok is not null)
                    tok.WriteTo(jw);
                else
                    jw.WriteNull();
            }
            jw.WriteEndArray();
            selectedJson = sw.ToString();
            return true;
        }
    }

    private IEnumerable<JObject>? TryResolveDirectObjectSequenceLocked(string path) => path switch
    {
        "world.myAvatar.items" => _inventory.Values,
        "world.myAvatar.houseitems" => _houseItems.Values,
        "world.myAvatar.tempitems" => _tempItems.Values,
        "world.bankinfo.items" => _bankItems.Values,
        "world.myAvatar.factions" => _factions,
        "world.shopinfo.items" => (_shopInfo?["items"] as JArray)?.OfType<JObject>() ?? Enumerable.Empty<JObject>(),
        "world.actions.active" => _activeSkills.OfType<JObject>(),
        "serialCmd.servers" => _servers,
        _ => null
    };

    private static string SerializeObjectsArray(IEnumerable<JObject> items)
    {
        using StringWriter sw = new();
        using JsonTextWriter jw = new(sw) { Formatting = Formatting.None };
        jw.WriteStartArray();
        foreach (JObject obj in items)
            obj.WriteTo(jw);
        jw.WriteEndArray();
        return sw.ToString();
    }

    private static string SerializeObjectMap(Dictionary<string, JObject> map, bool lowercaseKeys)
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

    private string SerializeWorldPlayersForPartyRulesLocked()
    {
        using StringWriter sw = new();
        using JsonTextWriter jw = new(sw) { Formatting = Formatting.None };
        jw.WriteStartArray();
        foreach (JObject uo in _uoTree.Values)
        {
            jw.WriteStartObject();
            jw.WritePropertyName("strFrame");
            jw.WriteValue(uo["strFrame"]?.Value<string>() ?? _cell);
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
        RecomputeQuestStatusesLocked();
        return SerializeIntObjectMap(_questTree);
    }

    private static string SerializeIntObjectMap(Dictionary<int, JObject> map)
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

    private string GetTargetField(string field, string fallback)
    {
        if (_targetMonMapId > 0 && _monsters.TryGetValue(_targetMonMapId, out JObject? m) && m[field] is not null)
            return JsonConvert.SerializeObject(m[field]);
        return fallback;
    }

    private void SetGameObjectValue(string path, object? value)
    {
        lock (_stateLock)
        {
            if (path.StartsWith("litePreference.data.", StringComparison.Ordinal))
            {
                _litePrefs[path] = value;
            }
            else if (path == "world.WALKSPEED" && value is not null && int.TryParse(value.ToString(), out int ws))
            {
                _walkSpeed = ws;
            }
            else if (path.StartsWith("world.actions.active[", StringComparison.Ordinal) &&
                     path.EndsWith("].ts", StringComparison.Ordinal))
            {
            }
        }
    }

}
