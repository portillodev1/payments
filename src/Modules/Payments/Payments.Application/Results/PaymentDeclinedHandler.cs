using BuildingBlocks.Messaging.Consumer;
using Microsoft.EntityFrameworkCore;
using Payments.Application.Timeline;
using Processing.Contracts;

namespace Payments.Application.Results;

internal sealed class PaymentDeclinedHandler(IPaymentsDbContext db, TimeProvider timeProvider)
    : IIntegrationEventHandler<PaymentDeclined>
{
    public async Task Handle(PaymentDeclined evt, CancellationToken ct)
    {
        var payment = await db.Payments.FirstOrDefaultAsync(p => p.Id == evt.PaymentId, ct)
            ?? throw new InvalidOperationException($"Pagamento {evt.PaymentId} não encontrado.");
        var before = payment.Status;
        var now = timeProvider.GetUtcNow();
        payment.Decline(evt.Reason, now);

        // Resultado repetido é no-op do agregado: sem entrada nova na linha do tempo (EVT-04).
        if (payment.Status != before)
            db.PaymentEvents.Add(PaymentEvent.Declined(payment.Id, evt.Reason, now));
        await db.SaveChangesAsync(ct);
    }
}
