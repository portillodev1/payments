using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Messaging;
using IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Payments.Application;
using Payments.Contracts;
using Payments.Domain;

namespace IntegrationTests.Payments;

[Collection(IntegrationCollection.Name)]
public sealed class CreatePaymentTests(IntegrationFixture fixture)
{
    [Fact]
    public async Task Corpo_valido_responde_202_com_Location_e_status_Pending()
    {
        using var client = fixture.Api.CreateClient();

        var response = await client.PostAsJsonAsync("/payments", ValidBody($"loja-{Guid.NewGuid():N}"));

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var id = body.GetProperty("id").GetGuid();
        Assert.Equal("Pending", body.GetProperty("status").GetString());
        Assert.Equal($"/payments/{id}", response.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task Corpo_valido_grava_pagamento_Pending_e_PaymentRequested_na_outbox()
    {
        using var client = fixture.Api.CreateClient();
        var merchant = $"loja-{Guid.NewGuid():N}";

        var response = await client.PostAsJsonAsync("/payments", ValidBody(merchant));
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        await using var scope = fixture.Api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
        var payment = await db.Payments.AsNoTracking().SingleAsync(p => p.Id == id);
        Assert.Equal(PaymentStatus.Pending, payment.Status);
        Assert.Equal(merchant, payment.MerchantId);
        Assert.Equal(15990, payment.AmountInCents);
        Assert.Equal("BRL", payment.Currency);

        var outbox = await db.OutboxMessages.AsNoTracking().SingleAsync(m => m.Key == id.ToString());
        Assert.Equal("payments.payment-requested.v1", outbox.Topic);
        Assert.Equal(nameof(PaymentRequested), outbox.Type);
        var evt = JsonSerializer.Deserialize<PaymentRequested>(outbox.Payload, IntegrationEventJson.Options)!;
        Assert.Equal(id, evt.PaymentId);
        Assert.Equal(merchant, evt.MerchantId);
        Assert.Equal(15990, evt.AmountInCents);
        Assert.Equal("BRL", evt.Currency);
        Assert.Equal("tok_approved", evt.CardToken);
    }

    public static TheoryData<string, object> InvalidBodies() => new()
    {
        { "merchantId", new { merchantId = "", amountInCents = 15990, currency = "BRL", cardToken = "tok_approved" } },
        { "currency", new { merchantId = "loja-123", amountInCents = 15990, currency = "", cardToken = "tok_approved" } },
        { "cardToken", new { merchantId = "loja-123", amountInCents = 15990, currency = "BRL", cardToken = "" } },
        { "amountInCents", new { merchantId = "loja-123", amountInCents = 0, currency = "BRL", cardToken = "tok_approved" } },
        { "amountInCents", new { merchantId = "loja-123", amountInCents = -1, currency = "BRL", cardToken = "tok_approved" } },
    };

    [Theory]
    [MemberData(nameof(InvalidBodies))]
    public async Task Campo_invalido_responde_400_com_o_campo_nos_erros_e_nao_grava_nada(string field, object body)
    {
        using var client = fixture.Api.CreateClient();
        var before = await CountRowsAsync();

        var response = await client.PostAsJsonAsync("/payments", body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        var errorKeys = problem.GetProperty("errors").EnumerateObject().Select(e => e.Name).ToList();
        Assert.Contains(errorKeys, k => string.Equals(k, field, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(before, await CountRowsAsync());
    }

    [Fact]
    public async Task Moeda_diferente_de_BRL_responde_422_com_ProblemDetails_e_nao_grava_nada()
    {
        using var client = fixture.Api.CreateClient();
        var before = await CountRowsAsync();

        var response = await client.PostAsJsonAsync("/payments",
            new { merchantId = "loja-123", amountInCents = 15990, currency = "USD", cardToken = "tok_approved" });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(422, problem.GetProperty("status").GetInt32());
        Assert.Equal(before, await CountRowsAsync());
    }

    private static object ValidBody(string merchant) =>
        new { merchantId = merchant, amountInCents = 15990, currency = "BRL", cardToken = "tok_approved" };

    private async Task<(int Payments, int Outbox)> CountRowsAsync()
    {
        await using var scope = fixture.Api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
        return (await db.Payments.CountAsync(), await db.OutboxMessages.CountAsync());
    }
}
