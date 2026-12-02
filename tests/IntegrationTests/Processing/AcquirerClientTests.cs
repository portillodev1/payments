using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Processing.Application.Acquirer;
using Processing.Infrastructure.Acquirer;

namespace IntegrationTests.Processing;

public sealed class AcquirerClientTests
{
    private static readonly Guid PaymentId = Guid.CreateVersion7();

    // PRC-01
    [Fact]
    public async Task Envia_paymentId_valor_e_token_para_authorizations()
    {
        var handler = new FakeAcquirerHandler(HttpStatusCode.OK, """{"status":"approved","transactionId":"acq_1"}""");

        await Client(handler).AuthorizeAsync(PaymentId, 15990, "tok_approved", CancellationToken.None);

        Assert.Equal(HttpMethod.Post, handler.Method);
        Assert.Equal("http://acquirer.test/authorizations", handler.Uri?.ToString());
        using var body = JsonDocument.Parse(handler.Body!);
        Assert.Equal(PaymentId, body.RootElement.GetProperty("paymentId").GetGuid());
        Assert.Equal(15990, body.RootElement.GetProperty("amountInCents").GetInt64());
        Assert.Equal("tok_approved", body.RootElement.GetProperty("cardToken").GetString());
    }

    // AQI-01
    [Fact]
    public async Task Envia_o_paymentId_como_Idempotency_Key()
    {
        var handler = new FakeAcquirerHandler(HttpStatusCode.OK, """{"status":"approved","transactionId":"acq_1"}""");

        await Client(handler).AuthorizeAsync(PaymentId, 15990, "tok_approved", CancellationToken.None);

        Assert.Equal(PaymentId.ToString(), handler.IdempotencyKey);
    }

    // STK-03 (lado do adquirente): reconsulta de aprovação guardada
    [Fact]
    public async Task Consulta_200_approved_vira_resultado_aprovado()
    {
        var handler = new FakeAcquirerHandler(HttpStatusCode.OK, """{"status":"approved","transactionId":"acq_abc"}""");

        var result = await Client(handler).GetAuthorizationAsync(PaymentId, CancellationToken.None);

        Assert.Equal(HttpMethod.Get, handler.Method);
        Assert.Equal($"http://acquirer.test/authorizations/{PaymentId}", handler.Uri?.ToString());
        Assert.NotNull(result);
        Assert.True(result.Approved);
        Assert.Equal("acq_abc", result.TransactionId);
    }

    // STK-03 (lado do adquirente): reconsulta de recusa guardada
    [Fact]
    public async Task Consulta_200_declined_vira_resultado_recusado()
    {
        var handler = new FakeAcquirerHandler(HttpStatusCode.OK, """{"status":"declined","reason":"insufficient_funds"}""");

        var result = await Client(handler).GetAuthorizationAsync(PaymentId, CancellationToken.None);

        Assert.NotNull(result);
        Assert.False(result.Approved);
        Assert.Equal("insufficient_funds", result.Reason);
    }

    // STK-04 (lado do adquirente)
    [Fact]
    public async Task Consulta_404_devolve_null()
    {
        var handler = new FakeAcquirerHandler(HttpStatusCode.NotFound, "");

        var result = await Client(handler).GetAuthorizationAsync(PaymentId, CancellationToken.None);

        Assert.Null(result);
    }

    // PRC-02 (lado do adquirente)
    [Fact]
    public async Task Resposta_approved_vira_resultado_aprovado_com_a_transacao()
    {
        var handler = new FakeAcquirerHandler(HttpStatusCode.OK, """{"status":"approved","transactionId":"acq_abc"}""");

        var result = await Client(handler).AuthorizeAsync(PaymentId, 15990, "tok_approved", CancellationToken.None);

        Assert.True(result.Approved);
        Assert.Equal("acq_abc", result.TransactionId);
        Assert.Null(result.Reason);
    }

    // PRC-03 (lado do adquirente)
    [Fact]
    public async Task Resposta_declined_vira_resultado_recusado_com_o_motivo()
    {
        var handler = new FakeAcquirerHandler(HttpStatusCode.OK, """{"status":"declined","reason":"insufficient_funds"}""");

        var result = await Client(handler).AuthorizeAsync(PaymentId, 15990, "tok_declined", CancellationToken.None);

        Assert.False(result.Approved);
        Assert.Equal("insufficient_funds", result.Reason);
        Assert.Null(result.TransactionId);
    }

    // PRC-04
    [Fact]
    public async Task Resposta_503_lanca_excecao()
    {
        var handler = new FakeAcquirerHandler(HttpStatusCode.ServiceUnavailable, "");

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() =>
            Client(handler).AuthorizeAsync(PaymentId, 15990, "tok_error", CancellationToken.None));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, ex.StatusCode);
    }

    // PRC-04 → RSL-02/RSL-03: o corte por tempo saiu do HttpClient.Timeout (5 s na fase 1) para o pipeline de
    // resiliência (timeout por tentativa e total), provado em AcquirerResilienceTests com o tok_slow real.
    [Fact]
    public void Client_registrado_usa_a_BaseUrl_configurada_e_deixa_o_timeout_para_o_pipeline()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Acquirer:BaseUrl"] = "http://localhost:5100" })
            .Build());
        services.AddAcquirerClient();
        using var provider = services.BuildServiceProvider();

        var http = provider.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(IAcquirerClient));

        Assert.Equal(Timeout.InfiniteTimeSpan, http.Timeout);
        Assert.Equal(new Uri("http://localhost:5100"), http.BaseAddress);
        Assert.IsType<AcquirerClient>(provider.GetRequiredService<IAcquirerClient>());
    }

    private static AcquirerClient Client(FakeAcquirerHandler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("http://acquirer.test") });

    private sealed class FakeAcquirerHandler(HttpStatusCode status, string json) : HttpMessageHandler
    {
        public HttpMethod? Method { get; private set; }

        public Uri? Uri { get; private set; }

        public string? Body { get; private set; }

        public string? IdempotencyKey { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Method = request.Method;
            Uri = request.RequestUri;
            IdempotencyKey = request.Headers.TryGetValues("Idempotency-Key", out var keys) ? keys.Single() : null;
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }
}
