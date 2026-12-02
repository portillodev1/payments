using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Payments.Application;
using Payments.Application.Create;
using Payments.Application.Get;
using Payments.Application.Idempotency;
using Payments.Application.Timeline;
using Payments.Domain;

namespace Payments.Module;

internal static partial class PaymentsEndpoints
{
    private const string IdempotencyKeyHeader = "Idempotency-Key";

    public static void Map(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/payments")
            .WithTags("Payments")
            .AddEndpointFilter(MapDomainExceptionTo422);

        group.MapPost("/", async (
            CreatePaymentRequest request, CreatePaymentHandler handler, HttpContext http, CancellationToken ct) =>
        {
            var response = await handler.Handle(request, http.Request.Headers[IdempotencyKeyHeader].ToString(), ct);
            if (response.Replayed)
                http.Response.Headers["Idempotent-Replayed"] = "true";
            http.Response.Headers.Location = response.Location;
            return TypedResults.Json(response.Body, statusCode: response.StatusCode);
        })
            .AddEndpointFilter(RequireIdempotencyKey)
            .AddEndpointFilter(MapIdempotencyConflictTo409);

        group.MapGet("/{id:guid}", async Task<IResult> (Guid id, IPaymentsDbContext db, CancellationToken ct) =>
            await db.Payments.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, ct) is { } payment
                ? TypedResults.Ok(PaymentResponse.From(payment))
                : TypedResults.NotFound());

        // Linha do tempo do pagamento em ordem crescente (EVT-01); pagamento inexistente → 404 (EVT-02).
        group.MapGet("/{id:guid}/events", async Task<IResult> (Guid id, IPaymentsDbContext db, CancellationToken ct) =>
        {
            if (!await db.Payments.AsNoTracking().AnyAsync(p => p.Id == id, ct))
                return TypedResults.NotFound();
            var events = await db.PaymentEvents.AsNoTracking()
                .Where(e => e.PaymentId == id)
                .OrderBy(e => e.OccurredAt).ThenBy(e => e.Id)
                .ToListAsync(ct);
            return TypedResults.Ok(events.Select(PaymentEventResponse.From));
        });
    }

    /// <summary>Header obrigatório: 1 a 64 caracteres de <c>[A-Za-z0-9_.:-]</c> (IDM-02, IDM-03).</summary>
    private static async ValueTask<object?> RequireIdempotencyKey(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var key = context.HttpContext.Request.Headers[IdempotencyKeyHeader].ToString();
        if (string.IsNullOrEmpty(key))
            return TypedResults.Problem(
                title: "Idempotency-Key obrigatória",
                detail: "Envie o header Idempotency-Key em todo POST /payments.",
                statusCode: StatusCodes.Status400BadRequest);
        if (!IdempotencyKeyFormat().IsMatch(key))
            return TypedResults.Problem(
                title: "Idempotency-Key inválida",
                detail: "A Idempotency-Key deve ter de 1 a 64 caracteres de [A-Za-z0-9_.:-].",
                statusCode: StatusCodes.Status400BadRequest);
        return await next(context);
    }

    /// <summary>Mesma chave em andamento (LCK-02): 409 com <c>Retry-After: 1</c> para o cliente repetir.</summary>
    private static async ValueTask<object?> MapIdempotencyConflictTo409(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        try
        {
            return await next(context);
        }
        catch (IdempotencyConflictException ex)
        {
            context.HttpContext.Response.Headers.RetryAfter = "1";
            return TypedResults.Problem(
                title: "Requisição em andamento",
                detail: ex.Message,
                statusCode: StatusCodes.Status409Conflict);
        }
    }

    [GeneratedRegex("^[A-Za-z0-9_.:-]{1,64}$")]
    private static partial Regex IdempotencyKeyFormat();

    private static async ValueTask<object?> MapDomainExceptionTo422(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        try
        {
            return await next(context);
        }
        catch (DomainException ex)
        {
            return TypedResults.Problem(
                title: "Regra de negócio violada",
                detail: ex.Message,
                statusCode: StatusCodes.Status422UnprocessableEntity);
        }
    }
}
