using BuildingBlocks.Abstractions;

namespace BuildingBlocks.Messaging.Consumer;

public interface IIntegrationEventHandler<in TEvent>
    where TEvent : IIntegrationEvent
{
    Task Handle(TEvent evt, CancellationToken ct);
}
