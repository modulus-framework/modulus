using Microsoft.EntityFrameworkCore;

namespace Modulus.Messaging.Outbox.EntityFrameworkCore;

public static class MessagingOutboxModelBuilderExtensions
{
    // With Endpoint (256) this stays inside the index key limits of SQL Server (1700 bytes) and MySQL (3072 bytes).
    internal const int PartitionKeyLength = 400;
    internal const int LastErrorLength = 2000;

    /// <summary>Maps <see cref="OutboxRecord"/> into the producing service's DbContext. Call it from <c>OnModelCreating</c>.</summary>
    public static ModelBuilder ApplyModulusMessagingOutbox(this ModelBuilder modelBuilder, string tableName = "messaging_outbox")
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        ArgumentException.ThrowIfNullOrWhiteSpace(tableName);

        modelBuilder.Entity<OutboxRecord>(b =>
        {
            b.ToTable(tableName);
            b.HasKey(r => r.MessageId);
            b.Property(r => r.Endpoint).HasMaxLength(256).IsRequired();
            b.Property(r => r.ConsumerKey).HasMaxLength(512);
            b.Property(r => r.MessageType).HasMaxLength(1024).IsRequired();
            b.Property(r => r.Body).IsRequired();
            b.Property(r => r.Headers).IsRequired();
            b.Property(r => r.PartitionKey).HasMaxLength(MessagingOutboxModelBuilderExtensions.PartitionKeyLength);
            b.Property(r => r.LastError).HasMaxLength(MessagingOutboxModelBuilderExtensions.LastErrorLength);
            b.HasIndex(r => new { r.Endpoint, r.PartitionKey, r.EnqueuedAt });
            b.HasIndex(r => new { r.Parked, r.LockedUntil, r.EnqueuedAt });
        });

        return modelBuilder;
    }
}
