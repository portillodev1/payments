using Confluent.Kafka;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BuildingBlocks.Messaging.Consumer;

/// <summary>
/// Consumer de um módulo (um consumer group). Confirma o offset só depois que o handler termina;
/// se o handler falhar, volta para a mesma mensagem (Seek) e tenta de novo após 2 s.
/// </summary>
internal sealed class KafkaConsumerWorker(
    string groupId,
    IReadOnlyCollection<string> topics,
    IOptions<KafkaOptions> options,
    IServiceScopeFactory scopeFactory,
    IntegrationEventDispatcher dispatcher,
    TimeProvider timeProvider,
    ILogger<KafkaConsumerWorker> logger) : BackgroundService
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(2);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();   // Consume() é bloqueante; não trava o startup do Host.

        using var consumer = new ConsumerBuilder<string, string>(new ConsumerConfig
        {
            BootstrapServers = options.Value.BootstrapServers,
            GroupId = groupId,
            EnableAutoCommit = false,
            AutoOffsetReset = AutoOffsetReset.Earliest,
        }).Build();

        consumer.Subscribe(topics);
        try
        {
            while (!stoppingToken.IsCancellationRequested)
                await ConsumeOneAsync(consumer, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        finally
        {
            consumer.Close();
        }
    }

    private async Task ConsumeOneAsync(IConsumer<string, string> consumer, CancellationToken ct)
    {
        ConsumeResult<string, string> result;
        try
        {
            result = consumer.Consume(ct);
        }
        catch (ConsumeException ex)
        {
            logger.LogError(ex, "Falha ao ler do Kafka no grupo {GroupId}", groupId);
            await Task.Delay(RetryDelay, timeProvider, ct);
            return;
        }

        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            await dispatcher.DispatchAsync(result.Message, scope.ServiceProvider, ct);
            consumer.Commit(result);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Falha ao processar {Topic}@{Offset} no grupo {GroupId}", result.Topic, result.Offset, groupId);
            consumer.Seek(result.TopicPartitionOffset);   // fase 1: tenta de novo (DLQ na fase 2)
            await Task.Delay(RetryDelay, timeProvider, ct);
        }
    }
}
