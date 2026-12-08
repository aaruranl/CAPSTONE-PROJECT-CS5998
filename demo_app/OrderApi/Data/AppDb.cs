using Microsoft.EntityFrameworkCore;

namespace OrderApi.Data;

public class AppDb(DbContextOptions<AppDb> options) : DbContext(options)
{
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<OrderItem> OrderItems => Set<OrderItem>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<Shipment> Shipments => Set<Shipment>();

    protected override void ConfigureConventions(ModelConfigurationBuilder config) =>
        config.Properties<decimal>().HavePrecision(10, 2);

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<Order>().Property(o => o.Status).HasConversion<string>().HasMaxLength(20);
        model.Entity<Order>().HasOne<Customer>().WithMany().HasForeignKey(o => o.CustomerId);
        model.Entity<OrderItem>().HasOne<Product>().WithMany().HasForeignKey(i => i.ProductId);

        // One payment and one shipment per order. The database enforces it, not only the code.
        model.Entity<Payment>().HasOne<Order>().WithOne().HasForeignKey<Payment>(p => p.OrderId);
        model.Entity<Shipment>().HasOne<Order>().WithOne().HasForeignKey<Shipment>(s => s.OrderId);

        // The last line of defence against selling more than there is
        model.Entity<Product>().ToTable(t => t.HasCheckConstraint("ck_products_stock", "\"Stock\" >= 0"));

        // First customers and products: part of the migration.
        // Every 10th customer has a low card limit, so some payments are declined in NORMAL use.
        model.Entity<Customer>().HasData(Enumerable.Range(1, 50).Select(n =>
            new Customer { Id = n, Name = $"Customer {n}", CardLimit = n % 10 == 0 ? 60 : 5000 }));
        model.Entity<Product>().HasData(Enumerable.Range(1, 20).Select(n =>
            new Product { Id = n, Name = $"Product {n}", Price = 4.99m + 3 * n, Stock = 200 }));
    }
}
