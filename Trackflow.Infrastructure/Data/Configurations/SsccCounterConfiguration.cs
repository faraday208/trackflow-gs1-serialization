using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Trackflow.Domain.Entities;

namespace Trackflow.Infrastructure.Data.Configurations;

public class SsccCounterConfiguration : IEntityTypeConfiguration<SsccCounter>
{
    public void Configure(EntityTypeBuilder<SsccCounter> builder)
    {
        builder.ToTable("SsccCounters");

        builder.HasKey(c => c.CompanyPrefix);

        builder.Property(c => c.CompanyPrefix)
            .HasMaxLength(7);
    }
}
