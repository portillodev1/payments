using BuildingBlocks.Abstractions;

namespace Processing.Contracts;

public sealed record PaymentAuthorized(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid PaymentId,
    string AcquirerTransactionId) : IIntegrationEvent;
