using System.Collections.Concurrent;
using System.Net;
using Processing.Application.Acquirer;

namespace IntegrationTests.Infrastructure;

/// <summary>
/// Adquirente fake determinístico por token (rules/testing.md #4), no lugar do HttpClient real:
/// <c>tok_approved</c> aprova com <see cref="TransactionIdFor"/>, <c>tok_declined</c> recusa por
/// <c>insufficient_funds</c>, <c>tok_error</c> falha como um 503 (a menos que o pagamento esteja em
/// <see cref="Recovered"/>, que simula o adquirente corrigido). Guarda cada chamada recebida.
/// </summary>
public sealed class FakeAcquirerClient : IAcquirerClient
{
    public ConcurrentQueue<(Guid PaymentId, long AmountInCents, string CardToken)> Calls { get; } = new();

    /// <summary>Pagamentos cujo <c>tok_error</c> passa a aprovar (adquirente "corrigido" antes de um reprocess).</summary>
    public ConcurrentDictionary<Guid, bool> Recovered { get; } = new();

    public static string TransactionIdFor(Guid paymentId) => $"acq_fake_{paymentId:N}";

    public Task<AcquirerResult> AuthorizeAsync(Guid paymentId, long amountInCents, string cardToken, CancellationToken ct)
    {
        Calls.Enqueue((paymentId, amountInCents, cardToken));
        if (cardToken == "tok_error" && Recovered.ContainsKey(paymentId))
            return Task.FromResult(AcquirerResult.Approval(TransactionIdFor(paymentId)));
        return cardToken switch
        {
            "tok_approved" => Task.FromResult(AcquirerResult.Approval(TransactionIdFor(paymentId))),
            "tok_declined" => Task.FromResult(AcquirerResult.Decline("insufficient_funds")),
            "tok_error" => throw new HttpRequestException("Adquirente indisponível", null, HttpStatusCode.ServiceUnavailable),
            _ => Task.FromResult(AcquirerResult.Decline("invalid_card")),
        };
    }
}
