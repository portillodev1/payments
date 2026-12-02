using System.Text;
using System.Text.Json;
using BuildingBlocks.Abstractions;
using Confluent.Kafka;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BuildingBlocks.Messaging.Consumer;

/// <summary>Liga um valor do header <c>event-type</c> ao handler do evento, montado no registro do módulo.</summary>
internal sealed record IntegrationEventRegistration(
    string EventType,
    Func<IServiceProvider, string, CancellationToken, Task> Dispatch)
{
    public static IntegrationEventRegistration For<TEvent>()
        where TEvent : IIntegrationEvent =>
        new(typeof(TEvent).Name, async (services, payload, ct) =>
        {
            var evt = JsonSerializer.Deserialize<TEvent>(payload, IntegrationEventJson.Options)
                ?? throw new InvalidOperationException($"Payload vazio para {typeof(TEvent).Name}.");
            await services.GetRequiredService<IIntegrationEventHandler<TEvent>>().Handle(evt, ct);
        });
}

/// <summary>Desserializa a mensagem no tipo indicado pelo header <c>event-type</c> e chama o handler registrado.</summary>
internal sealed class IntegrationEventDispatcher(
    IEnumerable<IntegrationEventRegistration> registrations,
    ILogger<IntegrationEventDispatcher> logger)
{
    private readonly Dictionary<string, IntegrationEventRegistration> _byType =
        registrations.ToDictionary(r => r.EventType, StringComparer.Ordinal);

    /// <summary>Indica se há handler registrado para o <c>event-type</c> da mensagem.</summary>
    public bool CanDispatch(Message<string, string> message) =>
        EventTypeOf(message) is { } eventType && _byType.ContainsKey(eventType);

    public async Task DispatchAsync(Message<string, string> message, IServiceProvider scopedServices, CancellationToken ct)
    {
        var eventType = EventTypeOf(message);
        if (eventType is null || !_byType.TryGetValue(eventType, out var registration))
        {
            logger.LogWarning("Mensagem sem handler para event-type {EventType}; ignorada", eventType);
            return;
        }

        await registration.Dispatch(scopedServices, message.Value, ct);
    }

    private static string? EventTypeOf(Message<string, string> message) =>
        message.Headers?.TryGetLastBytes("event-type", out var bytes) == true ? Encoding.UTF8.GetString(bytes) : null;
}
