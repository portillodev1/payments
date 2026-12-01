using System.Text.Json;
using BuildingBlocks.Abstractions;

namespace BuildingBlocks.Messaging.Outbox;

/// <summary>Evento gravado na mesma transação do agregado e publicado depois pelo OutboxPublisher.</summary>
public sealed class OutboxMessage
{
    public Guid Id { get; init; }

    public required string Topic { get; init; }

    public required string Key { get; init; }

    public required string Type { get; init; }

    public required string Payload { get; init; }

    public DateTimeOffset OccurredAt { get; init; }

    public DateTimeOffset? ProcessedAt { get; set; }

    public string? Error { get; set; }

    public static OutboxMessage From<T>(T evt, string topic, string key)
        where T : IIntegrationEvent
    {
        var type = evt.GetType();
        return new OutboxMessage
        {
            Id = evt.EventId,
            Topic = topic,
            Key = key,
            Type = type.Name,
            Payload = JsonSerializer.Serialize(evt, type, IntegrationEventJson.Options),
            OccurredAt = evt.OccurredAt,
        };
    }
}
