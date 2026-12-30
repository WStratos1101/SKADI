// © 2026 Wstratos & Nguyen Gia Bao. All rights reserved.
#if !IS_WINDOWS
using Skua.Core.Interfaces;
using Skua.Core.Models.Items;
using System;
using System.Collections.Generic;
using System.Linq;

namespace MacSkua.Skadi.Services;

public static class SkadiLoadoutHelper
{
    public const int BossMaxHpThreshold = 60_000;

    private static readonly string[] SoloClassPriority =
    [
        "Chrono ShadowSlayer",
        "Chrono ShadowHunter",
        "Void Highlord",
        "Chaos Avenger",
        "Verus DoomKnight",
        "ArchPaladin",
        "Dragon of Time",
        "Legion Revenant",
        "LightCaster",
        "Arcana Invoker",
        "ArchMage",
        "Yami no Ronin"
    ];

    private static readonly string[] FarmClassPriority =
    [
        "ArchMage",
        "Legion Revenant",
        "Arcana Invoker",
        "Dragon of Time",
        "NeChronomancer",
        "Master Ranger",
        "Blaze Binder",
        "Vampire Lord",
        "Shaman",
        "Eternal Inversionist"
    ];

    private static readonly (string Slot, string[] Candidates)[] BoostGearBySlot =
    [
        ("Weapon", new[]
        {
            "Necrotic Sword of Doom",
            "Necrotic Sword of the Abyss",
            "Necrotic Blade of the Underworld",
            "Hollowborn Sword of Doom",
            "Dual Necrotic Swords of Doom",
            "Exalted Apotheosis",
            "Sin of the Abyss",
            "Empowered Overfiend Blade",
            "Burning Blade of Abezeth",
            "Burning Blade"
        }),
        ("Armor", new[]
        {
            "Radiant Goddess of War",
            "Archfiend DeathLord",
            "Archfiend DoomLord",
            "Infernal Flame Pyromancer",
            "Awescended",
            "Armor of Awe"
        }),
        ("Helm", new[]
        {
            "Head of the Legion Beast",
            "Awescended Omni Cowl",
            "Helm of Awe"
        }),
        ("Cape", new[]
        {
            "Awescended Omni Wings",
            "Cape of Awe",
            "Archfiend DoomLord Cape"
        }),
        ("Pet", new[]
        {
            "Polly Roger"
        })
    ];

    internal static IReadOnlyList<(string Slot, string[] Candidates)> BoostGearCatalog => BoostGearBySlot;

    private static bool SlotMatches(string expectedSlot, string itemSlot)
    {
        if (string.IsNullOrWhiteSpace(itemSlot))
            return true;
        if (string.Equals(expectedSlot, itemSlot, StringComparison.OrdinalIgnoreCase))
            return true;
        if (string.Equals(expectedSlot, "Weapon", StringComparison.OrdinalIgnoreCase))
        {
            return itemSlot.Trim().ToLowerInvariant() is
                "sword" or "axe" or "dagger" or "gun" or "bow" or "mace" or
                "polearm" or "staff" or "wand" or "whip" or "handgun" or "rifle" or "gauntlet";
        }
        return false;
    }

    public static string? PickBestClassFromOwned(IEnumerable<string> ownedClassNames, bool isBossPresent)
    {
        HashSet<string> owned = new(
            ownedClassNames.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()),
            StringComparer.OrdinalIgnoreCase);
        if (owned.Count == 0)
            return null;

        string[] priority = isBossPresent ? SoloClassPriority : FarmClassPriority;
        foreach (string candidate in priority)
        {
            if (owned.Contains(candidate))
                return candidate;
        }
        return null;
    }

    public static List<string> PickBoostUpgradesFromOwned(
        IEnumerable<(string Name, string Slot, bool Equipped)> ownedItems)
    {
        List<(string Name, string Slot, bool Equipped)> list = ownedItems.ToList();
        List<string> toEquip = new();
        HashSet<string> added = new(StringComparer.OrdinalIgnoreCase);

        foreach (var (slot, candidates) in BoostGearBySlot)
        {
            foreach (string candidate in candidates)
            {
                var match = list.FirstOrDefault(i =>
                    !string.IsNullOrWhiteSpace(i.Name) &&
                    string.Equals(i.Name.Trim(), candidate, StringComparison.OrdinalIgnoreCase) &&
                    SlotMatches(slot, i.Slot));
                if (!string.IsNullOrWhiteSpace(match.Name))
                {
                    if (!match.Equipped && added.Add(match.Name.Trim()))
                        toEquip.Add(match.Name);
                    break; // Best owned item for this slot already found
                }
            }
        }
        return toEquip;
    }

    public static string? ResolveBestOwnedClass(IScriptInterface bot, bool isBossPresent)
    {
        try
        {
            List<string> owned = new();
            if (bot.Inventory.Items is { Count: > 0 } invItems)
            {
                foreach (InventoryItem item in invItems)
                {
                    if (item.Category == ItemCategory.Class && !string.IsNullOrWhiteSpace(item.Name))
                        owned.Add(item.Name);
                }
            }
            string? fromInv = PickBestClassFromOwned(owned, isBossPresent);
            if (!string.IsNullOrWhiteSpace(fromInv))
                return fromInv;

            if (bot.Bank.Items is { Count: > 0 } bankItems)
            {
                foreach (InventoryItem item in bankItems)
                {
                    if (item.Category == ItemCategory.Class && !string.IsNullOrWhiteSpace(item.Name))
                        owned.Add(item.Name);
                }
                return PickBestClassFromOwned(owned, isBossPresent);
            }
        }
        catch { }
        return null;
    }

    public static int TryEquipBestBoostGear(IScriptInterface bot, Action<string> log)
    {
        int equippedCount = 0;
        try
        {
            if (bot.Player.InCombat || bot.Inventory.Items is not { Count: > 0 } invItems)
                return 0;

            var items = invItems
                .Where(i => i.Category != ItemCategory.Class && !string.IsNullOrWhiteSpace(i.Name))
                .Select(i => (i.Name, i.Category.ToString(), i.Equipped));

            List<string> upgrades = PickBoostUpgradesFromOwned(items);
            foreach (string itemName in upgrades)
            {
                if (bot.Player.InCombat)
                    break;
                bot.Inventory.EquipItem(itemName);
                equippedCount++;
                log($"[SKADI:Loadout] Auto-equipped boost gear: '{itemName}'.");
            }
        }
        catch { }
        return equippedCount;
    }
}
#endif
