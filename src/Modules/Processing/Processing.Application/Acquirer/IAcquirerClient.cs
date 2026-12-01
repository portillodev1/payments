namespace Processing.Application.Acquirer;

/// <summary>Porta para o adquirente. Recusa é resultado; falha técnica (5xx, timeout) é exceção.</summary>
public interface IAcquirerClient
{
    Task<AcquirerResult> AuthorizeAsync(Guid paymentId, long amountInCents, string cardToken, CancellationToken ct);
}

public sealed record AcquirerResult(bool Approved, string? TransactionId, string? Reason)
{
    public static AcquirerResult Approval(string transactionId) => new(true, transactionId, null);

    public static AcquirerResult Decline(string reason) => new(false, null, reason);
}
