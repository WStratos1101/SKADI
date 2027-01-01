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

public sealed record UltraPotionSpec(string TonicName, string ElixirName);

public static class SkadiUltraPotionService
{
    public const int AlchemyGoldShopId = 2036;
    public const string AlchemyShopMap = "alchemyacademy";
    public const int MinReadyQuantity = 2;
    public const int DefaultBuyBatchQuantity = 5;

    private const int EstimatedSageBundleGold = 1_000_000;
    private const int EstimatedFateOrElixirBundleGold = 2_000_000;

    public static UltraPotionSpec ResolveSpec(SkadiUltraRole role, string? className)
    {
        bool isCaster = SkadiUltraGearService.IsCasterClass(role, className);

        return isCaster
            ? new UltraPotionSpec("Sage Tonic", "Potent Malevolence Elixir")
            : new UltraPotionSpec("Fate Tonic", "Potent Battle Elixir");
    }

    public static async Task<(List<UltraPotionProposal> MissingProposals, string? BagWarning)> ScanAndWithdrawPotionsAsync(
        IScriptInterface bot,
        UltraPotionSpec spec,
        Action<string> log,
        CancellationToken ct)
    {
        var proposals = new List<UltraPotionProposal>();
        string? warning = null;

        string[] targets = [spec.TonicName, spec.ElixirName];
        string[] categories = ["Tonic", "Elixir"];

        bool openedBank = false;
        for (int i = 0; i < targets.Length; i++)
        {
            string potionName = targets[i];
            int invQty = GetInventoryQuantity(bot, potionName);

            if (invQty < MinReadyQuantity)
            {
                var withdraw = await SkadiBankHelper.TryWithdrawFromBankAsync(
                    bot,
                    potionName,
                    log,
                    ct,
                    openBankFirst: !openedBank).ConfigureAwait(false);
                openedBank = true;
                invQty = withdraw.TotalQty;
                if (withdraw.Withdrew)
                    log($"[SKADI:Potion] Withdrew '{potionName}' (x{invQty}) from Bank (0 Gold).");
                else if (withdraw.InventoryFull)
                    warning ??= $"Inventory full — cannot withdraw '{potionName}' from Bank.";
            }

            if (invQty < MinReadyQuantity)
            {
                int bundleGold = potionName.Equals("Sage Tonic", StringComparison.OrdinalIgnoreCase)
                    ? EstimatedSageBundleGold
                    : EstimatedFateOrElixirBundleGold;
                proposals.Add(new UltraPotionProposal(
                    ItemName: potionName,
                    Category: categories[i],
                    CurrentQuantity: invQty,
                    TargetQuantity: DefaultBuyBatchQuantity,
                    ShopId: AlchemyGoldShopId,
                    MapName: AlchemyShopMap,
                    EstimatedGoldCost: bundleGold));
            }
        }

        return (proposals, warning);
    }

    public static async Task BuyApprovedPotionsWithGoldAsync(
        IScriptInterface bot,
        IReadOnlyList<UltraPotionProposal> proposals,
        Action<string> log,
        CancellationToken ct)
    {
        if (proposals is null || proposals.Count == 0 || bot.Player.InCombat)
            return;

        try
        {
            if (!string.Equals(bot.Map.Name, AlchemyShopMap, StringComparison.OrdinalIgnoreCase))
            {
                int roomNum = 90000 + (Math.Abs(Environment.ProcessId) % 9000);
                int roomId = bot.Map.RoomID > 0 ? bot.Map.RoomID : 1;
                log($"[SKADI:Potion] Joining /{AlchemyShopMap}-{roomNum} to buy approved Gold potions (0 AC)...");
                bot.Send.Packet($"%xt%zm%cmd%{roomId}%tfer%{bot.Player.Username}%{AlchemyShopMap}-{roomNum}%");

                DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(5);
                while (DateTimeOffset.UtcNow < deadline && !ct.IsCancellationRequested)
                {
                    await Task.Delay(250, ct).ConfigureAwait(false);
                    if (string.Equals(bot.Map.Name, AlchemyShopMap, StringComparison.OrdinalIgnoreCase))
                    {
                        await Task.Delay(350, ct).ConfigureAwait(false);
                        break;
                    }
                }
            }

            if (!string.Equals(bot.Map.Name, AlchemyShopMap, StringComparison.OrdinalIgnoreCase))
            {
                log($"[SKADI:Potion] Could not reach /{AlchemyShopMap} — skipping Gold potion purchase.");
                return;
            }

            bot.Shops.Load(AlchemyGoldShopId);
            await Task.Delay(700, ct).ConfigureAwait(false);

            List<ShopItem>? shopItems = bot.Shops.Items;
            if (shopItems is null || shopItems.Count == 0)
            {
                log($"[SKADI:Potion] Shop {AlchemyGoldShopId} returned no items — skipping.");
                return;
            }

            bool openedBankForVouchers = false;
            foreach (UltraPotionProposal proposal in proposals)
            {
                if (ct.IsCancellationRequested || bot.Player.InCombat)
                    break;

                int currentQty = GetInventoryQuantity(bot, proposal.ItemName);
                int needQty = Math.Max(0, proposal.TargetQuantity - currentQty);
                if (needQty <= 0)
                    continue;

                ShopItem? shopItem = shopItems.FirstOrDefault(s =>
                    !s.Coins &&
                    !string.IsNullOrWhiteSpace(s.Name) &&
                    string.Equals(s.Name.Trim(), proposal.ItemName, StringComparison.OrdinalIgnoreCase));

                if (shopItem is null)
                {
                    log($"[SKADI:Potion] '{proposal.ItemName}' (0-AC Gold entry) not found in shop {AlchemyGoldShopId} — skipping.");
                    continue;
                }

                List<(int ReqId, string ReqName, int ReqQty)> resolvedReqs = ResolveTurnInRequirements(shopItem, proposal.ItemName);
                if (resolvedReqs.Count > 0)
                {
                    bool allReqsReady = true;
                    foreach ((int reqId, string reqName, int reqQty) in resolvedReqs)
                    {
                        if (reqQty <= 0)
                            continue;

                        ShopItem? voucherItem = shopItems.FirstOrDefault(s =>
                            !s.Coins &&
                            ((reqId > 0 && s.ID == reqId) ||
                             (!string.IsNullOrWhiteSpace(reqName) && !string.IsNullOrWhiteSpace(s.Name) &&
                              string.Equals(s.Name.Trim(), reqName.Trim(), StringComparison.OrdinalIgnoreCase))) &&
                            (s.Requirements is null || s.Requirements.Count == 0));

                        string lookupName = !string.IsNullOrWhiteSpace(voucherItem?.Name)
                            ? voucherItem.Name.Trim()
                            : reqName;

                        int haveQty = GetInventoryQuantity(bot, lookupName, reqId);
                        if (haveQty < reqQty && (!string.IsNullOrWhiteSpace(lookupName) || reqId > 0))
                        {
                            var withdraw = await SkadiBankHelper.TryWithdrawFromBankAsync(
                                bot,
                                lookupName,
                                log,
                                ct,
                                itemId: reqId,
                                openBankFirst: !openedBankForVouchers).ConfigureAwait(false);
                            openedBankForVouchers = true;
                            haveQty = withdraw.TotalQty;
                            if (withdraw.Withdrew)
                                log($"[SKADI:Potion] Withdrew '{lookupName}' (x{withdraw.GainedQty}, total x{haveQty}) from Bank (0 Gold).");
                            else if (withdraw.InventoryFull)
                                log($"[SKADI:Potion] Inventory full — cannot withdraw '{lookupName}' from Bank.");
                        }

                        int needReqQty = Math.Max(0, reqQty - haveQty);
                        if (needReqQty <= 0)
                            continue;

                        if (voucherItem is null || !SkadiUltraGearService.IsSafeGoldOnlyShopItem(voucherItem, bot.Player.Gold, needReqQty))
                        {
                            log($"[SKADI:Potion] Skipping '{proposal.ItemName}' — missing turn-in '{lookupName}' (need {needReqQty}, not safely purchasable with Gold/0-AC).");
                            allReqsReady = false;
                            break;
                        }

                        if (haveQty == 0 && !await SkadiUltraGearService.EnsureFreeInventorySlotAsync(bot, log, ct).ConfigureAwait(false))
                        {
                            log($"[SKADI:Potion] Inventory full — cannot buy '{voucherItem.Name}'.");
                            allReqsReady = false;
                            break;
                        }

                        log($"[SKADI:Potion] Buying turn-in '{voucherItem.Name}' x{needReqQty} for {(long)voucherItem.Cost * needReqQty:N0} Gold (0 ACs)...");
                        bot.Shops.BuyItem(voucherItem.ID, voucherItem.ShopItemID, needReqQty);

                        DateTimeOffset voucherDeadline = DateTimeOffset.UtcNow.AddMilliseconds(1800);
                        while (DateTimeOffset.UtcNow < voucherDeadline && !ct.IsCancellationRequested)
                        {
                            await Task.Delay(250, ct).ConfigureAwait(false);
                            if (GetInventoryQuantity(bot, voucherItem.Name, voucherItem.ID) >= reqQty)
                                break;
                        }

                        if (GetInventoryQuantity(bot, voucherItem.Name, voucherItem.ID) < reqQty)
                        {
                            log($"[SKADI:Potion] Turn-in '{voucherItem.Name}' did not reach x{reqQty} after purchase — skipping '{proposal.ItemName}'.");
                            allReqsReady = false;
                            break;
                        }
                    }

                    if (!allReqsReady)
                        continue;

                    int bundleQty = Math.Max(1, shopItem.Quantity);
                    int bundleCost = shopItem.Cost;
                    if (!SkadiUltraGearService.IsSafeGoldOnlyShopItem(shopItem, bot.Player.Gold, 1))
                    {
                        log($"[SKADI:Potion] BLOCKED merge '{proposal.ItemName}' (Coins={shopItem.Coins}, Cost={bundleCost:N0}, Gold={bot.Player.Gold:N0}).");
                        continue;
                    }

                    if (currentQty == 0 && !await SkadiUltraGearService.EnsureFreeInventorySlotAsync(bot, log, ct).ConfigureAwait(false))
                    {
                        log($"[SKADI:Potion] Inventory full — cannot buy '{proposal.ItemName}'.");
                        continue;
                    }

                    log($"[SKADI:Potion] Merging '{proposal.ItemName}' (x{bundleQty} bundle, {bundleCost:N0} Gold + Gold Vouchers, 0 ACs)...");
                    bot.Shops.BuyItem(shopItem.ID, shopItem.ShopItemID, bundleQty);
                    await Task.Delay(750, ct).ConfigureAwait(false);
                    continue;
                }

                if (!SkadiUltraGearService.IsSafeGoldOnlyShopItem(shopItem, bot.Player.Gold, needQty))
                {
                    log($"[SKADI:Potion] BLOCKED '{proposal.ItemName}' (Coins={shopItem.Coins}, Cost={shopItem.Cost:N0} x{needQty}, Gold={bot.Player.Gold:N0}).");
                    continue;
                }

                if (currentQty == 0 && !await SkadiUltraGearService.EnsureFreeInventorySlotAsync(bot, log, ct).ConfigureAwait(false))
                {
                    log($"[SKADI:Potion] Inventory full — cannot buy '{proposal.ItemName}'.");
                    continue;
                }

                log($"[SKADI:Potion] Buying '{proposal.ItemName}' x{needQty} for {(long)shopItem.Cost * needQty:N0} Gold (0 ACs)...");
                bot.Shops.BuyItem(shopItem.ID, shopItem.ShopItemID, needQty);
                await Task.Delay(750, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            log($"[SKADI:Potion] Gold potion purchase warning (non-fatal): {ex.Message}");
        }
    }

    public static async Task ConsumePreFightPotionsAsync(
        IScriptInterface bot,
        UltraPotionSpec spec,
        Action<string> log,
        CancellationToken ct)
    {
        if (bot.Player.InCombat || !bot.Player.Alive)
            return;

        string[] potions = [spec.TonicName, spec.ElixirName];
        foreach (string potionName in potions)
        {
            if (ct.IsCancellationRequested || bot.Player.InCombat)
                break;

            InventoryItem? item = SkadiBankHelper.FindInInventory(bot, potionName);
            if (item is null || item.Quantity <= 0)
                continue;

            try
            {
                bot.Inventory.EquipUsableItem(item);
                await Task.Delay(450, ct).ConfigureAwait(false);
                bot.Skills.UseSkill(5);
                log($"[SKADI:Potion] Used '{item.Name}' (remaining ~{Math.Max(0, item.Quantity - 1)}).");
                await Task.Delay(1350, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch { }
        }
    }

    private static List<(int ReqId, string ReqName, int ReqQty)> ResolveTurnInRequirements(ShopItem shopItem, string potionName)
    {
        var list = new List<(int ReqId, string ReqName, int ReqQty)>();
        if (shopItem.Requirements is { Count: > 0 })
        {
            foreach (ItemBase req in shopItem.Requirements)
            {
                if (req.ID <= 0 && string.IsNullOrWhiteSpace(req.Name))
                    continue;
                int qty = req.Quantity > 0 ? req.Quantity : 1;
                list.Add((req.ID, req.Name?.Trim() ?? string.Empty, qty));
            }
        }

        if (list.Count > 0)
            return list;

        if (potionName.Equals("Sage Tonic", StringComparison.OrdinalIgnoreCase) ||
            potionName.Equals("Might Tonic", StringComparison.OrdinalIgnoreCase) ||
            potionName.Equals("Body Tonic", StringComparison.OrdinalIgnoreCase))
        {
            list.Add((0, "Gold Voucher 500k", 2));
        }
        else if (potionName.Equals("Fate Tonic", StringComparison.OrdinalIgnoreCase) ||
                 potionName.Equals("Potent Battle Elixir", StringComparison.OrdinalIgnoreCase) ||
                 potionName.Equals("Potent Malevolence Elixir", StringComparison.OrdinalIgnoreCase))
        {
            list.Add((0, "Gold Voucher 500k", 4));
        }

        return list;
    }

    private static int GetInventoryQuantity(IScriptInterface bot, string itemName, int itemId = 0)
        => SkadiBankHelper.GetInventoryQuantity(bot, itemName, itemId);
}
#endif
