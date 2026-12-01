using BuildingBlocks.Messaging.Consumer;
using Microsoft.EntityFrameworkCore;
using Processing.Contracts;

namespace Payments.Application.Results;

internal sealed class PaymentAuthorizedHandler(IPaymentsDbContext db, TimeProvider timeProvider)
    : IIntegrationEventHandler<PaymentAuthorized>
{
    public async Task Handle(PaymentAuthorized evt, CancellationToken ct)
    {
        var payment = await db.Payments.FirstOrDefaultAsync(p => p.Id == evt.PaymentId, ct)
            ?? throw new InvalidOperationException($"Pagamento {evt.PaymentId} não encontrado.");
        payment.Authorize(evt.AcquirerTransactionId, timeProvider.GetUtcNow());
        await db.SaveChangesAsync(ct);
    }
}
