using Confluent.Kafka;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BuildingBlocks.Messaging.Consumer;

/// <summary>
/// Consumer de um módulo (um consumer group). Cada mensagem passa pelo <see cref="IMessageProcessor"/> (inbox +
/// handler). Se falhar, o <see cref="FailureRouter"/> a republica no próximo tópico de retry (ou na DLQ) e o offset é
/// confirmado, então a partição segue. O offset só fica sem confirmar quando essa publicação falha: aí volta para a
/// mesma mensagem (Seek) e tenta de novo após 2 s.
/// </summary>
internal sealed class KafkaConsumerWorker(
    string groupId,
    IReadOnlyCollection<string> topics,
    IMessageProcessor processor,
    FailureRouter router,
    IOptions<KafkaOptions> options,
    IServiceScopeFactory scopeFactory,
    TimeProvider timeProvider,
    ILogger<KafkaConsumerWorker> logger) : BackgroundService
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(2);

    /// <summary>0 = tópicos originais do módulo.</summary>
    private const int Level = 0;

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

        Exception failure;
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            await processor.ProcessAsync(result, scope.ServiceProvider, ct);
            consumer.Commit(result);
            return;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            failure = ex;
        }

        try
        {
            await router.RouteAsync(result, Level, failure, ct);
            consumer.Commit(result);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogError(ex, "Falha ao rotear {Topic}@{Offset} no grupo {GroupId}; tentando de novo", result.Topic, result.Offset, groupId);
            consumer.Seek(result.TopicPartitionOffset);
            await Task.Delay(RetryDelay, timeProvider, ct);
        }
    }
}
