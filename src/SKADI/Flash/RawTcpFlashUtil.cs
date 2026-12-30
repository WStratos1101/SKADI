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

public sealed partial class RawTcpFlashUtil : ISkadiRawTcpFlash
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
    private readonly Dictionary<int, int> _questRejectCounts = new();
    private readonly Dictionary<int, DateTimeOffset> _questDesyncCooldownUntil = new();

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
    private string _mapFileName = string.Empty;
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

    public static Func<DateTimeOffset> UtcNowProvider { get; set; } = static () => DateTimeOffset.UtcNow;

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
        _questRejectCounts.Clear();
        _questDesyncCooldownUntil.Clear();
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
