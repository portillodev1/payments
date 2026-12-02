using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Acquirer.Simulator.Tests;

public sealed class IdempotentAuthorizationTests : IClassFixture<IdempotentAuthorizationTests.SimulatorFactory>
{
    private readonly HttpClient _client;

    public IdempotentAuthorizationTests(SimulatorFactory factory) => _client = factory.CreateClient();

    // AQI-02
    [Fact]
    public async Task Chave_repetida_devolve_a_mesma_aprovacao_com_header_de_replay()
    {
        var paymentId = Guid.CreateVersion7();

        using var first = await PostAsync(paymentId, "tok_approved");
        using var second = await PostAsync(paymentId, "tok_approved");

        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.False(first.Headers.Contains("Idempotent-Replayed"));
        Assert.Equal("true", Assert.Single(second.Headers.GetValues("Idempotent-Replayed")));
        var firstBody = await first.Content.ReadFromJsonAsync<JsonElement>();
        var secondBody = await second.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("approved", secondBody.GetProperty("status").GetString());
        Assert.Equal(firstBody.GetProperty("transactionId").GetString(), secondBody.GetProperty("transactionId").GetString());
    }

    // AQI-02
    [Fact]
    public async Task Chave_repetida_devolve_a_mesma_recusa_mesmo_com_outro_token()
    {
        var paymentId = Guid.CreateVersion7();

        using var first = await PostAsync(paymentId, "tok_declined");
        using var second = await PostAsync(paymentId, "tok_approved");

        Assert.Equal("true", Assert.Single(second.Headers.GetValues("Idempotent-Replayed")));
        var body = await second.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("declined", body.GetProperty("status").GetString());
        Assert.Equal("insufficient_funds", body.GetProperty("reason").GetString());
    }

    // AQI-02: chamadas concorrentes da mesma chave são serializadas e autorizam uma vez só.
    [Fact]
    public async Task Chamadas_concorrentes_com_a_mesma_chave_devolvem_a_mesma_transacao()
    {
        var paymentId = Guid.CreateVersion7();

        var responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => PostAsync(paymentId, "tok_approved")));

        var transactionIds = new HashSet<string?>();
        foreach (var response in responses)
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            transactionIds.Add((await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("transactionId").GetString());
            response.Dispose();
        }
        Assert.Single(transactionIds);
        Assert.Equal(9, responses.Count(r => r.Headers.Contains("Idempotent-Replayed")));
    }

    // AQI-03
    [Fact]
    public async Task Falha_tecnica_nao_e_guardada_e_a_chave_e_processada_de_novo()
    {
        var paymentId = Guid.CreateVersion7();

        using var first = await PostAsync(paymentId, "tok_error");
        using var second = await PostAsync(paymentId, "tok_error");
        using var query = await _client.GetAsync($"/authorizations/{paymentId}");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, first.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, second.StatusCode);
        Assert.False(second.Headers.Contains("Idempotent-Replayed"));
        Assert.Equal(HttpStatusCode.NotFound, query.StatusCode);
    }

    // AQI-03: depois de um 503, a mesma chave com um token que aprova é autorizada (não fica presa ao erro).
    [Fact]
    public async Task Depois_de_um_503_a_mesma_chave_pode_ser_aprovada()
    {
        var paymentId = Guid.CreateVersion7();

        using var failed = await PostAsync(paymentId, "tok_error");
        using var retried = await PostAsync(paymentId, "tok_approved");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.StatusCode);
        Assert.Equal(HttpStatusCode.OK, retried.StatusCode);
        Assert.False(retried.Headers.Contains("Idempotent-Replayed"));
        Assert.Equal("approved", (await retried.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());
    }

    // AQI-04 (FlakyFailures padrão = 2)
    [Fact]
    public async Task Token_flaky_falha_nas_duas_primeiras_chamadas_da_chave_e_aprova_na_terceira()
    {
        var paymentId = Guid.CreateVersion7();

        using var first = await PostAsync(paymentId, "tok_flaky");
        using var second = await PostAsync(paymentId, "tok_flaky");
        using var third = await PostAsync(paymentId, "tok_flaky");
        using var otherKey = await PostAsync(Guid.CreateVersion7(), "tok_flaky");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, first.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, second.StatusCode);
        Assert.Equal(HttpStatusCode.OK, third.StatusCode);
        var body = await third.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("approved", body.GetProperty("status").GetString());
        Assert.StartsWith("acq_", body.GetProperty("transactionId").GetString());
        Assert.Equal(HttpStatusCode.ServiceUnavailable, otherKey.StatusCode);   // contador é por chave
    }

    // AQI-04: Simulator:FlakyFailures configurável.
    [Fact]
    public async Task Token_flaky_respeita_a_quantidade_de_falhas_configurada()
    {
        await using var factory = new SimulatorFactory().WithWebHostBuilder(b => b.UseSetting("Simulator:FlakyFailures", "1"));
        using var client = factory.CreateClient();
        var paymentId = Guid.CreateVersion7();

        using var first = await PostAsync(client, paymentId, "tok_flaky");
        using var second = await PostAsync(client, paymentId, "tok_flaky");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
    }

    // AQI-05
    [Fact]
    public async Task Consulta_de_chave_respondida_devolve_200_com_o_resultado_guardado()
    {
        var paymentId = Guid.CreateVersion7();
        using var authorization = await PostAsync(paymentId, "tok_approved");
        var authorized = await authorization.Content.ReadFromJsonAsync<JsonElement>();

        using var query = await _client.GetAsync($"/authorizations/{paymentId}");

        Assert.Equal(HttpStatusCode.OK, query.StatusCode);
        var body = await query.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("approved", body.GetProperty("status").GetString());
        Assert.Equal(authorized.GetProperty("transactionId").GetString(), body.GetProperty("transactionId").GetString());
    }

    // AQI-05
    [Fact]
    public async Task Consulta_de_recusa_guardada_devolve_o_motivo()
    {
        var paymentId = Guid.CreateVersion7();
        using var _ = await PostAsync(paymentId, "tok_declined");

        using var query = await _client.GetAsync($"/authorizations/{paymentId}");

        Assert.Equal(HttpStatusCode.OK, query.StatusCode);
        var body = await query.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("declined", body.GetProperty("status").GetString());
        Assert.Equal("insufficient_funds", body.GetProperty("reason").GetString());
    }

    // AQI-06
    [Fact]
    public async Task Consulta_de_chave_desconhecida_responde_404()
    {
        using var query = await _client.GetAsync($"/authorizations/{Guid.CreateVersion7()}");

        Assert.Equal(HttpStatusCode.NotFound, query.StatusCode);
    }

    private Task<HttpResponseMessage> PostAsync(Guid paymentId, string cardToken) => PostAsync(_client, paymentId, cardToken);

    private static Task<HttpResponseMessage> PostAsync(HttpClient client, Guid paymentId, string cardToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/authorizations")
        {
            Content = JsonContent.Create(new { paymentId, amountInCents = 15990, cardToken }),
        };
        request.Headers.Add("Idempotency-Key", paymentId.ToString());
        return client.SendAsync(request);
    }

    public sealed class SimulatorFactory : WebApplicationFactory<Program>;
}
