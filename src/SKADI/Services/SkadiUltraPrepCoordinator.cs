// © 2026 Wstratos & Nguyen Gia Bao. All rights reserved.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace MacSkua.Skadi.Services;

public sealed record UltraForgeSlotProposal(
    string Slot,
    string CurrentItemName,
    string CurrentEnhanceLabel,
    string TargetEnhanceName,
    int TargetShopId,
    int TargetPatternOrProcId,
    bool OverwritesExistingForge,
    int EstimatedGoldCost);

public sealed record UltraPotionProposal(
    string ItemName,
    string Category,
    int CurrentQuantity,
    int TargetQuantity,
    int ShopId,
    string MapName,
    int EstimatedGoldCost);

public sealed class UltraPrepAccountRequest
{
    public string BatchKey { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
    public string Role { get; set; } = string.Empty;
    public string BossName { get; set; } = string.Empty;
    public int Gold { get; set; }
    public int ExpectedSquadSize { get; set; } = 4;
    public List<UltraForgeSlotProposal> ForgeProposals { get; set; } = new();
    public List<UltraPotionProposal> PotionProposals { get; set; } = new();
    public string? WarningMessage { get; set; }
    public long CreatedUtcMs { get; set; }
}

public sealed record UltraPrepDecision(
    string BatchKey,
    bool ApproveForge,
    bool ApprovePotions,
    bool RememberForSession,
    long DecidedUtcMs)
{
    public static UltraPrepDecision Skip(string batchKey)
        => new(batchKey, ApproveForge: false, ApprovePotions: false, RememberForSession: false,
            DecidedUtcMs: DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
}

public static class SkadiUltraPrepCoordinator
{
    public const int DefaultPopupTimeoutSeconds = 30;
    private const long UiAliveMaxAgeMs = 12_000;
    private const long StaleFileMaxAgeMs = 300_000; // 5 min

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    private static string? _overrideBaseDir;

    internal static string BaseDir
    {
        get
        {
            string dir = _overrideBaseDir ?? Path.Combine(Path.GetTempPath(), "macskua_skadi_ultra_prep");
            try { Directory.CreateDirectory(dir); } catch { }
            return dir;
        }
        set => _overrideBaseDir = value;
    }

    public static string BuildBatchKey(string bossName, int roomNumber)
    {
        long window = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 120;
        return SanitizeToken($"{bossName}_{roomNumber}_{window}");
    }

    public static void TouchUiHeartbeat()
    {
        try
        {
            string path = Path.Combine(BaseDir, "ui_alive.txt");
            string tmp = $"{path}.{Environment.ProcessId}.tmp";
            File.WriteAllText(tmp, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture));
            File.Move(tmp, path, overwrite: true);
        }
        catch { }
    }

    public static void ClearUiHeartbeat()
    {
        try
        {
            string path = Path.Combine(BaseDir, "ui_alive.txt");
            if (File.Exists(path))
                File.Delete(path);
        }
        catch { }
    }

    public static bool IsUiAlive()
    {
        try
        {
            string path = Path.Combine(BaseDir, "ui_alive.txt");
            if (!File.Exists(path))
                return false;
            string raw = File.ReadAllText(path).Trim();
            if (!long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out long tsMs))
                return false;
            long ageMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - tsMs;
            return ageMs >= -5_000 && ageMs <= UiAliveMaxAgeMs;
        }
        catch
        {
            return false;
        }
    }

    public static async Task<UltraPrepDecision> RequestAndWaitForDecisionAsync(
        UltraPrepAccountRequest request,
        TimeSpan? timeout = null,
        CancellationToken ct = default)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.BatchKey))
            return UltraPrepDecision.Skip(string.Empty);

        if (!IsUiAlive())
            return UltraPrepDecision.Skip(request.BatchKey);

        request.CreatedUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        string safeBatch = SanitizeToken(request.BatchKey);
        string safeUser = SanitizeToken(request.Username);
        string reqPath = Path.Combine(BaseDir, $"req_{safeBatch}_{safeUser}.json");
        string decPath = Path.Combine(BaseDir, $"dec_{safeBatch}.json");

        try
        {
            string tmp = $"{reqPath}.{Environment.ProcessId}.tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(request, JsonOpts));
            File.Move(tmp, reqPath, overwrite: true);
        }
        catch
        {
            return UltraPrepDecision.Skip(request.BatchKey);
        }

        TimeSpan effectiveTimeout = timeout ?? TimeSpan.FromSeconds(DefaultPopupTimeoutSeconds + 5);
        DateTimeOffset deadline = DateTimeOffset.UtcNow + effectiveTimeout;

        while (DateTimeOffset.UtcNow < deadline && !ct.IsCancellationRequested)
        {
            UltraPrepDecision? decision = TryReadDecision(decPath);
            if (decision is not null)
                return decision;

            if (!IsUiAlive())
                return UltraPrepDecision.Skip(request.BatchKey);

            try
            {
                await Task.Delay(200, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return UltraPrepDecision.Skip(request.BatchKey);
            }
        }

        return UltraPrepDecision.Skip(request.BatchKey);
    }

    public static IReadOnlyDictionary<string, List<UltraPrepAccountRequest>> ReadPendingBatches()
    {
        var result = new Dictionary<string, List<UltraPrepAccountRequest>>(StringComparer.OrdinalIgnoreCase);
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        try
        {
            foreach (string file in Directory.EnumerateFiles(BaseDir, "req_*.json"))
            {
                try
                {
                    string json = File.ReadAllText(file);
                    UltraPrepAccountRequest? req = JsonSerializer.Deserialize<UltraPrepAccountRequest>(json, JsonOpts);
                    if (req is null || string.IsNullOrWhiteSpace(req.BatchKey))
                    {
                        TryDelete(file);
                        continue;
                    }

                    if (nowMs - req.CreatedUtcMs > StaleFileMaxAgeMs)
                    {
                        TryDelete(file);
                        continue;
                    }

                    string safeBatch = SanitizeToken(req.BatchKey);
                    string decPath = Path.Combine(BaseDir, $"dec_{safeBatch}.json");
                    if (File.Exists(decPath))
                        continue;

                    if (!result.TryGetValue(req.BatchKey, out List<UltraPrepAccountRequest>? list))
                    {
                        list = new List<UltraPrepAccountRequest>();
                        result[req.BatchKey] = list;
                    }
                    list.Add(req);
                }
                catch { }
            }

            foreach (string file in Directory.EnumerateFiles(BaseDir, "dec_*.json"))
            {
                try
                {
                    UltraPrepDecision? dec = TryReadDecision(file);
                    if (dec is null || nowMs - dec.DecidedUtcMs > StaleFileMaxAgeMs)
                        TryDelete(file);
                }
                catch { }
            }
        }
        catch { }

        return result;
    }

    public static void PublishDecision(UltraPrepDecision decision)
    {
        if (decision is null || string.IsNullOrWhiteSpace(decision.BatchKey))
            return;

        string safeBatch = SanitizeToken(decision.BatchKey);
        string decPath = Path.Combine(BaseDir, $"dec_{safeBatch}.json");
        try
        {
            string tmp = $"{decPath}.{Environment.ProcessId}.tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(decision, JsonOpts));
            File.Move(tmp, decPath, overwrite: true);

            foreach (string reqFile in Directory.EnumerateFiles(BaseDir, $"req_{safeBatch}_*.json"))
                TryDelete(reqFile);
        }
        catch { }
    }

    private static UltraPrepDecision? TryReadDecision(string path)
    {
        try
        {
            if (!File.Exists(path))
                return null;
            string json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<UltraPrepDecision>(json, JsonOpts);
        }
        catch
        {
            return null;
        }
    }

    private static string SanitizeToken(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return "default";
        return new string(input.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray());
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch { }
    }
}
