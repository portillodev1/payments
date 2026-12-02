using System.Text;
using BuildingBlocks.Abstractions;
using BuildingBlocks.Messaging.Outbox;
using BuildingBlocks.Persistence;
using Confluent.Kafka;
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

/// <summary>Efeito gravado por um handler de teste, para provar que efeito e inbox são confirmados juntos.</summary>
public sealed class TestEffect
{
    public Guid Id { get; init; }

    public Guid EventId { get; init; }
}

/// <summary>DbContext de teste de um "módulo" consumidor (inbox + efeitos), num banco próprio ("consumer_tests").</summary>
public sealed class TestConsumerDbContext(DbContextOptions<TestConsumerDbContext> options) : DbContext(options)
{
    public const string DatabaseName = "consumer_tests";
    public const string Schema = "consumer_tests";

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.Entity<TestEffect>(e => e.ToTable("test_effects"));
        modelBuilder.ConfigureInbox();
        modelBuilder.ConfigureDeadLetters();
    }
}

public static class TestMessages
{
    /// <summary>Mensagem como o OutboxPublisher produziria: payload JSON e headers event-id/event-type.</summary>
    public static Message<string, string> From<T>(T evt, string topic)
        where T : IIntegrationEvent
    {
        var outbox = OutboxMessage.From(evt, topic, evt.EventId.ToString());
        return new Message<string, string>
        {
            Key = outbox.Key,
            Value = outbox.Payload,
            Headers = new Headers
            {
                { "event-id", Encoding.UTF8.GetBytes(outbox.Id.ToString()) },
                { "event-type", Encoding.UTF8.GetBytes(outbox.Type) },
            },
        };
    }

    public static string? Header(Message<string, string> message, string name) =>
        message.Headers.TryGetLastBytes(name, out var bytes) ? Encoding.UTF8.GetString(bytes) : null;
}
