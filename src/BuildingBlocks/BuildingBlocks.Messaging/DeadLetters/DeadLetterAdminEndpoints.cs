using System.Globalization;
using System.Text;
using BuildingBlocks.Messaging.Consumer;
using Confluent.Kafka;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BuildingBlocks.Messaging.DeadLetters;

public sealed record DeadLetterResponse(
    Guid Id,
    string OriginalTopic,
    string Key,
    Guid? EventId,
    string? EventType,
    string Payload,
    string Error,
    int Attempts,
    DateTimeOffset FailedAt,
    string Status,
    DateTimeOffset? ReprocessedAt);

public static class DeadLetterAdminEndpoints
{
    private const int MaxListed = 100;

    /// <summary>
    /// Admin da DLQ de um módulo, sobre <c>dead_letters</c> do <typeparamref name="TDbContext"/>:
    /// <c>GET /admin/{module}/dead-letters</c> e <c>POST /admin/{module}/dead-letters/{id}/reprocess</c>.
    /// Módulo que não mapeia estas rotas responde 404. A autorização é do <c>UseAdminApiKey</c>.
    /// </summary>
    public static IEndpointRouteBuilder MapDeadLetterAdmin<TDbContext>(this IEndpointRouteBuilder endpoints, string module)
        where TDbContext : DbContext
    {
        var group = endpoints.MapGroup($"/admin/{module}/dead-letters").WithTags("Admin");

        // O DbContext vem de RequestServices: um parâmetro do tipo genérico no delegate derruba o RouteHandlerAnalyzer (AD0001).

        group.MapGet("/", async (HttpContext http, CancellationToken ct) =>
        {
            var db = http.RequestServices.GetRequiredService<TDbContext>();
            var rows = await db.Set<DeadLetter>().AsNoTracking()
                .OrderByDescending(d => d.FailedAt)
                .Take(MaxListed)
                .ToListAsync(ct);
            return TypedResults.Ok(rows.Select(d => new DeadLetterResponse(
                d.Id, d.OriginalTopic, d.Key, d.EventId, d.EventType, d.Payload, d.Error, d.Attempts, d.FailedAt,
                d.Status.ToString(), d.ReprocessedAt)));
        });

        group.MapPost("/{id:guid}/reprocess", async Task<IResult> (
            Guid id, HttpContext http, IProducer<string, string> producer, TimeProvider timeProvider, CancellationToken ct) =>
        {
            var db = http.RequestServices.GetRequiredService<TDbContext>();
            var deadLetter = await db.Set<DeadLetter>().FirstOrDefaultAsync(d => d.Id == id, ct);
            if (deadLetter is null)
                return TypedResults.NotFound();
            if (deadLetter.Status == DeadLetterStatus.Reprocessed)
            {
                return TypedResults.Problem(
                    title: "Mensagem já reprocessada",
                    detail: $"A mensagem morta {id} foi reprocessada em {deadLetter.ReprocessedAt:O}.",
                    statusCode: StatusCodes.Status409Conflict);
            }

            // Reentra pelo retry.1 só do grupo que falhou, já vencida e com o contador zerado. Publica antes de marcar:
            // se a marcação falhar, um novo reprocess só gera duplicata, que a inbox absorve.
            var now = timeProvider.GetUtcNow();
            await producer.ProduceAsync(FailureTopics.Retry(module, 1), ToRetryMessage(deadLetter, now), ct);

            deadLetter.Status = DeadLetterStatus.Reprocessed;
            deadLetter.ReprocessedAt = now;
            await db.SaveChangesAsync(ct);
            return Results.Accepted();
        });

        return endpoints;
    }

    private static Message<string, string> ToRetryMessage(DeadLetter deadLetter, DateTimeOffset now)
    {
        var headers = new Headers();
        if (deadLetter.EventId is { } eventId)
            headers.Add("event-id", Encoding.UTF8.GetBytes(eventId.ToString()));
        if (deadLetter.EventType is { } eventType)
            headers.Add("event-type", Encoding.UTF8.GetBytes(eventType));
        headers.Add(FailureHeaders.OriginalTopic, Encoding.UTF8.GetBytes(deadLetter.OriginalTopic));
        headers.Add(FailureHeaders.Attempt, Encoding.UTF8.GetBytes("0"));
        headers.Add(FailureHeaders.NotBefore, Encoding.UTF8.GetBytes(now.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture)));
        return new Message<string, string> { Key = deadLetter.Key, Value = deadLetter.Payload, Headers = headers };
    }
}
