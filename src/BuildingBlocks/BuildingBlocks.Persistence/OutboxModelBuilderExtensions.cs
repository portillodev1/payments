using BuildingBlocks.Messaging.Outbox;
using Microsoft.EntityFrameworkCore;

namespace BuildingBlocks.Persistence;

public static class OutboxModelBuilderExtensions
{
    /// <summary>Mapeia <see cref="OutboxMessage"/> na tabela outbox_messages do schema padrão do DbContext.</summary>
    /// <remarks>Assume a convenção snake_case (EFCore.NamingConventions) no DbContext.</remarks>
    public static ModelBuilder ConfigureOutbox(this ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<OutboxMessage>(e =>
        {
            e.ToTable("outbox_messages");
            e.HasKey(m => m.Id);
            e.Property(m => m.Id).ValueGeneratedNever();
            e.Property(m => m.Topic).HasMaxLength(200);
            e.Property(m => m.Key).HasMaxLength(200);
            e.Property(m => m.Type).HasMaxLength(200);
            e.Property(m => m.Payload).HasColumnType("jsonb");
            e.HasIndex(m => m.OccurredAt).HasFilter("processed_at IS NULL");
        });
        return modelBuilder;
    }
}
