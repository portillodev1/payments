using BuildingBlocks.Messaging.Outbox;
using Microsoft.EntityFrameworkCore;
using Processing.Domain;

namespace Processing.Application;

/// <summary>Unidade de trabalho do módulo: tentativa e evento de resultado gravados no mesmo SaveChangesAsync.</summary>
public interface IProcessingDbContext
{
    DbSet<PaymentAttempt> Attempts { get; }

    DbSet<OutboxMessage> OutboxMessages { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}
