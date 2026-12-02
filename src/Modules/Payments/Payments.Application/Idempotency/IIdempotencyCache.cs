using Payments.Application.Create;

namespace Payments.Application.Idempotency;

/// <summary>
/// Cache da resposta de uma criação por (lojista, chave), com TTL de 24 h (LCK-04). É só otimização: nunca lança,
/// e uma falha do Redis vira cache vazio (LCK-05, LCK-06).
/// </summary>
public interface IIdempotencyCache
{
    Task<CachedIdempotentResponse?> GetAsync(string merchantId, string key, CancellationToken ct);

    Task SetAsync(string merchantId, string key, CachedIdempotentResponse response, CancellationToken ct);
}

/// <summary>O que o replay precisa: o hash para detectar payload diferente e a resposta original.</summary>
public sealed record CachedIdempotentResponse(string RequestHash, int StatusCode, CreatePaymentResponse Body, string Location);
