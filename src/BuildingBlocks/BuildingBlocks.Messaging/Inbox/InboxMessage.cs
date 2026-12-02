namespace BuildingBlocks.Messaging.Inbox;

/// <summary>
/// Evento já processado pelo módulo (PK = <c>event-id</c>). Gravado na mesma transação dos efeitos do handler,
/// para que uma nova entrega do mesmo evento seja reconhecida como duplicada.
/// </summary>
public sealed class InboxMessage
{
    public Guid Id { get; init; }

    public required string EventType { get; init; }

    public DateTimeOffset ProcessedAt { get; init; }
}
