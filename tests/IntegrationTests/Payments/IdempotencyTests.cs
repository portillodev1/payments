using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Payments.Application;

namespace IntegrationTests.Payments;

/// <summary>Idempotência do <c>POST /payments</c> com o Postgres como fonte da verdade (IDM-01..08).</summary>
[Collection(IntegrationCollection.Name)]
public sealed class IdempotencyTests(IntegrationFixture fixture)
{
    private WebApplicationFactory<Program> Api => fixture.Api;

    // IDM-01
    [Fact]
    public async Task Chave_nova_cria_o_pagamento_e_grava_a_chave_com_a_resposta()
    {
        using var client = Api.CreateClient();
        var merchant = NewMerchant();
        var key = PaymentsApi.NewKey();

        using var response = await client.PostPaymentAsync(Body(merchant), key);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.False(response.Headers.Contains("Idempotent-Replayed"));
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        await using var scope = Api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
        var record = await db.IdempotencyKeys.AsNoTracking().SingleAsync(r => r.MerchantId == merchant && r.Key == key);
        Assert.Equal(id, record.PaymentId);
        Assert.Equal(202, record.StatusCode);
        Assert.Equal($"/payments/{id}", record.Location);
        Assert.Matches("^[0-9a-f]{64}$", record.RequestHash);
        using var stored = JsonDocument.Parse(record.ResponseBody);
        Assert.Equal(id, stored.RootElement.GetProperty("id").GetGuid());
        Assert.Equal("Pending", stored.RootElement.GetProperty("status").GetString());
        Assert.Equal(1, await db.Payments.CountAsync(p => p.Id == id));
        Assert.Equal(1, await db.OutboxMessages.CountAsync(m => m.Key == id.ToString()));
    }

    // IDM-02
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task Sem_Idempotency_Key_responde_400_e_nao_cria_pagamento(string? key)
    {
        using var client = Api.CreateClient();
        var merchant = NewMerchant();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/payments") { Content = JsonContent.Create(Body(merchant)) };
        if (key is not null)
            request.Headers.TryAddWithoutValidation(PaymentsApi.IdempotencyKeyHeader, key);

        using var response = await client.SendAsync(request);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest);
        Assert.Equal(0, await PaymentsOfAsync(merchant));
    }

    // IDM-03
    [Theory]
    [InlineData("a234567890123456789012345678901234567890123456789012345678901234X")]   // 65 caracteres
    [InlineData("chave com espaco")]
    [InlineData("barra/nao")]
    [InlineData("asterisco*")]
    public async Task Idempotency_Key_fora_do_formato_responde_400_e_nao_cria_pagamento(string key)
    {
        using var client = Api.CreateClient();
        var merchant = NewMerchant();

        using var response = await client.PostPaymentAsync(Body(merchant), key);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest);
        Assert.Equal(0, await PaymentsOfAsync(merchant));
    }

    // IDM-03 (limite): 64 caracteres de [A-Za-z0-9_.:-] é válida
    [Fact]
    public async Task Idempotency_Key_com_64_caracteres_permitidos_e_aceita()
    {
        using var client = Api.CreateClient();
        var key = ("Az09_.:-" + Guid.NewGuid().ToString("N") + new string('x', 64))[..64];

        using var response = await client.PostPaymentAsync(Body(NewMerchant()), key);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
    }

    // IDM-04
    [Fact]
    public async Task Mesma_chave_e_mesmo_payload_devolve_a_primeira_resposta_sem_criar_pagamento_nem_outbox()
    {
        using var client = Api.CreateClient();
        var merchant = NewMerchant();
        var key = PaymentsApi.NewKey();

        using var first = await client.PostPaymentAsync(Body(merchant), key);
        using var second = await client.PostPaymentAsync(Body(merchant), key);

        Assert.Equal(first.StatusCode, second.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, second.StatusCode);
        Assert.Equal(await first.Content.ReadAsStringAsync(), await second.Content.ReadAsStringAsync());
        Assert.Equal(first.Headers.Location, second.Headers.Location);
        Assert.Equal("true", Assert.Single(second.Headers.GetValues("Idempotent-Replayed")));
        var id = (await first.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        Assert.Equal(1, await PaymentsOfAsync(merchant));
        Assert.Equal(1, await OutboxOfAsync(id));
    }

    // IDM-05
    [Fact]
    public async Task Mesma_chave_com_payload_diferente_responde_422_sem_criar_pagamento()
    {
        using var client = Api.CreateClient();
        var merchant = NewMerchant();
        var key = PaymentsApi.NewKey();
        using var first = await client.PostPaymentAsync(Body(merchant), key);

        using var response = await client.PostPaymentAsync(Body(merchant, amountInCents: 100), key);

        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        await AssertProblemAsync(response, HttpStatusCode.UnprocessableEntity);
        Assert.False(response.Headers.Contains("Idempotent-Replayed"));
        Assert.Equal(1, await PaymentsOfAsync(merchant));
    }

    // IDM-05: cada campo do hash (merchantId é o escopo da chave, IDM-06) muda o payload. A moeda USD também violaria
    // a regra de domínio, por isso a resposta precisa ser a do conflito de chave, não a da moeda.
    [Theory]
    [InlineData("amountInCents")]
    [InlineData("currency")]
    [InlineData("cardToken")]
    public async Task Mesma_chave_com_qualquer_campo_do_payload_alterado_responde_422_de_chave_reusada(string field)
    {
        using var client = Api.CreateClient();
        var merchant = NewMerchant();
        var key = PaymentsApi.NewKey();
        using var first = await client.PostPaymentAsync(Body(merchant), key);
        var changed = field switch
        {
            "amountInCents" => Body(merchant, amountInCents: 100),
            "currency" => Body(merchant, currency: "USD"),
            "cardToken" => Body(merchant, cardToken: "tok_declined"),
            _ => throw new ArgumentOutOfRangeException(nameof(field)),
        };

        using var response = await client.PostPaymentAsync(changed, key);

        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        var problem = await AssertProblemAsync(response, HttpStatusCode.UnprocessableEntity);
        Assert.Equal($"A Idempotency-Key '{key}' já foi usada com um payload diferente.", problem.GetProperty("detail").GetString());
        Assert.False(response.Headers.Contains("Idempotent-Replayed"));
        Assert.Equal(1, await PaymentsOfAsync(merchant));
    }

    // IDM-06
    [Fact]
    public async Task Mesma_chave_de_outro_lojista_e_chave_nova()
    {
        using var client = Api.CreateClient();
        var key = PaymentsApi.NewKey();
        var otherMerchant = NewMerchant();

        using var first = await client.PostPaymentAsync(Body(NewMerchant()), key);
        using var second = await client.PostPaymentAsync(Body(otherMerchant), key);

        Assert.Equal(HttpStatusCode.Accepted, second.StatusCode);
        Assert.False(second.Headers.Contains("Idempotent-Replayed"));
        var firstId = (await first.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var secondId = (await second.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        Assert.NotEqual(firstId, secondId);
        Assert.Equal(1, await PaymentsOfAsync(otherMerchant));
    }

    // IDM-07
    [Fact]
    public async Task Mesmo_conteudo_com_espacamento_e_ordem_de_campos_diferentes_e_replay()
    {
        using var client = Api.CreateClient();
        var merchant = NewMerchant();
        var key = PaymentsApi.NewKey();
        var compact = $$"""{"merchantId":"{{merchant}}","amountInCents":15990,"currency":"BRL","cardToken":"tok_approved"}""";
        var reordered = $$"""
            {
                "cardToken" : "tok_approved",
                "currency"  : "BRL",
                "amountInCents" : 15990,
                "merchantId" : "{{merchant}}"
            }
            """;

        using var first = await PostRawAsync(client, compact, key);
        using var second = await PostRawAsync(client, reordered, key);

        Assert.Equal(HttpStatusCode.Accepted, second.StatusCode);
        Assert.Equal("true", Assert.Single(second.Headers.GetValues("Idempotent-Replayed")));
        Assert.Equal(await first.Content.ReadAsStringAsync(), await second.Content.ReadAsStringAsync());
        Assert.Equal(1, await PaymentsOfAsync(merchant));
    }

    // IDM-08: corpo inválido (400) não grava a chave e repetir dá o mesmo erro
    [Fact]
    public async Task Corpo_invalido_nao_grava_a_chave_e_repetir_da_o_mesmo_400()
    {
        using var client = Api.CreateClient();
        var merchant = NewMerchant();
        var key = PaymentsApi.NewKey();

        using var first = await client.PostPaymentAsync(Body(merchant, amountInCents: 0), key);
        using var second = await client.PostPaymentAsync(Body(merchant, amountInCents: 0), key);

        await AssertProblemAsync(first, HttpStatusCode.BadRequest);
        await AssertProblemAsync(second, HttpStatusCode.BadRequest);
        Assert.False(await KeyExistsAsync(merchant, key));
        using var valid = await client.PostPaymentAsync(Body(merchant), key);   // a chave segue livre
        Assert.Equal(HttpStatusCode.Accepted, valid.StatusCode);
        Assert.False(valid.Headers.Contains("Idempotent-Replayed"));
    }

    // IDM-08: regra de domínio violada (422) não grava a chave e repetir dá o mesmo erro
    [Fact]
    public async Task Regra_de_dominio_violada_nao_grava_a_chave_e_repetir_da_o_mesmo_422()
    {
        using var client = Api.CreateClient();
        var merchant = NewMerchant();
        var key = PaymentsApi.NewKey();

        using var first = await client.PostPaymentAsync(Body(merchant, currency: "USD"), key);
        using var second = await client.PostPaymentAsync(Body(merchant, currency: "USD"), key);

        await AssertProblemAsync(first, HttpStatusCode.UnprocessableEntity);
        await AssertProblemAsync(second, HttpStatusCode.UnprocessableEntity);
        Assert.False(await KeyExistsAsync(merchant, key));
        Assert.Equal(0, await PaymentsOfAsync(merchant));
    }

    // Corrida na PK de idempotency_keys (23505) vira replay: requisições simultâneas criam 1 pagamento.
    // Sem o lock do Redis (porta fechada), todas chegam juntas ao Postgres.
    [Fact]
    public async Task Requisicoes_simultaneas_com_a_mesma_chave_criam_um_pagamento_e_devolvem_o_mesmo_id()
    {
        await using var raceApi = new GatewayFactory(
            fixture, "gateway_no_redis", backgroundWorkers: false, redisConnectionString: UnreachableRedis);
        using var client = raceApi.CreateClient();
        var merchant = NewMerchant();
        var key = PaymentsApi.NewKey();

        var responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => client.PostPaymentAsync(Body(merchant), key)));

        var ids = new HashSet<Guid>();
        foreach (var response in responses)
        {
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            ids.Add((await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid());
            response.Dispose();
        }
        Assert.Single(ids);
        Assert.Equal(1, await PaymentsOfAsync(merchant, raceApi));
        Assert.Equal(1, await OutboxOfAsync(ids.Single(), raceApi));
    }

    /// <summary>Redis inalcançável (porta fechada): lock <c>Unavailable</c> e cache vazio.</summary>
    public const string UnreachableRedis = "127.0.0.1:1";

    private static string NewMerchant() => $"loja-{Guid.NewGuid():N}";

    private static object Body(
        string merchant, long amountInCents = 15990, string currency = "BRL", string cardToken = "tok_approved") =>
        new { merchantId = merchant, amountInCents, currency, cardToken };

    private static Task<HttpResponseMessage> PostRawAsync(HttpClient client, string json, string key)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/payments")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        request.Headers.Add(PaymentsApi.IdempotencyKeyHeader, key);
        return client.SendAsync(request);
    }

    private static async Task<JsonElement> AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal((int)status, problem.GetProperty("status").GetInt32());
        return problem;
    }

    private Task<int> PaymentsOfAsync(string merchant) => PaymentsOfAsync(merchant, Api);

    private static async Task<int> PaymentsOfAsync(string merchant, WebApplicationFactory<Program> api)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
        return await db.Payments.CountAsync(p => p.MerchantId == merchant);
    }

    private Task<int> OutboxOfAsync(Guid paymentId) => OutboxOfAsync(paymentId, Api);

    private static async Task<int> OutboxOfAsync(Guid paymentId, WebApplicationFactory<Program> api)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
        return await db.OutboxMessages.CountAsync(m => m.Key == paymentId.ToString());
    }

    private async Task<bool> KeyExistsAsync(string merchant, string key)
    {
        await using var scope = Api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
        return await db.IdempotencyKeys.AnyAsync(r => r.MerchantId == merchant && r.Key == key);
    }
}
