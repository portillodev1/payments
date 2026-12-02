using System.Text.Json;

namespace Payments.Application.Timeline;

/// <summary>
/// Entrada da linha do tempo do pagamento (<c>payments.payment_events</c>), gravada pelo Payments na mesma transação
/// de cada mudança (EVT-03). <see cref="Data"/> é JSON com os dados do evento, ou nulo quando não há dado extra.
/// </summary>
public sealed class PaymentEvent
{
    private static readonly JsonSerializerOptions DataJson = new(JsonSerializerDefaults.Web);

    private PaymentEvent()
    {
    }

    public Guid Id { get; private set; }

    public Guid PaymentId { get; private set; }

    public string Type { get; private set; } = default!;

    public DateTimeOffset OccurredAt { get; private set; }

    public string? Data { get; private set; }

    public static PaymentEvent Requested(Guid paymentId, DateTimeOffset now) =>
        New(paymentId, "PaymentRequested", now, data: null);

    public static PaymentEvent Authorized(Guid paymentId, string acquirerTransactionId, DateTimeOffset now) =>
        New(paymentId, "PaymentAuthorized", now, new { acquirerTransactionId });

    public static PaymentEvent Declined(Guid paymentId, string reason, DateTimeOffset now) =>
        New(paymentId, "PaymentDeclined", now, new { reason });

    public static PaymentEvent StatusCheckRequested(Guid paymentId, DateTimeOffset now) =>
        New(paymentId, "PaymentStatusCheckRequested", now, data: null);

    private static PaymentEvent New(Guid paymentId, string type, DateTimeOffset now, object? data) => new()
    {
        Id = Guid.CreateVersion7(),
        PaymentId = paymentId,
        Type = type,
        OccurredAt = now,
        Data = data is null ? null : JsonSerializer.Serialize(data, DataJson),
    };
}
