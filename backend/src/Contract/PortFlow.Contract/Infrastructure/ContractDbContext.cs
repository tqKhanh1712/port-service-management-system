using Microsoft.EntityFrameworkCore;

using PortFlow.Contract.Domain;
using PortFlow.Shared.Persistence;

using ContractEntity = PortFlow.Contract.Domain.Contract;

namespace PortFlow.Contract.Infrastructure;

public sealed class ContractDbContext(DbContextOptions<ContractDbContext> options) : DbContext(options)
{
    public DbSet<ContractEntity> Contracts => Set<ContractEntity>();
    public DbSet<Addendum> Addenda => Set<Addendum>();
    public DbSet<ContractTerms> Terms => Set<ContractTerms>();
    public DbSet<ContractActivePeriod> ActivePeriods => Set<ContractActivePeriod>();
    public DbSet<ContractVersion> Versions => Set<ContractVersion>();
    internal DbSet<ApprovedDocument> ApprovedDocuments => Set<ApprovedDocument>();
    internal DbSet<DocumentSigningBinding> SigningBindings => Set<DocumentSigningBinding>();

    protected override void OnModelCreating(ModelBuilder m)
    {
        m.HasDefaultSchema("contract");
        m.Entity<ContractEntity>(e =>
        {
            e.ToTable("contract");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Status).HasConversion<string>();
            e.Property(x => x.SigningState).HasConversion<string>();
            e.Property(x => x.RequiresESign).HasColumnName("requires_esign");
            e.Property(x => x.Value).HasPrecision(18, 2);
            e.Ignore(x => x.PaymentTerms);
            e.Ignore(x => x.Services);
            e.HasMany<ContractServiceLine>("_services").WithOne().HasForeignKey("ContractId").IsRequired().OnDelete(DeleteBehavior.Cascade);
            e.Navigation("_services").AutoInclude();
        });
        m.Entity<ContractServiceLine>(e =>
        {
            e.ToTable("contract_service");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property<Guid>("ContractId");
        });
        m.Entity<Addendum>(e =>
        {
            e.ToTable("addendum");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Status).HasConversion<string>();
            e.Property(x => x.SigningState).HasConversion<string>();
            e.Property(x => x.RequiresESign).HasColumnName("requires_esign");
            e.Property(x => x.Type).HasConversion<string>();
            e.Property(x => x.ChangesJson).HasColumnName("changes").HasColumnType("jsonb");
            e.Ignore(x => x.Changes);
            e.Property(x => x.SubmitConfigSnapshot).HasColumnType("jsonb");
        });
        m.Entity<ContractTerms>(e =>
        {
            e.ToTable("contract_terms");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
        });
        m.Entity<ContractVersion>(e =>
        {
            e.ToTable("contract_version");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.SnapshotJson).HasColumnName("snapshot").HasColumnType("jsonb");
        });
        m.Entity<ApprovedDocument>(e =>
        {
            e.ToTable("approved_document");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.SnapshotJson).HasColumnName("snapshot").HasColumnType("jsonb");
            e.Property(x => x.PdfBytes).HasColumnType("bytea");
            e.HasIndex(x => new { x.DocumentType, x.DocumentId, x.Revision }).IsUnique()
                .HasDatabaseName("uq_approved_document_revision");
        });
        m.Entity<ContractActivePeriod>(e => { e.ToTable("contract_active_period"); e.HasKey(x => x.Id); e.Property(x => x.Id).ValueGeneratedNever(); });
        m.Entity<DocumentSigningBinding>(e => { e.ToTable("document_signing_binding"); e.HasKey(x => x.SessionId); e.Property(x => x.SessionId).ValueGeneratedNever(); });
        m.ApplyAggregateRootConventions();
    }
}