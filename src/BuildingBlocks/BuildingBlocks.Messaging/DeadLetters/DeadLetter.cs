namespace BuildingBlocks.Messaging.DeadLetters;

public enum DeadLetterStatus
{
    Pending,
    Reprocessed,
}

/// <summary>Mensagem que esgotou as tentativas (ou envenenada), gravada a partir de <c>&lt;módulo&gt;.dlq</c>.</summary>
public sealed class DeadLetter
{
    /// <summary>Header <c>dead-letter-id</c>: uma mensagem da DLQ vira no máximo uma linha.</summary>
    public Guid Id { get; init; }

    public required string OriginalTopic { get; init; }

    public required string Key { get; init; }

    public Guid? EventId { get; init; }

    public string? EventType { get; init; }

    public required string Payload { get; init; }

    public required string Error { get; init; }

    public int Attempts { get; init; }

    public DateTimeOffset FailedAt { get; init; }

    public DeadLetterStatus Status { get; set; } = DeadLetterStatus.Pending;

    public DateTimeOffset? ReprocessedAt { get; set; }
}
