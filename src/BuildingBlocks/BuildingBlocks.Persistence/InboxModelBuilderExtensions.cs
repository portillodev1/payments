using BuildingBlocks.Messaging.Inbox;
using Microsoft.EntityFrameworkCore;

namespace BuildingBlocks.Persistence;

public static class InboxModelBuilderExtensions
{
    /// <summary>Mapeia <see cref="InboxMessage"/> na tabela inbox_messages do schema padrão do DbContext.</summary>
    /// <remarks>Assume a convenção snake_case (EFCore.NamingConventions) no DbContext.</remarks>
    public static ModelBuilder ConfigureInbox(this ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<InboxMessage>(e =>
        {
            e.ToTable("inbox_messages");
            e.HasKey(m => m.Id);
            e.Property(m => m.Id).ValueGeneratedNever();
            e.Property(m => m.EventType).HasMaxLength(200);
        });
        return modelBuilder;
    }
}
