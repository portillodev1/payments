using System.Net;
using System.Net.Http.Json;
using Processing.Application.Acquirer;

namespace Processing.Infrastructure.Acquirer;

/// <summary>Anti-corruption layer: traduz o JSON do adquirente para <see cref="AcquirerResult"/>.</summary>
internal sealed class AcquirerClient(HttpClient http) : IAcquirerClient
{
    public async Task<AcquirerResult> AuthorizeAsync(Guid paymentId, long amountInCents, string cardToken, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/authorizations")
        {
            Content = JsonContent.Create(new AuthorizationRequest(paymentId, amountInCents, cardToken)),
        };
        // Um PaymentId = uma autorização: repetir a chamada devolve o resultado já dado (AQI-01).
        request.Headers.Add("Idempotency-Key", paymentId.ToString());

        using var response = await http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();   // 5xx é falha técnica: a mensagem será reprocessada (PRC-04)
        return await ReadResultAsync(response, ct);
    }

    public async Task<AcquirerResult?> GetAuthorizationAsync(Guid paymentId, CancellationToken ct)
    {
        using var response = await http.GetAsync($"/authorizations/{paymentId}", ct);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;
        response.EnsureSuccessStatusCode();
        return await ReadResultAsync(response, ct);
    }

    private static async Task<AcquirerResult> ReadResultAsync(HttpResponseMessage response, CancellationToken ct)
    {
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
