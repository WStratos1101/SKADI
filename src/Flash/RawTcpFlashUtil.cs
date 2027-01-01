// © 2026 Wstratos & Nguyen Gia Bao. All rights reserved.
// SKADI Assistant — Proprietary (LICENSE-SKADI). Canonical repo: https://github.com/WStratos1101/SKADI

using MacSkua.Skadi.Flash.Engine;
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

public sealed class RawTcpFlashUtil : ISkadiRawTcpFlash
{
    private readonly AqwStateStore _state = new();
    private readonly AqwPacketReducer _reducer;
    private readonly AqwActionDispatcher _dispatcher;
    private readonly SemaphoreSlim _connectGate = new(1, 1);
    private readonly ConcurrentQueue<string> _recentLogs = new();

    private SmartFoxClient? _sfs;
    private CancellationTokenSource? _sessionCts;
    private Task? _respawnWatchTask;
    private int _bankLoadInFlight;

    public event FlashCallHandler? FlashCall;
    public event Action<string>? LogEmitted;
    public event Action<string>? RawPacketReceived;

    public static Func<DateTimeOffset> UtcNowProvider { get; set; } = static () => DateTimeOffset.UtcNow;

    public bool IsWorldLoaded => _state.IsWorldLoaded;
    public bool IsConnected => _state.IsConnected && (_sfs?.IsConnected ?? false);
    public string ActiveUsername => _state.Username;
    public string ActiveServerName => _state.ServerName;

    public string? ForcedClassOverride
    {
        get => _state.ForcedClassOverride;
        set => _state.ForcedClassOverride = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    public RawTcpFlashUtil()
    {
        _reducer = new AqwPacketReducer(_state, () => UtcNowProvider());
        _dispatcher = new AqwActionDispatcher(
            state: _state,
            utcNow: () => UtcNowProvider(),
            sendRaw: SendRawFireAndForget,
            emitLog: EmitLog,
            applyLocalPacket: ApplyLocalClientPacket,
            triggerBankLoad: TriggerBankLoadFireAndForget,
            disconnectAsync: () => _ = DisconnectInternalAsync(),
            connectToServer: srv => _ = Task.Run(() => ConnectAsync(_state.Username, _state.Password, srv, ct: CancellationToken.None)));
    }

    public int EquippedConsumableItemId => _state.EquippedConsumableItemId;

    public void InitializeFlash()
    {
        if (_state.IsInitialized)
            return;
        _state.IsInitialized = true;
    }

    public string? Call(string function, params object[] args) => Call<string>(function, args);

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
        object? result = _dispatcher.DispatchCall(function, args);
        return ConvertResult(result, type);
    }

    public object FromFlashXml(XElement el) => el.Value;

    public IFlashObject<T> CreateFlashObject<T>(string path)
    {
        int id = _dispatcher.AllocateLinkId(path);
        return new FlashObject<T>(id, this);
    }

    public async Task<(bool Ok, string Message)> ConnectAsync(
        string username,
        string password,
        string serverName,
        string? logDir = null,
        CancellationToken ct = default)
    {
        await _connectGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await DisconnectInternalAsync().ConfigureAwait(false);
            _state.LastConnectError = string.Empty;

            _state.Username = username.Trim();
            _state.Password = password;
            _state.ServerName = string.IsNullOrWhiteSpace(serverName) ? "Twilly" : serverName.Trim();

            string resolvedLogDir = !string.IsNullOrWhiteSpace(logDir)
                ? logDir
                : Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    "Library", "Application Support", "MacSkua", "raw_tcp_logs");
            Directory.CreateDirectory(resolvedLogDir);
            string versionCachePath = Path.Combine(resolvedLogDir, "client_version.cache");

            using AqwHttpClient http = new();
            EmitLog($"[HTTP] Authenticating '{_state.Username}'...");
            AqwLoginResult login = await http.LoginAsync(_state.Username, _state.Password, ct).ConfigureAwait(false);
            if (!login.Success)
            {
                string err = $"HTTP login failed: {login.ErrorMessage}";
                EmitLog($"[HTTP] {err}");
                return (false, err);
            }

            lock (_state.SyncRoot)
            {
                _state.Servers.Clear();
                foreach (AqwServerInfo s in login.Servers)
                {
                    HostAllowlist.AllowHost(s.Ip);
                    _state.Servers.Add(new JObject
                    {
                        ["sName"] = s.Name,
                        ["sIP"] = s.Ip,
                        ["iPort"] = s.Port,
                        ["iCount"] = s.PlayerCount,
                        ["iMax"] = s.MaxPlayers,
                        ["bOnline"] = s.Online ? 1 : 0,
                        ["bUpg"] = s.UpgradeOnly ? 1 : 0,
                        ["iChat"] = s.ChatLevel
                    });
                }
            }

            bool isMember = login.UpgradeDays >= 0 || _state.UpgDays >= 0;
            AqwServerInfo? server = AqwHttpClient.SelectServer(login.Servers, _state.ServerName, isMember);
            if (server is null)
            {
                string err = $"No online server matching '{_state.ServerName}'.";
                _state.LastConnectError = $"Connection lost: {err}";
                EmitLog($"[HTTP] {err}");
                return (false, err);
            }

            _state.Username = login.Username;
            _state.Uid = login.UserId;
            _state.CharId = login.UserId;
            _state.UpgDays = login.UpgradeDays;
            _state.Token = login.Token;
            _state.ServerIp = server.Ip;
            _state.ServerName = server.Name;

            (string apiVer, string buildTag) = await http.GetGameVersionInfoAsync(ct).ConfigureAwait(false);
            string clientVer = LoadClientVersion(versionCachePath, apiVer);
            EmitLog($"[HTTP] Authenticated {_state.Username} (uid={_state.Uid}, ver={clientVer}, build={buildTag}) -> {server.Name} ({server.Ip}:{server.Port})");

            return await ConnectSfsInternalAsync(
                server.Ip,
                server.Port,
                _state.Username,
                login.Token,
                clientVer,
                versionCachePath,
                ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _state.LastConnectError = $"Connection lost: {ex.Message}";
            EmitLog($"[TCP] Connect error: {ex.Message}");
            return (false, ex.Message);
        }
        finally
        {
            _connectGate.Release();
        }
    }

    public async Task<(bool Ok, string Message)> ConnectDirectAsync(
        string host,
        int port,
        string username,
        string token,
        CancellationToken ct = default)
    {
        await _connectGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await DisconnectInternalAsync().ConfigureAwait(false);
            _state.LastConnectError = string.Empty;
            _state.Username = username.Trim();
            _state.ServerIp = host;
            _state.ServerName = "Loopback";
            return await ConnectSfsInternalAsync(host, port, _state.Username, token, "5.31", null, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _state.LastConnectError = $"Connection lost: {ex.Message}";
            EmitLog($"[TCP] Connect error: {ex.Message}");
            return (false, ex.Message);
        }
        finally
        {
            _connectGate.Release();
        }
    }

    private async Task<(bool Ok, string Message)> ConnectSfsInternalAsync(
        string host,
        int port,
        string username,
        string token,
        string clientVersion,
        string? versionCachePath,
        CancellationToken ct)
    {
        CancellationTokenSource sessionCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        SmartFoxClient sfs = new();
        _sessionCts = sessionCts;
        _sfs = sfs;

        sfs.PacketReceived += packet =>
        {
            if (!ReferenceEquals(_sfs, sfs))
                return;
            OnInboundPacket(packet);
        };
        sfs.Disconnected += reason =>
        {
            if (!ReferenceEquals(_sfs, sfs))
                return;
            _state.IsConnected = false;
            _state.IsLoggedIn = false;
            EmitLog($"[TCP] Disconnected: {reason}");
            RaiseFlashCall("connectionLost");
        };

        try
        {
            HostAllowlist.EnsureAllowedHost(host, "SKADI SmartFox TCP");
            await sfs.ConnectAndHandshakeAsync(host, port, username, token, clientVersion: clientVersion, onStepLog: EmitLog, ct: _sessionCts.Token).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(versionCachePath))
                SaveClientVersion(versionCachePath, clientVersion);
        }
        catch (SmartFoxLoginRejectedException ex) when (!string.IsNullOrWhiteSpace(ex.RequiredVersion) && !string.Equals(ex.RequiredVersion, clientVersion, StringComparison.OrdinalIgnoreCase))
        {
            string reqVer = ex.RequiredVersion!;
            EmitLog($"[AutoVer] Updating cached AQW version {clientVersion} -> {reqVer} and retrying...");
            if (!string.IsNullOrWhiteSpace(versionCachePath))
                SaveClientVersion(versionCachePath, reqVer);
            await sfs.ConnectAndHandshakeAsync(host, port, username, token, clientVersion: reqVer, onStepLog: EmitLog, ct: _sessionCts.Token).ConfigureAwait(false);
        }

        _state.LastConnectError = string.Empty;
        _state.IsConnected = true;
        _state.IsLoggedIn = true;

        DateTimeOffset mapDeadline1 = DateTimeOffset.UtcNow.AddSeconds(5);
        while (!_sessionCts.IsCancellationRequested && string.IsNullOrEmpty(_state.MapName) && DateTimeOffset.UtcNow < mapDeadline1 && sfs.IsConnected)
            await Task.Delay(120, _sessionCts.Token).ConfigureAwait(false);

        if (sfs.IsConnected && string.IsNullOrEmpty(_state.MapName))
        {
            EmitLog("[Init] No moveToArea yet — resending firstJoin...");
            await SendRawSafeAsync("%xt%zm%firstJoin%1%", _sessionCts.Token).ConfigureAwait(false);
            DateTimeOffset mapDeadline2 = DateTimeOffset.UtcNow.AddSeconds(7);
            while (!_sessionCts.IsCancellationRequested && string.IsNullOrEmpty(_state.MapName) && DateTimeOffset.UtcNow < mapDeadline2 && sfs.IsConnected)
                await Task.Delay(120, _sessionCts.Token).ConfigureAwait(false);
        }

        if (sfs.IsConnected && !_state.InventoryLoaded)
        {
            int uid = _state.Uid > 0 ? _state.Uid : 1;
            int rid = _state.RoomId > 0 ? _state.RoomId : 1;
            await SendRawSafeAsync($"%xt%zm%retrieveUserDatas%{rid}%{uid}%", _sessionCts.Token).ConfigureAwait(false);
            await SendRawSafeAsync($"%xt%zm%retrieveInventory%{rid}%{uid}%", _sessionCts.Token).ConfigureAwait(false);
            EmitLog($"[Init] Sent retrieveUserDatas + retrieveInventory (uid={uid})...");

            DateTimeOffset invDeadline = DateTimeOffset.UtcNow.AddSeconds(10);
            while (!_sessionCts.IsCancellationRequested && !_state.InventoryLoaded && DateTimeOffset.UtcNow < invDeadline && sfs.IsConnected)
                await Task.Delay(150, _sessionCts.Token).ConfigureAwait(false);

            if (sfs.IsConnected && !_state.InventoryLoaded)
            {
                rid = _state.RoomId > 0 ? _state.RoomId : 1;
                EmitLog($"[Init] Retrying retrieveUserDatas + retrieveInventory (uid={uid}, rid={rid})...");
                await SendRawSafeAsync($"%xt%zm%retrieveUserDatas%{rid}%{uid}%", _sessionCts.Token).ConfigureAwait(false);
                await SendRawSafeAsync($"%xt%zm%retrieveInventory%{rid}%{uid}%", _sessionCts.Token).ConfigureAwait(false);
                DateTimeOffset invDeadline2 = DateTimeOffset.UtcNow.AddSeconds(8);
                while (!_sessionCts.IsCancellationRequested && !_state.InventoryLoaded && DateTimeOffset.UtcNow < invDeadline2 && sfs.IsConnected)
                    await Task.Delay(150, _sessionCts.Token).ConfigureAwait(false);
            }

            int invCount;
            lock (_state.SyncRoot) { invCount = _state.Inventory.Count; }
            EmitLog(_state.InventoryLoaded
                ? $"[Init] Ready ({invCount} inventory items, map={_state.AreaName})."
                : "[Init] Inventory/map load timed out.");
            if (_state.InventoryLoaded)
                await LoadBankViaHttpAsync(_sessionCts.Token).ConfigureAwait(false);
        }

        if (!sfs.IsConnected || string.IsNullOrEmpty(_state.MapName) || !_state.InventoryLoaded)
        {
            string reason = string.IsNullOrEmpty(_state.MapName)
                ? "Server did not send initial room (firstJoin throttled)"
                : "Server did not finish loading inventory";
            EmitLog($"[Init] Aborting incomplete session: {reason}.");
            await DisconnectInternalAsync().ConfigureAwait(false);
            _state.LastConnectError = string.Empty;
            return (false, reason);
        }

        _respawnWatchTask = Task.Run(() => RespawnWatchLoopAsync(_sessionCts.Token), CancellationToken.None);
        RaiseFlashCall("loaded");
        return (true, "Connected");
    }

    private void OnInboundPacket(DecodedPacket packet)
    {
        JObject? parsedJsonDataObj = null;
        List<ReducerEffect>? effects = null;

        try
        {
            if (packet.Kind == PacketKind.JsonExt)
            {
                (parsedJsonDataObj, effects) = _reducer.ApplyJsonPacket(packet.Content);
            }
            else if (packet.Kind == PacketKind.StringExt)
            {
                effects = _reducer.ApplyStringPacket(packet.Content);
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

        if (effects is { Count: > 0 })
            ExecuteReducerEffects(effects);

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

    private void ApplyLocalClientPacket(string pkt)
    {
        List<ReducerEffect> effects = pkt.TrimStart().StartsWith('{')
            ? _reducer.ApplyJsonPacket(pkt, isLocalClientPacket: true).Effects
            : _reducer.ApplyStringPacket(pkt);
        if (effects.Count > 0)
            ExecuteReducerEffects(effects);
    }

    private void ExecuteReducerEffects(List<ReducerEffect> effects)
    {
        foreach (ReducerEffect eff in effects)
        {
            switch (eff.Kind)
            {
                case ReducerEffectKind.SendPacket when !string.IsNullOrWhiteSpace(eff.Text):
                    SendRawFireAndForget(eff.Text);
                    break;

                case ReducerEffectKind.EmitLog when !string.IsNullOrWhiteSpace(eff.Text):
                    EmitLog(eff.Text);
                    break;

                case ReducerEffectKind.RequestInventoryResync:
                    RequestInventoryResyncIfNeeded(eff.Text ?? "resync");
                    break;

                case ReducerEffectKind.TriggerBankLoad:
                    TriggerBankLoadFireAndForget();
                    break;

                case ReducerEffectKind.BuyItemRejected:
                    TryAutoRecoverBuyItemRejection(eff.IntArg, eff.Text ?? string.Empty);
                    break;

                case ReducerEffectKind.NotifyItemAddedToBank when eff.JsonPayload is not null:
                    NotifyItemAddedToBank(eff.JsonPayload, eff.IntArg);
                    break;

                case ReducerEffectKind.EnrichMapCells when !string.IsNullOrWhiteSpace(eff.Text) && !string.IsNullOrWhiteSpace(eff.Text2):
                    _ = EnrichMapCellsFromSwfAsync(eff.Text, eff.Text2);
                    break;
            }
        }
    }

    private static void NotifyItemAddedToBank(JObject itemJson, int qty)
    {
        try
        {
            var bankItem = itemJson.ToObject<Skua.Core.Models.Items.ItemBase>();
            if (bankItem is not null)
            {
                CommunityToolkit.Mvvm.Messaging.StrongReferenceMessenger.Default.Send<Skua.Core.Messaging.ItemAddedToBankMessage, int>(
                    new(bankItem, qty),
                    (int)Skua.Core.Messaging.MessageChannels.GameEvents);
            }
        }
        catch { }
    }

    private void RequestInventoryResyncIfNeeded(string reason)
    {
        if (!_state.IsLoggedIn || _state.Uid <= 0)
            return;

        DateTimeOffset now = UtcNowProvider();
        int rid, uid;
        lock (_state.SyncRoot)
        {
            if ((now - _state.LastInventoryResyncUtc).TotalMilliseconds < 3000.0)
                return;
            _state.LastInventoryResyncUtc = now;
            rid = _state.RoomId;
            uid = _state.Uid;
        }

        EmitLog($"[InventorySync] Resyncing inventory from server ({reason})...");
        SendRawFireAndForget($"%xt%zm%retrieveInventory%{rid}%{uid}%");
    }

    private void TryAutoRecoverBuyItemRejection(int rejItemId, string serverMsg)
    {
        if (!_state.IsLoggedIn || _state.Uid <= 0)
            return;

        DateTimeOffset now = UtcNowProvider();
        int rid, uid;
        lock (_state.SyncRoot)
        {
            if ((now - _state.LastShopAutoFixUtc).TotalMilliseconds < 3500.0)
                return;
            _state.LastShopAutoFixUtc = now;
            rid = _state.RoomId;
            uid = _state.Uid;
        }

        string lower = serverMsg.ToLowerInvariant();
        if (lower.Contains("full") || lower.Contains("space") || lower.Contains("slot") || lower.Contains("room"))
        {
            bool isHouseFull = lower.Contains("house");
            List<(int itemId, int charItemId, string name)> toBank = new();

            lock (_state.SyncRoot)
            {
                HashSet<int> protectedIds = new();
                if (rejItemId > 0) protectedIds.Add(rejItemId);
                if (_state.ShopInfo?["items"] is JArray shopItems)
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

                IEnumerable<JObject> source = isHouseFull ? _state.HouseItems.Values : _state.Inventory.Values;
                foreach (JObject it in source)
                {
                    if (toBank.Count >= 2) break;
                    int id = it["ItemID"]?.Value<int>() ?? 0;
                    int charItemId = it["CharItemID"]?.Value<int>() ?? 0;
                    if (id <= 0 || charItemId <= 0 || protectedIds.Contains(id)) continue;

                    bool isAc = (it["bCoins"]?.Value<int>() ?? 0) == 1 || it["bCoins"]?.Value<bool>() == true;
                    bool isEquipped = (it["bEquip"]?.Value<int>() ?? 0) == 1 || it["bEquip"]?.Value<bool>() == true;
                    if (!isAc || isEquipped) continue;

                    if (!isHouseFull && (AqwStateStore.IsClassItem(it) || AqwStateStore.IsHouseItem(it) || AqwStateStore.IsMiscItem(it)))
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
                    SendRawFireAndForget($"%xt%zm%bankFromInv%{rid}%{id}%{charItemId}%");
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
            SendRawFireAndForget($"%xt%zm%retrieveUserDatas%{rid}%{uid}%");
            return;
        }

        int shopId;
        lock (_state.SyncRoot)
            shopId = _state.ShopInfo?["ShopID"]?.Value<int>() ?? 0;
        if (shopId > 0)
        {
            EmitLog($"[ShopAutoFix] Reloading shop {shopId} after rejection...");
            SendRawFireAndForget($"%xt%zm%loadShop%{rid}%{shopId}%");
        }
    }

    private void TriggerBankLoadFireAndForget()
    {
        _ = Task.Run(() => LoadBankViaHttpAsync(_sessionCts?.Token ?? CancellationToken.None), CancellationToken.None);
    }

    private async Task LoadBankViaHttpAsync(CancellationToken ct)
    {
        if (_state.CharId <= 0 || string.IsNullOrWhiteSpace(_state.Token))
            return;

        DateTimeOffset now = DateTimeOffset.UtcNow;
        lock (_state.SyncRoot)
        {
            if ((now - _state.LastBankLoadUtc).TotalMilliseconds < 2500.0)
                return;
            _state.LastBankLoadUtc = now;
        }

        if (Interlocked.CompareExchange(ref _bankLoadInFlight, 1, 0) != 0)
            return;

        try
        {
            using AqwHttpClient http = new();
            (bool ok, string body, string? err) = await http.GetBankJsonAsync(_state.CharId, _state.Token, ct).ConfigureAwait(false);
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

            EmitLog($"[BankSync] Loaded {loadedCount} bank items via HTTP API.");
            RaiseFlashCall("pext", "{\"params\":{\"type\":\"json\",\"dataObj\":{\"cmd\":\"loadBank\"}}}");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            EmitLog($"[BankSync] HTTP bank load error: {ex.Message}");
        }
        finally
        {
            Interlocked.Exchange(ref _bankLoadInFlight, 0);
        }
    }

    private async Task EnrichMapCellsFromSwfAsync(string mapFile, string expectedMapName)
    {
        try
        {
            CancellationToken ct = _sessionCts?.Token ?? CancellationToken.None;
            string[] labels = await SwfMapCellsProvider.GetLabelsAsync(mapFile, ct).ConfigureAwait(false);
            if (labels.Length == 0)
                return;

            lock (_state.SyncRoot)
            {
                if (!string.Equals(_state.MapName, expectedMapName, StringComparison.OrdinalIgnoreCase))
                    return;

                foreach (string label in labels)
                {
                    if (!string.IsNullOrWhiteSpace(label) && !_state.MapCells.Contains(label, StringComparer.OrdinalIgnoreCase))
                        _state.MapCells.Add(label);
                }
            }
        }
        catch { }
    }

    private async Task RespawnWatchLoopAsync(CancellationToken ct)
    {
        try
        {
            using PeriodicTimer timer = new(TimeSpan.FromMilliseconds(250));
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                if (!IsConnected)
                    break;

                bool dead;
                bool shouldAutoAttack = false;
                bool shouldRespawnMove = false;
                string respawnCell = "Enter";
                string respawnPad = "Spawn";
                int rid, uid;
                lock (_state.SyncRoot)
                {
                    dead = _state.PlayerState == 0 || (_state.MaxHp > 0 && _state.Hp <= 0);
                    rid = _state.RoomId > 0 ? _state.RoomId : 1;
                    uid = _state.Uid;

                    if (!dead && (_state.PendingRespawnMove || _state.DeadSinceUtc != DateTimeOffset.MinValue))
                    {
                        _state.PendingRespawnMove = false;
                        shouldRespawnMove = true;
                        respawnCell = string.IsNullOrWhiteSpace(_state.SpawnCell) ? "Enter" : _state.SpawnCell;
                        respawnPad = string.IsNullOrWhiteSpace(_state.SpawnPad) ? "Spawn" : _state.SpawnPad;
                        _state.Cell = respawnCell;
                        _state.Pad = respawnPad;
                    }

                    if (!dead && _state.AutoAttackActive && _state.TargetMonMapId > 0 &&
                        _state.Monsters.TryGetValue(_state.TargetMonMapId, out JObject? mon) &&
                        string.Equals(mon["strFrame"]?.Value<string>(), _state.Cell, StringComparison.OrdinalIgnoreCase) &&
                        (mon["intHP"]?.Value<int>() ?? 0) > 0 &&
                        (mon["intState"]?.Value<int>() ?? 1) != 0)
                    {
                        shouldAutoAttack = true;
                    }
                    else if (dead)
                    {
                        _state.AutoAttackActive = false;
                    }
                }

                DateTimeOffset now = DateTimeOffset.UtcNow;
                if (dead)
                {
                    if (_state.DeadSinceUtc == DateTimeOffset.MinValue)
                        _state.DeadSinceUtc = now;
                    else if ((now - _state.DeadSinceUtc).TotalSeconds >= 10.2 &&
                             (now - _state.LastRespawnSentUtc).TotalSeconds >= 3.0 &&
                             uid > 0)
                    {
                        _state.LastRespawnSentUtc = now;
                        await SendRawSafeAsync($"%xt%zm%resPlayerTimed%{rid}%{uid}%", ct).ConfigureAwait(false);
                    }
                }
                else
                {
                    _state.DeadSinceUtc = DateTimeOffset.MinValue;
                    if (shouldRespawnMove && !respawnCell.Equals("Enter", StringComparison.OrdinalIgnoreCase))
                        await SendRawSafeAsync($"%xt%zm%moveToCell%{rid}%{respawnCell}%{respawnPad}%", ct).ConfigureAwait(false);

                    if (shouldAutoAttack)
                        _dispatcher.UseSkill(0);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch { }
    }

    private void SendRawFireAndForget(string packet)
    {
        RaiseFlashCall("packet", packet);
        _ = SendRawSafeAsync(packet, _sessionCts?.Token ?? CancellationToken.None);
    }

    private async Task SendRawSafeAsync(string packet, CancellationToken ct)
    {
        SmartFoxClient? sfs = _sfs;
        if (sfs is null || !sfs.IsConnected)
            return;
        try
        {
            await sfs.SendRawAsync(packet, ct).ConfigureAwait(false);
        }
        catch { }
    }

    private void RaiseFlashCall(string function, params object[] args)
    {
        try { FlashCall?.Invoke(function, args); }
        catch { }
    }

    private void EmitLog(string line)
    {
        _recentLogs.Enqueue(line);
        while (_recentLogs.Count > 200)
            _recentLogs.TryDequeue(out _);
        LogEmitted?.Invoke(line);
    }

    public List<string> DrainLogs()
    {
        List<string> result = new();
        while (_recentLogs.TryDequeue(out string? line))
            result.Add(line);
        return result;
    }

    private static object? ConvertResult(object? val, Type targetType)
    {
        if (val is null) return DefaultProvider.GetDefault(targetType);
        if (targetType.IsInstanceOfType(val)) return val;
        if (targetType == typeof(string))
            return val is bool bv ? (bv ? "true" : "false") : val.ToString();
        if (targetType == typeof(bool))
        {
            string s = val.ToString()?.Trim() ?? string.Empty;
            return s.Equals("true", StringComparison.OrdinalIgnoreCase) || s == "1";
        }
        if (targetType == typeof(int) && int.TryParse(val.ToString(), out int iv)) return iv;
        if (targetType == typeof(long) && long.TryParse(val.ToString(), out long lv)) return lv;
        if (targetType == typeof(float) && float.TryParse(val.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out float fv)) return fv;
        if (targetType == typeof(double) && double.TryParse(val.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out double dv)) return dv;
        try { return JsonConvert.DeserializeObject(val.ToString()!, targetType); }
        catch { return DefaultProvider.GetDefault(targetType); }
    }

    private static string LoadClientVersion(string cachePath, string apiNumericVer)
    {
        if (!string.IsNullOrWhiteSpace(apiNumericVer)) return apiNumericVer;
        try
        {
            if (File.Exists(cachePath))
            {
                string cached = File.ReadAllText(cachePath).Trim();
                if (Regex.IsMatch(cached, @"^\d+(?:\.\d+)+$")) return cached;
            }
        }
        catch { }
        return "5.31";
    }

    private static void SaveClientVersion(string cachePath, string version)
    {
        try { File.WriteAllText(cachePath, version.Trim()); } catch { }
    }

    private async Task DisconnectInternalAsync()
    {
        _state.IsConnected = false;
        _state.IsLoggedIn = false;

        CancellationTokenSource? cts = _sessionCts;
        _sessionCts = null;
        SmartFoxClient? sfs = _sfs;
        _sfs = null;
        Task? watchTask = _respawnWatchTask;
        _respawnWatchTask = null;

        if (cts is not null)
        {
            try { await cts.CancelAsync().ConfigureAwait(false); } catch { }
        }
        if (watchTask is not null)
        {
            try { await watchTask.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false); } catch { }
        }
        if (sfs is not null)
        {
            try { await sfs.DisposeAsync().ConfigureAwait(false); } catch { }
        }
        cts?.Dispose();

        lock (_state.SyncRoot)
            _state.ResetSessionStateLocked();
    }

    public void Dispose()
    {
        try { DisconnectInternalAsync().GetAwaiter().GetResult(); } catch { }
        try { _connectGate.Dispose(); } catch { }
    }
}
