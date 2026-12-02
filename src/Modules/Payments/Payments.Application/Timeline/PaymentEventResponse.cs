using System.Text.Json;

namespace Payments.Application.Timeline;

/// <summary>Item de <c>GET /payments/{id}/events</c>: <c>{ type, occurredAt, data }</c> (EVT-01).</summary>
public sealed record PaymentEventResponse(string Type, DateTimeOffset OccurredAt, JsonElement? Data)
{
    public static PaymentEventResponse From(PaymentEvent e) => new(
        e.Type, e.OccurredAt, e.Data is null ? null : JsonDocument.Parse(e.Data).RootElement.Clone());
}
