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

        // The fault switch (FaultSwitch): to show the detection system reacting. Needs the API key like the rest.
        app.MapGet("/faults", (FaultSwitch faults) => Results.Ok(faults.State()));

        app.MapPost("/faults/off", (FaultSwitch faults) =>
        {
            faults.SwitchOffAll();
            return Results.Ok(faults.State());
        });

        app.MapPost("/faults/{name}", (string name, double? rate, int? minutes, FaultSwitch faults) =>
        {
            if (!FaultSwitch.Known.ContainsKey(name))
                return Results.NotFound(new { error = $"No fault {name}; choose from {string.Join(", ", FaultSwitch.Known.Keys)}" });
            if (rate is <= 0 or > 1)
                return Results.BadRequest(new { error = "rate is the share of requests hit: more than 0, at most 1" });
            if (minutes is < 1 or > FaultSwitch.MaxMinutes)
                return Results.BadRequest(new { error = $"minutes: 1 to {FaultSwitch.MaxMinutes}" });

            faults.SwitchOn(name, rate ?? 1.0, minutes ?? 5);
            return Results.Ok(faults.State());
        });

        // Open to everyone, not logged, and without a database call: a hosting service asks every few
        // seconds, which would keep the shared database awake all month and use up its free hours.
        app.MapGet(HttpContextRoutes.Health, () => Results.Ok(new { status = "ok" }));
    }
}
