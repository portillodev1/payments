using System.Text.Json;
using BuildingBlocks.Messaging.Outbox;
using Microsoft.EntityFrameworkCore;
using Payments.Application.Idempotency;
using Payments.Contracts;
using Payments.Domain;

namespace Payments.Application.Create;

/// <summary>
/// Cria o pagamento e grava o <see cref="PaymentRequested"/> na outbox e a chave de idempotência no mesmo
/// SaveChangesAsync. Chave já usada pelo lojista: replay da primeira resposta (mesmo payload) ou 422 (outro payload).
/// </summary>
public sealed class CreatePaymentHandler(IPaymentsDbContext db, TimeProvider timeProvider)
{
    private const int Accepted = 202;

    private static readonly JsonSerializerOptions ResponseJson = new(JsonSerializerDefaults.Web);

    public async Task<IdempotentResponse> Handle(CreatePaymentRequest request, string idempotencyKey, CancellationToken ct)
    {
        var hash = RequestHash.Compute(request);

        if (await FindAsync(request.MerchantId, idempotencyKey, ct) is { } existing)
            return Replay(existing, hash, idempotencyKey);

        var now = timeProvider.GetUtcNow();
        var payment = Payment.Create(request.MerchantId, request.AmountInCents, request.Currency, now);

        var evt = new PaymentRequested(
            Guid.CreateVersion7(), now, payment.Id,
            payment.MerchantId, payment.AmountInCents, payment.Currency, request.CardToken);

        var body = new CreatePaymentResponse(payment.Id, payment.Status.ToString());
        var location = $"/payments/{payment.Id}";

        db.Payments.Add(payment);
        db.OutboxMessages.Add(OutboxMessage.From(evt, PaymentsTopics.PaymentRequested, key: payment.Id.ToString()));
        db.IdempotencyKeys.Add(IdempotencyRecord.Create(
            request.MerchantId, idempotencyKey, hash, payment.Id,
            Accepted, JsonSerializer.Serialize(body, ResponseJson), location, now));

        try
        {
            await db.SaveChangesAsync(ct);   // uma transação: pagamento + evento + chave
        }
        catch (DbUpdateException)
        {
            // Corrida na PK (merchant_id, key) (23505): outra requisição gravou a chave primeiro e nada desta foi
            // gravado. Responde como replay dela; sem a chave no banco, o erro era outro e sobe.
            var winner = await FindAsync(request.MerchantId, idempotencyKey, ct);
            if (winner is null)
                throw;
            return Replay(winner, hash, idempotencyKey);
        }

        return new IdempotentResponse(Accepted, body, location, Replayed: false);
    }

    private Task<IdempotencyRecord?> FindAsync(string merchantId, string key, CancellationToken ct) =>
        db.IdempotencyKeys.AsNoTracking().FirstOrDefaultAsync(r => r.MerchantId == merchantId && r.Key == key, ct);

    private static IdempotentResponse Replay(IdempotencyRecord record, string hash, string key)
    {
        if (record.RequestHash != hash)
            throw new IdempotencyPayloadMismatchException(key);
        var body = JsonSerializer.Deserialize<CreatePaymentResponse>(record.ResponseBody, ResponseJson)!;
        return new IdempotentResponse(record.StatusCode, body, record.Location, Replayed: true);
    }
}
