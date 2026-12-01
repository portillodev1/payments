using System.Collections.Concurrent;
using System.Net;
using Processing.Application.Acquirer;

namespace IntegrationTests.Infrastructure;

/// <summary>
/// Adquirente fake determinístico por token (rules/testing.md #4), no lugar do HttpClient real:
/// <c>tok_approved</c> aprova com <see cref="TransactionIdFor"/>, <c>tok_declined</c> recusa por
/// <c>insufficient_funds</c>, <c>tok_error</c> falha como um 503. Guarda cada chamada recebida.
/// </summary>
public sealed class FakeAcquirerClient : IAcquirerClient
{
    public ConcurrentQueue<(Guid PaymentId, long AmountInCents, string CardToken)> Calls { get; } = new();

    public static string TransactionIdFor(Guid paymentId) => $"acq_fake_{paymentId:N}";

    public Task<AcquirerResult> AuthorizeAsync(Guid paymentId, long amountInCents, string cardToken, CancellationToken ct)
    {
        Calls.Enqueue((paymentId, amountInCents, cardToken));
        return cardToken switch
        {
            "tok_approved" => Task.FromResult(AcquirerResult.Approval(TransactionIdFor(paymentId))),
            "tok_declined" => Task.FromResult(AcquirerResult.Decline("insufficient_funds")),
            "tok_error" => throw new HttpRequestException("Adquirente indisponível", null, HttpStatusCode.ServiceUnavailable),
            _ => Task.FromResult(AcquirerResult.Decline("invalid_card")),
        };
    }
}
