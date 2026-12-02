namespace Processing.Application.Acquirer;

/// <summary>Porta para o adquirente. Recusa é resultado; falha técnica (5xx, timeout) é exceção.</summary>
public interface IAcquirerClient
{
    /// <summary>Autoriza com <c>Idempotency-Key</c> = <paramref name="paymentId"/>: repetir devolve o mesmo resultado (AQI-01).</summary>
    Task<AcquirerResult> AuthorizeAsync(Guid paymentId, long amountInCents, string cardToken, CancellationToken ct);

    /// <summary>Resultado já dado pelo adquirente para o pagamento, ou <c>null</c> se ele não o conhece (404).</summary>
    Task<AcquirerResult?> GetAuthorizationAsync(Guid paymentId, CancellationToken ct);
}

public sealed record AcquirerResult(bool Approved, string? TransactionId, string? Reason)
{
    public static AcquirerResult Approval(string transactionId) => new(true, transactionId, null);

    public static AcquirerResult Decline(string reason) => new(false, null, reason);
}
