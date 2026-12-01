var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

// Atraso do tok_slow configurável para os testes não esperarem 8 s (spec ACQ-03).
var slowDelay = app.Configuration.GetValue("Simulator:SlowDelay", TimeSpan.FromSeconds(8));

// Recusa é resposta de negócio (200); 503 é falha técnica.
app.MapPost("/authorizations", async Task<IResult> (AuthorizationRequest request, CancellationToken ct) =>
{
    switch (request.CardToken)
    {
        case "tok_approved":
            return Approved();
        case "tok_declined":
            return Declined("insufficient_funds");
        case "tok_slow":
            await Task.Delay(slowDelay, ct);
            return Approved();
        case "tok_error":
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        default:
            return Declined("invalid_card");
    }
});

app.Run();

static IResult Approved() => Results.Ok(new { status = "approved", transactionId = $"acq_{Guid.NewGuid():N}" });

static IResult Declined(string reason) => Results.Ok(new { status = "declined", reason });

internal sealed record AuthorizationRequest(Guid PaymentId, long AmountInCents, string CardToken);

public partial class Program;
