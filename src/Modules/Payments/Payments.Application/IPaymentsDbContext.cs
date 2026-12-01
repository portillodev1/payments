using BuildingBlocks.Messaging.Outbox;
using Microsoft.EntityFrameworkCore;
using Payments.Domain;

namespace Payments.Application;

/// <summary>Unidade de trabalho do módulo: pagamento e outbox gravados no mesmo SaveChangesAsync.</summary>
public interface IPaymentsDbContext
{
    DbSet<Payment> Payments { get; }

    DbSet<OutboxMessage> OutboxMessages { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}
