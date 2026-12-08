using OrderApi.Logging;
using OrderApi.Services;

namespace OrderApi.Endpoints;

/// <summary>The addresses of the API. Each one only passes the request on to a service.</summary>
public static class ApiEndpoints
{
    public static void MapApi(this WebApplication app)
    {
        app.MapPost("/orders", async (NewOrder request, OrderService orders) =>
            (await orders.CreateAsync(request)).ToResult());

        app.MapGet("/orders/{id:int}", async (int id, OrderService orders) =>
            (await orders.GetAsync(id)).ToResult());

        app.MapPost("/orders/{id:int}/cancel", async (int id, OrderService orders) =>
            (await orders.CancelAsync(id)).ToResult());

        app.MapGet("/customers/{id:int}/orders", async (int id, OrderService orders) =>
            (await orders.ListAsync(id)).ToResult());

        app.MapGet("/products", async (ProductService products) =>
            (await products.ListAsync()).ToResult());

        app.MapGet("/products/{id:int}", async (int id, ProductService products) =>
            (await products.GetAsync(id)).ToResult());

        app.MapPost("/products/{id:int}/restock", async (int id, Restock request, ProductService products) =>
            (await products.RestockAsync(id, request.Quantity)).ToResult());

        // Open to everyone, not logged, and without a database call: a hosting service asks every few
        // seconds, which would keep the shared database awake all month and use up its free hours.
        app.MapGet(HttpContextRoutes.Health, () => Results.Ok(new { status = "ok" }));
    }
}
