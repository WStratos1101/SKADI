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
    public const string GoldVoucher500kName = "Gold Voucher 500k";
    public const string ArcaneQuillName = "Arcane Quill";
    public const string ZealousInkName = "Zealous Ink";

    public const string SpellcraftMap = "spellcraft";
    public const int SpellcraftInkShopId = 549;
    public const int SpellcraftScrollShopId = 622;
    public const int ArcaneQuillShopId = 693;
    public const int ArcaneQuillShopItemId = 7686;
    public const int EnrageQuestId = 2330;
    public const int EnrageRewardQuantity = 40;
    public const int MinReadyScrollCount = 30;
    public const int RestockTargetScrollCount = 120;

    public static async Task EnsureEnrageScrollEquippedAsync(
        IScriptInterface bot,
        Action<string> log,
        CancellationToken ct,
        int goldThreshold = SkadiUltraGearService.DefaultAutoSpendGoldThreshold)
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
            log($"[SKADI:Ultra] {ScrollOfEnrageName} low/missing ({scroll?.Quantity ?? 0}) — heading to /{SpellcraftMap} to restock (>={RestockTargetScrollCount})...");
            await RestockScrollOfEnrageAsync(bot, log, ct, goldThreshold).ConfigureAwait(false);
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
        CancellationToken ct,
        int goldThreshold = SkadiUltraGearService.DefaultAutoSpendGoldThreshold)
    {
        try
        {
            int effectiveGoldThreshold = goldThreshold > 0
                ? goldThreshold
                : SkadiUltraGearService.DefaultAutoSpendGoldThreshold;

            int currentScrollQty = SkadiBankHelper.GetInventoryQuantity(bot, ScrollOfEnrageName);
            if (currentScrollQty >= MinReadyScrollCount)
                return;

            int deficit = Math.Max(1, RestockTargetScrollCount - currentScrollQty);
            int neededTurnIns = Math.Clamp((int)Math.Ceiling(deficit / (double)EnrageRewardQuantity), 1, 10);

            bool openedBank = false;
            int haveInk = SkadiBankHelper.GetInventoryQuantity(bot, ZealousInkName);
            if (haveInk < neededTurnIns)
            {
                var inkWithdraw = await SkadiBankHelper.TryWithdrawFromBankAsync(
                    bot, ZealousInkName, log, ct, openBankFirst: !openedBank).ConfigureAwait(false);
                openedBank = true;
                haveInk = inkWithdraw.TotalQty;
                if (inkWithdraw.Withdrew)
                    log($"[SKADI:Ultra] Withdrew '{ZealousInkName}' (x{inkWithdraw.GainedQty}, total x{haveInk}) from Bank.");
            }

            if (haveInk < neededTurnIns)
            {
                int needInk = neededTurnIns - haveInk;
                int haveQuill = SkadiBankHelper.GetInventoryQuantity(bot, ArcaneQuillName);
                if (haveQuill < needInk)
                {
                    var quillWithdraw = await SkadiBankHelper.TryWithdrawFromBankAsync(
                        bot, ArcaneQuillName, log, ct, openBankFirst: !openedBank).ConfigureAwait(false);
                    openedBank = true;
                    haveQuill = quillWithdraw.TotalQty;
                    if (quillWithdraw.Withdrew)
                        log($"[SKADI:Ultra] Withdrew '{ArcaneQuillName}' (x{quillWithdraw.GainedQty}, total x{haveQuill}) from Bank.");
                }

                int needQuill = Math.Max(0, needInk - haveQuill);
                int needVouchers = needQuill > 0 ? Math.Max(1, (int)Math.Ceiling(needQuill / 5.0)) : 0;
                int haveVouchers = SkadiBankHelper.GetInventoryQuantity(bot, GoldVoucher500kName);
                if (needVouchers > 0 && haveVouchers < needVouchers)
                {
                    var voucherWithdraw = await SkadiBankHelper.TryWithdrawFromBankAsync(
                        bot, GoldVoucher500kName, log, ct, openBankFirst: !openedBank).ConfigureAwait(false);
                    openedBank = true;
                    haveVouchers = voucherWithdraw.TotalQty;
                    if (voucherWithdraw.Withdrew)
                        log($"[SKADI:Ultra] Withdrew '{GoldVoucher500kName}' (x{voucherWithdraw.GainedQty}, total x{haveVouchers}) from Bank (0 Gold).");
                }

                if (!string.Equals(bot.Map.Name, SpellcraftMap, StringComparison.OrdinalIgnoreCase))
                {
                    bot.Map.Join($"{SpellcraftMap}-9999");
                    await Task.Delay(1500, ct).ConfigureAwait(false);
                }

                bot.Shops.Load(ArcaneQuillShopId);
                await Task.Delay(700, ct).ConfigureAwait(false);
                var shopItems = bot.Shops.Items;

                if (shopItems is { Count: > 0 })
                {
                    if (needVouchers > 0 && haveVouchers < needVouchers)
                    {
                        int buyVoucherQty = needVouchers - haveVouchers;
                        if (bot.Player.Gold > effectiveGoldThreshold)
                        {
                            ShopItem? voucherItem = shopItems.FirstOrDefault(s =>
                                !s.Coins &&
                                !string.IsNullOrWhiteSpace(s.Name) &&
                                string.Equals(s.Name.Trim(), GoldVoucher500kName, StringComparison.OrdinalIgnoreCase) &&
                                (s.Requirements is null || s.Requirements.Count == 0));

                            if (voucherItem is not null &&
                                SkadiUltraGearService.IsSafeGoldOnlyShopItem(voucherItem, bot.Player.Gold, buyVoucherQty))
                            {
                                bool hasSlot = haveVouchers > 0 ||
                                    await SkadiUltraGearService.EnsureFreeInventorySlotAsync(bot, log, ct).ConfigureAwait(false);
                                if (hasSlot)
                                {
                                    log($"[SKADI:Ultra] Buying '{voucherItem.Name}' x{buyVoucherQty} for {(long)voucherItem.Cost * buyVoucherQty:N0} Gold (0 ACs)...");
                                    bot.Shops.BuyItem(voucherItem.ID, voucherItem.ShopItemID, buyVoucherQty);
                                    haveVouchers = await WaitForQuantityIncreaseAsync(bot, GoldVoucher500kName, haveVouchers, 1800, ct).ConfigureAwait(false);
                                }
                            }
                        }
                        else
                        {
                            log($"[SKADI:Ultra] Gold ({bot.Player.Gold:N0}) <= {effectiveGoldThreshold:N0} — skipping auto-purchase of '{GoldVoucher500kName}' (using owned materials only).");
                        }
                    }

                    haveQuill = SkadiBankHelper.GetInventoryQuantity(bot, ArcaneQuillName);
                    if (haveQuill < needInk && haveVouchers > 0)
                    {
                        ShopItem? quillItem = shopItems.FirstOrDefault(s =>
                            !s.Coins &&
                            s.ShopItemID == ArcaneQuillShopItemId)
                            ?? shopItems.FirstOrDefault(s =>
                                !s.Coins &&
                                !string.IsNullOrWhiteSpace(s.Name) &&
                                string.Equals(s.Name.Trim(), ArcaneQuillName, StringComparison.OrdinalIgnoreCase));

                        if (quillItem is not null && SkadiUltraGearService.IsSafeGoldOnlyShopItem(quillItem, bot.Player.Gold, 1))
                        {
                            bool hasSlot = haveQuill > 0 ||
                                await SkadiUltraGearService.EnsureFreeInventorySlotAsync(bot, log, ct).ConfigureAwait(false);
                            if (hasSlot)
                            {
                                int mergeQuillTarget = Math.Max(quillItem.Quantity, needInk - haveQuill);
                                log($"[SKADI:Ultra] Merging '{quillItem.Name}' (x{mergeQuillTarget}) in Shop {ArcaneQuillShopId} (0 ACs)...");
                                bot.Shops.BuyItem(quillItem.ID, quillItem.ShopItemID, mergeQuillTarget);
                                haveQuill = await WaitForQuantityIncreaseAsync(bot, ArcaneQuillName, haveQuill, 1800, ct).ConfigureAwait(false);
                            }
                        }
                    }

                    haveInk = SkadiBankHelper.GetInventoryQuantity(bot, ZealousInkName);
                    int stillNeedInk = Math.Max(0, neededTurnIns - haveInk);
                    if (stillNeedInk > 0 && haveQuill > 0)
                    {
                        ShopItem? inkItem = shopItems.FirstOrDefault(s =>
                            !s.Coins &&
                            !string.IsNullOrWhiteSpace(s.Name) &&
                            string.Equals(s.Name.Trim(), ZealousInkName, StringComparison.OrdinalIgnoreCase));

                        if (inkItem is not null && SkadiUltraGearService.IsSafeGoldOnlyShopItem(inkItem, bot.Player.Gold, 1))
                        {
                            bool hasSlot = haveInk > 0 ||
                                await SkadiUltraGearService.EnsureFreeInventorySlotAsync(bot, log, ct).ConfigureAwait(false);
                            if (hasSlot)
                            {
                                int mergeInkQty = Math.Min(stillNeedInk, haveQuill);
                                log($"[SKADI:Ultra] Merging '{inkItem.Name}' x{mergeInkQty} in Shop {ArcaneQuillShopId} (0 ACs)...");
                                bot.Shops.BuyItem(inkItem.ID, inkItem.ShopItemID, mergeInkQty);
                                haveInk = await WaitForQuantityIncreaseAsync(bot, ZealousInkName, haveInk, 1800, ct).ConfigureAwait(false);
                            }
                        }
                    }
                }
            }

            haveInk = SkadiBankHelper.GetInventoryQuantity(bot, ZealousInkName);
            if (haveInk > 0)
            {
                if (!string.Equals(bot.Map.Name, SpellcraftMap, StringComparison.OrdinalIgnoreCase))
                {
                    bot.Map.Join($"{SpellcraftMap}-9999");
                    await Task.Delay(1500, ct).ConfigureAwait(false);
                }

                try
                {
                    bot.Drops.Add(ScrollOfEnrageName);
                    if (!bot.Drops.Enabled)
                        bot.Drops.Start();
                }
                catch { }

                int beforeQty = SkadiBankHelper.GetInventoryQuantity(bot, ScrollOfEnrageName);
                bool hasScrollSlot = beforeQty > 0 ||
                    await SkadiUltraGearService.EnsureFreeInventorySlotAsync(bot, log, ct).ConfigureAwait(false);
                if (hasScrollSlot)
                {
                    int turnIns = Math.Min(neededTurnIns, haveInk);
                    int rid = bot.Map.RoomID > 0 ? bot.Map.RoomID : 1;

                    try
                    {
                        if (!bot.Quests.IsInProgress(EnrageQuestId))
                        {
                            bot.Send.Packet($"%xt%zm%getQuests%{rid}%{EnrageQuestId}%");
                            await Task.Delay(250, ct).ConfigureAwait(false);
                            bot.Send.Packet($"%xt%zm%acceptQuest%{rid}%{EnrageQuestId}%");
                            await Task.Delay(350, ct).ConfigureAwait(false);
                        }
                    }
                    catch (OperationCanceledException) { throw; }
                    catch { }

                    log($"[SKADI:Ultra] Turning in Quest #{EnrageQuestId} x{turnIns} for {ScrollOfEnrageName} (+{turnIns * EnrageRewardQuantity})...");
                    try
                    {
                        bot.Send.Packet($"%xt%zm%tryQuestComplete%{rid}%{EnrageQuestId}%-1%false%{turnIns}%wvz%");
                        await Task.Delay(700, ct).ConfigureAwait(false);
                        bot.Drops.Pickup(ScrollOfEnrageName);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch { }

                    int afterQty = await WaitForQuantityIncreaseAsync(bot, ScrollOfEnrageName, beforeQty, 2200, ct).ConfigureAwait(false);

                    if (afterQty <= beforeQty)
                    {
                        log($"[SKADI:Ultra] Multi turn-in did not confirm — retrying Quest #{EnrageQuestId} via Spellcraft packet...");
                        try
                        {
                            bot.Send.Packet($"%xt%zm%crafting%{rid}%spellOnStart%7%1555%Spell%");
                            await Task.Delay(5000, ct).ConfigureAwait(false);
                            bot.Send.Packet($"%xt%zm%crafting%{rid}%spellComplete%7%{EnrageQuestId}%Enrage%");
                            await Task.Delay(900, ct).ConfigureAwait(false);
                            bot.Drops.Pickup(ScrollOfEnrageName);
                        }
                        catch (OperationCanceledException) { throw; }
                        catch { }

                        afterQty = await WaitForQuantityIncreaseAsync(bot, ScrollOfEnrageName, beforeQty, 1800, ct).ConfigureAwait(false);
                    }

                    if (afterQty > beforeQty)
                        log($"[SKADI:Ultra] Restocked {ScrollOfEnrageName}: x{beforeQty} -> x{afterQty}.");
                }
            }

            InventoryItem? afterCraft = SkadiBankHelper.FindInInventory(bot, ScrollOfEnrageName);
            if (afterCraft is null || afterCraft.Quantity < MinReadyScrollCount)
            {
                try
                {
                    if (!string.Equals(bot.Map.Name, SpellcraftMap, StringComparison.OrdinalIgnoreCase))
                    {
                        bot.Map.Join($"{SpellcraftMap}-9999");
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

    private static async Task<int> WaitForQuantityIncreaseAsync(
        IScriptInterface bot,
        string itemName,
        int beforeQty,
        int timeoutMs,
        CancellationToken ct)
    {
        int afterQty = SkadiBankHelper.GetInventoryQuantity(bot, itemName);
        if (afterQty > beforeQty)
            return afterQty;

        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTimeOffset.UtcNow < deadline && !ct.IsCancellationRequested)
        {
            await Task.Delay(250, ct).ConfigureAwait(false);
            afterQty = SkadiBankHelper.GetInventoryQuantity(bot, itemName);
            if (afterQty > beforeQty)
                return afterQty;
        }

        return afterQty;
    }
}
#endif
