namespace BuildingBlocks.Abstractions;

/// <summary>Evento de integração: contrato público trocado entre módulos pelo Kafka.</summary>
public interface IIntegrationEvent
{
    Guid EventId { get; }

    DateTimeOffset OccurredAt { get; }
}
