using BuildingBlocks.Messaging.Outbox;
using Microsoft.EntityFrameworkCore;
using Payments.Application.Idempotency;
using Payments.Application.Timeline;
using Payments.Domain;

namespace Payments.Application;

/// <summary>
/// Unidade de trabalho do módulo: pagamento, outbox, chave de idempotência e linha do tempo gravados no mesmo
/// SaveChangesAsync.
/// </summary>
public interface IPaymentsDbContext
{
    DbSet<Payment> Payments { get; }

    DbSet<OutboxMessage> OutboxMessages { get; }

    DbSet<IdempotencyRecord> IdempotencyKeys { get; }

    DbSet<PaymentEvent> PaymentEvents { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}
