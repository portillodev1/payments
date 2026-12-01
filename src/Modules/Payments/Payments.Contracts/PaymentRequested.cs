using BuildingBlocks.Abstractions;

namespace Payments.Contracts;

public sealed record PaymentRequested(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid PaymentId,
    string MerchantId,
    long AmountInCents,
    string Currency,
    string CardToken) : IIntegrationEvent;
