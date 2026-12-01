using BuildingBlocks.Messaging.Consumer;
using BuildingBlocks.Messaging.Outbox;
using Payments.Contracts;
using Processing.Application.Acquirer;
using Processing.Contracts;
using Processing.Domain;

namespace Processing.Application;

/// <summary>
/// Autoriza o pagamento pedido no adquirente e grava a tentativa e o evento de resultado na outbox no mesmo
/// SaveChangesAsync. Falha técnica do adquirente propaga a exceção: nada é gravado e a mensagem é reprocessada.
/// </summary>
internal sealed class PaymentRequestedHandler(IProcessingDbContext db, IAcquirerClient acquirer, TimeProvider timeProvider)
    : IIntegrationEventHandler<PaymentRequested>
{
    public async Task Handle(PaymentRequested evt, CancellationToken ct)
    {
        var attempt = PaymentAttempt.Start(evt.PaymentId, timeProvider.GetUtcNow());
        var result = await acquirer.AuthorizeAsync(evt.PaymentId, evt.AmountInCents, evt.CardToken, ct);
        var now = timeProvider.GetUtcNow();

        // Furo conhecido (F2-04): se o processo cair entre a aprovação e o SaveChanges, o adquirente é chamado de novo.
        OutboxMessage outcome;
        if (result.Approved)
        {
            attempt.Approve(result.TransactionId!, now);
            outcome = OutboxMessage.From(
                new PaymentAuthorized(Guid.CreateVersion7(), now, evt.PaymentId, result.TransactionId!),
                ProcessingTopics.PaymentAuthorized, key: evt.PaymentId.ToString());
        }
        else
        {
            attempt.Decline(result.Reason!, now);
            outcome = OutboxMessage.From(
                new PaymentDeclined(Guid.CreateVersion7(), now, evt.PaymentId, result.Reason!),
                ProcessingTopics.PaymentDeclined, key: evt.PaymentId.ToString());
        }

        db.Attempts.Add(attempt);
        db.OutboxMessages.Add(outcome);
        await db.SaveChangesAsync(ct);   // uma transação: tentativa + evento
    }
}
