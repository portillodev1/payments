using BuildingBlocks.Messaging.Outbox;
using Payments.Contracts;
using Payments.Domain;

namespace Payments.Application.Create;

/// <summary>Cria o pagamento e grava o <see cref="PaymentRequested"/> na outbox no mesmo SaveChangesAsync.</summary>
public sealed class CreatePaymentHandler(IPaymentsDbContext db, TimeProvider timeProvider)
{
    public async Task<Payment> Handle(CreatePaymentRequest request, CancellationToken ct)
    {
        var now = timeProvider.GetUtcNow();
        var payment = Payment.Create(request.MerchantId, request.AmountInCents, request.Currency, now);

        var evt = new PaymentRequested(
            Guid.CreateVersion7(), now, payment.Id,
            payment.MerchantId, payment.AmountInCents, payment.Currency, request.CardToken);

        db.Payments.Add(payment);
        db.OutboxMessages.Add(OutboxMessage.From(evt, PaymentsTopics.PaymentRequested, key: payment.Id.ToString()));

        await db.SaveChangesAsync(ct);   // uma transação: pagamento + evento
        return payment;
    }
}
