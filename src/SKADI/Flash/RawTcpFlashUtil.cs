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

public sealed class RawTcpFlashUtil : ISkadiRawTcpFlash
{
    private readonly object _stateLock = new();
    private readonly SemaphoreSlim _connectGate = new(1, 1);
    private readonly Dictionary<string, object?> _litePrefs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, JObject> _questTree = new();
    private readonly Dictionary<int, JObject> _monsters = new();
    private readonly Dictionary<string, JObject> _uoTree = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, JObject> _inventory = new();
    private readonly Dictionary<int, JObject> _houseItems = new();
    private readonly Dictionary<int, JObject> _tempItems = new();
    private readonly Dictionary<int, JObject> _bankItems = new();
    private readonly Dictionary<int, JObject> _knownDropItems = new();
    private readonly Dictionary<string, JObject> _selfAuras = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, Dictionary<string, JObject>> _otherPlayerAuras = new();
    private readonly Dictionary<int, Dictionary<string, JObject>> _monAuras = new();
    private readonly List<JObject> _factions = new();
    private readonly List<JObject> _servers = new();
    private readonly List<string> _mapCells = new() { "Enter", "Boss" };
    private readonly ConcurrentQueue<string> _recentLogs = new();
    private readonly Dictionary<int, string> _lnkPaths = new();

    private SmartFoxClient? _sfs;
    private CancellationTokenSource? _sessionCts;
    private Task? _respawnWatchTask;
    private int _actionCounter;
    private int _lnkIdCounter;
    private DateTimeOffset _lastGcdUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _deadSinceUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastRespawnSentUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastAlchStartUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastInventoryResyncUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastShopAutoFixUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastBankLoadUtc = DateTimeOffset.MinValue;
    private int _bankLoadInFlight;
    private readonly List<(int ItemId, int Qty)> _pendingCraftInputs = new();
    private readonly Dictionary<int, int> _pendingQuestTurnIns = new();

    private volatile bool _isInitialized;
    private volatile bool _isConnected;
    private volatile bool _isLoggedIn;
    private volatile bool _inventoryLoaded;
    private volatile bool _mapLoadInProgress;
    private volatile bool _isKicked;
    private volatile int _targetMonMapId;
    private volatile int _equippedConsumableItemId;
    private volatile bool _autoAttackActive;

    private int _uid;
    private int _charId;
    private string _sToken = string.Empty;
    private string _username = string.Empty;
    private string _password = string.Empty;
    private string _serverIp = string.Empty;
    private string _serverName = string.Empty;
    private int _roomId = 1;
    private string _mapName = string.Empty;
    private string _areaName = string.Empty;
    private string _cell = "Enter";
    private string _pad = "Spawn";
    private string _spawnCell = "Enter";
    private string _spawnPad = "Spawn";
    private volatile bool _pendingRespawnMove;
    private int _posX = 500;
    private int _posY = 380;
    private int _walkSpeed = 8;
    private int _hp = 1000;
    private int _maxHp = 1000;
    private int _mp = 100;
    private int _maxMp = 100;
    private int _level = 1;
    private int _playerState = 1; // 0=dead, 1=idle, 2=combat
    private bool _afk;
    private double _haste;
    private int _gold;
    private int _coins;
    private int _exp;
    private int _expToLevel = 100;
    private int _bagSlots = 50;
    private int _bankSlots = 50;
    private int _houseSlots = 20;
    private int _upgDays = -1;
    private int _accessLevel = 1;
    private int _curCp;
    private int _cpToRank = 100;
    private int _classRank = 1;
    private string _className = string.Empty;
    private int _gunslingerBurstActive;
    private volatile string? _forcedClassOverride;

    public string? ForcedClassOverride
    {
        get => _forcedClassOverride;
        set => _forcedClassOverride = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
    private string _guildName = string.Empty;
    private string _strQuests = string.Empty;
    private long _ia0;
    private long _ia1;
    private long _id0;
    private JObject _objData = new();
    private JObject _sta = new() { ["$tha"] = 0.0 };
    private JArray _activeSkills = CreateDefaultSkillsArray();
    private JObject? _shopInfo;

    public event FlashCallHandler? FlashCall;
    public event Action<string>? LogEmitted;
    public event Action<string>? RawPacketReceived;

    public bool IsWorldLoaded => _isLoggedIn && _isConnected && _inventoryLoaded && !string.IsNullOrEmpty(_mapName) && !string.IsNullOrEmpty(_username);
    public bool IsConnected => _isConnected && (_sfs?.IsConnected ?? false);
    public string ActiveUsername => _username;
    public string ActiveServerName => _serverName;

    public void InitializeFlash()
    {
        if (_isInitialized)
            return;
        _isInitialized = true;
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

            _username = username.Trim();
            _password = password;
            _serverName = string.IsNullOrWhiteSpace(serverName) ? "Twilly" : serverName.Trim();

            string resolvedLogDir = !string.IsNullOrWhiteSpace(logDir)
                ? logDir
                : Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    "Library", "Application Support", "MacSkua", "raw_tcp_logs");
            Directory.CreateDirectory(resolvedLogDir);
            string versionCachePath = Path.Combine(resolvedLogDir, "client_version.cache");

            using AqwHttpClient http = new();
            EmitLog($"[HTTP] Authenticating '{_username}'...");
            AqwLoginResult login = await http.LoginAsync(_username, _password, ct).ConfigureAwait(false);
            if (!login.Success)
            {
                string err = $"HTTP login failed: {login.ErrorMessage}";
                EmitLog($"[HTTP] {err}");
                return (false, err);
            }

            lock (_stateLock)
            {
                _servers.Clear();
                foreach (AqwServerInfo s in login.Servers)
                {
                    Skua.Core.Utils.HostAllowlist.AllowHost(s.Ip);
                    _servers.Add(new JObject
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

            bool isMember = login.UpgradeDays >= 0 || _upgDays >= 0;
            AqwServerInfo? server = AqwHttpClient.SelectServer(login.Servers, _serverName, isMember);
            if (server is null)
            {
                string err = $"No online server matching '{_serverName}'.";
                EmitLog($"[HTTP] {err}");
                return (false, err);
            }

            _username = login.Username;
            _uid = login.UserId;
            _charId = login.UserId;
            _upgDays = login.UpgradeDays;
            _sToken = login.Token;
            _serverIp = server.Ip;
            _serverName = server.Name;

            (string apiVer, string buildTag) = await http.GetGameVersionInfoAsync(ct).ConfigureAwait(false);
            string clientVer = LoadClientVersion(versionCachePath, apiVer);
            EmitLog($"[HTTP] Authenticated {_username} (uid={_uid}, ver={clientVer}, build={buildTag}) -> {server.Name} ({server.Ip}:{server.Port})");

            return await ConnectSfsInternalAsync(
                server.Ip,
                server.Port,
                _username,
                login.Token,
                clientVer,
                versionCachePath,
                ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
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
            _username = username.Trim();
            _serverIp = host;
            _serverName = "Loopback";
            return await ConnectSfsInternalAsync(host, port, _username, token, "5.31", null, ct).ConfigureAwait(false);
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
            _isConnected = false;
            _isLoggedIn = false;
            EmitLog($"[TCP] Disconnected: {reason}");
            RaiseFlashCall("connectionLost");
        };

        try
        {
            Skua.Core.Utils.HostAllowlist.EnsureAllowedHost(host, "SKADI SmartFox TCP");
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

        _isConnected = true;
        _isLoggedIn = true;

        DateTimeOffset mapDeadline1 = DateTimeOffset.UtcNow.AddSeconds(5);
        while (!_sessionCts.IsCancellationRequested && string.IsNullOrEmpty(_mapName) && DateTimeOffset.UtcNow < mapDeadline1 && sfs.IsConnected)
            await Task.Delay(120, _sessionCts.Token).ConfigureAwait(false);

        if (sfs.IsConnected && string.IsNullOrEmpty(_mapName))
        {
            EmitLog("[Init] No moveToArea yet — resending firstJoin...");
            await SendRawSafeAsync("%xt%zm%firstJoin%1%", _sessionCts.Token).ConfigureAwait(false);
            DateTimeOffset mapDeadline2 = DateTimeOffset.UtcNow.AddSeconds(7);
            while (!_sessionCts.IsCancellationRequested && string.IsNullOrEmpty(_mapName) && DateTimeOffset.UtcNow < mapDeadline2 && sfs.IsConnected)
                await Task.Delay(120, _sessionCts.Token).ConfigureAwait(false);
        }

        if (sfs.IsConnected && !_inventoryLoaded)
        {
            int uid = _uid > 0 ? _uid : 1;
            int rid = _roomId > 0 ? _roomId : 1;
            await SendRawSafeAsync($"%xt%zm%retrieveUserDatas%{rid}%{uid}%", _sessionCts.Token).ConfigureAwait(false);
            await SendRawSafeAsync($"%xt%zm%retrieveInventory%{rid}%{uid}%", _sessionCts.Token).ConfigureAwait(false);
            EmitLog($"[Init] Sent retrieveUserDatas + retrieveInventory (uid={uid})...");

            DateTimeOffset invDeadline = DateTimeOffset.UtcNow.AddSeconds(10);
            while (!_sessionCts.IsCancellationRequested && !_inventoryLoaded && DateTimeOffset.UtcNow < invDeadline && sfs.IsConnected)
                await Task.Delay(150, _sessionCts.Token).ConfigureAwait(false);

            if (sfs.IsConnected && !_inventoryLoaded)
            {
                rid = _roomId > 0 ? _roomId : 1;
                EmitLog($"[Init] Retrying retrieveUserDatas + retrieveInventory (uid={uid}, rid={rid})...");
                await SendRawSafeAsync($"%xt%zm%retrieveUserDatas%{rid}%{uid}%", _sessionCts.Token).ConfigureAwait(false);
                await SendRawSafeAsync($"%xt%zm%retrieveInventory%{rid}%{uid}%", _sessionCts.Token).ConfigureAwait(false);
                DateTimeOffset invDeadline2 = DateTimeOffset.UtcNow.AddSeconds(8);
                while (!_sessionCts.IsCancellationRequested && !_inventoryLoaded && DateTimeOffset.UtcNow < invDeadline2 && sfs.IsConnected)
                    await Task.Delay(150, _sessionCts.Token).ConfigureAwait(false);
            }

            int invCount;
            lock (_stateLock) { invCount = _inventory.Count; }
            EmitLog(_inventoryLoaded
                ? $"[Init] Ready ({invCount} inventory items, map={_areaName})."
                : "[Init] Inventory/map load timed out.");
            if (_inventoryLoaded)
            {
                await LoadBankViaHttpAsync(_sessionCts.Token).ConfigureAwait(false);
            }
        }

        if (!sfs.IsConnected || string.IsNullOrEmpty(_mapName) || !_inventoryLoaded)
        {
            string reason = string.IsNullOrEmpty(_mapName)
                ? "Server did not send initial room (firstJoin throttled)"
                : "Server did not finish loading inventory";
            EmitLog($"[Init] Aborting incomplete session: {reason}.");
            await DisconnectInternalAsync().ConfigureAwait(false);
            return (false, reason);
        }

        _respawnWatchTask = Task.Run(() => RespawnWatchLoopAsync(_sessionCts.Token), CancellationToken.None);

        RaiseFlashCall("loaded");
        return (true, "Connected");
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
                lock (_stateLock)
                {
                    dead = _playerState == 0 || (_maxHp > 0 && _hp <= 0);
                    rid = _roomId > 0 ? _roomId : 1;
                    uid = _uid;

                    if (!dead && (_pendingRespawnMove || _deadSinceUtc != DateTimeOffset.MinValue))
                    {
                        _pendingRespawnMove = false;
                        shouldRespawnMove = true;
                        respawnCell = string.IsNullOrWhiteSpace(_spawnCell) ? "Enter" : _spawnCell;
                        respawnPad = string.IsNullOrWhiteSpace(_spawnPad) ? "Spawn" : _spawnPad;
                        _cell = respawnCell;
                        _pad = respawnPad;
                    }

                    if (!dead && _autoAttackActive && _targetMonMapId > 0 &&
                        _monsters.TryGetValue(_targetMonMapId, out JObject? mon) &&
                        string.Equals(mon["strFrame"]?.Value<string>(), _cell, StringComparison.OrdinalIgnoreCase) &&
                        (mon["intHP"]?.Value<int>() ?? 0) > 0 &&
                        (mon["intState"]?.Value<int>() ?? 1) != 0)
                    {
                        shouldAutoAttack = true;
                    }
                    else if (dead)
                    {
                        _autoAttackActive = false;
                    }
                }

                DateTimeOffset now = DateTimeOffset.UtcNow;
                if (dead)
                {
                    if (_deadSinceUtc == DateTimeOffset.MinValue)
                        _deadSinceUtc = now;
                    else if ((now - _deadSinceUtc).TotalSeconds >= 10.2 &&
                             (now - _lastRespawnSentUtc).TotalSeconds >= 3.0 &&
                             uid > 0)
                    {
                        _lastRespawnSentUtc = now;
                        await SendRawSafeAsync($"%xt%zm%resPlayerTimed%{rid}%{uid}%", ct).ConfigureAwait(false);
                    }
                }
                else
                {
                    _deadSinceUtc = DateTimeOffset.MinValue;
                    if (shouldRespawnMove)
                    {
                        if (!respawnCell.Equals("Enter", StringComparison.OrdinalIgnoreCase))
                            await SendRawSafeAsync($"%xt%zm%moveToCell%{rid}%{respawnCell}%{respawnPad}%", ct).ConfigureAwait(false);
                    }
                    if (shouldAutoAttack)
                        UseSkill(0);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch { }
    }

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
                    _knownDropItems[id] = (JObject)it.DeepClone();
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

            if (q["turnin"] is not JArray turnins || turnins.Count == 0)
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
        if (o["bSuccess"]?.Value<int>() == 0 || o["bitSuccess"]?.Value<int>() == 0)
        {
            string msg = o["sMsg"]?.Value<string>() ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(msg))
                EmitLog($"[Quest] ccqr rejected: {msg}");
            RequestInventoryResyncIfNeeded("ccqr rejected");
            return;
        }
        int qid = o["QuestID"]?.Value<int>() ?? 0;
        lock (_stateLock)
        {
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
        lock (_stateLock) { _lnkPaths[id] = path; }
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
                return _curCp;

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
                    }
                }
                return 1;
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

            DateTimeOffset now = DateTimeOffset.UtcNow;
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

            DateTimeOffset now = DateTimeOffset.UtcNow;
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
        if (IsAuraExpired(a, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()))
            return false;
        aura = a;
        return true;
    }

    private static bool HasAnyNonExpiredAura(Dictionary<string, JObject> dict)
    {
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        foreach (JObject a in dict.Values)
        {
            if (!IsAuraExpired(a, nowMs))
                return true;
        }
        return false;
    }

    private static string SerializeActiveAuras(Dictionary<string, JObject> dict)
    {
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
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
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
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
        try
        {
            FlashCall?.Invoke(function, args);
        }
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

    private static int ExtractItemIdFromArg(object? arg)
    {
        if (arg is null) return 0;
        if (arg is int i) return i;
        int propId = ExtractIntPropFromArg(arg, "ItemID", 0);
        if (propId > 0) return propId;
        string s = arg.ToString() ?? string.Empty;
        return int.TryParse(s, out int parsed) ? parsed : 0;
    }

    private static int ExtractIntPropFromArg(object? arg, string propName, int fallback)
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

    private static string? ExtractStrPropFromArg(object? arg, string propName)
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

    private static string ArgStr(object[] args, int idx, string def = "") =>
        idx >= 0 && idx < args.Length && args[idx] is not null ? args[idx].ToString() ?? def : def;

    private static int ArgInt(object[] args, int idx, int def = 0) =>
        idx >= 0 && idx < args.Length && args[idx] is not null && int.TryParse(args[idx].ToString(), out int v) ? v : def;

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
        if (targetType == typeof(float) && float.TryParse(val.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out float fv)) return fv;
        if (targetType == typeof(double) && double.TryParse(val.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out double dv)) return dv;
        try { return JsonConvert.DeserializeObject(val.ToString()!, targetType); }
        catch { return DefaultProvider.GetDefault(targetType); }
    }

    private static int FromBase36Char(char c) =>
        c is >= '0' and <= '9' ? c - '0'
        : c is >= 'a' and <= 'z' ? c - 'a' + 10
        : c is >= 'A' and <= 'Z' ? c - 'A' + 10
        : 0;

    private static char ToBase36Char(int val) =>
        val is >= 0 and <= 9 ? (char)('0' + val)
        : val is >= 10 and <= 35 ? (char)('a' + (val - 10))
        : '0';

    private static JArray CreateDefaultSkillsArray() => new()
    {
        new JObject { ["ref"] = "aa", ["nam"] = "Auto Attack", ["cd"] = 2000, ["mp"] = 0, ["tgt"] = "h", ["isOK"] = true, ["ts"] = 0 },
        new JObject { ["ref"] = "a1", ["nam"] = "Skill 1", ["cd"] = 3000, ["mp"] = 10, ["tgt"] = "h", ["isOK"] = true, ["ts"] = 0 },
        new JObject { ["ref"] = "a2", ["nam"] = "Skill 2", ["cd"] = 6000, ["mp"] = 15, ["tgt"] = "h", ["isOK"] = true, ["ts"] = 0 },
        new JObject { ["ref"] = "a3", ["nam"] = "Skill 3", ["cd"] = 8000, ["mp"] = 20, ["tgt"] = "h", ["isOK"] = true, ["ts"] = 0 },
        new JObject { ["ref"] = "a4", ["nam"] = "Skill 4", ["cd"] = 12000, ["mp"] = 25, ["tgt"] = "h", ["isOK"] = true, ["ts"] = 0 },
        new JObject { ["ref"] = "i1", ["nam"] = "Potions", ["cd"] = 10000, ["mp"] = 0, ["tgt"] = "f", ["isOK"] = true, ["ts"] = 0 }
    };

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

    private void ResetSessionStateLocked()
    {
        _questTree.Clear();
        _monsters.Clear();
        _uoTree.Clear();
        _inventory.Clear();
        _houseItems.Clear();
        _tempItems.Clear();
        _bankItems.Clear();
        _knownDropItems.Clear();
        _selfAuras.Clear();
        _otherPlayerAuras.Clear();
        _monAuras.Clear();
        _factions.Clear();
        _lnkPaths.Clear();
        _pendingCraftInputs.Clear();
        _pendingQuestTurnIns.Clear();
        _mapCells.Clear();
        _mapCells.Add("Enter");
        _shopInfo = null;
        _objData = new JObject();
        _sta = new JObject { ["$tha"] = 0.0 };
        _activeSkills = CreateDefaultSkillsArray();
        _roomId = 1;
        _mapName = string.Empty;
        _areaName = string.Empty;
        _cell = "Enter";
        _pad = "Spawn";
        _spawnCell = "Enter";
        _spawnPad = "Spawn";
        _pendingRespawnMove = false;
        _hp = 1000;
        _maxHp = 1000;
        _mp = 100;
        _maxMp = 100;
        _playerState = 1;
        _afk = false;
        _haste = 0.0;
        _targetMonMapId = 0;
        _equippedConsumableItemId = 0;
        _autoAttackActive = false;
        _mapLoadInProgress = false;
        _inventoryLoaded = false;
        _isKicked = false;
        _lastGcdUtc = DateTimeOffset.MinValue;
        _deadSinceUtc = DateTimeOffset.MinValue;
        _lastRespawnSentUtc = DateTimeOffset.MinValue;
        _lastAlchStartUtc = DateTimeOffset.MinValue;
    }

    private async Task DisconnectInternalAsync()
    {
        _isConnected = false;
        _isLoggedIn = false;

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

        lock (_stateLock)
        {
            ResetSessionStateLocked();
        }
    }

    public void Dispose()
    {
        try { DisconnectInternalAsync().GetAwaiter().GetResult(); } catch { }
    }
}
