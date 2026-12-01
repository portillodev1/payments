using System.ComponentModel.DataAnnotations;

namespace Payments.Application.Create;

public sealed record CreatePaymentRequest(
    [property: Required] string MerchantId,
    [property: Range(1, long.MaxValue)] long AmountInCents,
    [property: Required] string Currency,
    [property: Required] string CardToken);

public sealed record CreatePaymentResponse(Guid Id, string Status);
