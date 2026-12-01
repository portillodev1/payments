using System.Text;
using Confluent.Kafka;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BuildingBlocks.Messaging.Outbox;

/// <summary>
/// Lê as linhas não processadas da outbox do módulo (lote de 50, <c>FOR UPDATE SKIP LOCKED</c>),
/// publica cada uma no Kafka e marca <c>processed_at</c> na mesma transação. Garante at-least-once.
/// </summary>
internal sealed class OutboxPublisher<TDbContext> : BackgroundService
    where TDbContext : DbContext
{
    private const int BatchSize = 50;
    private static readonly TimeSpan IdleDelay = TimeSpan.FromMilliseconds(500);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IProducer<string, string> _producer;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<OutboxPublisher<TDbContext>> _logger;
    private readonly string _sql;

    public OutboxPublisher(
        IServiceScopeFactory scopeFactory,
        IProducer<string, string> producer,
        TimeProvider timeProvider,
        ILogger<OutboxPublisher<TDbContext>> logger,
        string schema)
    {
        _scopeFactory = scopeFactory;
        _producer = producer;
        _timeProvider = timeProvider;
        _logger = logger;
        // schema é constante do módulo, nunca input do usuário. Montado aqui para evitar o EF1002.
        _sql = $"""
            SELECT * FROM {schema}.outbox_messages
            WHERE processed_at IS NULL
            ORDER BY occurred_at
            LIMIT {BatchSize}
            FOR UPDATE SKIP LOCKED
            """;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var published = 0;
            try
            {
                published = await PublishPendingAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                // A transação foi desfeita: as linhas continuam pendentes e voltam na próxima volta.
                _logger.LogError(ex, "Falha ao publicar a outbox de {DbContext}", typeof(TDbContext).Name);
            }

            if (published == 0)
            {
                try
                {
                    await Task.Delay(IdleDelay, _timeProvider, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }

    /// <summary>Publica um lote. Se o Kafka falhar, lança e nenhuma linha do lote é marcada.</summary>
    internal async Task<int> PublishPendingAsync(CancellationToken ct)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TDbContext>();
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var batch = await db.Set<OutboxMessage>().FromSqlRaw(_sql).ToListAsync(ct);

        foreach (var msg in batch)
        {
            await _producer.ProduceAsync(msg.Topic, new Message<string, string>
            {
                Key = msg.Key,
                Value = msg.Payload,
                Headers = new Headers
                {
                    { "event-id", Encoding.UTF8.GetBytes(msg.Id.ToString()) },
                    { "event-type", Encoding.UTF8.GetBytes(msg.Type) },
                },
            }, ct);
            msg.ProcessedAt = _timeProvider.GetUtcNow();
        }

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return batch.Count;
    }
}
