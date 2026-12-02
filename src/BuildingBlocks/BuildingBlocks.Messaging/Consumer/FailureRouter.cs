using System.Globalization;
using System.Text;
using Confluent.Kafka;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BuildingBlocks.Messaging.Consumer;

/// <summary>Headers que o roteamento de falha escreve na mensagem republicada.</summary>
public static class FailureHeaders
{
    public const string OriginalTopic = "original-topic";
    public const string Attempt = "attempt";
    public const string Error = "error";
    public const string NotBefore = "not-before";
    public const string FailedAt = "failed-at";
    public const string DeadLetterId = "dead-letter-id";

    internal static readonly string[] All = [OriginalTopic, Attempt, Error, NotBefore, FailedAt, DeadLetterId];
}

/// <summary>
/// Tira da partição uma mensagem cujo processamento falhou: republica em <c>&lt;módulo&gt;.retry.N+1</c> (com
/// <c>not-before</c>) ou, no último nível ou para mensagem envenenada, em <c>&lt;módulo&gt;.dlq</c>. Mantém key,
/// payload e os headers originais (<c>event-id</c>, <c>event-type</c>). Publica direto no Kafka, fora da outbox (AD-005):
/// a mensagem já existe e a inbox absorve uma eventual duplicata.
/// </summary>
internal sealed class FailureRouter(
    string module,
    IProducer<string, string> producer,
    IOptions<RetryOptions> options,
    TimeProvider timeProvider,
    ILogger<FailureRouter> logger)
{
    private const int MaxErrorLength = 1000;

    /// <param name="level">0 = tópico original; N = <c>retry.N</c>.</param>
    /// <exception cref="KafkaException">A publicação falhou; o offset não deve ser confirmado.</exception>
    public async Task RouteAsync(ConsumeResult<string, string> result, int level, Exception error, CancellationToken ct)
    {
        var message = result.Message;
        var now = timeProvider.GetUtcNow();
        var attempt = level + 1;
        var originalTopic = HeaderOf(message, FailureHeaders.OriginalTopic) ?? result.Topic;
        var errorText = Truncate($"{error.GetType().Name}: {error.Message}");

        var headers = new Headers();
        foreach (var header in message.Headers ?? [])
        {
            if (!FailureHeaders.All.Contains(header.Key, StringComparer.Ordinal))
                headers.Add(header.Key, header.GetValueBytes());
        }

        Add(headers, FailureHeaders.OriginalTopic, originalTopic);
        Add(headers, FailureHeaders.Attempt, attempt.ToString(CultureInfo.InvariantCulture));
        Add(headers, FailureHeaders.Error, errorText);

        string destination;
        if (level >= FailureTopics.MaxRetryLevel || error is PoisonMessageException)
        {
            destination = FailureTopics.DeadLetter(module);
            Add(headers, FailureHeaders.FailedAt, now.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture));
            Add(headers, FailureHeaders.DeadLetterId, Guid.CreateVersion7().ToString());
        }
        else
        {
            destination = FailureTopics.Retry(module, attempt);
            var notBefore = now + DelayFor(level);
            Add(headers, FailureHeaders.NotBefore, notBefore.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture));
        }

        await producer.ProduceAsync(destination, new Message<string, string>
        {
            Key = message.Key,
            Value = message.Value,
            Headers = headers,
        }, ct);

        logger.LogWarning(
            "Mensagem de {OriginalTopic} (event-id {EventId}) enviada para {Destination} na tentativa {Attempt}: {Error}",
            originalTopic, HeaderOf(message, "event-id"), destination, attempt, errorText);
    }

    private TimeSpan DelayFor(int level)
    {
        var delays = options.Value.Delays is { Length: > 0 } configured ? configured : RetryOptions.DefaultDelays;
        return delays[Math.Min(level, delays.Length - 1)];
    }

    private static void Add(Headers headers, string key, string value) => headers.Add(key, Encoding.UTF8.GetBytes(value));

    private static string? HeaderOf(Message<string, string> message, string key) =>
        message.Headers?.TryGetLastBytes(key, out var bytes) == true ? Encoding.UTF8.GetString(bytes) : null;

    private static string Truncate(string text) => text.Length <= MaxErrorLength ? text : text[..MaxErrorLength];
}
