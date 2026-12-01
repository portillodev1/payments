using System.Net.Http.Json;
using Processing.Application.Acquirer;

namespace Processing.Infrastructure.Acquirer;

/// <summary>Anti-corruption layer: traduz o JSON do adquirente para <see cref="AcquirerResult"/>.</summary>
internal sealed class AcquirerClient(HttpClient http) : IAcquirerClient
{
    public async Task<AcquirerResult> AuthorizeAsync(Guid paymentId, long amountInCents, string cardToken, CancellationToken ct)
    {
        using var response = await http.PostAsJsonAsync(
            "/authorizations", new AuthorizationRequest(paymentId, amountInCents, cardToken), ct);
        response.EnsureSuccessStatusCode();   // 5xx é falha técnica: a mensagem será reprocessada (PRC-04)

        var body = await response.Content.ReadFromJsonAsync<AuthorizationResponse>(ct)
            ?? throw new InvalidOperationException("Adquirente respondeu sem corpo.");

        return body.Status switch
        {
            "approved" => AcquirerResult.Approval(body.TransactionId
                ?? throw new InvalidOperationException("Aprovação sem transactionId.")),
            "declined" => AcquirerResult.Decline(body.Reason
                ?? throw new InvalidOperationException("Recusa sem reason.")),
            _ => throw new InvalidOperationException($"Status desconhecido do adquirente: {body.Status}."),
        };
    }

    private sealed record AuthorizationRequest(Guid PaymentId, long AmountInCents, string CardToken);

    private sealed record AuthorizationResponse(string Status, string? TransactionId, string? Reason);
}
