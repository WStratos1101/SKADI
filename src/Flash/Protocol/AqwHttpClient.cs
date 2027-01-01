// © 2026 Wstratos & Nguyen Gia Bao. All rights reserved.

using Skua.Core.Utils;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace MacSkua.Skadi.Flash.Protocol;

public sealed record AqwServerInfo(
    string Name,
    string Ip,
    int Port,
    int PlayerCount,
    int MaxPlayers,
    bool Online,
    bool UpgradeOnly,
    int ChatLevel);

public sealed record AqwLoginResult(
    bool Success,
    string Username,
    int UserId,
    string Token,
    string? ErrorMessage,
    IReadOnlyList<AqwServerInfo> Servers,
    int UpgradeDays = -1);

public sealed class AqwHttpClient : IDisposable
{
    private const string LoginUrl = "https://game.aq.com/game/api/login/now";
    private const string GameVersionUrl = "https://game.aq.com/game/api/data/gameversion";
    private const string ServersPrimaryUrl = "https://game.aq.com/game/api/data/servers";
    private const string ServersFallbackUrl = "https://content.aq.com/game/api/data/servers";
    private const string BankApiUrl = "https://game.aq.com/game/api/char/bank";

    private readonly HttpClient _http;
    private readonly bool _ownsClient;

    public AqwHttpClient(HttpClient? httpClient = null)
    {
        if (httpClient is null)
        {
            _http = new HttpClient(new HostAllowlistHandler(new HttpClientHandler()))
            {
                Timeout = TimeSpan.FromSeconds(20)
            };
            _ownsClient = true;
        }
        else
        {
            _http = httpClient;
            _ownsClient = false;
        }

        if (_http.DefaultRequestHeaders.UserAgent.Count == 0)
        {
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/537.36");
        }
    }

    public async Task<AqwLoginResult> LoginAsync(string username, string password, CancellationToken ct)
    {
        var payload = new
        {
            user = username,
            pass = password,
            option = 1
        };

        using HttpResponseMessage response = await _http.PostAsJsonAsync(LoginUrl, payload, ct).ConfigureAwait(false);
        string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            string safeBody = CredentialRedactor.Redact(body);
            if (safeBody.Length > 240)
                safeBody = safeBody[..240] + "...";
            return new AqwLoginResult(false, username, 0, string.Empty, $"HTTP {(int)response.StatusCode}: {safeBody}", Array.Empty<AqwServerInfo>());
        }

        using JsonDocument doc = JsonDocument.Parse(body);
        JsonElement root = doc.RootElement;

        if (!root.TryGetProperty("login", out JsonElement loginEl) || loginEl.ValueKind != JsonValueKind.Object)
        {
            return new AqwLoginResult(false, username, 0, string.Empty, "Missing 'login' object in HTTP response.", Array.Empty<AqwServerInfo>());
        }

        int bSuccess = ReadInt(loginEl, "bSuccess", 0);
        string sMsg = ReadString(loginEl, "sMsg", string.Empty);
        if (bSuccess != 1)
        {
            return new AqwLoginResult(false, username, 0, string.Empty, string.IsNullOrWhiteSpace(sMsg) ? "Login rejected by server." : sMsg, Array.Empty<AqwServerInfo>());
        }

        string token = ReadString(loginEl, "sToken", string.Empty);
        CredentialRedactor.RegisterSecret(token);
        string resolvedUser = ReadString(loginEl, "unm", username);
        int userId = ReadInt(loginEl, "userid", 0);
        int upgDays = ReadInt(loginEl, "iUpgDays", -1);

        List<AqwServerInfo> servers = new();
        if (root.TryGetProperty("servers", out JsonElement serversEl) && serversEl.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement s in serversEl.EnumerateArray())
            {
                AqwServerInfo parsed = ParseServer(s);
                HostAllowlist.AllowHost(parsed.Ip);
                servers.Add(parsed);
            }
        }

        if (servers.Count == 0)
        {
            servers.AddRange(await GetServersAsync(ct).ConfigureAwait(false));
        }

        return new AqwLoginResult(
            Success: !string.IsNullOrWhiteSpace(token),
            Username: resolvedUser,
            UserId: userId,
            Token: token,
            ErrorMessage: string.IsNullOrWhiteSpace(token) ? "Empty sToken in login response." : null,
            Servers: servers,
            UpgradeDays: upgDays);
    }

    public async Task<(string ClientVersion, string BuildTag)> GetGameVersionInfoAsync(CancellationToken ct = default)
    {
        string buildTag = string.Empty;
        try
        {
            string json = await _http.GetStringAsync(GameVersionUrl, ct).ConfigureAwait(false);
            using JsonDocument doc = JsonDocument.Parse(json);
            buildTag = ReadString(doc.RootElement, "sVersion", string.Empty);

            if (!string.IsNullOrWhiteSpace(buildTag) &&
                Regex.IsMatch(buildTag.Trim(), @"^\d+\.\d+(\.\d+)?$"))
            {
                return (buildTag.Trim(), buildTag.Trim());
            }
        }
        catch
        {
        }

        return (string.Empty, buildTag);
    }

    public async Task<IReadOnlyList<AqwServerInfo>> GetServersAsync(CancellationToken ct)
    {
        foreach (string url in new[] { ServersPrimaryUrl, ServersFallbackUrl })
        {
            try
            {
                string json = await _http.GetStringAsync(url, ct).ConfigureAwait(false);
                using JsonDocument doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Array)
                    continue;

                List<AqwServerInfo> result = new();
                foreach (JsonElement el in doc.RootElement.EnumerateArray())
                {
                    AqwServerInfo parsed = ParseServer(el);
                    HostAllowlist.AllowHost(parsed.Ip);
                    result.Add(parsed);
                }
                if (result.Count > 0)
                    return result;
            }
            catch
            {
            }
        }

        return Array.Empty<AqwServerInfo>();
    }

    public async Task<(bool Ok, string Body, string? Error)> GetBankJsonAsync(
        int charId,
        string token,
        CancellationToken ct = default)
    {
        if (charId <= 0 || string.IsNullOrWhiteSpace(token))
            return (false, string.Empty, "Missing charId or token for bank API.");

        string url = $"{BankApiUrl}?v={DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}";
        using HttpRequestMessage req = new(HttpMethod.Post, url);
        req.Headers.TryAddWithoutValidation("ccid", charId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        req.Headers.TryAddWithoutValidation("token", token);
        req.Content = new FormUrlEncodedContent(new[] { new KeyValuePair<string, string>("cat", "all") });

        using HttpResponseMessage resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        string body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            return (false, body, $"HTTP {(int)resp.StatusCode}");

        return (true, body, null);
    }

    public static AqwServerInfo? SelectServer(
        IReadOnlyList<AqwServerInfo> servers,
        string? requestedName,
        bool isMember = false)
    {
        if (servers.Count == 0)
            return null;

        bool IsEligible(AqwServerInfo s) =>
            s.Online
            && (!s.UpgradeOnly || isMember)
            && (isMember || s.MaxPlayers <= 0 || s.PlayerCount < s.MaxPlayers);

        if (!string.IsNullOrWhiteSpace(requestedName))
        {
            AqwServerInfo? exact = servers.FirstOrDefault(s =>
                IsEligible(s) && string.Equals(s.Name, requestedName, StringComparison.OrdinalIgnoreCase));
            if (exact is not null)
                return exact;

            AqwServerInfo? partial = servers.FirstOrDefault(s =>
                IsEligible(s) && s.Name.Contains(requestedName, StringComparison.OrdinalIgnoreCase));
            if (partial is not null)
                return partial;
        }

        return servers.FirstOrDefault(s =>
            IsEligible(s) &&
            !s.Name.Contains("Test", StringComparison.OrdinalIgnoreCase));
    }

    private static AqwServerInfo ParseServer(JsonElement el)
    {
        return new AqwServerInfo(
            Name: ReadString(el, "sName", string.Empty),
            Ip: ReadString(el, "sIP", string.Empty),
            Port: ReadInt(el, "iPort", 5588),
            PlayerCount: ReadInt(el, "iCount", 0),
            MaxPlayers: ReadInt(el, "iMax", 0),
            Online: ReadInt(el, "bOnline", 1) == 1,
            UpgradeOnly: ReadInt(el, "bUpg", 0) == 1,
            ChatLevel: ReadInt(el, "iChat", 2));
    }

    private static string ReadString(JsonElement el, string prop, string fallback)
    {
        if (!el.TryGetProperty(prop, out JsonElement val))
            return fallback;

        return val.ValueKind switch
        {
            JsonValueKind.String => val.GetString() ?? fallback,
            JsonValueKind.Number => val.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => fallback
        };
    }

    private static int ReadInt(JsonElement el, string prop, int fallback)
    {
        if (!el.TryGetProperty(prop, out JsonElement val))
            return fallback;

        if (val.ValueKind == JsonValueKind.Number && val.TryGetInt32(out int num))
            return num;

        if (val.ValueKind == JsonValueKind.String && int.TryParse(val.GetString(), out int parsed))
            return parsed;

        return fallback;
    }

    public void Dispose()
    {
        if (_ownsClient)
            _http.Dispose();
    }
}
