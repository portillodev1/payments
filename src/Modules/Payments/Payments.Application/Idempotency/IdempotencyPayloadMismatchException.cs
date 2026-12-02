using Payments.Domain;

namespace Payments.Application.Idempotency;

/// <summary>Chave já usada pelo lojista com outro payload (IDM-05): vira 422.</summary>
public sealed class IdempotencyPayloadMismatchException(string key)
    : DomainException($"A Idempotency-Key '{key}' já foi usada com um payload diferente.");
