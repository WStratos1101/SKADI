// © 2026 Wstratos & Nguyen Gia Bao. All rights reserved.
#if !IS_WINDOWS
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MacSkua.Skadi.Models;
using Skua.Core.Interfaces;
using Skua.Core.Models.Items;
using Skua.Core.Models.Shops;

namespace MacSkua.Skadi.Services;

public sealed record UltraInventoryItemSnapshot(
    int ItemId,
    string Name,
    string Slot,
    bool Equipped,
    int EnhancementPatternId,
    int ProcId,
    int EnhancementLevel);

public sealed record UltraEnhanceSpec(
    int BasePatternId,
    int[] PreferredWeaponProcs,
    int[] PreferredHelmPatterns,
    int[] PreferredCapePatterns);

public sealed record UltraGearPlan(
    string? ArmorToEquip,
    string? PetToEquip,
    string? WeaponToEquip,
    bool ShouldEnhanceWeapon,
    string? HelmToEquip,
    bool ShouldEnhanceHelm,
    string? CapeToEquip,
    bool ShouldEnhanceCape);

public static class SkadiUltraGearService
{
    public const int EnhWizard = 6;
    public const int EnhHealer = 7;
    public const int EnhLucky = 9;
    public const int EnhForge = 10;
    public const int EnhAbsolution = 11;
    public const int EnhVainglory = 24;
    public const int EnhExamen = 26;
    public const int EnhPneuma = 27;
    public const int EnhAnima = 28;
    public const int EnhPenitence = 29;
    public const int EnhLament = 30;
    public const int EnhHearty = 32;

    public const int ProcSpiralCarve = 2;
    public const int ProcAweBlast = 3;
    public const int ProcHealthVamp = 4;
    public const int ProcLacerate = 7;
    public const int ProcSmite = 8;
    public const int ProcValiance = 9;
    public const int ProcArcanasConcerto = 10;
    public const int ProcDauntless = 14;
    public const int ProcRavenous = 15;

    private const int ShopForgeWeapon = 2142;
    private const int ShopForgeCape = 2143;
    private const int ShopForgeHelm = 2164;
    private const int ShopAweLucky = 639;
    private const int ShopAweWizard = 636;
    private const int ShopLuckyHigh = 763;
    private const int ShopLuckyLow = 147;
    private const int ShopWizardHigh = 765;
    private const int ShopWizardLow = 144;

    public const int DefaultAutoSpendGoldThreshold = 30_000_000;
    private const int MinGoldForAutoEnhance = 250_000;
    private const int EnhanceTimeoutMs = 15_000;

    public static bool IsSafeGoldOnlyShopItem(ShopItem? item, int playerGold, int quantity = 1)
    {
        if (item is null || item.Coins || item.Cost < 0 || quantity <= 0)
            return false;
        long totalCost = (long)item.Cost * quantity;
        return totalCost <= playerGold;
    }

    public static bool IsForgeEnhancement(int patternId, int procId)
        => patternId >= 10 || procId >= 7;

    public static string DescribeEnhancement(int patternId, int procId)
    {
        if (procId > 0 && ProcKeywords.TryGetValue(procId, out string? procName))
            return procName;
        if (patternId > 0 && PatternKeywords.TryGetValue(patternId, out string? patName))
            return patName;
        return patternId > 0 ? $"Pattern#{patternId}" : "None";
    }

    public static async Task<bool> EnsureFreeInventorySlotAsync(
        IScriptInterface bot,
        Action<string> log,
        CancellationToken ct)
    {
        try
        {
            if (bot.Inventory.FreeSlots > 0)
                return true;

            InventoryItem? candidate = bot.Inventory.Items?.FirstOrDefault(i =>
                i.Coins &&
                !i.Equipped &&
                i.Category != ItemCategory.Class &&
                !string.IsNullOrWhiteSpace(i.Name) &&
                bot.Inventory.CanBank(i) &&
                !bot.Inventory.IsFavorited(i.ID));

            if (candidate is null)
                return false;

            if (bot.Inventory.ToBank(candidate))
            {
                await Task.Delay(350, ct).ConfigureAwait(false);
                log($"[SKADI:Gear] Inventory full — moved AC item '{candidate.Name}' to Bank to free 1 slot.");
                return bot.Inventory.FreeSlots > 0;
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { }

        return bot.Inventory.FreeSlots > 0;
    }

    private static readonly Dictionary<int, string> ProcKeywords = new()
    {
        [ProcSpiralCarve] = "Spiral Carve",
        [ProcAweBlast] = "Awe Blast",
        [ProcHealthVamp] = "Health Vamp",
        [ProcLacerate] = "Lacerate",
        [ProcSmite] = "Smite",
        [ProcValiance] = "Valiance",
        [ProcArcanasConcerto] = "Arcana",
        [ProcDauntless] = "Dauntless",
        [ProcRavenous] = "Ravenous"
    };

    private static readonly Dictionary<int, string> PatternKeywords = new()
    {
        [EnhWizard] = "Wizard",
        [EnhHealer] = "Healer",
        [EnhLucky] = "Lucky",
        [EnhForge] = "Forge",
        [EnhAbsolution] = "Absolution",
        [EnhVainglory] = "Vainglory",
        [EnhExamen] = "Examen",
        [EnhPneuma] = "Pneuma",
        [EnhAnima] = "Anima",
        [EnhPenitence] = "Penitence",
        [EnhLament] = "Lament",
        [EnhHearty] = "Hearty"
    };

    public static bool IsCasterClass(SkadiUltraRole role, string? className)
    {
        return role == SkadiUltraRole.LR ||
            (!string.IsNullOrWhiteSpace(className) &&
             (className.Contains("Revenant", StringComparison.OrdinalIgnoreCase) ||
              className.Contains("StoneCrusher", StringComparison.OrdinalIgnoreCase) ||
              className.Contains("Infinity Titan", StringComparison.OrdinalIgnoreCase) ||
              className.Contains("LightCaster", StringComparison.OrdinalIgnoreCase) ||
              className.Contains("Shaman", StringComparison.OrdinalIgnoreCase) ||
              className.Contains("ArchMage", StringComparison.OrdinalIgnoreCase) ||
              className.Contains("Arcana Invoker", StringComparison.OrdinalIgnoreCase)));
    }

    public static UltraEnhanceSpec ResolveSpec(SkadiUltraBoss boss, SkadiUltraRole role, string? className)
    {
        bool isCaster = IsCasterClass(role, className);

        int basePattern = isCaster ? EnhWizard : EnhLucky;

        if (boss == SkadiUltraBoss.UltraDage)
        {
            return new UltraEnhanceSpec(
                BasePatternId: basePattern,
                PreferredWeaponProcs: role == SkadiUltraRole.DPS
                    ? new[] { ProcDauntless, ProcHealthVamp }
                    : new[] { ProcHealthVamp },
                PreferredHelmPatterns: isCaster
                    ? new[] { EnhWizard, EnhHearty, EnhForge }
                    : new[] { EnhLucky, EnhHearty, EnhAnima, EnhForge },
                PreferredCapePatterns: new[] { EnhPenitence, EnhLament, basePattern });
        }

        bool highDamageBoss = boss is SkadiUltraBoss.UltraSpeaker or SkadiUltraBoss.UltraGramiel
            or SkadiUltraBoss.ChampionDrakath or SkadiUltraBoss.UltraDarkon
            or SkadiUltraBoss.UltraTyndarius or SkadiUltraBoss.UltraEngineer;

        int[] weaponProcs = role switch
        {
            SkadiUltraRole.LR => new[] { ProcArcanasConcerto, ProcValiance, ProcAweBlast, ProcSpiralCarve },
            SkadiUltraRole.AP => new[] { ProcValiance, ProcLacerate, ProcAweBlast, ProcSpiralCarve },
            SkadiUltraRole.LOO => new[] { ProcAweBlast, ProcValiance, ProcSpiralCarve },
            SkadiUltraRole.DPS when isCaster => new[] { ProcValiance, ProcAweBlast, ProcSpiralCarve },
            SkadiUltraRole.DPS when boss == SkadiUltraBoss.UltraDarkon => new[] { ProcValiance, ProcRavenous, ProcSmite, ProcAweBlast, ProcSpiralCarve },
            _ => new[] { ProcDauntless, ProcValiance, ProcRavenous, ProcSmite, ProcSpiralCarve }
        };

        bool isTankDps = role == SkadiUltraRole.DPS && highDamageBoss &&
            !string.IsNullOrWhiteSpace(className) &&
            (className.Contains("Chaos Avenger", StringComparison.OrdinalIgnoreCase) ||
             className.Contains("King's Echo", StringComparison.OrdinalIgnoreCase) ||
             className.Contains("Verus DoomKnight", StringComparison.OrdinalIgnoreCase) ||
             className.Contains("Void Highlord", StringComparison.OrdinalIgnoreCase));

        bool needsHeartySupportHelm = boss is SkadiUltraBoss.UltraDarkon or SkadiUltraBoss.UltraGramiel
            or SkadiUltraBoss.ChampionDrakath or SkadiUltraBoss.UltraSpeaker or SkadiUltraBoss.UltraTyndarius;
        int[] helmPatterns = role switch
        {
            SkadiUltraRole.LR when needsHeartySupportHelm => new[] { EnhHearty, EnhWizard, EnhForge },
            SkadiUltraRole.LR => new[] { EnhWizard, EnhHearty, EnhForge },
            SkadiUltraRole.LOO when needsHeartySupportHelm => new[] { EnhHearty, EnhLucky, EnhForge },
            SkadiUltraRole.LOO or SkadiUltraRole.AP => new[] { EnhLucky, EnhHearty, EnhForge },
            SkadiUltraRole.DPS when isCaster && needsHeartySupportHelm => new[] { EnhHearty, EnhWizard, EnhForge },
            SkadiUltraRole.DPS when isCaster => new[] { EnhWizard, EnhHearty, EnhForge },
            _ => new[] { EnhForge, EnhLucky, EnhHearty }
        };

        int[] capePatterns = role switch
        {
            SkadiUltraRole.LOO when highDamageBoss => new[] { EnhPenitence, EnhAbsolution, EnhLucky },
            SkadiUltraRole.LOO => new[] { EnhAbsolution, EnhPenitence, EnhLucky },
            SkadiUltraRole.AP or SkadiUltraRole.LR when highDamageBoss => new[] { EnhPenitence, basePattern },
            SkadiUltraRole.DPS when isCaster && highDamageBoss => new[] { EnhPenitence, EnhAbsolution, EnhWizard },
            SkadiUltraRole.DPS when isCaster => new[] { EnhPenitence, EnhAbsolution, EnhWizard },
            SkadiUltraRole.DPS when boss == SkadiUltraBoss.UltraDarkon => new[] { EnhPenitence, EnhLament, EnhLucky },
            SkadiUltraRole.DPS when isTankDps => new[] { EnhPenitence, EnhVainglory, EnhLament, EnhLucky },
            SkadiUltraRole.DPS => new[] { EnhVainglory, EnhLament, EnhPenitence, EnhLucky },
            _ => new[] { EnhPenitence, basePattern }
        };

        return new UltraEnhanceSpec(basePattern, weaponProcs, helmPatterns, capePatterns);
    }

    public static UltraGearPlan PlanUltraGear(
        IReadOnlyList<UltraInventoryItemSnapshot> items,
        UltraEnhanceSpec spec,
        bool allowAutoEnhance)
    {
        if (items is null || items.Count == 0)
            return new UltraGearPlan(null, null, null, false, null, false, null, false);

        string[] weaponBoosts = GetBoostList("Weapon");
        string[] armorBoosts = GetBoostList("Armor");
        string[] petBoosts = GetBoostList("Pet");

        string? armorToEquip = PickBestBoostForSlot(items, "Armor", armorBoosts);
        string? petToEquip = PickBestBoostForSlot(items, "Pet", petBoosts);

        List<UltraInventoryItemSnapshot> weapons = items
            .Where(i => !string.IsNullOrWhiteSpace(i.Name) && IsWeaponSlot(i.Slot))
            .ToList();

        string? weaponToEquip = null;
        bool shouldEnhanceWeapon = false;
        if (weapons.Count > 0)
        {
            UltraInventoryItemSnapshot? tier1BoostAndEnh = FindBestWeaponByProcs(
                weapons.Where(w => IsInList(w.Name, weaponBoosts)),
                spec.PreferredWeaponProcs,
                weaponBoosts);
            if (tier1BoostAndEnh is not null)
            {
                weaponToEquip = tier1BoostAndEnh.Equipped ? null : tier1BoostAndEnh.Name;
            }
            else
            {
                UltraInventoryItemSnapshot? tier2EnhOnly = FindBestWeaponByProcs(weapons, spec.PreferredWeaponProcs, weaponBoosts);
                if (tier2EnhOnly is not null)
                {
                    weaponToEquip = tier2EnhOnly.Equipped ? null : tier2EnhOnly.Name;
                }
                else
                {
                    string? tier3BoostOnly = PickBestBoostForSlot(weapons, "Weapon", weaponBoosts, out bool boostAlreadyEquipped);
                    if (tier3BoostOnly is not null || boostAlreadyEquipped)
                    {
                        weaponToEquip = tier3BoostOnly;
                        shouldEnhanceWeapon = false;
                    }
                    else
                    {
                        shouldEnhanceWeapon = allowAutoEnhance && weapons.Any(w => w.Equipped);
                    }
                }
            }
        }

        var (helmToEquip, shouldEnhanceHelm) = PlanPatternSlot(items, "Helm", spec.PreferredHelmPatterns, allowAutoEnhance);

        var (capeToEquip, shouldEnhanceCape) = PlanPatternSlot(items, "Cape", spec.PreferredCapePatterns, allowAutoEnhance);

        return new UltraGearPlan(
            ArmorToEquip: armorToEquip,
            PetToEquip: petToEquip,
            WeaponToEquip: weaponToEquip,
            ShouldEnhanceWeapon: shouldEnhanceWeapon,
            HelmToEquip: helmToEquip,
            ShouldEnhanceHelm: shouldEnhanceHelm,
            CapeToEquip: capeToEquip,
            ShouldEnhanceCape: shouldEnhanceCape);
    }

    private static (string? ItemToEquip, bool ShouldEnhance) PlanPatternSlot(
        IReadOnlyList<UltraInventoryItemSnapshot> items,
        string slotName,
        int[] preferredPatterns,
        bool allowAutoEnhance)
    {
        List<UltraInventoryItemSnapshot> slotItems = items
            .Where(i => !string.IsNullOrWhiteSpace(i.Name) && string.Equals(i.Slot, slotName, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (slotItems.Count == 0)
            return (null, false);

        foreach (int patternId in preferredPatterns)
        {
            UltraInventoryItemSnapshot? equippedMatch = slotItems.FirstOrDefault(i => i.Equipped && i.EnhancementPatternId == patternId);
            if (equippedMatch is not null)
                return (null, false);

            UltraInventoryItemSnapshot? bagMatch = slotItems
                .Where(i => i.EnhancementPatternId == patternId)
                .OrderByDescending(i => i.EnhancementLevel)
                .FirstOrDefault();
            if (bagMatch is not null)
                return (bagMatch.Name, false);
        }

        return (null, allowAutoEnhance && slotItems.Any(i => i.Equipped));
    }

    private static UltraInventoryItemSnapshot? FindBestWeaponByProcs(
        IEnumerable<UltraInventoryItemSnapshot> candidates,
        int[] preferredProcs,
        string[] weaponBoostPriority)
    {
        List<UltraInventoryItemSnapshot> list = candidates.ToList();
        if (list.Count == 0)
            return null;

        foreach (int procId in preferredProcs)
        {
            var matches = list.Where(w => w.ProcId == procId).ToList();
            if (matches.Count == 0)
                continue;

            return matches
                .OrderBy(w => GetBoostRank(w.Name, weaponBoostPriority))
                .ThenByDescending(w => w.Equipped ? 1 : 0)
                .ThenByDescending(w => w.EnhancementLevel)
                .First();
        }
        return null;
    }

    private static string? PickBestBoostForSlot(
        IEnumerable<UltraInventoryItemSnapshot> items,
        string slotName,
        string[] boostCandidates)
    {
        return PickBestBoostForSlot(items, slotName, boostCandidates, out _);
    }

    private static string? PickBestBoostForSlot(
        IEnumerable<UltraInventoryItemSnapshot> items,
        string slotName,
        string[] boostCandidates,
        out bool alreadyEquipped)
    {
        alreadyEquipped = false;
        List<UltraInventoryItemSnapshot> list = items.ToList();
        foreach (string candidate in boostCandidates)
        {
            UltraInventoryItemSnapshot? match = list.FirstOrDefault(i =>
                !string.IsNullOrWhiteSpace(i.Name) &&
                string.Equals(i.Name.Trim(), candidate, StringComparison.OrdinalIgnoreCase) &&
                (slotName == "Weapon" ? IsWeaponSlot(i.Slot) : string.Equals(i.Slot, slotName, StringComparison.OrdinalIgnoreCase)));
            if (match is not null)
            {
                if (match.Equipped)
                {
                    alreadyEquipped = true;
                    return null;
                }
                return match.Name;
            }
        }
        return null;
    }

    private static string[] GetBoostList(string slot)
    {
        foreach (var entry in SkadiLoadoutHelper.BoostGearCatalog)
        {
            if (string.Equals(entry.Slot, slot, StringComparison.OrdinalIgnoreCase))
                return entry.Candidates;
        }
        return Array.Empty<string>();
    }

    private static bool IsInList(string name, string[] list)
    {
        string trimmed = name.Trim();
        foreach (string entry in list)
        {
            if (string.Equals(trimmed, entry, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static int GetBoostRank(string name, string[] boostPriority)
    {
        string trimmed = name.Trim();
        for (int i = 0; i < boostPriority.Length; i++)
        {
            if (string.Equals(trimmed, boostPriority[i], StringComparison.OrdinalIgnoreCase))
                return i;
        }
        return int.MaxValue;
    }

    private static bool IsWeaponSlot(string slot)
    {
        if (string.IsNullOrWhiteSpace(slot))
            return false;
        return slot.Trim().ToLowerInvariant() is
            "weapon" or "sword" or "axe" or "dagger" or "gun" or "bow" or "mace" or
            "polearm" or "staff" or "wand" or "whip" or "handgun" or "rifle" or "gauntlet";
    }

    public static Task PrepareUltraGearAsync(
        IScriptInterface bot,
        SkadiUltraBoss boss,
        SkadiUltraRole role,
        string? className,
        bool allowAutoEnhance,
        Action<string> log,
        CancellationToken ct)
    {
        return PrepareUltraLoadoutAndPotionsAsync(
            bot, boss, role, className,
            allowAutoEnhance: allowAutoEnhance,
            goldThreshold: DefaultAutoSpendGoldThreshold,
            allowPopup: false,
            batchKey: string.Empty,
            expectedSquadSize: 4,
            bossDisplayName: boss.ToString(),
            log: log,
            ct: ct);
    }

    public static async Task PrepareUltraLoadoutAndPotionsAsync(
        IScriptInterface bot,
        SkadiUltraBoss boss,
        SkadiUltraRole role,
        string? className,
        bool allowAutoEnhance,
        int goldThreshold,
        bool allowPopup,
        string batchKey,
        int expectedSquadSize,
        string bossDisplayName,
        Action<string> log,
        CancellationToken ct)
    {
        try
        {
            if (bot.Player.InCombat || bot.Inventory.Items is not { Count: > 0 })
                return;

            int effectiveGoldThreshold = goldThreshold > 0 ? goldThreshold : DefaultAutoSpendGoldThreshold;
            UltraEnhanceSpec spec = ResolveSpec(boss, role, className);
            UltraPotionSpec potionSpec = SkadiUltraPotionService.ResolveSpec(role, className);

            List<UltraInventoryItemSnapshot> snapshots = BuildSnapshots(bot);
            string? bagWarning = null;

            bagWarning = await ScanBankAndWithdrawBestGearAsync(bot, spec, snapshots, log, ct).ConfigureAwait(false);
            snapshots = BuildSnapshots(bot);

            var (potionProposals, potionBagWarning) = await SkadiUltraPotionService
                .ScanAndWithdrawPotionsAsync(bot, potionSpec, log, ct)
                .ConfigureAwait(false);
            bagWarning ??= potionBagWarning;

            UltraGearPlan plan = PlanUltraGear(snapshots, spec, allowAutoEnhance);
            if (boss == SkadiUltraBoss.UltraDage && allowAutoEnhance &&
                !snapshots.Any(i => IsWeaponSlot(i.Slot) && spec.PreferredWeaponProcs.Contains(i.ProcId)))
            {
                plan = plan with { ShouldEnhanceWeapon = true };
            }

            await EquipIfNeededAsync(bot, plan.ArmorToEquip, "Armor (Boost)", log, ct).ConfigureAwait(false);
            await EquipIfNeededAsync(bot, plan.PetToEquip, "Pet (Boost)", log, ct).ConfigureAwait(false);
            await EquipIfNeededAsync(bot, plan.WeaponToEquip, "Weapon", log, ct).ConfigureAwait(false);
            await EquipIfNeededAsync(bot, plan.HelmToEquip, "Helm", log, ct).ConfigureAwait(false);
            await EquipIfNeededAsync(bot, plan.CapeToEquip, "Cape", log, ct).ConfigureAwait(false);

            if (allowAutoEnhance && bot.Player.Gold >= MinGoldForAutoEnhance)
            {
                using CancellationTokenSource stdCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                stdCts.CancelAfter(EnhanceTimeoutMs);
                await ApplyNormalAndAweAutoEnhanceAsync(bot, plan, spec, boss, log, stdCts.Token).ConfigureAwait(false);
            }
            else if (allowAutoEnhance && (plan.ShouldEnhanceWeapon || plan.ShouldEnhanceHelm || plan.ShouldEnhanceCape))
            {
                log($"[SKADI:Gear] Skipping Auto-Enhance (Gold={bot.Player.Gold:N0} < {MinGoldForAutoEnhance:N0}); using currently equipped enhancements.");
            }

            int currentGold = bot.Player.Gold;
            if (currentGold <= effectiveGoldThreshold)
            {
                if (plan.ShouldEnhanceWeapon || plan.ShouldEnhanceHelm || plan.ShouldEnhanceCape || potionProposals.Count > 0)
                {
                    log($"[SKADI:Prep] Gold={currentGold:N0} <= {effectiveGoldThreshold:N0} — skipping Forge & Gold Potion purchase (Normal/Awe ready).");
                }
                return;
            }

            List<UltraForgeSlotProposal> forgeProposals = new();
            if (allowAutoEnhance && (plan.ShouldEnhanceWeapon || plan.ShouldEnhanceHelm || plan.ShouldEnhanceCape))
            {
                forgeProposals = await ProbeUnlockedForgeProposalsAsync(bot, plan, spec, log, ct).ConfigureAwait(false);
            }

            if (forgeProposals.Count == 0 && potionProposals.Count == 0)
                return;

            if (!allowPopup || string.IsNullOrWhiteSpace(batchKey) || !SkadiUltraPrepCoordinator.IsUiAlive())
            {
                log($"[SKADI:Prep] Pending Forge({forgeProposals.Count})/Potion({potionProposals.Count}) proposals skipped (headless/no-popup mode).");
                return;
            }

            var request = new UltraPrepAccountRequest
            {
                BatchKey = batchKey,
                Username = bot.Player.Username ?? "Unknown",
                Role = role.ToString(),
                BossName = bossDisplayName,
                Gold = currentGold,
                ExpectedSquadSize = Math.Max(1, expectedSquadSize),
                ForgeProposals = forgeProposals,
                PotionProposals = potionProposals,
                WarningMessage = bagWarning
            };

            log($"[SKADI:Prep] Requesting Squad confirmation (Forge={forgeProposals.Count}, Potions={potionProposals.Count}, Gold={currentGold:N0})...");
            UltraPrepDecision decision = await SkadiUltraPrepCoordinator
                .RequestAndWaitForDecisionAsync(request, ct: ct)
                .ConfigureAwait(false);

            if (decision.ApproveForge && forgeProposals.Count > 0)
            {
                using CancellationTokenSource forgeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                forgeCts.CancelAfter(EnhanceTimeoutMs);
                await ApplyApprovedForgeProposalsAsync(bot, forgeProposals, log, forgeCts.Token).ConfigureAwait(false);
            }
            else if (forgeProposals.Count > 0)
            {
                log("[SKADI:Prep] User declined Forge Auto-Enhance — keeping Normal/Awe gear.");
            }

            if (decision.ApprovePotions && potionProposals.Count > 0)
            {
                await SkadiUltraPotionService
                    .BuyApprovedPotionsWithGoldAsync(bot, potionProposals, log, ct)
                    .ConfigureAwait(false);
            }
            else if (potionProposals.Count > 0)
            {
                log("[SKADI:Prep] User declined Gold Potion purchase — proceeding to boss.");
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            log("[SKADI:Gear] Ultra prep timed out — proceeding to boss with current gear.");
        }
        catch (Exception ex)
        {
            log($"[SKADI:Gear] Gear prep warning (non-fatal): {ex.Message}");
        }
    }

    private static List<UltraInventoryItemSnapshot> BuildSnapshots(IScriptInterface bot)
    {
        if (bot.Inventory.Items is not { Count: > 0 } invItems)
            return new List<UltraInventoryItemSnapshot>();

        return invItems
            .Where(i => i.Category != ItemCategory.Class && !string.IsNullOrWhiteSpace(i.Name))
            .Select(i => new UltraInventoryItemSnapshot(
                i.ID,
                i.Name,
                i.Category.ToString(),
                i.Equipped,
                i.EnhancementPatternID,
                i.ProcID,
                i.EnhancementLevel))
            .ToList();
    }

    private static async Task<string?> ScanBankAndWithdrawBestGearAsync(
        IScriptInterface bot,
        UltraEnhanceSpec spec,
        List<UltraInventoryItemSnapshot> snapshots,
        Action<string> log,
        CancellationToken ct)
    {
        string? warning = null;
        bool needWeapon = spec.PreferredWeaponProcs.Length > 0 &&
            !snapshots.Any(i => IsWeaponSlot(i.Slot) && i.ProcId == spec.PreferredWeaponProcs[0]);
        bool needHelm = spec.PreferredHelmPatterns.Length > 0 &&
            !snapshots.Any(i => string.Equals(i.Slot, "Helm", StringComparison.OrdinalIgnoreCase) &&
                                i.EnhancementPatternId == spec.PreferredHelmPatterns[0]);
        bool needCape = spec.PreferredCapePatterns.Length > 0 &&
            !snapshots.Any(i => string.Equals(i.Slot, "Cape", StringComparison.OrdinalIgnoreCase) &&
                                i.EnhancementPatternId == spec.PreferredCapePatterns[0]);

        if (!needWeapon && !needHelm && !needCape)
            return null;

        try
        {
            bot.Bank.Open();
            await Task.Delay(450, ct).ConfigureAwait(false);
            if (bot.Bank.Items is not { Count: > 0 } bankItems)
                return null;

            if (needWeapon)
            {
                string[] weaponBoosts = GetBoostList("Weapon");
                var bankWeapon = bankItems
                    .Where(i => !string.IsNullOrWhiteSpace(i.Name) &&
                                IsWeaponSlot(i.Category.ToString()) &&
                                spec.PreferredWeaponProcs.Contains(i.ProcID))
                    .OrderBy(i => Array.IndexOf(spec.PreferredWeaponProcs, i.ProcID))
                    .ThenBy(i => GetBoostRank(i.Name, weaponBoosts))
                    .ThenByDescending(i => i.EnhancementLevel)
                    .FirstOrDefault();

                if (bankWeapon is not null)
                {
                    var w = await SkadiBankHelper.TryWithdrawFromBankAsync(bot, bankWeapon.Name, log, ct, openBankFirst: false).ConfigureAwait(false);
                    if (w.Withdrew)
                        log($"[SKADI:Gear] Withdrew Weapon '{bankWeapon.Name}' ({DescribeEnhancement(bankWeapon.EnhancementPatternID, bankWeapon.ProcID)}) from Bank (0 Gold).");
                    else if (w.InventoryFull)
                        warning ??= $"Inventory full — could not withdraw Weapon '{bankWeapon.Name}' from Bank.";
                }
            }

            if (needHelm)
            {
                var bankHelm = bankItems
                    .Where(i => !string.IsNullOrWhiteSpace(i.Name) &&
                                i.Category == ItemCategory.Helm &&
                                spec.PreferredHelmPatterns.Contains(i.EnhancementPatternID))
                    .OrderBy(i => Array.IndexOf(spec.PreferredHelmPatterns, i.EnhancementPatternID))
                    .ThenByDescending(i => i.EnhancementLevel)
                    .FirstOrDefault();

                if (bankHelm is not null)
                {
                    var h = await SkadiBankHelper.TryWithdrawFromBankAsync(bot, bankHelm.Name, log, ct, openBankFirst: false).ConfigureAwait(false);
                    if (h.Withdrew)
                        log($"[SKADI:Gear] Withdrew Helm '{bankHelm.Name}' ({DescribeEnhancement(bankHelm.EnhancementPatternID, 0)}) from Bank (0 Gold).");
                    else if (h.InventoryFull)
                        warning ??= $"Inventory full — could not withdraw Helm '{bankHelm.Name}' from Bank.";
                }
            }

            if (needCape)
            {
                var bankCape = bankItems
                    .Where(i => !string.IsNullOrWhiteSpace(i.Name) &&
                                i.Category == ItemCategory.Cape &&
                                spec.PreferredCapePatterns.Contains(i.EnhancementPatternID))
                    .OrderBy(i => Array.IndexOf(spec.PreferredCapePatterns, i.EnhancementPatternID))
                    .ThenByDescending(i => i.EnhancementLevel)
                    .FirstOrDefault();

                if (bankCape is not null)
                {
                    var c = await SkadiBankHelper.TryWithdrawFromBankAsync(bot, bankCape.Name, log, ct, openBankFirst: false).ConfigureAwait(false);
                    if (c.Withdrew)
                        log($"[SKADI:Gear] Withdrew Cape '{bankCape.Name}' ({DescribeEnhancement(bankCape.EnhancementPatternID, 0)}) from Bank (0 Gold).");
                    else if (c.InventoryFull)
                        warning ??= $"Inventory full — could not withdraw Cape '{bankCape.Name}' from Bank.";
                }
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { }

        return warning;
    }

    private static async Task ApplyNormalAndAweAutoEnhanceAsync(
        IScriptInterface bot,
        UltraGearPlan plan,
        UltraEnhanceSpec spec,
        SkadiUltraBoss boss,
        Action<string> log,
        CancellationToken ct)
    {
        int playerLevel = Math.Max(1, bot.Player.Level);

        if (plan.ShouldEnhanceWeapon)
        {
            InventoryItem? eqWeapon = bot.Inventory.Items?.FirstOrDefault(i => i.Equipped && IsWeaponSlot(i.Category.ToString()));
            if (eqWeapon is not null)
            {
                bool hasForge = IsForgeEnhancement(eqWeapon.EnhancementPatternID, eqWeapon.ProcID);
                bool mustOverrideForDage = boss == SkadiUltraBoss.UltraDage && !spec.PreferredWeaponProcs.Contains(eqWeapon.ProcID);
                if (!hasForge || mustOverrideForDage)
                {
                    bool appliedAwe = false;
                    int aweShop = spec.BasePatternId == EnhWizard ? ShopAweWizard : ShopAweLucky;
                    foreach (int procId in spec.PreferredWeaponProcs.Where(p => p is >= 2 and <= 6))
                    {
                        if (ProcKeywords.TryGetValue(procId, out string? keyword) &&
                            await TryApplyFromShopAsync(bot, eqWeapon, aweShop, keyword, playerLevel, log, ct).ConfigureAwait(false))
                        {
                            appliedAwe = true;
                            break;
                        }
                    }

                    if (!appliedAwe && !hasForge)
                    {
                        int stdShop = ResolveStandardShopId(spec.BasePatternId, playerLevel);
                        string stdKeyword = spec.BasePatternId == EnhWizard ? "Wizard" : "Lucky";
                        await TryApplyFromShopAsync(bot, eqWeapon, stdShop, stdKeyword, playerLevel, log, ct).ConfigureAwait(false);
                    }
                }
            }
        }

        if (plan.ShouldEnhanceHelm)
        {
            InventoryItem? eqHelm = bot.Inventory.Items?.FirstOrDefault(i => i.Equipped && i.Category == ItemCategory.Helm);
            if (eqHelm is not null && !IsForgeEnhancement(eqHelm.EnhancementPatternID, 0))
            {
                int stdShop = ResolveStandardShopId(spec.BasePatternId, playerLevel);
                string stdKeyword = spec.BasePatternId == EnhWizard ? "Wizard" : "Lucky";
                await TryApplyFromShopAsync(bot, eqHelm, stdShop, stdKeyword, playerLevel, log, ct).ConfigureAwait(false);
            }
        }

        if (plan.ShouldEnhanceCape)
        {
            InventoryItem? eqCape = bot.Inventory.Items?.FirstOrDefault(i => i.Equipped && i.Category == ItemCategory.Cape);
            if (eqCape is not null && !IsForgeEnhancement(eqCape.EnhancementPatternID, 0))
            {
                int stdShop = ResolveStandardShopId(spec.BasePatternId, playerLevel);
                string stdKeyword = spec.BasePatternId == EnhWizard ? "Wizard" : "Lucky";
                await TryApplyFromShopAsync(bot, eqCape, stdShop, stdKeyword, playerLevel, log, ct).ConfigureAwait(false);
            }
        }
    }

    private static async Task<List<UltraForgeSlotProposal>> ProbeUnlockedForgeProposalsAsync(
        IScriptInterface bot,
        UltraGearPlan plan,
        UltraEnhanceSpec spec,
        Action<string> log,
        CancellationToken ct)
    {
        var proposals = new List<UltraForgeSlotProposal>();
        int playerLevel = Math.Max(1, bot.Player.Level);
        bool isMember = bot.Player.IsMember;

        bool wantsForgeWeapon = plan.ShouldEnhanceWeapon && spec.PreferredWeaponProcs.Any(p => p >= 7);
        bool wantsForgeHelm = plan.ShouldEnhanceHelm && spec.PreferredHelmPatterns.Any(p => p >= 10);
        bool wantsForgeCape = plan.ShouldEnhanceCape && spec.PreferredCapePatterns.Any(p => p >= 10);

        if (!wantsForgeWeapon && !wantsForgeHelm && !wantsForgeCape)
            return proposals;

        if (!await EnsureForgeMapIfRequiredAsync(bot, ShopForgeWeapon, log, ct).ConfigureAwait(false))
            return proposals;

        if (wantsForgeWeapon)
        {
            InventoryItem? eqWeapon = bot.Inventory.Items?.FirstOrDefault(i => i.Equipped && IsWeaponSlot(i.Category.ToString()));
            if (eqWeapon is not null)
            {
                UltraForgeSlotProposal? p = await ProbeSingleForgeSlotAsync(
                    bot, "Weapon", eqWeapon, ShopForgeWeapon,
                    spec.PreferredWeaponProcs.Where(x => x >= 7).ToArray(),
                    isWeaponProc: true, playerLevel, isMember, ct).ConfigureAwait(false);
                if (p is not null)
                    proposals.Add(p);
            }
        }

        if (wantsForgeHelm)
        {
            InventoryItem? eqHelm = bot.Inventory.Items?.FirstOrDefault(i => i.Equipped && i.Category == ItemCategory.Helm);
            if (eqHelm is not null)
            {
                UltraForgeSlotProposal? p = await ProbeSingleForgeSlotAsync(
                    bot, "Helm", eqHelm, ShopForgeHelm,
                    spec.PreferredHelmPatterns.Where(x => x >= 10).ToArray(),
                    isWeaponProc: false, playerLevel, isMember, ct).ConfigureAwait(false);
                if (p is not null)
                    proposals.Add(p);
            }
        }

        if (wantsForgeCape)
        {
            InventoryItem? eqCape = bot.Inventory.Items?.FirstOrDefault(i => i.Equipped && i.Category == ItemCategory.Cape);
            if (eqCape is not null)
            {
                UltraForgeSlotProposal? p = await ProbeSingleForgeSlotAsync(
                    bot, "Cape", eqCape, ShopForgeCape,
                    spec.PreferredCapePatterns.Where(x => x >= 10).ToArray(),
                    isWeaponProc: false, playerLevel, isMember, ct).ConfigureAwait(false);
                if (p is not null)
                    proposals.Add(p);
            }
        }

        return proposals;
    }

    private static async Task<UltraForgeSlotProposal?> ProbeSingleForgeSlotAsync(
        IScriptInterface bot,
        string slotLabel,
        InventoryItem equippedItem,
        int shopId,
        int[] preferredIds,
        bool isWeaponProc,
        int playerLevel,
        bool isMember,
        CancellationToken ct)
    {
        try
        {
            bot.Shops.Load(shopId);
            await Task.Delay(600, ct).ConfigureAwait(false);
            List<ShopItem>? shopItems = bot.Shops.Items;
            if (shopItems is null || shopItems.Count == 0)
                return null;

            foreach (int targetId in preferredIds)
            {
                string? keyword = isWeaponProc
                    ? (ProcKeywords.TryGetValue(targetId, out string? pk) ? pk : null)
                    : (PatternKeywords.TryGetValue(targetId, out string? patk) ? patk : null);
                if (string.IsNullOrWhiteSpace(keyword))
                    continue;

                ShopItem? match = shopItems
                    .Where(s => s.Category == ItemCategory.Enhancement
                                && s.Level <= playerLevel
                                && (!s.Upgrade || isMember)
                                && IsSafeGoldOnlyShopItem(s, bot.Player.Gold)
                                && !string.IsNullOrWhiteSpace(s.Name)
                                && s.Name.Contains(keyword, StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(s => s.Level)
                    .ThenByDescending(s => s.Upgrade ? 1 : 0)
                    .FirstOrDefault();

                if (match is null)
                    continue;

                if ((isWeaponProc && equippedItem.ProcID == targetId) ||
                    (!isWeaponProc && equippedItem.EnhancementPatternID == targetId))
                    return null;

                return new UltraForgeSlotProposal(
                    Slot: slotLabel,
                    CurrentItemName: equippedItem.Name,
                    CurrentEnhanceLabel: DescribeEnhancement(equippedItem.EnhancementPatternID, equippedItem.ProcID),
                    TargetEnhanceName: keyword,
                    TargetShopId: shopId,
                    TargetPatternOrProcId: targetId,
                    OverwritesExistingForge: IsForgeEnhancement(equippedItem.EnhancementPatternID, equippedItem.ProcID),
                    EstimatedGoldCost: Math.Max(0, match.Cost));
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { }

        return null;
    }

    private static async Task ApplyApprovedForgeProposalsAsync(
        IScriptInterface bot,
        IReadOnlyList<UltraForgeSlotProposal> proposals,
        Action<string> log,
        CancellationToken ct)
    {
        int playerLevel = Math.Max(1, bot.Player.Level);
        foreach (UltraForgeSlotProposal proposal in proposals)
        {
            if (ct.IsCancellationRequested || bot.Player.InCombat)
                break;

            InventoryItem? targetItem = proposal.Slot switch
            {
                "Weapon" => bot.Inventory.Items?.FirstOrDefault(i => i.Equipped && IsWeaponSlot(i.Category.ToString())),
                "Helm" => bot.Inventory.Items?.FirstOrDefault(i => i.Equipped && i.Category == ItemCategory.Helm),
                "Cape" => bot.Inventory.Items?.FirstOrDefault(i => i.Equipped && i.Category == ItemCategory.Cape),
                _ => null
            };

            if (targetItem is null)
                continue;

            int expectedPattern = proposal.Slot == "Weapon" ? 0 : proposal.TargetPatternOrProcId;
            await TryApplyFromShopAsync(
                bot, targetItem, proposal.TargetShopId, proposal.TargetEnhanceName,
                playerLevel, log, ct, expectedPatternId: expectedPattern).ConfigureAwait(false);
        }
    }

    private static async Task EquipIfNeededAsync(
        IScriptInterface bot,
        string? itemName,
        string slotLabel,
        Action<string> log,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(itemName) || bot.Player.InCombat)
            return;

        try
        {
            bot.Inventory.EquipItem(itemName);
            log($"[SKADI:Gear] Swapped {slotLabel} -> '{itemName}' (from inventory, 0 Gold).");
            await Task.Delay(550, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch { }
    }

    internal static bool IsForgeShop(int shopId)
        => shopId is ShopForgeWeapon or ShopForgeCape or ShopForgeHelm;

    private static async Task<bool> EnsureForgeMapIfRequiredAsync(
        IScriptInterface bot,
        int shopId,
        Action<string> log,
        CancellationToken ct)
    {
        if (!IsForgeShop(shopId))
            return true;

        if (string.Equals(bot.Map.Name, "forge", StringComparison.OrdinalIgnoreCase))
            return true;

        try
        {
            int roomNum = 90000 + (Math.Abs(Environment.ProcessId) % 9000);
            int roomId = bot.Map.RoomID > 0 ? bot.Map.RoomID : 1;
            log($"[SKADI:Gear] Moving to /forge-{roomNum} before opening Forge shop {shopId}...");
            bot.Send.Packet($"%xt%zm%cmd%{roomId}%tfer%{bot.Player.Username}%forge-{roomNum}%");

            DateTimeOffset deadline = DateTimeOffset.UtcNow.AddMilliseconds(3500);
            while (DateTimeOffset.UtcNow < deadline && !ct.IsCancellationRequested)
            {
                await Task.Delay(250, ct).ConfigureAwait(false);
                if (string.Equals(bot.Map.Name, "forge", StringComparison.OrdinalIgnoreCase))
                {
                    await Task.Delay(350, ct).ConfigureAwait(false);
                    return true;
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch { }

        log($"[SKADI:Gear] Could not reach /forge in time — skipping Forge shop {shopId} to avoid server kick.");
        return false;
    }

    private static async Task<bool> TryApplyFromShopAsync(
        IScriptInterface bot,
        InventoryItem item,
        int shopId,
        string enhanceKeyword,
        int playerLevel,
        Action<string> log,
        CancellationToken ct,
        int expectedPatternId = 0)
    {
        if (bot.Player.InCombat)
            return false;

        if (expectedPatternId > 0 && item.EnhancementPatternID == expectedPatternId)
            return true;

        if (!await EnsureForgeMapIfRequiredAsync(bot, shopId, log, ct).ConfigureAwait(false))
            return false;

        try
        {
            bot.Shops.Load(shopId);
            await Task.Delay(650, ct).ConfigureAwait(false);

            List<ShopItem>? shopItems = bot.Shops.Items;
            if (shopItems is null || shopItems.Count == 0)
            {
                log($"[SKADI:Gear] Shop {shopId} returned no items while searching '{enhanceKeyword}'.");
                return false;
            }

            bool isMember = bot.Player.IsMember;
            ShopItem? best = shopItems
                .Where(s => s.Category == ItemCategory.Enhancement
                            && s.Level <= playerLevel
                            && (!s.Upgrade || isMember)
                            && IsSafeGoldOnlyShopItem(s, bot.Player.Gold)
                            && !string.IsNullOrWhiteSpace(s.Name)
                            && s.Name.Contains(enhanceKeyword, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(s => s.Level)
                .ThenByDescending(s => s.Upgrade ? 1 : 0)
                .FirstOrDefault();

            if (best is null)
            {
                log($"[SKADI:Gear] '{enhanceKeyword}' not available in shop {shopId} (locked/not unlocked or Lv>{playerLevel}).");
                return false;
            }

            int beforePattern = item.EnhancementPatternID;
            int beforeProc = item.ProcID;
            int beforeLvl = item.EnhancementLevel;

            int roomId = bot.Map.RoomID > 0 ? bot.Map.RoomID : 1;
            bot.Send.Packet($"%xt%zm%enhanceItemShop%{roomId}%{item.ID}%{best.ID}%{shopId}%");

            for (int poll = 0; poll < 12; poll++)
            {
                await Task.Delay(150, ct).ConfigureAwait(false);
                InventoryItem? refreshed = bot.Inventory.Items?.FirstOrDefault(i => i.ID == item.ID && i.CharItemID == item.CharItemID)
                    ?? bot.Inventory.Items?.FirstOrDefault(i => i.ID == item.ID);
                if (refreshed is not null &&
                    ((expectedPatternId > 0 && refreshed.EnhancementPatternID == expectedPatternId) ||
                     refreshed.EnhancementPatternID != beforePattern ||
                     refreshed.ProcID != beforeProc ||
                     refreshed.EnhancementLevel != beforeLvl))
                {
                    log($"[SKADI:Gear] Auto-Enhanced '{item.Name}' -> {best.Name} (Lv {best.Level}).");
                    return true;
                }
            }

            log($"[SKADI:Gear] Server did not confirm '{best.Name}' on '{item.Name}' within 1.8s (pattern stayed {beforePattern}).");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch { }

        return false;
    }

    private static int ResolveStandardShopId(int basePatternId, int playerLevel)
    {
        if (basePatternId == EnhWizard)
            return playerLevel >= 50 ? ShopWizardHigh : ShopWizardLow;
        return playerLevel >= 50 ? ShopLuckyHigh : ShopLuckyLow;
    }
}
#endif
