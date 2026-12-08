using Microsoft.EntityFrameworkCore;
using OrderApi.Data;

namespace OrderApi.Services;

public class StockService(AppDb db, ILogger<StockService> log)
{
    /// <summary>Takes the quantity out of the stock. Returns null if there is not enough, or no such product.</summary>
    public async Task<Product?> ReserveAsync(int productId, int quantity)
    {
        // Check and subtract in ONE database statement. Reading first and subtracting later
        // would let two orders at the same moment both take the last item.
        var changed = await db.Products
            .Where(p => p.Id == productId && p.Stock >= quantity)
            .ExecuteUpdateAsync(set => set.SetProperty(p => p.Stock, p => p.Stock - quantity));

        var product = await db.Products.AsNoTracking().FirstOrDefaultAsync(p => p.Id == productId);
        if (product is null)
        {
            log.LogWarning("No product has number {ProductId}", productId);
            return null;
        }
        if (changed == 0)
        {
            log.LogWarning("Insufficient stock of product {ProductId}: wanted {Quantity}", productId, quantity);
            return null;
        }

        log.LogInformation("Reserved {Quantity} of product {ProductId}, {Left} left", quantity, productId, product.Stock);
        return product;
    }

    /// <summary>Puts the items of an order back into the stock.</summary>
    public async Task ReleaseAsync(IEnumerable<OrderItem> items)
    {
        foreach (var item in items.OrderBy(i => i.ProductId))
        {
            await db.Products.Where(p => p.Id == item.ProductId)
                .ExecuteUpdateAsync(set => set.SetProperty(p => p.Stock, p => p.Stock + item.Quantity));
            log.LogInformation("Released {Quantity} of product {ProductId}", item.Quantity, item.ProductId);
        }
    }
}
