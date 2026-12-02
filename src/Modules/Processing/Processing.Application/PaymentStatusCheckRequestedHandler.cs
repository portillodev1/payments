using BuildingBlocks.Messaging.Consumer;
using BuildingBlocks.Messaging.Outbox;
using Microsoft.Extensions.Logging;
using Payments.Contracts;
using Processing.Application.Acquirer;
using Processing.Contracts;

namespace Processing.Application;

/// <summary>
/// Reconsulta de pagamento preso: pergunta ao adquirente o resultado já dado e republica como
/// <see cref="PaymentAuthorized"/>/<see cref="PaymentDeclined"/> pela outbox (STK-03). Se o adquirente não conhece o
/// pagamento (404), não publica nada: sem o token não dá para reautorizar (STK-04).
/// </summary>
internal sealed class PaymentStatusCheckRequestedHandler(
    IProcessingDbContext db,
    IAcquirerClient acquirer,
    TimeProvider timeProvider,
    ILogger<PaymentStatusCheckRequestedHandler> logger) : IIntegrationEventHandler<PaymentStatusCheckRequested>
{
    public async Task Handle(PaymentStatusCheckRequested evt, CancellationToken ct)
    {
        var result = await acquirer.GetAuthorizationAsync(evt.PaymentId, ct);
        if (result is null)
        {
            logger.LogWarning(
                "Adquirente não conhece o pagamento {PaymentId} na reconsulta; nenhum resultado publicado", evt.PaymentId);
            return;
        }

        var now = timeProvider.GetUtcNow();
        db.OutboxMessages.Add(result.Approved
            ? OutboxMessage.From(
                new PaymentAuthorized(Guid.CreateVersion7(), now, evt.PaymentId, result.TransactionId!),
                ProcessingTopics.PaymentAuthorized, key: evt.PaymentId.ToString())
            : OutboxMessage.From(
                new PaymentDeclined(Guid.CreateVersion7(), now, evt.PaymentId, result.Reason!),
                ProcessingTopics.PaymentDeclined, key: evt.PaymentId.ToString()));
        await db.SaveChangesAsync(ct);
    }
}
