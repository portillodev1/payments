using BuildingBlocks.Messaging.Outbox;
using BuildingBlocks.Persistence;
using Microsoft.EntityFrameworkCore;
using Processing.Application;
using Processing.Domain;

namespace Processing.Infrastructure.Persistence;

internal sealed class ProcessingDbContext(DbContextOptions<ProcessingDbContext> options)
    : DbContext(options), IProcessingDbContext
{
    public const string Schema = "processing";

    public DbSet<PaymentAttempt> Attempts => Set<PaymentAttempt>();

    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(ProcessingDbContext).Assembly);
        modelBuilder.ConfigureOutbox();
        modelBuilder.ConfigureInbox();
        modelBuilder.ConfigureDeadLetters();
    }
}
