using Microsoft.EntityFrameworkCore;
using OrderApi.Data;

namespace OrderApi.Tests;

/// <summary>The migration scripts in OrderApi/Data/Migrations.</summary>
[Collection(PostgresTests.Name)]
public class DatabaseTests(TempPostgres postgres)
{
    private AppDb NewDb() => new(new DbContextOptionsBuilder<AppDb>().UseNpgsql(postgres.NewDatabase()).Options);

    [Fact]
    public async Task The_migration_creates_the_tables_and_the_first_rows()
    {
        await using var db = NewDb();
        await db.Database.MigrateAsync();

        Assert.Equal(50, await db.Customers.CountAsync());
        Assert.Equal(5, await db.Customers.CountAsync(c => c.CardLimit == 60));
        Assert.Equal(20, await db.Products.CountAsync(p => p.Stock == 200));
        Assert.Equal(0, await db.Orders.CountAsync());
    }

    [Fact]
    public async Task Applying_it_again_keeps_the_data()
    {
        await using var db = NewDb();
        await db.Database.MigrateAsync();
        await db.Products.ExecuteUpdateAsync(set => set.SetProperty(p => p.Stock, 3));

        await db.Database.MigrateAsync();

        Assert.Equal(20, await db.Products.CountAsync(p => p.Stock == 3));
    }

    [Fact]
    public void The_migrations_are_up_to_date_with_the_code()
    {
        using var db = NewDb();
        Assert.False(db.Database.HasPendingModelChanges(), "Run: dotnet ef migrations add <Name> -o Data/Migrations");
    }

    [Fact]
    public async Task The_database_itself_refuses_negative_stock_and_a_second_payment()
    {
        await using var db = NewDb();
        await db.Database.MigrateAsync();
        await Assert.ThrowsAnyAsync<Exception>(() => db.Products.ExecuteUpdateAsync(set => set.SetProperty(p => p.Stock, -1)));

        var order = new Order { CustomerId = 1 };
        db.Orders.Add(order);
        await db.SaveChangesAsync();
        db.Payments.Add(new Payment { OrderId = order.Id, Amount = 5 });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        db.Payments.Add(new Payment { OrderId = order.Id, Amount = 5 });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task The_tests_do_not_use_the_real_database()
    {
        await using var app = new TestApp(postgres);
        Assert.Equal("test", await app.Db(db => db.Database.SqlQuery<string>($"SELECT current_user::text AS \"Value\"").SingleAsync()));
    }
}
