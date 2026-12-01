using BuildingBlocks.Messaging.Consumer;
using Microsoft.EntityFrameworkCore;
using Processing.Contracts;

namespace Payments.Application.Results;

internal sealed class PaymentDeclinedHandler(IPaymentsDbContext db, TimeProvider timeProvider)
    : IIntegrationEventHandler<PaymentDeclined>
{
    public async Task Handle(PaymentDeclined evt, CancellationToken ct)
    {
        var payment = await db.Payments.FirstOrDefaultAsync(p => p.Id == evt.PaymentId, ct)
            ?? throw new InvalidOperationException($"Pagamento {evt.PaymentId} não encontrado.");
        payment.Decline(evt.Reason, timeProvider.GetUtcNow());
        await db.SaveChangesAsync(ct);
    }
}
