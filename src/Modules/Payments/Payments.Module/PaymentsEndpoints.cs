using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Payments.Application;
using Payments.Application.Create;
using Payments.Application.Get;
using Payments.Domain;

namespace Payments.Module;

internal static class PaymentsEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/payments")
            .WithTags("Payments")
            .AddEndpointFilter(MapDomainExceptionTo422);

        group.MapPost("/", async (CreatePaymentRequest request, CreatePaymentHandler handler, CancellationToken ct) =>
        {
            var payment = await handler.Handle(request, ct);
            return TypedResults.Accepted(
                $"/payments/{payment.Id}",
                new CreatePaymentResponse(payment.Id, payment.Status.ToString()));
        });

        group.MapGet("/{id:guid}", async Task<IResult> (Guid id, IPaymentsDbContext db, CancellationToken ct) =>
            await db.Payments.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, ct) is { } payment
                ? TypedResults.Ok(PaymentResponse.From(payment))
                : TypedResults.NotFound());
    }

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
