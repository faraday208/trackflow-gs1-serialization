using Microsoft.EntityFrameworkCore;
using Trackflow.Domain.Entities;
using Trackflow.Shared.Enums;

namespace Trackflow.Infrastructure.Data;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options)
    {
    }

    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<WorkOrder> WorkOrders => Set<WorkOrder>();
    public DbSet<SerialNumber> SerialNumbers => Set<SerialNumber>();
    public DbSet<PackingUnit> PackingUnits => Set<PackingUnit>();
    public DbSet<SsccCounter> SsccCounters => Set<SsccCounter>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);

        // Soft delete: every entity hides its deleted rows. All entities carry the same filter, so required
        // navigations (product -> customer, work order -> product, ...) never point at a filtered-out principal
        // without the dependent being filtered as well.
        modelBuilder.Entity<Customer>().HasQueryFilter(e => !e.IsDeleted);
        modelBuilder.Entity<Product>().HasQueryFilter(e => !e.IsDeleted);
        modelBuilder.Entity<WorkOrder>().HasQueryFilter(e => !e.IsDeleted);
        modelBuilder.Entity<SerialNumber>().HasQueryFilter(e => !e.IsDeleted);
        modelBuilder.Entity<PackingUnit>().HasQueryFilter(e => !e.IsDeleted);

        SeedData(modelBuilder);
    }

    public override int SaveChanges()
    {
        UpdateTimestamps();
        return base.SaveChanges();
    }

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        UpdateTimestamps();
        return base.SaveChangesAsync(cancellationToken);
    }

    private void UpdateTimestamps()
    {
        var entries = ChangeTracker.Entries<BaseEntity>();

        foreach (var entry in entries)
        {
            if (entry.State == EntityState.Added)
            {
                // A row that already carries its creation time keeps it (the demo seed writes history in the past)
                if (entry.Entity.CreatedAt == default)
                    entry.Entity.CreatedAt = DateTime.UtcNow;
            }
            else if (entry.State == EntityState.Modified)
            {
                entry.Entity.UpdatedAt = DateTime.UtcNow;
            }
        }
    }

    private static void SeedData(ModelBuilder modelBuilder)
    {
        var customerId = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var product1Id = Guid.Parse("22222222-2222-2222-2222-222222222222");
        var product2Id = Guid.Parse("33333333-3333-3333-3333-333333333333");
        var workOrderId = Guid.Parse("44444444-4444-4444-4444-444444444444");

        modelBuilder.Entity<Customer>().HasData(new Customer
        {
            Id = customerId,
            CompanyName = "Demo Company Ltd.",
            GLN = "8690000000005",
            Description = "Demo customer",
            CreatedAt = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc)
        });

        modelBuilder.Entity<Product>().HasData(
            new Product
            {
                Id = product1Id,
                CustomerId = customerId,
                GTIN = "08690000000012",
                Name = "Demo Product 1",
                CreatedAt = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc)
            },
            new Product
            {
                Id = product2Id,
                CustomerId = customerId,
                GTIN = "08690000000029",
                Name = "Demo Product 2",
                CreatedAt = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc)
            }
        );

        modelBuilder.Entity<WorkOrder>().HasData(new WorkOrder
        {
            Id = workOrderId,
            ProductId = product1Id,
            Quantity = 100,
            LotNumber = "LOT001",
            ExpiryDate = new DateTime(2026, 12, 31, 0, 0, 0, DateTimeKind.Utc),
            SerialStart = 1,
            Status = WorkOrderStatus.Created,
            BoxCapacity = 10,
            PalletCapacity = 10,
            CreatedAt = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc)
        });
    }
}
