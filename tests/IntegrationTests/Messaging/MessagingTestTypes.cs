using BuildingBlocks.Abstractions;
using BuildingBlocks.Persistence;
using Microsoft.EntityFrameworkCore;

namespace IntegrationTests.Messaging;

public sealed record MessagingTestEvent(Guid EventId, DateTimeOffset OccurredAt, string Text) : IIntegrationEvent;

/// <summary>DbContext de teste só com a outbox, num banco próprio ("messaging_tests").</summary>
public sealed class TestOutboxDbContext(DbContextOptions<TestOutboxDbContext> options) : DbContext(options)
{
    public const string Schema = "messaging_tests";

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.ConfigureOutbox();
    }
}
