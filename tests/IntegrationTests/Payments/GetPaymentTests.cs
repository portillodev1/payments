using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Payments.Application;
using Payments.Domain;

namespace IntegrationTests.Payments;

[Collection(IntegrationCollection.Name)]
public sealed class GetPaymentTests(IntegrationFixture fixture)
{
    private static readonly DateTimeOffset CreatedAt = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset DecidedAt = CreatedAt.AddSeconds(2);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Id_existente_responde_200_com_todos_os_campos(bool authorized)
    {
        var merchant = $"loja-{Guid.NewGuid():N}";
        var payment = Payment.Create(merchant, 15990, "BRL", CreatedAt);
        if (authorized) payment.Authorize("acq_123", DecidedAt);
        else payment.Decline("insufficient_funds", DecidedAt);
        await SeedAsync(payment);
        using var client = fixture.Api.CreateClient();

        var response = await client.GetAsync($"/payments/{payment.Id}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(payment.Id, body.GetProperty("id").GetGuid());
        Assert.Equal(merchant, body.GetProperty("merchantId").GetString());
        Assert.Equal(15990, body.GetProperty("amountInCents").GetInt64());
        Assert.Equal("BRL", body.GetProperty("currency").GetString());
        Assert.Equal(authorized ? "Authorized" : "Declined", body.GetProperty("status").GetString());
        Assert.Equal(authorized ? "acq_123" : null, body.GetProperty("acquirerTransactionId").GetString());
        Assert.Equal(authorized ? null : "insufficient_funds", body.GetProperty("declineReason").GetString());
        Assert.Equal(CreatedAt, body.GetProperty("createdAt").GetDateTimeOffset());
        Assert.Equal(DecidedAt, body.GetProperty("updatedAt").GetDateTimeOffset());
    }

    [Fact]
    public async Task Id_inexistente_responde_404()
    {
        using var client = fixture.Api.CreateClient();

        var response = await client.GetAsync($"/payments/{Guid.CreateVersion7()}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Id_que_nao_e_GUID_responde_404()
    {
        using var client = fixture.Api.CreateClient();

        var response = await client.GetAsync("/payments/nao-e-guid");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private async Task SeedAsync(Payment payment)
    {
        await using var scope = fixture.Api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
        db.Payments.Add(payment);
        await db.SaveChangesAsync();
    }
}
