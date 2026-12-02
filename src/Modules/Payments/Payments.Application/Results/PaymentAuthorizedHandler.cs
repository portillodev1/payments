using BuildingBlocks.Messaging.Consumer;
using Microsoft.EntityFrameworkCore;
using Payments.Application.Timeline;
using Processing.Contracts;

namespace Payments.Application.Results;

internal sealed class PaymentAuthorizedHandler(IPaymentsDbContext db, TimeProvider timeProvider)
    : IIntegrationEventHandler<PaymentAuthorized>
{
    public async Task Handle(PaymentAuthorized evt, CancellationToken ct)
    {
        var payment = await db.Payments.FirstOrDefaultAsync(p => p.Id == evt.PaymentId, ct)
            ?? throw new InvalidOperationException($"Pagamento {evt.PaymentId} não encontrado.");
        var before = payment.Status;
        var now = timeProvider.GetUtcNow();
        payment.Authorize(evt.AcquirerTransactionId, now);

        // Resultado repetido é no-op do agregado: sem entrada nova na linha do tempo (EVT-04).
        if (payment.Status != before)
            db.PaymentEvents.Add(PaymentEvent.Authorized(payment.Id, evt.AcquirerTransactionId, now));
        await db.SaveChangesAsync(ct);
    }
}
