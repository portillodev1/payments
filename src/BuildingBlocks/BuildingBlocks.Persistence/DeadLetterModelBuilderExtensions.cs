using BuildingBlocks.Messaging.DeadLetters;
using Microsoft.EntityFrameworkCore;

namespace BuildingBlocks.Persistence;

public static class DeadLetterModelBuilderExtensions
{
    /// <summary>Mapeia <see cref="DeadLetter"/> na tabela dead_letters do schema padrão do DbContext.</summary>
    /// <remarks>Assume a convenção snake_case (EFCore.NamingConventions) no DbContext.</remarks>
    public static ModelBuilder ConfigureDeadLetters(this ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<DeadLetter>(e =>
        {
            e.ToTable("dead_letters");
            e.HasKey(m => m.Id);
            e.Property(m => m.Id).ValueGeneratedNever();
            e.Property(m => m.OriginalTopic).HasMaxLength(200);
            e.Property(m => m.Key).HasMaxLength(200);
            e.Property(m => m.EventType).HasMaxLength(200);
            e.Property(m => m.Status).HasConversion<string>().HasMaxLength(20);
            e.HasIndex(m => m.FailedAt);
        });
        return modelBuilder;
    }
}
