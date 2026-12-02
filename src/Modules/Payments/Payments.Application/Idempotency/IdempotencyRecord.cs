namespace Payments.Application.Idempotency;

/// <summary>
/// Resposta de uma criação bem-sucedida guardada por (<see cref="MerchantId"/>, <see cref="Key"/>), gravada na mesma
/// transação do pagamento e da outbox (IDM-01). É a fonte da verdade da idempotência (AD-006).
/// </summary>
public sealed class IdempotencyRecord
{
    private IdempotencyRecord()
    {
    }

    public string MerchantId { get; private set; } = default!;

    public string Key { get; private set; } = default!;

    /// <summary>SHA-256 (hex) da forma canônica do corpo (<see cref="RequestHash"/>).</summary>
    public string RequestHash { get; private set; } = default!;

    public Guid PaymentId { get; private set; }

    public int StatusCode { get; private set; }

    /// <summary>Corpo JSON da resposta original.</summary>
    public string ResponseBody { get; private set; } = default!;

    public string Location { get; private set; } = default!;

    public DateTimeOffset CreatedAt { get; private set; }

    public static IdempotencyRecord Create(
        string merchantId, string key, string requestHash, Guid paymentId,
        int statusCode, string responseBody, string location, DateTimeOffset now) => new()
        {
            MerchantId = merchantId,
            Key = key,
            RequestHash = requestHash,
            PaymentId = paymentId,
            StatusCode = statusCode,
            ResponseBody = responseBody,
            Location = location,
            CreatedAt = now,
        };
}
