using Payments.Domain;

namespace Payments.Application.Get;

public sealed record PaymentResponse(
    Guid Id,
    string MerchantId,
    long AmountInCents,
    string Currency,
    string Status,
    string? AcquirerTransactionId,
    string? DeclineReason,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt)
{
    public static PaymentResponse From(Payment p) => new(
        p.Id, p.MerchantId, p.AmountInCents, p.Currency, p.Status.ToString(),
        p.AcquirerTransactionId, p.DeclineReason, p.CreatedAt, p.UpdatedAt);
}
