using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using IntegrationTests.Infrastructure;

namespace IntegrationTests.EndToEnd;

/// <summary>POST /payments → outbox → Kafka → Processing (adquirente fake) → outbox → Kafka → Payments → GET.</summary>
[Collection(IntegrationCollection.Name)]
public sealed class PaymentFlowTests(IntegrationFixture fixture)
{
    // E2E-01
    [Fact]
    public async Task Pagamento_com_token_aprovado_fica_Authorized_em_ate_15_segundos()
    {
        using var client = fixture.Gateway.CreateClient();

        var id = await CreateAsync(client, "tok_approved");
        var payment = await WaitNotPendingAsync(client, id);

        Assert.Equal("Authorized", payment.GetProperty("status").GetString());
        Assert.Equal(FakeAcquirerClient.TransactionIdFor(id), payment.GetProperty("acquirerTransactionId").GetString());
    }

    // E2E-02
    [Fact]
    public async Task Pagamento_com_token_recusado_fica_Declined_por_saldo_insuficiente_em_ate_15_segundos()
    {
        using var client = fixture.Gateway.CreateClient();

        var id = await CreateAsync(client, "tok_declined");
        var payment = await WaitNotPendingAsync(client, id);

        Assert.Equal("Declined", payment.GetProperty("status").GetString());
        Assert.Equal("insufficient_funds", payment.GetProperty("declineReason").GetString());
    }

    private static async Task<Guid> CreateAsync(HttpClient client, string cardToken)
    {
        var response = await client.PostAsJsonAsync("/payments",
            new { merchantId = "loja-e2e", amountInCents = 15990, currency = "BRL", cardToken });
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static Task<JsonElement> WaitNotPendingAsync(HttpClient client, Guid id) =>
        Poll.UntilAsync(
            () => client.GetFromJsonAsync<JsonElement>($"/payments/{id}"),
            p => p.GetProperty("status").GetString() != "Pending",
            $"pagamento {id} sair de Pending",
            TimeSpan.FromSeconds(15));
}
