using System.Text;
using BuildingBlocks.Messaging.Inbox;
using Confluent.Kafka;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BuildingBlocks.Messaging.Consumer;

/// <summary>Resultado do processamento de uma mensagem consumida.</summary>
internal enum ProcessOutcome
{
    /// <summary>Handler executado e <c>event-id</c> gravado na inbox.</summary>
    Processed,

    /// <summary><c>event-id</c> já estava na inbox; o handler não foi chamado.</summary>
    Duplicate,

    /// <summary>Nenhum handler para o <c>event-type</c>; a mensagem é descartada com warning.</summary>
    Ignored,
}

/// <summary>Mensagem que nunca vai ser processada (ex.: sem <c>event-id</c> válido); vai direto para a DLQ.</summary>
internal sealed class PoisonMessageException(string message) : Exception(message);

/// <summary>Processa uma mensagem consumida dentro do escopo de DI do consumer.</summary>
internal interface IMessageProcessor
{
    Task<ProcessOutcome> ProcessAsync(ConsumeResult<string, string> result, IServiceProvider scopedServices, CancellationToken ct);
}

/// <summary>
/// Inbox do módulo: numa transação do DbContext, pula o evento se o <c>event-id</c> já foi processado; senão chama o
/// handler e grava o <c>event-id</c> em <c>inbox_messages</c>. O <c>SaveChangesAsync</c> do handler roda dentro da
/// transação explícita, então efeitos e inbox são confirmados juntos ou nada é.
/// </summary>
internal sealed class MessageProcessor<TDbContext>(
    IntegrationEventDispatcher dispatcher,
    TimeProvider timeProvider,
    ILogger<MessageProcessor<TDbContext>> logger) : IMessageProcessor
    where TDbContext : DbContext
{
    public async Task<ProcessOutcome> ProcessAsync(
        ConsumeResult<string, string> result, IServiceProvider scopedServices, CancellationToken ct)
    {
        var message = result.Message;
        var eventId = EventIdOf(message)
            ?? throw new PoisonMessageException("Mensagem sem header event-id com um GUID válido.");

        if (!dispatcher.CanDispatch(message))
        {
            logger.LogWarning("Mensagem sem handler para event-type {EventType}; ignorada", EventTypeOf(message));
            return ProcessOutcome.Ignored;
        }

        var db = scopedServices.GetRequiredService<TDbContext>();
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        if (await db.Set<InboxMessage>().AnyAsync(m => m.Id == eventId, ct))
        {
            logger.LogInformation("Evento {EventId} já processado; entrega duplicada ignorada", eventId);
            return ProcessOutcome.Duplicate;
        }

        await dispatcher.DispatchAsync(message, scopedServices, ct);

        db.Set<InboxMessage>().Add(new InboxMessage
        {
            Id = eventId,
            EventType = EventTypeOf(message)!,
            ProcessedAt = timeProvider.GetUtcNow(),
        });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return ProcessOutcome.Processed;
    }

    private static Guid? EventIdOf(Message<string, string> message) =>
        message.Headers?.TryGetLastBytes("event-id", out var bytes) == true
        && Guid.TryParse(Encoding.UTF8.GetString(bytes), out var id)
            ? id
            : null;

    private static string? EventTypeOf(Message<string, string> message) =>
        message.Headers?.TryGetLastBytes("event-type", out var bytes) == true ? Encoding.UTF8.GetString(bytes) : null;
}
