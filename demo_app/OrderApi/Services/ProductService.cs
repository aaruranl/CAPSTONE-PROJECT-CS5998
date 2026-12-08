using Microsoft.EntityFrameworkCore;
using OrderApi.Data;

namespace OrderApi.Services;

public record Restock(int Quantity);

public class ProductService(AppDb db, ILogger<ProductService> log)
{
    public async Task<Outcome> ListAsync()
    {
        log.LogInformation("Listing products");
        var products = await db.Products.AsNoTracking().OrderBy(p => p.Id).ToListAsync();
        log.LogInformation("Listed {Count} products", products.Count);
        return Outcome.Ok(products);
    }

    public async Task<Outcome> GetAsync(int id)
    {
        log.LogInformation("Fetching product {ProductId}", id);
        var product = await db.Products.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id);
        if (product is null)
            return MissingProduct(id);

        log.LogInformation("Fetched product {ProductId}: {Stock} in stock", id, product.Stock);
        return Outcome.Ok(product);
    }

    public async Task<Outcome> RestockAsync(int id, int quantity)
    {
        if (quantity is < 1 or > 500)
        {
            log.LogWarning("Unacceptable restock quantity {Quantity}", quantity);
            return Outcome.Error(StatusCodes.Status400BadRequest, "The quantity must be 1 to 500");
        }

        log.LogInformation("Restocking product {ProductId} with {Quantity}", id, quantity);
        await db.Products.Where(p => p.Id == id)
            .ExecuteUpdateAsync(set => set.SetProperty(p => p.Stock, p => p.Stock + quantity));
        var product = await db.Products.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id);
        if (product is null)
            return MissingProduct(id);

        log.LogInformation("Restocked product {ProductId}: now {Stock}", id, product.Stock);
        return Outcome.Ok(product);
    }

    private Outcome MissingProduct(int id)
    {
        log.LogWarning("No product has number {ProductId}", id);
        return Outcome.Error(StatusCodes.Status404NotFound, "No such product");
    }
}
