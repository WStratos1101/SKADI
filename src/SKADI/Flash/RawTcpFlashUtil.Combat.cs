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
    private bool TargetAndAttackMonster(int monMapId, string? name, bool attack)
    {
        int resolvedId = 0;
        lock (_stateLock)
        {
            if (monMapId > 0)
            {
                JObject? byId = _monsters.Values
                    .Where(m =>
                        string.Equals(m["strFrame"]?.Value<string>(), _cell, StringComparison.OrdinalIgnoreCase) &&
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
                JObject? match = _monsters.Values
                    .Where(m =>
                        string.Equals(m["strFrame"]?.Value<string>(), _cell, StringComparison.OrdinalIgnoreCase) &&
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

        _targetMonMapId = resolvedId;
        if (attack)
        {
            _autoAttackActive = true;
            UseSkill(0);
        }
        return true;
    }

    private string? GetIncapacitatingAuraReasonLocked(long nowMs)
    {
        foreach (JObject a in _selfAuras.Values)
        {
            string? cat = a["cat"]?.Value<string>();
            if (cat is not ("stun" or "stone" or "disable"))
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

    private bool IsSelfIncapacitatedLocked(long nowMs) =>
        GetIncapacitatingAuraReasonLocked(nowMs) is not null;

    private double GetGcdMsLocked() =>
        1500.0 * (1.0 - Math.Clamp(_haste, -1.0, 0.5));

    private double GetEffectiveCooldownMsLocked(int index, int rawCdMs)
    {
        return rawCdMs * (1.0 - Math.Clamp(_haste, -1.0, 0.5));
    }

    private bool CanUseSkill(int index)
    {
        lock (_stateLock)
        {
            if (_playerState == 0 || (_maxHp > 0 && _hp <= 0))
                return false;
            if (index < 0 || index >= _activeSkills.Count || _activeSkills[index] is not JObject sk)
                return false;

            DateTimeOffset now = UtcNowProvider();
            long nowMs = now.ToUnixTimeMilliseconds();
            if (IsSelfIncapacitatedLocked(nowMs))
                return false;

            int cd = sk["cd"]?.Value<int>() ?? 2000;
            double effectiveCd = GetEffectiveCooldownMsLocked(index, cd);
            if (index is >= 1 and <= 4)
            {
                double effectiveGcd = Math.Max(250.0, Math.Min(GetGcdMsLocked(), effectiveCd));
                if ((now - _lastGcdUtc).TotalMilliseconds < effectiveGcd)
                    return false;
            }

            int mpCost = sk["mp"]?.Value<int>() ?? 0;
            bool freeGunslingerShot = index == 0 && TryGetActiveAura(_selfAuras, "Gunslinger Stance", out _);
            if (!freeGunslingerShot && _maxMp > 0 && _mp < mpCost)
                return false;

            long lastTs = sk["ts"]?.Value<long>() ?? 0;
            if ((nowMs - lastTs) < effectiveCd)
                return false;

            string tgt = sk["tgt"]?.Value<string>() ?? "h";
            string nam = sk["nam"]?.Value<string>() ?? string.Empty;
            bool isHostile = tgt.Equals("h", StringComparison.OrdinalIgnoreCase) ||
                (index == 5 && (nam.Contains("Enrage", StringComparison.OrdinalIgnoreCase) || nam.Contains("Decay", StringComparison.OrdinalIgnoreCase)));
            if (isHostile && !HasAnyLivingMonsterInCurrentCellLocked())
                return false;

            return true;
        }
    }

    private bool HasAnyLivingMonsterInCurrentCellLocked()
    {
        if (_targetMonMapId > 0 &&
            _monsters.TryGetValue(_targetMonMapId, out JObject? primary) &&
            string.Equals(primary["strFrame"]?.Value<string>(), _cell, StringComparison.OrdinalIgnoreCase) &&
            (primary["intHP"]?.Value<int>() ?? 0) > 0 &&
            (primary["intState"]?.Value<int>() ?? 1) != 0)
        {
            return true;
        }

        foreach (JObject m in _monsters.Values)
        {
            if (string.Equals(m["strFrame"]?.Value<string>(), _cell, StringComparison.OrdinalIgnoreCase) &&
                (m["intHP"]?.Value<int>() ?? 0) > 0 &&
                (m["intState"]?.Value<int>() ?? 1) != 0)
            {
                return true;
            }
        }
        return false;
    }

    private bool UseSkill(int index)
    {
        string actionPayload;
        int consumableItemId = 0;

        lock (_stateLock)
        {
            if (_playerState == 0 || (_maxHp > 0 && _hp <= 0))
                return false;
            if (index < 0 || index >= _activeSkills.Count || _activeSkills[index] is not JObject sk)
                return false;

            DateTimeOffset now = UtcNowProvider();
            long nowMs = now.ToUnixTimeMilliseconds();

            if (IsSelfIncapacitatedLocked(nowMs))
                return false;

            int cd = sk["cd"]?.Value<int>() ?? 2000;
            double effectiveCd = GetEffectiveCooldownMsLocked(index, cd);
            if (index is >= 1 and <= 4)
            {
                double effectiveGcd = Math.Max(250.0, Math.Min(GetGcdMsLocked(), effectiveCd));
                if ((now - _lastGcdUtc).TotalMilliseconds < effectiveGcd)
                    return false;
            }

            long lastTs = sk["ts"]?.Value<long>() ?? 0;
            if ((nowMs - lastTs) < effectiveCd)
                return false;

            int mpCost = sk["mp"]?.Value<int>() ?? 0;
            bool freeGunslingerShot = index == 0 && TryGetActiveAura(_selfAuras, "Gunslinger Stance", out _);
            if (!freeGunslingerShot && _maxMp > 0 && _mp < mpCost)
                return false;

            string skillRef = sk["ref"]?.Value<string>() ?? (index == 0 ? "aa" : index == 5 ? "i1" : $"a{index}");
            string tgt = sk["tgt"]?.Value<string>() ?? "h";
            string nam = sk["nam"]?.Value<string>() ?? string.Empty;
            int tgtMax = sk["tgtMax"]?.Value<int>() ?? (tgt.Equals("f", StringComparison.OrdinalIgnoreCase) ? 6 : 1);
            if (tgtMax < 1) tgtMax = 1;

            if (index == 5)
            {
                consumableItemId = _equippedConsumableItemId;
                if (consumableItemId <= 0)
                {
                    JObject? eqCons = _inventory.Values.FirstOrDefault(item =>
                        (item["bEquip"]?.Value<int>() ?? 0) == 1 &&
                        (item["sLink"]?.Value<string>() is "scroll" or "tonic" or "elixir" or "potion"));
                    consumableItemId = eqCons?["ItemID"]?.Value<int>() ?? 0;
                }
            }

            bool isScrollHostile = index == 5 &&
                (nam.Contains("Enrage", StringComparison.OrdinalIgnoreCase) ||
                 nam.Contains("Decay", StringComparison.OrdinalIgnoreCase) ||
                 tgt.Equals("h", StringComparison.OrdinalIgnoreCase) ||
                 _inventory.Values.Any(item =>
                     (item["bEquip"]?.Value<int>() ?? 0) == 1 &&
                     string.Equals(item["sLink"]?.Value<string>(), "scroll", StringComparison.OrdinalIgnoreCase) &&
                     (string.Equals(item["sName"]?.Value<string>(), "Scroll of Enrage", StringComparison.OrdinalIgnoreCase) ||
                      string.Equals(item["sName"]?.Value<string>(), "Scroll of Decay", StringComparison.OrdinalIgnoreCase))));

            bool isSelfConsumable = index == 5 && !isScrollHostile &&
                consumableItemId > 0 &&
                _inventory.TryGetValue(consumableItemId, out JObject? eqConsumableObj) &&
                (eqConsumableObj["sLink"]?.Value<string>() is "tonic" or "elixir" or "potion");

            if (!isScrollHostile && (isSelfConsumable || tgt.Equals("s", StringComparison.OrdinalIgnoreCase)))
            {
                actionPayload = $"{skillRef}>p:{_uid}";
            }
            else if (!isScrollHostile && tgt.Equals("f", StringComparison.OrdinalIgnoreCase))
            {
                List<int> friendlyIds = new();
                if (_uid > 0)
                    friendlyIds.Add(_uid);

                if (tgtMax > 1)
                {
                    var teammates = _uoTree.Values
                        .Where(uo =>
                        {
                            int eid = uo["entID"]?.Value<int>() ?? 0;
                            if (eid <= 0 || eid == _uid) return false;
                            string frame = uo["strFrame"]?.Value<string>() ?? string.Empty;
                            if (!string.IsNullOrEmpty(frame) && !string.Equals(frame, _cell, StringComparison.OrdinalIgnoreCase))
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
                int primaryMonId = _targetMonMapId;
                if (primaryMonId <= 0 ||
                    !_monsters.TryGetValue(primaryMonId, out JObject? primaryMon) ||
                    !string.Equals(primaryMon["strFrame"]?.Value<string>(), _cell, StringComparison.OrdinalIgnoreCase) ||
                    (primaryMon["intHP"]?.Value<int>() ?? 0) <= 0)
                {
                    JObject? fallbackMon = _monsters.Values.FirstOrDefault(m =>
                        string.Equals(m["strFrame"]?.Value<string>(), _cell, StringComparison.OrdinalIgnoreCase) &&
                        (m["intHP"]?.Value<int>() ?? 0) > 0 &&
                        (m["intState"]?.Value<int>() ?? 1) != 0);
                    primaryMonId = fallbackMon?["MonMapID"]?.Value<int>() ?? 0;
                    if (primaryMonId <= 0)
                        return false;
                    _targetMonMapId = primaryMonId;
                }

                List<int> hostileIds = new() { primaryMonId };
                if (tgtMax > 1 && !isScrollHostile)
                {
                    foreach (JObject m in _monsters.Values)
                    {
                        if (hostileIds.Count >= tgtMax) break;
                        int mid = m["MonMapID"]?.Value<int>() ?? 0;
                        if (mid <= 0 || mid == primaryMonId) continue;
                        if (!string.Equals(m["strFrame"]?.Value<string>(), _cell, StringComparison.OrdinalIgnoreCase)) continue;
                        if ((m["intHP"]?.Value<int>() ?? 0) <= 0 || (m["intState"]?.Value<int>() ?? 1) == 0) continue;
                        hostileIds.Add(mid);
                    }
                }

                actionPayload = string.Join(",", hostileIds.Select(id => $"{skillRef}>m:{id}"));
            }

            sk["ts"] = nowMs;
            if (index is >= 1 and <= 4)
                _lastGcdUtc = now;
        }

        int actId = (Interlocked.Increment(ref _actionCounter) - 1) % 251;
        if (actId < 0) actId += 251;
        string garPacket = (index == 5 && consumableItemId > 0)
            ? $"%xt%zm%gar%1%{actId}%{actionPayload}%{consumableItemId}%wvz%"
            : $"%xt%zm%gar%1%{actId}%{actionPayload}%wvz%";
        SendRawFireAndForget(garPacket);

        if (index == 5 && consumableItemId > 0)
        {
            lock (_stateLock)
                ConsumeInventoryItemLocked(consumableItemId, 1, includeTemp: false, includeHouse: false);
        }

        if (index == 0)
        {
            bool inGunslinger;
            lock (_stateLock)
                inGunslinger = TryGetActiveAura(_selfAuras, "Gunslinger Stance", out _);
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
                while (DateTimeOffset.UtcNow < deadline && _isLoggedIn)
                {
                    bool stillInStance;
                    int monId;
                    double shotDelayMs;
                    lock (_stateLock)
                    {
                        stillInStance = TryGetActiveAura(_selfAuras, "Gunslinger Stance", out _);
                        monId = _targetMonMapId;
                        int rawCd = _activeSkills.Count > 0 && _activeSkills[0] is JObject sk0
                            ? (sk0["cd"]?.Value<int>() ?? 200)
                            : 200;
                        shotDelayMs = Math.Max(95.0, GetEffectiveCooldownMsLocked(0, rawCd) + 4.0);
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

    private static string ResolveInventoryPool(object? itemArg)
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
        bool isMisc = itemType is ("Item" or "Resource" or "Quest Item") &&
                      !(itemType == "Item" && !string.IsNullOrWhiteSpace(itemMeta) && Regex.IsMatch(itemMeta, @"^\s*[0-9]+\s*$"));
        return isMisc ? "misc" : "bag";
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

            bool affordable = HasShopMaterialsLocked(cand, quantity);
            if (!affordable)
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
                if (GetOwnedQuantityLocked(matId) < matQty * bundles)
                    return false;
            }
        }

        int tokId = item["TokID"]?.Value<int>() ?? 0;
        int tokQty = item["TokQty"]?.Value<int>() ?? 0;
        if (tokId > 0 && tokQty > 0 && GetOwnedQuantityLocked(tokId) < tokQty * bundles)
            return false;

        int cost = item["iCost"]?.Value<int>() ?? 0;
        if (cost > 0)
        {
            bool isCoins = item["bCoins"]?.Value<int>() == 1 || item["bCoins"]?.Value<bool>() == true;
            if (isCoins && _coins < cost * bundles) return false;
            if (!isCoins && _gold < cost * bundles) return false;
        }

        return true;
    }

    private int GetOwnedQuantityLocked(int itemId)
    {
        int total = 0;
        if (_inventory.TryGetValue(itemId, out JObject? inv))
            total += inv["iQty"]?.Value<int>() ?? 1;
        if (_tempItems.TryGetValue(itemId, out JObject? tmp))
            total += tmp["iQty"]?.Value<int>() ?? 1;
        if (_houseItems.TryGetValue(itemId, out JObject? house))
            total += house["iQty"]?.Value<int>() ?? 1;
        return total;
    }

    private string EvaluateUnmetPurchaseRequirements(int itemId, int shopItemId, int quantity)
    {
        List<string> missing = new();
        lock (_stateLock)
        {
            JObject? item = _shopInfo?["items"] is JArray shopItems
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
            if (qsIndex >= 0)
            {
                int currentVal = qsIndex < _strQuests.Length ? FromBase36Char(_strQuests[qsIndex]) : 0;
                if (currentVal < qsValue)
                    missing.Add("Quest requirement not met.");
            }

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
                int have = _inventory.TryGetValue(reqId, out JObject? owned)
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
        int itemId = ExtractIntPropFromArg(itemArg, "ItemID", 0);
        string? itemName = ExtractStrPropFromArg(itemArg, "sName");
        string pool = ResolveInventoryPool(itemArg);

        lock (_stateLock)
        {
            if (pool == "class")
                return true;

            JObject? existing = itemId > 0 && _inventory.TryGetValue(itemId, out JObject? byId)
                ? byId
                : (!string.IsNullOrWhiteSpace(itemName)
                    ? _inventory.Values.FirstOrDefault(i => string.Equals(i["sName"]?.Value<string>(), itemName, StringComparison.OrdinalIgnoreCase))
                    : null);
            if (existing is not null)
            {
                int qty = existing["iQty"]?.Value<int>() ?? 1;
                int maxStk = existing["iStk"]?.Value<int>() ?? 1;
                if (maxStk > 1 && qty < maxStk)
                    return true;
            }

            if (pool == "house")
                return _houseItems.Count < (_houseSlots > 0 ? _houseSlots : 20);

            int freed = 0;
            if (outgoingArg is not null && ResolveInventoryPool(outgoingArg) == pool)
                freed++;

            if (purchase && itemId > 0 && _shopInfo?["items"] is JArray shopItems)
            {
                JObject? shopMatch = shopItems.OfType<JObject>().FirstOrDefault(i => i["ItemID"]?.Value<int>() == itemId);
                JArray? turnIns = shopMatch?["turnIn"] as JArray ?? shopMatch?["turnin"] as JArray;
                if (turnIns is not null)
                {
                    int bundle = Math.Max(1, shopMatch!["iQty"]?.Value<int>() ?? 1);
                    int bundles = Math.Max(1, (quantity <= 0 ? bundle : quantity) / bundle);
                    foreach (JToken tok in turnIns)
                    {
                        if (tok is not JObject mat) continue;
                        int matId = mat["ItemID"]?.Value<int>() ?? 0;
                        int reqQty = (mat["iQty"]?.Value<int>() ?? 0) * bundles;
                        if (matId <= 0 || reqQty <= 0) continue;
                        if (_inventory.TryGetValue(matId, out JObject? owned)
                            && (owned["iQty"]?.Value<int>() ?? 0) <= reqQty
                            && ResolveInventoryPool(owned) == pool)
                        {
                            freed++;
                        }
                    }
                }
            }

            int bagSlots = _bagSlots > 0 ? _bagSlots : 50;
            if (pool == "misc")
                return (_inventory.Values.Count(IsMiscItem) - freed) < Math.Max(120, bagSlots);

            int bagUsed = _inventory.Values.Count(i => !IsClassItem(i) && !IsHouseItem(i) && !IsMiscItem(i));
            return (bagUsed - freed) < bagSlots;
        }
    }

    private bool BuyShopItem(string? name, int itemId, int shopItemId, int quantity, int explicitShopId = 0)
    {
        int resolvedShopId = explicitShopId;
        int resolvedItemId = itemId;
        int resolvedShopItemId = shopItemId;
        int resolvedQty = quantity <= 0 ? 1 : quantity;

        lock (_stateLock)
        {
            if (_shopInfo is not null)
            {
                if (resolvedShopId <= 0)
                    resolvedShopId = _shopInfo["ShopID"]?.Value<int>() ?? 0;
                if (_shopInfo["items"] is JArray items)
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

        SendRawFireAndForget($"%xt%zm%buyItem%{_roomId}%{resolvedItemId}%{resolvedShopId}%{resolvedShopItemId}%{resolvedQty}%");
        return true;
    }

    private const long AuraExpiryGraceMs = 350L;

    private static bool IsAuraExpired(JObject a, long nowMs)
    {
        int dur = a["dur"]?.Value<int>() ?? 0;
        long ts = a["ts"]?.Value<long>() ?? 0;
        return dur > 0 && ts > 0 && (nowMs - ts) >= (dur * 1000L + AuraExpiryGraceMs);
    }

    private void ClearShortCombatSelfAurasLocked()
    {
        List<string> toRemove = new();
        foreach (KeyValuePair<string, JObject> kv in _selfAuras)
        {
            int dur = kv.Value["dur"]?.Value<int>() ?? 0;
            string? potType = kv.Value["potionType"]?.Value<string>();
            if (dur > 0 && dur <= 120 && string.IsNullOrWhiteSpace(potType))
                toRemove.Add(kv.Key);
        }
        foreach (string key in toRemove)
            _selfAuras.Remove(key);
    }

    private static bool TryGetActiveAura(Dictionary<string, JObject> dict, string auraName, out JObject? aura)
    {
        aura = null;
        if (string.IsNullOrWhiteSpace(auraName) || !dict.TryGetValue(auraName, out JObject? a))
            return false;
        if (IsAuraExpired(a, UtcNowProvider().ToUnixTimeMilliseconds()))
            return false;
        aura = a;
        return true;
    }

    private static bool HasAnyNonExpiredAura(Dictionary<string, JObject> dict)
    {
        long nowMs = UtcNowProvider().ToUnixTimeMilliseconds();
        foreach (JObject a in dict.Values)
        {
            if (!IsAuraExpired(a, nowMs))
                return true;
        }
        return false;
    }

    private static string SerializeActiveAuras(Dictionary<string, JObject> dict)
    {
        long nowMs = UtcNowProvider().ToUnixTimeMilliseconds();
        JArray arr = new();
        foreach (JObject a in dict.Values)
        {
            if (!IsAuraExpired(a, nowMs))
                arr.Add(a.DeepClone());
        }
        return arr.ToString(Formatting.None);
    }

    private static int GetAuraStackCount(JObject a)
    {
        if (a["_stk"] is JToken s1 && s1.Type is JTokenType.Integer or JTokenType.Float)
            return Math.Max(1, (int)Math.Round(s1.Value<double>()));
        if (a["stk"] is JToken s2 && s2.Type is JTokenType.Integer or JTokenType.Float)
            return Math.Max(1, (int)Math.Round(s2.Value<double>()));
        return 1;
    }

    private static string SerializeAuraSnapshots(Dictionary<string, JObject> dict)
    {
        long nowMs = UtcNowProvider().ToUnixTimeMilliseconds();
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
                ["persist"] = dur <= 0,
                ["icon"] = a["icon"]?.Value<string>() ?? string.Empty,
                ["desc"] = a["desc"]?.Value<string>() ?? string.Empty
            });
        }
        return arr.ToString(Formatting.None);
    }

}
