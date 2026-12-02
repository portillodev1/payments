using System.Text.Json;
using BuildingBlocks.Messaging.Outbox;
using Microsoft.EntityFrameworkCore;
using Payments.Application.Idempotency;
using Payments.Application.Timeline;
using Payments.Contracts;
using Payments.Domain;

namespace Payments.Application.Create;

/// <summary>
/// Cria o pagamento e grava o <see cref="PaymentRequested"/> na outbox, a chave de idempotência e a primeira entrada
/// da linha do tempo no mesmo SaveChangesAsync. Chave já usada pelo lojista: replay da primeira resposta (mesmo
/// payload) ou 422 (outro payload).
/// O Redis serializa requisições da mesma chave (lock) e guarda a resposta (cache); o Postgres é a fonte da verdade
/// e basta sozinho quando o Redis está fora (AD-006).
/// </summary>
public sealed class CreatePaymentHandler(
    IPaymentsDbContext db, IIdempotencyLock idempotencyLock, IIdempotencyCache cache, TimeProvider timeProvider)
{
    private const int Accepted = 202;

    private static readonly JsonSerializerOptions ResponseJson = new(JsonSerializerDefaults.Web);

    public async Task<IdempotentResponse> Handle(CreatePaymentRequest request, string idempotencyKey, CancellationToken ct)
    {
        var hash = RequestHash.Compute(request);

        await using var lease = await idempotencyLock.TryAcquireAsync(request.MerchantId, idempotencyKey, ct);
        if (lease.Status == LockStatus.Busy)
            throw new IdempotencyConflictException(idempotencyKey);

        if (await cache.GetAsync(request.MerchantId, idempotencyKey, ct) is { } cached)
            return Replay(cached, hash, idempotencyKey);

        if (await FindAsync(request.MerchantId, idempotencyKey, ct) is { } existing)
            return Replay(ToCached(existing), hash, idempotencyKey);   // cache vazio: replay do Postgres (LCK-06)

        var now = timeProvider.GetUtcNow();
        var payment = Payment.Create(request.MerchantId, request.AmountInCents, request.Currency, now);

        var evt = new PaymentRequested(
            Guid.CreateVersion7(), now, payment.Id,
            payment.MerchantId, payment.AmountInCents, payment.Currency, request.CardToken);

        var response = new CachedIdempotentResponse(
            hash, Accepted, new CreatePaymentResponse(payment.Id, payment.Status.ToString()), $"/payments/{payment.Id}");

        db.Payments.Add(payment);
        db.OutboxMessages.Add(OutboxMessage.From(evt, PaymentsTopics.PaymentRequested, key: payment.Id.ToString()));
        db.IdempotencyKeys.Add(IdempotencyRecord.Create(
            request.MerchantId, idempotencyKey, hash, payment.Id,
            response.StatusCode, JsonSerializer.Serialize(response.Body, ResponseJson), response.Location, now));
        db.PaymentEvents.Add(PaymentEvent.Requested(payment.Id, now));   // EVT-03; replay não chega aqui

        try
        {
            await db.SaveChangesAsync(ct);   // uma transação: pagamento + evento + chave + linha do tempo
        }
        catch (DbUpdateException)
        {
            // Corrida na PK (merchant_id, key) (23505), possível sem o lock (Redis fora ou lock expirado): outra
            // requisição gravou a chave primeiro e nada desta foi gravado. Responde como replay dela; sem a chave
            // no banco, o erro era outro e sobe.
            var winner = await FindAsync(request.MerchantId, idempotencyKey, ct);
            if (winner is null)
                throw;
            response = ToCached(winner);
            await cache.SetAsync(request.MerchantId, idempotencyKey, response, ct);
            return Replay(response, hash, idempotencyKey);
        }

        await cache.SetAsync(request.MerchantId, idempotencyKey, response, ct);   // LCK-04
        return new IdempotentResponse(response.StatusCode, response.Body, response.Location, Replayed: false);
    }

    private Task<IdempotencyRecord?> FindAsync(string merchantId, string key, CancellationToken ct) =>
        db.IdempotencyKeys.AsNoTracking().FirstOrDefaultAsync(r => r.MerchantId == merchantId && r.Key == key, ct);

    private static CachedIdempotentResponse ToCached(IdempotencyRecord record) => new(
        record.RequestHash, record.StatusCode,
        JsonSerializer.Deserialize<CreatePaymentResponse>(record.ResponseBody, ResponseJson)!, record.Location);

    private static IdempotentResponse Replay(CachedIdempotentResponse stored, string hash, string key)
    {
        if (stored.RequestHash != hash)
            throw new IdempotencyPayloadMismatchException(key);
        return new IdempotentResponse(stored.StatusCode, stored.Body, stored.Location, Replayed: true);
    }
}
