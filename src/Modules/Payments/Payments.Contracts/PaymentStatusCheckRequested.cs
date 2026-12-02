using BuildingBlocks.Abstractions;

namespace Payments.Contracts;

/// <summary>Pagamento preso em <c>Pending</c>: o Processing deve reconsultar o adquirente (STK-02, STK-03).</summary>
public sealed record PaymentStatusCheckRequested(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid PaymentId) : IIntegrationEvent;
