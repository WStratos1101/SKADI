// © 2026 Wstratos & Nguyen Gia Bao. All rights reserved.
#if !IS_WINDOWS
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Skua.Core.Interfaces;
using Skua.Core.Models.Items;

namespace MacSkua.Skadi.Services;

public static class SkadiBankHelper
{
    public static InventoryItem? FindInInventory(IScriptInterface bot, string? itemName, int itemId = 0)
    {
        try
        {
            return bot.Inventory.Items?.FirstOrDefault(i =>
                (itemId > 0 && i.ID == itemId) ||
                (!string.IsNullOrWhiteSpace(itemName) && !string.IsNullOrWhiteSpace(i.Name) &&
                 string.Equals(i.Name.Trim(), itemName.Trim(), StringComparison.OrdinalIgnoreCase)));
        }
        catch
        {
            return null;
        }
    }

    public static int GetInventoryQuantity(IScriptInterface bot, string? itemName, int itemId = 0)
    {
        return FindInInventory(bot, itemName, itemId)?.Quantity ?? 0;
    }

    public static async Task<(bool Withdrew, int GainedQty, int TotalQty, bool InventoryFull)> TryWithdrawFromBankAsync(
        IScriptInterface bot,
        string? itemName,
        Action<string> log,
        CancellationToken ct,
        int itemId = 0,
        bool openBankFirst = true)
    {
        int beforeQty = GetInventoryQuantity(bot, itemName, itemId);
        if (string.IsNullOrWhiteSpace(itemName) && itemId <= 0)
            return (false, 0, beforeQty, false);

        try
        {
            if (openBankFirst)
            {
                bot.Bank.Open();
                await Task.Delay(450, ct).ConfigureAwait(false);
            }

            bool hasByName = !string.IsNullOrWhiteSpace(itemName) && bot.Bank.Contains(itemName);
            bool hasById = itemId > 0 && bot.Bank.Contains(itemId);
            if (!hasByName && !hasById)
                return (false, 0, beforeQty, false);

            bool hasSpace = beforeQty > 0 || await SkadiUltraGearService.EnsureFreeInventorySlotAsync(bot, log, ct).ConfigureAwait(false);
            if (!hasSpace)
                return (false, 0, beforeQty, true);

            if (hasByName)
                bot.Bank.ToInventory(itemName!);
            else
                bot.Bank.ToInventory(itemId);

            DateTimeOffset deadline = DateTimeOffset.UtcNow.AddMilliseconds(1200);
            int afterQty = beforeQty;
            while (DateTimeOffset.UtcNow < deadline && !ct.IsCancellationRequested)
            {
                await Task.Delay(200, ct).ConfigureAwait(false);
                afterQty = GetInventoryQuantity(bot, itemName, itemId);
                if (afterQty > beforeQty)
                    break;
            }

            int gained = Math.Max(0, afterQty - beforeQty);
            return (gained > 0, gained, afterQty, false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return (false, 0, GetInventoryQuantity(bot, itemName, itemId), false);
        }
    }
}
#endif
