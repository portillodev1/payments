using Payments.Application.Create;

namespace Payments.Application.Idempotency;

/// <summary>Resposta do <c>POST /payments</c>; <see cref="Replayed"/> indica que veio de uma chave já usada (IDM-04).</summary>
public sealed record IdempotentResponse(int StatusCode, CreatePaymentResponse Body, string Location, bool Replayed);
