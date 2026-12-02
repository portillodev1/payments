var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton<AuthorizationStore>();
var app = builder.Build();

// Atraso do tok_slow configurável para os testes não esperarem 8 s (spec ACQ-03).
var slowDelay = app.Configuration.GetValue("Simulator:SlowDelay", TimeSpan.FromSeconds(8));
// Quantas chamadas do tok_flaky falham (503) por chave antes de aprovar (AQI-04).
var flakyFailures = app.Configuration.GetValue("Simulator:FlakyFailures", 2);

// Recusa é resposta de negócio (200); 503 é falha técnica e nunca é guardada (AQI-03).
// Com Idempotency-Key, a chave repetida devolve o resultado guardado (AQI-02); sem ela, nada é guardado.
app.MapPost("/authorizations", async Task<IResult> (
    AuthorizationRequest request, HttpContext http, AuthorizationStore store, CancellationToken ct) =>
{
    string? key = http.Request.Headers["Idempotency-Key"];
    if (string.IsNullOrEmpty(key))
        return ToResult(await AuthorizeAsync(request, request.PaymentId.ToString(), store, ct));

    using (await store.LockAsync(key, ct))
    {
        if (store.Find(key) is { } stored)
        {
            http.Response.Headers["Idempotent-Replayed"] = "true";
            return Results.Ok(stored.ToBody());
        }

        var result = await AuthorizeAsync(request, key, store, ct);
        if (result is not null)
            store.Save(key, result);
        return ToResult(result);
    }
});

// Reconsulta pelo PaymentId, que é a Idempotency-Key usada pelo Processing (AQI-05, AQI-06).
app.MapGet("/authorizations/{paymentId}", (string paymentId, AuthorizationStore store) =>
    store.Find(paymentId) is { } stored ? Results.Ok(stored.ToBody()) : Results.NotFound());

app.Run();

// null = falha técnica (503).
async Task<StoredAuthorization?> AuthorizeAsync(
    AuthorizationRequest request, string flakyKey, AuthorizationStore store, CancellationToken ct)
{
    switch (request.CardToken)
    {
        case "tok_approved":
            return Approved();
        case "tok_declined":
            return new StoredAuthorization("declined", null, "insufficient_funds");
        case "tok_slow":
            await Task.Delay(slowDelay, ct);
            return Approved();
        case "tok_error":
            return null;
        case "tok_flaky":
            return store.CountFlakyCall(flakyKey) <= flakyFailures ? null : Approved();
        default:
            return new StoredAuthorization("declined", null, "invalid_card");
    }
}

static StoredAuthorization Approved() => new("approved", $"acq_{Guid.NewGuid():N}", null);

static IResult ToResult(StoredAuthorization? result) =>
    result is null ? Results.StatusCode(StatusCodes.Status503ServiceUnavailable) : Results.Ok(result.ToBody());

internal sealed record AuthorizationRequest(Guid PaymentId, long AmountInCents, string CardToken);

public partial class Program;
