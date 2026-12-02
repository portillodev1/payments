using BuildingBlocks.Messaging.Outbox;
using Microsoft.EntityFrameworkCore;
using Payments.Application.Idempotency;
using Payments.Domain;

namespace Payments.Application;

/// <summary>Unidade de trabalho do módulo: pagamento, outbox e chave de idempotência gravados no mesmo SaveChangesAsync.</summary>
public interface IPaymentsDbContext
{
    DbSet<Payment> Payments { get; }

    DbSet<OutboxMessage> OutboxMessages { get; }

    DbSet<IdempotencyRecord> IdempotencyKeys { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}
