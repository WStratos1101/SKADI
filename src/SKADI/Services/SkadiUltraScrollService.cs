// © 2026 Wstratos & Nguyen Gia Bao. All rights reserved.
#if !IS_WINDOWS
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Skua.Core.Interfaces;
using Skua.Core.Models.Items;
using Skua.Core.Models.Shops;

namespace MacSkua.Skadi.Services;

public static class SkadiUltraScrollService
{
    public const string ScrollOfEnrageName = "Scroll of Enrage";
    public const string ScrollOfLifeStealName = "Scroll of Life Steal";
    public const int SpellcraftInkShopId = 549;
    public const int SpellcraftScrollShopId = 622;
    public const int MinReadyScrollCount = 30;
    public const int RestockTargetScrollCount = 60;

    public static async Task EnsureEnrageScrollEquippedAsync(
        IScriptInterface bot,
        Action<string> log,
        CancellationToken ct)
    {
        InventoryItem? scroll = SkadiBankHelper.FindInInventory(bot, ScrollOfEnrageName);
        if (scroll is null || scroll.Quantity < MinReadyScrollCount)
        {
            await SkadiBankHelper.TryWithdrawFromBankAsync(bot, ScrollOfEnrageName, log, ct, openBankFirst: true)
                .ConfigureAwait(false);
            scroll = SkadiBankHelper.FindInInventory(bot, ScrollOfEnrageName);
        }

        if (scroll is null || scroll.Quantity < MinReadyScrollCount)
        {
            log($"[SKADI:Ultra] {ScrollOfEnrageName} low/missing ({scroll?.Quantity ?? 0}) — heading to spellcraft to buy/merge...");
            await RestockScrollOfEnrageAsync(bot, log, ct).ConfigureAwait(false);
            scroll = SkadiBankHelper.FindInInventory(bot, ScrollOfEnrageName);
        }

        if (scroll is not null)
        {
            log($"[SKADI:Ultra] Equipping {ScrollOfEnrageName} (x{scroll.Quantity}) into slot 5 (geia)...");
            try
            {
                bot.Inventory.EquipUsableItem(scroll);
                await Task.Delay(500, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                log($"[SKADI:Ultra] EquipUsableItem warning: {ex.Message}");
            }
        }
        else
        {
            log($"[SKADI:Ultra] Warning: {ScrollOfEnrageName} still unavailable — taunt slot 5 may fail!");
        }
    }

    public static async Task<bool> TryEquipLifeStealScrollAsync(
        IScriptInterface bot,
        string bossName,
        Action<string> log,
        CancellationToken ct)
    {
        InventoryItem? lifeSteal = SkadiBankHelper.FindInInventory(bot, ScrollOfLifeStealName);
        if (lifeSteal is null)
        {
            await SkadiBankHelper.TryWithdrawFromBankAsync(bot, ScrollOfLifeStealName, log, ct, openBankFirst: true)
                .ConfigureAwait(false);
            lifeSteal = SkadiBankHelper.FindInInventory(bot, ScrollOfLifeStealName);
        }

        if (lifeSteal is null)
            return false;

        log($"[SKADI:Ultra] Equipping {ScrollOfLifeStealName} (x{lifeSteal.Quantity}) into slot 5 for {bossName} sustain...");
        try
        {
            bot.Inventory.EquipUsableItem(lifeSteal);
            await Task.Delay(500, ct).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            log($"[SKADI:Ultra] EquipUsableItem warning: {ex.Message}");
            return false;
        }
    }

    public static async Task RestockScrollOfEnrageAsync(
        IScriptInterface bot,
        Action<string> log,
        CancellationToken ct)
    {
        try
        {
            InventoryItem? ink = SkadiBankHelper.FindInInventory(bot, "Zealous Ink");
            if (ink is null || ink.Quantity < 5)
            {
                try
                {
                    if (!string.Equals(bot.Map.Name, "dragonrune", StringComparison.OrdinalIgnoreCase))
                    {
                        bot.Map.Join("dragonrune-9999");
                        await Task.Delay(1500, ct).ConfigureAwait(false);
                    }
                    bot.Shops.Load(SpellcraftInkShopId);
                    await Task.Delay(700, ct).ConfigureAwait(false);
                    ShopItem? inkItem = bot.Shops.Items?.FirstOrDefault(i =>
                        !i.Coins &&
                        string.Equals(i.Name, "Zealous Ink", StringComparison.OrdinalIgnoreCase));
                    if (inkItem is not null && SkadiUltraGearService.IsSafeGoldOnlyShopItem(inkItem, bot.Player.Gold, 5))
                    {
                        bool hasInkSlot = ink is not null || await SkadiUltraGearService.EnsureFreeInventorySlotAsync(bot, log, ct).ConfigureAwait(false);
                        if (hasInkSlot)
                        {
                            bot.Shops.BuyItem(inkItem.ID, inkItem.ShopItemID, 5);
                            await Task.Delay(800, ct).ConfigureAwait(false);
                        }
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch { }
            }

            if (SkadiBankHelper.FindInInventory(bot, "Zealous Ink") is not null)
            {
                if (!string.Equals(bot.Map.Name, "spellcraft", StringComparison.OrdinalIgnoreCase))
                {
                    bot.Map.Join("spellcraft-9999");
                    await Task.Delay(1500, ct).ConfigureAwait(false);
                }

                try
                {
                    bot.Drops.Add(ScrollOfEnrageName);
                    if (!bot.Drops.Enabled)
                        bot.Drops.Start();
                }
                catch { }

                for (int attempt = 0; attempt < 4 && !ct.IsCancellationRequested; attempt++)
                {
                    InventoryItem? current = SkadiBankHelper.FindInInventory(bot, ScrollOfEnrageName);
                    int beforeQty = current?.Quantity ?? 0;
                    if (beforeQty >= RestockTargetScrollCount)
                        break;
                    if (SkadiBankHelper.FindInInventory(bot, "Zealous Ink") is null)
                        break;

                    if (beforeQty == 0 && !await SkadiUltraGearService.EnsureFreeInventorySlotAsync(bot, log, ct).ConfigureAwait(false))
                        break;

                    log($"[SKADI:Ultra] Crafting {ScrollOfEnrageName} via Spellcraft (batch {attempt + 1})...");
                    try
                    {
                        int rid = bot.Map.RoomID > 0 ? bot.Map.RoomID : 1;
                        bot.Send.Packet($"%xt%zm%crafting%{rid}%spellOnStart%7%1555%Spell%");
                        await Task.Delay(5000, ct).ConfigureAwait(false);
                        bot.Send.Packet($"%xt%zm%crafting%{rid}%spellComplete%7%2330%Enrage%");
                        await Task.Delay(1200, ct).ConfigureAwait(false);
                        bot.Drops.Pickup(ScrollOfEnrageName);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch { }

                    int afterQty = beforeQty;
                    DateTimeOffset pickupDeadline = DateTimeOffset.UtcNow.AddMilliseconds(1800);
                    while (DateTimeOffset.UtcNow < pickupDeadline && !ct.IsCancellationRequested)
                    {
                        await Task.Delay(250, ct).ConfigureAwait(false);
                        afterQty = SkadiBankHelper.GetInventoryQuantity(bot, ScrollOfEnrageName);
                        if (afterQty > beforeQty)
                            break;
                    }

                    if (afterQty <= beforeQty)
                        break;
                }
            }

            InventoryItem? afterCraft = SkadiBankHelper.FindInInventory(bot, ScrollOfEnrageName);
            if (afterCraft is null || afterCraft.Quantity < MinReadyScrollCount)
            {
                try
                {
                    if (!string.Equals(bot.Map.Name, "spellcraft", StringComparison.OrdinalIgnoreCase))
                    {
                        bot.Map.Join("spellcraft-9999");
                        await Task.Delay(1500, ct).ConfigureAwait(false);
                    }
                    bot.Shops.Load(SpellcraftScrollShopId);
                    await Task.Delay(600, ct).ConfigureAwait(false);
                    ShopItem? shopScroll = bot.Shops.Items?.FirstOrDefault(i =>
                        !i.Coins &&
                        string.Equals(i.Name, ScrollOfEnrageName, StringComparison.OrdinalIgnoreCase));
                    if (shopScroll is not null && SkadiUltraGearService.IsSafeGoldOnlyShopItem(shopScroll, bot.Player.Gold, 30))
                    {
                        bool hasScrollSlot = afterCraft is not null || await SkadiUltraGearService.EnsureFreeInventorySlotAsync(bot, log, ct).ConfigureAwait(false);
                        if (hasScrollSlot)
                        {
                            bot.Shops.BuyItem(shopScroll.ID, shopScroll.ShopItemID, 30);
                            await Task.Delay(600, ct).ConfigureAwait(false);
                        }
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch { }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            log($"[SKADI:Ultra] Restock {ScrollOfEnrageName} warning: {ex.Message}");
        }
    }
}
#endif
