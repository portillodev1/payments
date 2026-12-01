using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Acquirer.Simulator.Tests;

public sealed class AuthorizationEndpointTests : IClassFixture<AuthorizationEndpointTests.SimulatorFactory>
{
    private static readonly TimeSpan SlowDelay = TimeSpan.FromMilliseconds(300);

    private readonly HttpClient _client;

    public AuthorizationEndpointTests(SimulatorFactory factory) => _client = factory.CreateClient();

    // ACQ-01
    [Fact]
    public async Task Token_aprovado_responde_200_approved_com_transacao_acq()
    {
        var (status, body) = await AuthorizeAsync("tok_approved");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("approved", body.GetProperty("status").GetString());
        Assert.StartsWith("acq_", body.GetProperty("transactionId").GetString());
    }

    // ACQ-02
    [Fact]
    public async Task Token_recusado_responde_200_declined_por_saldo_insuficiente()
    {
        var (status, body) = await AuthorizeAsync("tok_declined");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("declined", body.GetProperty("status").GetString());
        Assert.Equal("insufficient_funds", body.GetProperty("reason").GetString());
    }

    // ACQ-03
    [Fact]
    public async Task Token_lento_espera_o_atraso_configurado_e_responde_approved()
    {
        var watch = Stopwatch.StartNew();
        var (status, body) = await AuthorizeAsync("tok_slow");
        watch.Stop();

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("approved", body.GetProperty("status").GetString());
        Assert.StartsWith("acq_", body.GetProperty("transactionId").GetString());
        Assert.True(watch.Elapsed >= SlowDelay, $"Respondeu em {watch.Elapsed}, antes do atraso de {SlowDelay}.");
    }

    // ACQ-04
    [Fact]
    public async Task Token_de_erro_responde_503()
    {
        var response = await _client.PostAsJsonAsync("/authorizations", Body("tok_error"));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    // ACQ-05
    [Fact]
    public async Task Token_desconhecido_responde_200_declined_por_cartao_invalido()
    {
        var (status, body) = await AuthorizeAsync("tok_qualquer");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("declined", body.GetProperty("status").GetString());
        Assert.Equal("invalid_card", body.GetProperty("reason").GetString());
    }

    private static object Body(string cardToken) =>
        new { paymentId = Guid.CreateVersion7(), amountInCents = 15990, cardToken };

    private async Task<(HttpStatusCode Status, JsonElement Body)> AuthorizeAsync(string cardToken)
    {
        var response = await _client.PostAsJsonAsync("/authorizations", Body(cardToken));
        return (response.StatusCode, await response.Content.ReadFromJsonAsync<JsonElement>());
    }

    public sealed class SimulatorFactory : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder) =>
            builder.UseSetting("Simulator:SlowDelay", SlowDelay.ToString());
    }
}
