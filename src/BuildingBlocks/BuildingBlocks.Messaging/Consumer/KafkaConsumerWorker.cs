using System.Globalization;
using System.Text;
using Confluent.Kafka;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BuildingBlocks.Messaging.Consumer;

/// <summary>
/// Consumer de um nível de um módulo. Nível 0 (grupo <c>&lt;módulo&gt;</c>) lê os tópicos originais; nível N (grupo
/// <c>&lt;módulo&gt;.retry</c>) lê <c>&lt;módulo&gt;.retry.N</c> e espera o <c>not-before</c> da mensagem antes de
/// processar. Cada mensagem passa pelo <see cref="IMessageProcessor"/> (inbox + handler). Se falhar, o
/// <see cref="FailureRouter"/> a republica no próximo nível (ou na DLQ) e o offset é confirmado, então a partição segue.
/// O offset só fica sem confirmar quando essa publicação falha: aí volta para a mesma mensagem (Seek) e tenta de novo
/// após 2 s.
/// </summary>
// SPEC_DEVIATION: o design prevê um RetryWorker separado; o worker de retry é este mesmo consumer com level > 0.
// Reason: o laço (consumir, processar, rotear, confirmar/Seek) é idêntico; só a espera do not-before muda.
internal sealed class KafkaConsumerWorker(
    string groupId,
    IReadOnlyCollection<string> topics,
    int level,
    IMessageProcessor processor,
    FailureRouter router,
    IOptions<KafkaOptions> options,
    IServiceScopeFactory scopeFactory,
    TimeProvider timeProvider,
    ILogger<KafkaConsumerWorker> logger) : BackgroundService
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(2);

    /// <summary>Limite do librdkafka entre dois Consume(); a espera do not-before tem de caber nele (atrasos &lt; 300 s).</summary>
    internal const int MaxPollIntervalMs = 300_000;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();   // Consume() é bloqueante; não trava o startup do Host.

        using var consumer = new ConsumerBuilder<string, string>(new ConsumerConfig
        {
            BootstrapServers = options.Value.BootstrapServers,
            GroupId = groupId,
            EnableAutoCommit = false,
            AutoOffsetReset = AutoOffsetReset.Earliest,
            MaxPollIntervalMs = MaxPollIntervalMs,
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

        if (level > 0)
            await WaitUntilNotBeforeAsync(result.Message, ct);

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
            await router.RouteAsync(result, level, failure, ct);
            consumer.Commit(result);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogError(ex, "Falha ao rotear {Topic}@{Offset} no grupo {GroupId}; tentando de novo", result.Topic, result.Offset, groupId);
            consumer.Seek(result.TopicPartitionOffset);
            await Task.Delay(RetryDelay, timeProvider, ct);
        }
    }

    /// <summary>Num mesmo nível o atraso é constante, então a mensagem da frente é sempre a que vence primeiro.</summary>
    private async Task WaitUntilNotBeforeAsync(Message<string, string> message, CancellationToken ct)
    {
        if (message.Headers?.TryGetLastBytes(FailureHeaders.NotBefore, out var bytes) != true
            || !long.TryParse(Encoding.UTF8.GetString(bytes), NumberStyles.Integer, CultureInfo.InvariantCulture, out var unixMs))
            return;

        // Em laço: o timer pode disparar alguns ms antes do relógio de parede chegar ao not-before.
        var notBefore = DateTimeOffset.FromUnixTimeMilliseconds(unixMs);
        for (var wait = notBefore - timeProvider.GetUtcNow(); wait > TimeSpan.Zero; wait = notBefore - timeProvider.GetUtcNow())
            await Task.Delay(wait, timeProvider, ct);
    }
}
