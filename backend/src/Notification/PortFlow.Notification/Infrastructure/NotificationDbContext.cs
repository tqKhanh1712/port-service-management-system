using Microsoft.EntityFrameworkCore;
using NotificationEntity = PortFlow.Notification.Domain.Notification;

namespace PortFlow.Notification.Infrastructure;

public sealed class NotificationDbContext(DbContextOptions<NotificationDbContext> options) : DbContext(options)
{
    public DbSet<NotificationEntity> Notifications => Set<NotificationEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("notification");
        modelBuilder.Entity<NotificationEntity>(n =>
        {
            n.ToTable("notification");
            n.HasKey(x => x.Id);
            n.Property(x => x.Id).ValueGeneratedNever();
            n.Property(x => x.Type).IsRequired();
            n.Property(x => x.Title).IsRequired();
            n.Property(x => x.Body).IsRequired();
            n.Property(x => x.CreatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
            n.HasAlternateKey(x => new { x.RecipientUserId, x.SourceEventId, x.Type })
                .HasName("uq_notification_recipient_event_type");
            n.HasIndex(x => new { x.RecipientUserId, x.CreatedAt, x.Id }, "ix_notification_recipient_time")
                .IsDescending(false, true, true);
            n.HasIndex(x => new { x.RecipientUserId, x.CreatedAt, x.Id }, "ix_notification_unread")
                .IsDescending(false, true, true).HasFilter("read_at IS NULL");
        });
    }
}
