using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Payments.Application;
using Payments.Application.Idempotency;
using StackExchange.Redis;

namespace IntegrationTests.Payments;

/// <summary>Lock e cache de idempotência no Redis do fixture (LCK-01..06).</summary>
[Collection(IntegrationCollection.Name)]
public sealed class RedisIdempotencyTests(IntegrationFixture fixture) : IAsyncLifetime
{
    private ConnectionMultiplexer _redis = default!;

    private IDatabase Redis => _redis.GetDatabase();

    public async Task InitializeAsync() => _redis = await ConnectionMultiplexer.ConnectAsync(fixture.RedisConnectionString);

    public async Task DisposeAsync() => await _redis.DisposeAsync();

    // LCK-01 + LCK-02: o lock idem:lock:<merchantId>:<chave> com outro dono bloqueia a requisição
    [Fact]
    public async Task Lock_ocupado_por_outra_requisicao_responde_409_com_Retry_After_1_sem_criar_pagamento()
    {
        using var client = fixture.Api.CreateClient();
        var merchant = NewMerchant();
        var key = PaymentsApi.NewKey();
        await Redis.StringSetAsync($"idem:lock:{merchant}:{key}", "outra-requisicao", TimeSpan.FromSeconds(10));

        using var response = await client.PostPaymentAsync(Body(merchant), key);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(TimeSpan.FromSeconds(1), response.Headers.RetryAfter?.Delta);
        Assert.Equal(409, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetInt32());
        Assert.Equal(0, await PaymentsOfAsync(fixture.Api, merchant));
    }

    // LCK-03: a requisição que não é dona não libera o lock
    [Fact]
    public async Task Requisicao_bloqueada_nao_libera_o_lock_de_outro_dono()
    {
        using var client = fixture.Api.CreateClient();
        var merchant = NewMerchant();
        var key = PaymentsApi.NewKey();
        var lockKey = $"idem:lock:{merchant}:{key}";
        await Redis.StringSetAsync(lockKey, "outra-requisicao", TimeSpan.FromSeconds(10));

        using var _ = await client.PostPaymentAsync(Body(merchant), key);

        Assert.Equal("outra-requisicao", (string?)await Redis.StringGetAsync(lockKey));
    }

    // LCK-03: o dono libera o lock no fim, com sucesso ou com erro
    [Theory]
    [InlineData("BRL", HttpStatusCode.Accepted)]
    [InlineData("USD", HttpStatusCode.UnprocessableEntity)]
    public async Task Dono_libera_o_lock_ao_terminar(string currency, HttpStatusCode expected)
    {
        using var client = fixture.Api.CreateClient();
        var merchant = NewMerchant();
        var key = PaymentsApi.NewKey();

        using var response = await client.PostPaymentAsync(Body(merchant, currency), key);

        Assert.Equal(expected, response.StatusCode);
        Assert.False(await Redis.KeyExistsAsync($"idem:lock:{merchant}:{key}"));
    }

    // LCK-03: lock expirado e readquirido por outra requisição não é apagado pelo dono antigo
    [Fact]
    public async Task Liberar_lease_nao_apaga_lock_readquirido_por_outro_token()
    {
        var idempotencyLock = fixture.Api.Services.GetRequiredService<IIdempotencyLock>();
        var merchant = NewMerchant();
        var key = PaymentsApi.NewKey();
        var lockKey = $"idem:lock:{merchant}:{key}";

        var lease = await idempotencyLock.TryAcquireAsync(merchant, key, CancellationToken.None);
        Assert.Equal(LockStatus.Acquired, lease.Status);
        await Redis.StringSetAsync(lockKey, "novo-dono", TimeSpan.FromSeconds(10));   // simula expiração + nova aquisição
        await lease.DisposeAsync();

        Assert.Equal("novo-dono", (string?)await Redis.StringGetAsync(lockKey));
    }

    // LCK-01: SET NX PX 10000
    [Fact]
    public async Task Lock_adquirido_expira_em_10_segundos_e_a_segunda_aquisicao_fica_Busy()
    {
        var idempotencyLock = fixture.Api.Services.GetRequiredService<IIdempotencyLock>();
        var merchant = NewMerchant();
        var key = PaymentsApi.NewKey();

        await using var first = await idempotencyLock.TryAcquireAsync(merchant, key, CancellationToken.None);
        await using var second = await idempotencyLock.TryAcquireAsync(merchant, key, CancellationToken.None);

        Assert.Equal(LockStatus.Acquired, first.Status);
        Assert.Equal(LockStatus.Busy, second.Status);
        var ttl = await Redis.KeyTimeToLiveAsync($"idem:lock:{merchant}:{key}");
        Assert.NotNull(ttl);
        Assert.InRange(ttl.Value, TimeSpan.FromSeconds(9), TimeSpan.FromSeconds(10));
    }

    // LCK-04
    [Fact]
    public async Task Criacao_com_202_guarda_a_resposta_no_cache_por_24_horas()
    {
        using var client = fixture.Api.CreateClient();
        var merchant = NewMerchant();
        var key = PaymentsApi.NewKey();

        using var response = await client.PostPaymentAsync(Body(merchant), key);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var cacheKey = $"idem:resp:{merchant}:{key}";
        var ttl = await Redis.KeyTimeToLiveAsync(cacheKey);
        Assert.NotNull(ttl);
        Assert.InRange(ttl.Value, TimeSpan.FromHours(24) - TimeSpan.FromMinutes(1), TimeSpan.FromHours(24));
        using var cached = JsonDocument.Parse((string)(await Redis.StringGetAsync(cacheKey))!);
        Assert.Equal(id, cached.RootElement.GetProperty("body").GetProperty("id").GetGuid());
        Assert.Equal(202, cached.RootElement.GetProperty("statusCode").GetInt32());
        Assert.Equal($"/payments/{id}", cached.RootElement.GetProperty("location").GetString());
    }

    // LCK-04 (contraparte): erro não vai para o cache
    [Fact]
    public async Task Erro_de_dominio_nao_e_guardado_no_cache()
    {
        using var client = fixture.Api.CreateClient();
        var merchant = NewMerchant();
        var key = PaymentsApi.NewKey();

        using var response = await client.PostPaymentAsync(Body(merchant, "USD"), key);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.False(await Redis.KeyExistsAsync($"idem:resp:{merchant}:{key}"));
    }

    // LCK-06
    [Fact]
    public async Task Sem_a_resposta_no_cache_o_replay_vem_do_Postgres()
    {
        using var client = fixture.Api.CreateClient();
        var merchant = NewMerchant();
        var key = PaymentsApi.NewKey();
        using var first = await client.PostPaymentAsync(Body(merchant), key);
        Assert.True(await Redis.KeyDeleteAsync($"idem:resp:{merchant}:{key}"));

        using var replay = await client.PostPaymentAsync(Body(merchant), key);

        Assert.Equal(HttpStatusCode.Accepted, replay.StatusCode);
        Assert.Equal("true", Assert.Single(replay.Headers.GetValues("Idempotent-Replayed")));
        Assert.Equal(await first.Content.ReadAsStringAsync(), await replay.Content.ReadAsStringAsync());
        Assert.Equal(first.Headers.Location, replay.Headers.Location);
        Assert.Equal(1, await PaymentsOfAsync(fixture.Api, merchant));
    }

    // LCK-05
    [Fact]
    public async Task Com_Redis_inalcancavel_a_API_mantem_replay_422_e_um_pagamento_por_chave()
    {
        await using var api = new GatewayFactory(
            fixture, "gateway_no_redis", backgroundWorkers: false, redisConnectionString: IdempotencyTests.UnreachableRedis);
        using var client = api.CreateClient();
        var merchant = NewMerchant();
        var key = PaymentsApi.NewKey();

        using var first = await client.PostPaymentAsync(Body(merchant), key);
        using var replay = await client.PostPaymentAsync(Body(merchant), key);
        using var mismatch = await client.PostPaymentAsync(Body(merchant, amountInCents: 100), key);

        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, replay.StatusCode);
        Assert.Equal("true", Assert.Single(replay.Headers.GetValues("Idempotent-Replayed")));
        Assert.Equal(await first.Content.ReadAsStringAsync(), await replay.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, mismatch.StatusCode);
        Assert.Equal(1, await PaymentsOfAsync(api, merchant));
    }

    private static string NewMerchant() => $"loja-{Guid.NewGuid():N}";

    private static object Body(string merchant, string currency = "BRL", long amountInCents = 15990) =>
        new { merchantId = merchant, amountInCents, currency, cardToken = "tok_approved" };

    private static async Task<int> PaymentsOfAsync(WebApplicationFactory<Program> api, string merchant)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
        return await db.Payments.CountAsync(p => p.MerchantId == merchant);
    }
}
