using System.Net.Http.Json;

namespace IntegrationTests.Infrastructure;

/// <summary><c>POST /payments</c> com o header <c>Idempotency-Key</c> obrigatório (IDM-02).</summary>
public static class PaymentsApi
{
    public const string IdempotencyKeyHeader = "Idempotency-Key";

    /// <summary>Chave nova e válida (formato da IDM-03).</summary>
    public static string NewKey() => $"test-{Guid.NewGuid():N}";

    /// <summary>Envia o corpo com <paramref name="idempotencyKey"/>, ou com uma chave nova se for <c>null</c>.</summary>
    public static Task<HttpResponseMessage> PostPaymentAsync(this HttpClient client, object body, string? idempotencyKey = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/payments") { Content = JsonContent.Create(body) };
        request.Headers.Add(IdempotencyKeyHeader, idempotencyKey ?? NewKey());
        return client.SendAsync(request);
    }
}
