// © 2026 Wstratos & Nguyen Gia Bao. All rights reserved.
#if !IS_WINDOWS
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using MacSkua.Skadi.Models;

namespace MacSkua.Skadi.Services;

public sealed record UltraAllPlan(
    IReadOnlyList<SkadiUltraBoss> PendingDailies,
    IReadOnlyList<SkadiUltraBoss> PendingWeeklies,
    IReadOnlyList<SkadiUltraBoss> FullQueue)
{
    public bool AllCompleted => FullQueue.Count == 0;
}

public static class SkadiUltraAllCoordinator
{
    public static readonly SkadiUltraBoss[] DailyBosses =
    {
        SkadiUltraBoss.UltraEzrajal,    // 2021-06-25 (#8152)
        SkadiUltraBoss.UltraWarden,     // 2021-06-25 (#8153)
        SkadiUltraBoss.UltraEngineer,   // 2021-06-25 (#8154)
        SkadiUltraBoss.UltraTyndarius,  // 2021-07-16 (#8245)
    };

    public static readonly SkadiUltraBoss[] WeeklyBosses =
    {
        SkadiUltraBoss.ChampionDrakath, // 2021-10-08 (#8300)
        SkadiUltraBoss.UltraDrago,      // 2022-02-18 (#8397)
        SkadiUltraBoss.UltraDage,       // 2022-03-11 (#8547)
        SkadiUltraBoss.UltraNulgath,    // 2022-05-20 (#8692)
        SkadiUltraBoss.UltraDarkon,     // 2022-07-08 (#8746)
        SkadiUltraBoss.UltraSpeaker,    // 2023-03-24 (#9173)
        SkadiUltraBoss.UltraGramiel,    // 2025-06-06 (#10301)
    };

    public static readonly SkadiUltraBoss[] AllConcreteBosses =
        DailyBosses.Concat(WeeklyBosses).ToArray();

    public static readonly SkadiUltraBoss[] DropdownBosses =
        new[] { SkadiUltraBoss.ALL }.Concat(AllConcreteBosses).ToArray();

    private static readonly Dictionary<SkadiUltraBoss, int> BossQuestIds = new()
    {
        [SkadiUltraBoss.UltraEzrajal] = 8152,
        [SkadiUltraBoss.UltraWarden] = 8153,
        [SkadiUltraBoss.UltraEngineer] = 8154,
        [SkadiUltraBoss.UltraTyndarius] = 8245,
        [SkadiUltraBoss.ChampionDrakath] = 8300,
        [SkadiUltraBoss.UltraDrago] = 8397,
        [SkadiUltraBoss.UltraDage] = 8547,
        [SkadiUltraBoss.UltraNulgath] = 8692,
        [SkadiUltraBoss.UltraDarkon] = 8746,
        [SkadiUltraBoss.UltraSpeaker] = 9173,
        [SkadiUltraBoss.UltraGramiel] = 10301,
    };

    public static readonly int[] AllUltraQuestIds =
        AllConcreteBosses.Select(GetQuestId).ToArray();

    public static int GetQuestId(SkadiUltraBoss boss)
        => BossQuestIds.TryGetValue(boss, out int qid) ? qid : 0;

    public static UltraAllPlan BuildQueueFromScans(IReadOnlyDictionary<string, HashSet<int>> completedByAccount)
    {
        bool IsPending(SkadiUltraBoss boss)
        {
            int qid = GetQuestId(boss);
            if (qid <= 0)
                return false;
            if (completedByAccount is null || completedByAccount.Count == 0)
                return true;
            return completedByAccount.Values.Any(doneSet => doneSet is null || !doneSet.Contains(qid));
        }

        List<SkadiUltraBoss> pendingDailies = DailyBosses.Where(IsPending).ToList();
        List<SkadiUltraBoss> pendingWeeklies = WeeklyBosses.Where(IsPending).ToList();
        List<SkadiUltraBoss> full = new(pendingDailies.Count + pendingWeeklies.Count);
        full.AddRange(pendingDailies);
        full.AddRange(pendingWeeklies);
        return new UltraAllPlan(pendingDailies, pendingWeeklies, full);
    }

    public static IReadOnlyList<SkadiUltraBoss> BuildWeeklyReplayQueue() => WeeklyBosses;

    private static string GetSessionDir(string sessionId)
    {
        string safe = SanitizeToken(sessionId);
        return Path.Combine(Path.GetTempPath(), "macskua_skadi_ultra_all", safe);
    }

    public static string CreateSessionId() => $"{Environment.ProcessId}_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}";

    public static void PublishQuestScan(string sessionId, string username, IReadOnlyCollection<int> completedQuestIds)
    {
        if (string.IsNullOrWhiteSpace(sessionId) || string.IsNullOrWhiteSpace(username))
            return;
        try
        {
            string dir = GetSessionDir(sessionId);
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, $"scan_{SanitizeToken(username)}.json");
            string tmp = $"{path}.{Environment.ProcessId}.tmp";
            string json = JsonSerializer.Serialize(new ScanRecord(username.Trim(), completedQuestIds.Distinct().ToArray(), DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
            File.WriteAllText(tmp, json);
            File.Move(tmp, path, overwrite: true);
        }
        catch { }
    }

    public static Dictionary<string, HashSet<int>> ReadQuestScans(string sessionId)
    {
        var result = new Dictionary<string, HashSet<int>>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(sessionId))
            return result;
        try
        {
            string dir = GetSessionDir(sessionId);
            if (!Directory.Exists(dir))
                return result;

            foreach (string file in Directory.GetFiles(dir, "scan_*.json"))
            {
                try
                {
                    ScanRecord? rec = JsonSerializer.Deserialize<ScanRecord>(File.ReadAllText(file));
                    if (rec is not null && !string.IsNullOrWhiteSpace(rec.Username))
                        result[rec.Username] = new HashSet<int>(rec.CompletedQuestIds ?? Array.Empty<int>());
                }
                catch { }
            }
        }
        catch { }
        return result;
    }

    public static void PublishBossFinished(string sessionId, string username, SkadiUltraBoss boss)
    {
        if (string.IsNullOrWhiteSpace(sessionId) || string.IsNullOrWhiteSpace(username) || boss == SkadiUltraBoss.ALL)
            return;
        try
        {
            string dir = GetSessionDir(sessionId);
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, $"done_{boss}_{SanitizeToken(username)}.txt");
            string tmp = $"{path}.{Environment.ProcessId}.tmp";
            File.WriteAllText(tmp, DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString());
            File.Move(tmp, path, overwrite: true);
        }
        catch { }
    }

    public static int CountFinishedForBoss(string sessionId, SkadiUltraBoss boss)
    {
        if (string.IsNullOrWhiteSpace(sessionId) || boss == SkadiUltraBoss.ALL)
            return 0;
        try
        {
            string dir = GetSessionDir(sessionId);
            if (!Directory.Exists(dir))
                return 0;
            return Directory.GetFiles(dir, $"done_{boss}_*.txt").Length;
        }
        catch
        {
            return 0;
        }
    }

    public static void CleanupSession(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
            return;
        try
        {
            string dir = GetSessionDir(sessionId);
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
        catch { }
    }

    private static string SanitizeToken(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "unknown";
        char[] chars = value.Trim().ToLowerInvariant()
            .Select(c => char.IsLetterOrDigit(c) || c == '_' || c == '-' ? c : '_')
            .ToArray();
        return new string(chars);
    }

    private sealed record ScanRecord(string Username, int[] CompletedQuestIds, long TimestampUnix);
}
#endif
