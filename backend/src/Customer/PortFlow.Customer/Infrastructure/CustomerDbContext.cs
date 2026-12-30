using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using PortFlow.Customer.Domain;
using PortFlow.Shared.Config;
using PortFlow.Shared.Persistence;
using CustomerEntity = PortFlow.Customer.Domain.Customer;

namespace PortFlow.Customer.Infrastructure;

public sealed class CustomerDbContext(DbContextOptions<CustomerDbContext> options) : DbContext(options)
{
    public DbSet<CustomerEntity> Customers => Set<CustomerEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("customer");
        modelBuilder.Entity<CustomerEntity>(entity =>
        {
            entity.ToTable("customer");
            entity.HasKey(c => c.Id);
            entity.Property(c => c.Code).HasConversion(c => c.Value, v => CustomerCode.Of(v));
            entity.Property(c => c.TaxCode).HasConversion(c => c.Value, v => TaxCode.Of(v));
            entity.Property(c => c.Status).HasConversion<string>();
            entity.Property(c => c.Representative).HasColumnType("jsonb")
                .HasConversion(v => JsonSerializer.Serialize(v, JsonConfig.Options),
                    v => JsonSerializer.Deserialize<Representative>(v, JsonConfig.Options)!);
            entity.Property(c => c.Contacts).HasColumnType("jsonb")
                .HasConversion(v => JsonSerializer.Serialize(v, JsonConfig.Options),
                    v => JsonSerializer.Deserialize<IReadOnlyList<Contact>>(v, JsonConfig.Options)!)
                .Metadata.SetValueComparer(new ValueComparer<IReadOnlyList<Contact>>(
                    (a, b) => a != null && b != null && a.SequenceEqual(b),
                    v => v.Aggregate(0, (hash, contact) => HashCode.Combine(hash, contact)),
                    v => v.ToArray()));
        });
        modelBuilder.ApplyAggregateRootConventions();
    }
}
