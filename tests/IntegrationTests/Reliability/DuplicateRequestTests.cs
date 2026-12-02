using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Payments.Application;
using Payments.Contracts;

namespace IntegrationTests.Reliability;

/// <summary>Prova de duplicidade 0% sob requisições concorrentes com a mesma chave (DUP-01).</summary>
[Collection(IntegrationCollection.Name)]
public sealed class DuplicateRequestTests(IntegrationFixture fixture)
{
    private const int ConcurrentRequests = 20;

    // DUP-01: API com o Redis do fixture e sem publishers, para a outbox ficar parada e ser contada.
    [Fact]
    public async Task Vinte_POST_concorrentes_com_a_mesma_chave_criam_exatamente_um_pagamento()
    {
        using var client = fixture.Api.CreateClient();
        var merchant = $"loja-dup-{Guid.NewGuid():N}";
        var body = new { merchantId = merchant, amountInCents = 15990, currency = "BRL", cardToken = "tok_approved" };
        var key = PaymentsApi.NewKey();
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var requests = Enumerable.Range(0, ConcurrentRequests).Select(async _ =>
        {
            await start.Task;   // todas saem juntas
            using var response = await client.PostPaymentAsync(body, key);
            Guid? id = response.StatusCode == HttpStatusCode.Accepted
                ? (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid()
                : null;
            return (response.StatusCode, Id: id);
        }).ToList();
        start.SetResult();
        var responses = await Task.WhenAll(requests);

        Assert.All(responses, r => Assert.Contains(r.StatusCode, new[] { HttpStatusCode.Accepted, HttpStatusCode.Conflict }));
        var accepted = responses.Where(r => r.StatusCode == HttpStatusCode.Accepted).ToList();
        Assert.NotEmpty(accepted);
        Assert.Single(accepted.Select(r => r.Id).Distinct());

        await using var scope = fixture.Api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
        var payment = Assert.Single(await db.Payments.AsNoTracking().Where(p => p.MerchantId == merchant).ToListAsync());
        Assert.Equal(accepted[0].Id, payment.Id);
        Assert.Equal(1, await PaymentRequestedInOutboxAsync(merchant));
    }

    /// <summary>Linhas <c>PaymentRequested</c> da outbox do lojista, pelo payload (independe do id do pagamento).</summary>
    private async Task<long> PaymentRequestedInOutboxAsync(string merchant)
    {
        await using var connection = new NpgsqlConnection(fixture.ConnectionString("gateway_api"));
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT count(*) FROM payments.outbox_messages WHERE topic = @topic AND payload->>'merchantId' = @merchant",
            connection);
        command.Parameters.AddWithValue("topic", PaymentsTopics.PaymentRequested);
        command.Parameters.AddWithValue("merchant", merchant);
        return (long)(await command.ExecuteScalarAsync())!;
    }
}
