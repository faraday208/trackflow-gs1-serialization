using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Trackflow.Domain.Entities;

namespace Trackflow.Infrastructure.Data.Configurations;

public class SerialNumberConfiguration : IEntityTypeConfiguration<SerialNumber>
{
    public void Configure(EntityTypeBuilder<SerialNumber> builder)
    {
        builder.ToTable("SerialNumbers");

        builder.HasKey(s => s.Id);

        builder.Property(s => s.Serial)
            .IsRequired()
            .HasMaxLength(50);

        builder.Property(s => s.GS1Barcode)
            .IsRequired()
            .HasMaxLength(200);

        // A serial is unique within a work order; uniqueness per GTIN across work orders is enforced in WorkOrderService
        builder.HasIndex(s => new { s.WorkOrderId, s.Serial })
            .IsUnique();

        builder.HasIndex(s => s.Serial);

        builder.HasOne(s => s.WorkOrder)
            .WithMany(w => w.SerialNumbers)
            .HasForeignKey(s => s.WorkOrderId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(s => s.PackingUnit)
            .WithMany(p => p.SerialNumbers)
            .HasForeignKey(s => s.PackingUnitId)
            .OnDelete(DeleteBehavior.SetNull);
    }
}
