namespace Payments.Application.Idempotency;

/// <summary>Outra requisição com a mesma chave está em andamento (LCK-02): vira 409 com <c>Retry-After: 1</c>.</summary>
public sealed class IdempotencyConflictException(string key)
    : Exception($"Já existe uma requisição em andamento com a Idempotency-Key '{key}'.");
