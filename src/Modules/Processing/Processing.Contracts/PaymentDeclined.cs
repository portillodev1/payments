using BuildingBlocks.Abstractions;

namespace Processing.Contracts;

public sealed record PaymentDeclined(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid PaymentId,
    string Reason) : IIntegrationEvent;
