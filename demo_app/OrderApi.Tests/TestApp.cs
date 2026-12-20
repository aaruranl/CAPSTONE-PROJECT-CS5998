using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Npgsql;
using OrderApi.Data;
using OrderApi.Logging;
using OrderApi.Services;

namespace OrderApi.Tests;

/// <summary>A bank that gives the answers a test asked for, then approves everything.</summary>
public class FakeBank : IPaymentGateway
{
    public Queue<PaymentAnswer> Answers { get; } = new();
    public bool Crash { get; set; }

    public Task<PaymentAnswer> ChargeAsync(decimal amount, decimal cardLimit)
    {
        if (Crash)
            throw new InvalidOperationException("secret detail\nsecond line");
        return Task.FromResult(Answers.TryDequeue(out var answer) ? answer : PaymentAnswer.Approved);
    }
}

/// <summary>A clock the tests move forward by hand (the fault switch's time limit).</summary>
public class FakeClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>
/// The real API on a real PostgreSQL (TempPostgres), with its own database and log folder.
/// Every test gets a fresh database. Nothing here deletes one: they disappear with the temporary server.
/// </summary>
public class TestApp(TempPostgres postgres) : WebApplicationFactory<Program>
{
    public const string Key = "test-key";

    private readonly string _connection = postgres.NewDatabase();
    private readonly string _logs = Directory.CreateTempSubdirectory("orderapi-test-").FullName;

    public FakeBank Bank { get; } = new();
    public FakeClock Clock { get; } = new();

    /// <summary>Where the app sends its log lines (a fake detection API in the tests); null = shipping off.</summary>
    public string? ShipTo { get; init; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("ConnectionStrings:DefaultConnection", _connection);  // wins over appsettings.json
        builder.UseSetting("Logs:Folder", _logs);
        builder.UseSetting("ApiKey", Key);
        builder.UseSetting($"{LogShipper.Section}:Url", ShipTo ?? "");  // never the real detection API
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IPaymentGateway>();
            services.AddSingleton<IPaymentGateway>(Bank);
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Clock);
        });
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        var host = base.CreateHost(builder);
        using var scope = host.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDb>().Database;

        // Never run a test on the real database, whatever the settings say
        if (database.GetConnectionString() != _connection)
            throw new InvalidOperationException("The tests must use the temporary database.");

        database.Migrate();  // the same migration scripts that create the real database
        return host;
    }

    public HttpClient Client()
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Add(ApiKeyCheck.Header, Key);
        return client;
    }

    public async Task<T> Db<T>(Func<AppDb, Task<T>> query)
    {
        using var scope = Services.CreateScope();
        return await query(scope.ServiceProvider.GetRequiredService<AppDb>());
    }

    public Task<int> Stock(int productId) => Db(async db => (await db.Products.FindAsync(productId))!.Stock);

    public string[] LogLines() => Directory.GetFiles(_logs).SelectMany(path =>
    {
        using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
        return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r'));
    }).ToArray();

    /// <summary>The "LEVEL first-word" of every line of one request, in order.</summary>
    public string[] Steps(HttpResponseMessage response) => LogLines()
        .Select(line => line.Split(' ', 5))
        .Where(f => f[2] == response.Headers.GetValues(RequestLog.Header).Single())
        .Select(f => $"{f[1]} {f[4].Split(' ')[0]}").ToArray();

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        NpgsqlConnection.ClearAllPools();
        Directory.Delete(_logs, recursive: true);
        GC.SuppressFinalize(this);
    }
}

public static class Calls
{
    public static Task<HttpResponseMessage> Order(this HttpClient client, int customer, params (int Product, int Quantity)[] items) =>
        client.PostAsJsonAsync("/orders", new
        {
            customerId = customer,
            items = items.Select(i => new { productId = i.Product, quantity = i.Quantity }),
        });

    public static Task<HttpResponseMessage> Cancel(this HttpClient client, int order) =>
        client.PostAsync($"/orders/{order}/cancel", null);

    public static async Task<int> Id(this HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
}
