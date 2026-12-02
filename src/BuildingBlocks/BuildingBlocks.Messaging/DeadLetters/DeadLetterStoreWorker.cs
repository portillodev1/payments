using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using BuildingBlocks.Messaging.Consumer;
using Confluent.Kafka;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BuildingBlocks.Messaging.DeadLetters;

/// <summary>
/// Lê <c>&lt;módulo&gt;.dlq</c> (grupo <c>&lt;módulo&gt;.dlq-store</c>) e grava cada mensagem em <c>dead_letters</c>
/// do DbContext do módulo, uma vez por <c>dead-letter-id</c>. O offset só é confirmado depois do insert; se o banco
/// falhar, volta para a mesma mensagem (Seek) e tenta de novo após 2 s.
/// </summary>
internal sealed class DeadLetterStoreWorker<TDbContext>(
    string module,
    IOptions<KafkaOptions> options,
    IServiceScopeFactory scopeFactory,
    TimeProvider timeProvider,
    ILogger<DeadLetterStoreWorker<TDbContext>> logger) : BackgroundService
    where TDbContext : DbContext
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(2);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();   // Consume() é bloqueante; não trava o startup do Host.

        using var consumer = new ConsumerBuilder<string, string>(new ConsumerConfig
        {
            BootstrapServers = options.Value.BootstrapServers,
            GroupId = $"{module}.dlq-store",
            EnableAutoCommit = false,
            AutoOffsetReset = AutoOffsetReset.Earliest,
        }).Build();

        consumer.Subscribe(FailureTopics.DeadLetter(module));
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
            logger.LogError(ex, "Falha ao ler a DLQ do módulo {Module}", module);
            await Task.Delay(RetryDelay, timeProvider, ct);
            return;
        }

        try
        {
            var deadLetter = From(result);
            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<TDbContext>();
            if (!await db.Set<DeadLetter>().AnyAsync(d => d.Id == deadLetter.Id, ct))
            {
                db.Set<DeadLetter>().Add(deadLetter);
                await db.SaveChangesAsync(ct);
                logger.LogWarning(
                    "Mensagem morta {DeadLetterId} de {OriginalTopic} (event-id {EventId}) gravada após {Attempts} tentativas: {Error}",
                    deadLetter.Id, deadLetter.OriginalTopic, deadLetter.EventId, deadLetter.Attempts, deadLetter.Error);
            }

            consumer.Commit(result);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogError(ex, "Falha ao gravar {Topic}@{Offset} em dead_letters", result.Topic, result.Offset);
            consumer.Seek(result.TopicPartitionOffset);
            await Task.Delay(RetryDelay, timeProvider, ct);
        }
    }

    private DeadLetter From(ConsumeResult<string, string> result)
    {
        var message = result.Message;
        return new DeadLetter
        {
            Id = Guid.TryParse(HeaderOf(message, FailureHeaders.DeadLetterId), out var id) ? id : FallbackId(result),
            OriginalTopic = HeaderOf(message, FailureHeaders.OriginalTopic) ?? result.Topic,
            Key = message.Key ?? string.Empty,
            EventId = Guid.TryParse(HeaderOf(message, "event-id"), out var eventId) ? eventId : null,
            EventType = HeaderOf(message, "event-type"),
            Payload = message.Value ?? string.Empty,
            Error = HeaderOf(message, FailureHeaders.Error) ?? string.Empty,
            Attempts = int.TryParse(HeaderOf(message, FailureHeaders.Attempt), NumberStyles.Integer, CultureInfo.InvariantCulture, out var attempts) ? attempts : 0,
            FailedAt = long.TryParse(HeaderOf(message, FailureHeaders.FailedAt), NumberStyles.Integer, CultureInfo.InvariantCulture, out var failedAt)
                ? DateTimeOffset.FromUnixTimeMilliseconds(failedAt)
                : timeProvider.GetUtcNow(),
            Status = DeadLetterStatus.Pending,
        };
    }

    /// <summary>Mensagem publicada na DLQ por fora do FailureRouter: id estável derivado da posição no tópico.</summary>
    private static Guid FallbackId(ConsumeResult<string, string> result) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes($"{result.Topic}:{result.Partition.Value}:{result.Offset.Value}")).AsSpan(0, 16));

    private static string? HeaderOf(Message<string, string> message, string key) =>
        message.Headers?.TryGetLastBytes(key, out var bytes) == true ? Encoding.UTF8.GetString(bytes) : null;
}
