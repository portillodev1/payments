using BuildingBlocks.Messaging.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Payments.Application.Timeline;
using Payments.Contracts;
using Payments.Domain;

namespace Payments.Application.StuckCheck;

/// <summary>
/// A cada <see cref="StuckCheckOptions.Interval"/>, pede a reconsulta dos pagamentos presos em <c>Pending</c>: marca
/// <c>last_status_check_at</c> e grava o <see cref="PaymentStatusCheckRequested"/> na outbox e a entrada na linha do
/// tempo no mesmo SaveChangesAsync (STK-01, STK-02). Quem fala com o adquirente é o Processing (AD-001).
/// </summary>
public sealed class StuckPaymentScanner(
    IServiceScopeFactory scopeFactory,
    IOptions<StuckCheckOptions> options,
    TimeProvider timeProvider,
    ILogger<StuckPaymentScanner> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(options.Value.Interval, timeProvider);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await RunOnceAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Nada foi gravado; a próxima volta seleciona os mesmos pagamentos.
                    logger.LogError(ex, "Falha na varredura de pagamentos presos");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>Uma varredura: devolve quantos pagamentos tiveram a reconsulta pedida.</summary>
    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        var (threshold, batchSize) = (options.Value.Threshold, options.Value.BatchSize);
        var now = timeProvider.GetUtcNow();
        var cutoff = now - threshold;

        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();

        // Presos: Pending há mais de Threshold e sem reconsulta no último Threshold (STK-01, STK-05).
        var stuck = await db.Payments
            .Where(p => p.Status == PaymentStatus.Pending
                && p.CreatedAt < cutoff
                && (p.LastStatusCheckAt == null || p.LastStatusCheckAt < cutoff))
            .OrderBy(p => p.CreatedAt)
            .Take(batchSize)
            .ToListAsync(ct);

        foreach (var payment in stuck)
        {
            payment.RequestStatusCheck(now);
            db.OutboxMessages.Add(OutboxMessage.From(
                new PaymentStatusCheckRequested(Guid.CreateVersion7(), now, payment.Id),
                PaymentsTopics.PaymentStatusCheckRequested, key: payment.Id.ToString()));
            db.PaymentEvents.Add(PaymentEvent.StatusCheckRequested(payment.Id, now));   // EVT-03
        }

        if (stuck.Count > 0)
        {
            await db.SaveChangesAsync(ct);   // uma transação: marcas + outbox + linha do tempo
            logger.LogInformation("Reconsulta pedida para {Count} pagamento(s) preso(s)", stuck.Count);
        }

        return stuck.Count;
    }
}
