using System.Net;
using System.Net.Http.Json;
using BuildingBlocks.Messaging.Consumer;
using BuildingBlocks.Messaging.DeadLetters;
using IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Payments.Application;
using Payments.Contracts;
using Payments.Domain;
using Payments.Infrastructure.Persistence;
using Processing.Infrastructure.Persistence;

namespace IntegrationTests.Messaging;

[Collection(IntegrationCollection.Name)]
public sealed class DeadLetterAdminTests(IntegrationFixture fixture)
{
    // DLQ-01
    [Theory]
    [InlineData(null)]
    [InlineData("chave-errada")]
    public async Task Requisicao_admin_sem_chave_ou_com_chave_errada_responde_401(string? key)
    {
        var client = fixture.Gateway.CreateClient();

        var response = await client.SendAsync(Request(HttpMethod.Get, "/admin/processing/dead-letters", key));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    // DLQ-01: "sem executar a ação"
    [Fact]
    public async Task Reprocess_com_chave_errada_responde_401_e_nao_reprocessa()
    {
        var deadLetter = await SeedProcessingAsync(DeadLetterStatus.Pending);
        var client = fixture.Gateway.CreateClient();

        var response = await client.SendAsync(
            Request(HttpMethod.Post, $"/admin/processing/dead-letters/{deadLetter.Id}/reprocess", "chave-errada"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var stored = await FindProcessingAsync(deadLetter.Id);
        Assert.Equal(DeadLetterStatus.Pending, stored.Status);
        Assert.Null(stored.ReprocessedAt);
    }

    // DLQ-02
    [Theory]
    [InlineData("")]
    [InlineData(GatewayFactory.AdminApiKey)]
    public async Task Sem_Admin_ApiKey_configurada_toda_requisicao_admin_responde_401(string key)
    {
        await using var factory = fixture.Api.WithWebHostBuilder(b => b.UseSetting("Admin:ApiKey", ""));
        var client = factory.CreateClient();

        var response = await client.SendAsync(Request(HttpMethod.Get, "/admin/payments/dead-letters", key));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    // DLQ-04
    [Fact]
    public async Task GET_lista_as_mensagens_mortas_do_modulo_em_ordem_decrescente_de_failed_at_no_maximo_100()
    {
        // 101 linhas no futuro: são as mais recentes da tabela, então a resposta é exatamente as 100 últimas.
        var baseTime = DateTimeOffset.UtcNow.AddDays(1);
        var seeded = Enumerable.Range(0, 101).Select(i => NewDeadLetter("payments.test", baseTime.AddSeconds(i))).ToList();
        await using (var scope = fixture.Gateway.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PaymentsDbContext>();
            db.Set<DeadLetter>().AddRange(seeded);
            await db.SaveChangesAsync();
        }

        var client = fixture.Gateway.CreateClient();
        var response = await client.SendAsync(Request(HttpMethod.Get, "/admin/payments/dead-letters", GatewayFactory.AdminApiKey));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = (await response.Content.ReadFromJsonAsync<List<DeadLetterResponse>>())!;
        Assert.Equal(100, body.Count);
        Assert.Equal(seeded.OrderByDescending(d => d.FailedAt).Take(100).Select(d => d.Id), body.Select(d => d.Id));
        var newest = seeded[^1];
        var first = body[0];
        Assert.Equal(newest.OriginalTopic, first.OriginalTopic);
        Assert.Equal(newest.Key, first.Key);
        Assert.Equal(newest.EventId, first.EventId);
        Assert.Equal(newest.EventType, first.EventType);
        Assert.Equal(newest.Payload, first.Payload);
        Assert.Equal(newest.Error, first.Error);
        Assert.Equal(4, first.Attempts);
        Assert.Equal(newest.FailedAt, first.FailedAt);
        Assert.Equal("Pending", first.Status);
        Assert.Null(first.ReprocessedAt);
    }

    // DLQ-05 (+ DLQ-03 ponta a ponta): pedido envenenado vai para a DLQ do processing; corrigido, o reprocess o autoriza
    [Fact]
    public async Task Reprocess_publica_em_retry_1_marca_Reprocessed_e_o_handler_corrigido_autoriza_o_pagamento()
    {
        var payment = Payment.Create("loja-dlq", 15990, "BRL", DateTimeOffset.UtcNow);
        await using (var scope = fixture.Gateway.Services.CreateAsyncScope())
        {
            var payments = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
            payments.Payments.Add(payment);
            await payments.SaveChangesAsync();
        }

        var evt = new PaymentRequested(Guid.CreateVersion7(), DateTimeOffset.UtcNow, payment.Id, "loja-dlq", 15990, "BRL", "tok_error");
        await fixture.PublishEventAsync(evt, PaymentsTopics.PaymentRequested, payment.Id.ToString());
        var client = fixture.Gateway.CreateClient();

        var listed = await Poll.UntilAsync(
            async () => (await (await client.SendAsync(Request(HttpMethod.Get, "/admin/processing/dead-letters", GatewayFactory.AdminApiKey)))
                .Content.ReadFromJsonAsync<List<DeadLetterResponse>>())!.SingleOrDefault(d => d.EventId == evt.EventId),
            d => d is not null,
            "pedido envenenado na DLQ do processing",
            TimeSpan.FromSeconds(30));
        Assert.Equal(4, listed!.Attempts);
        Assert.Equal(PaymentsTopics.PaymentRequested, listed.OriginalTopic);
        Assert.Equal("Pending", listed.Status);

        fixture.Gateway.Acquirer.Recovered[payment.Id] = true;   // "corrige" o adquirente
        var before = DateTimeOffset.UtcNow;
        var response = await client.SendAsync(
            Request(HttpMethod.Post, $"/admin/processing/dead-letters/{listed.Id}/reprocess", GatewayFactory.AdminApiKey));

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var republished = fixture.ConsumeFirstWhere(
            FailureTopics.Retry("processing", 1),
            m => TestMessages.Header(m, "event-id") == evt.EventId.ToString() && TestMessages.Header(m, "attempt") == "0",
            Poll.DefaultTimeout);
        var notBefore = DateTimeOffset.FromUnixTimeMilliseconds(long.Parse(TestMessages.Header(republished.Message, "not-before")!));
        Assert.InRange(notBefore, before.AddSeconds(-1), DateTimeOffset.UtcNow.AddSeconds(1));
        Assert.Equal(payment.Id.ToString(), republished.Message.Key);
        Assert.Equal(nameof(PaymentRequested), TestMessages.Header(republished.Message, "event-type"));

        var stored = await FindProcessingAsync(listed.Id);
        Assert.Equal(DeadLetterStatus.Reprocessed, stored.Status);
        Assert.NotNull(stored.ReprocessedAt);

        var authorized = await Poll.UntilAsync(() => FindPaymentAsync(payment.Id), p => p.Status != PaymentStatus.Pending, "pagamento autorizado");
        Assert.Equal(PaymentStatus.Authorized, authorized.Status);
        Assert.Equal(FakeAcquirerClient.TransactionIdFor(payment.Id), authorized.AcquirerTransactionId);
    }

    // DLQ-06
    [Fact]
    public async Task Reprocess_de_id_inexistente_responde_404()
    {
        var client = fixture.Gateway.CreateClient();

        var response = await client.SendAsync(
            Request(HttpMethod.Post, $"/admin/processing/dead-letters/{Guid.CreateVersion7()}/reprocess", GatewayFactory.AdminApiKey));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // DLQ-07
    [Fact]
    public async Task Reprocess_de_mensagem_ja_reprocessada_responde_409_sem_republicar()
    {
        var deadLetter = await SeedProcessingAsync(DeadLetterStatus.Reprocessed);
        var client = fixture.Gateway.CreateClient();

        var response = await client.SendAsync(
            Request(HttpMethod.Post, $"/admin/processing/dead-letters/{deadLetter.Id}/reprocess", GatewayFactory.AdminApiKey));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(deadLetter.ReprocessedAt, (await FindProcessingAsync(deadLetter.Id)).ReprocessedAt);
        Assert.Throws<TimeoutException>(() => fixture.ConsumeFirstWhere(
            FailureTopics.Retry("processing", 1),
            m => TestMessages.Header(m, "event-id") == deadLetter.EventId.ToString(),
            TimeSpan.FromSeconds(3)));
    }

    // DLQ-08
    [Theory]
    [InlineData("GET", "/admin/desconhecido/dead-letters")]
    [InlineData("POST", "/admin/desconhecido/dead-letters/0193a1b2-0000-7000-8000-000000000000/reprocess")]
    public async Task Modulo_que_nao_esta_habilitado_responde_404(string method, string path)
    {
        var client = fixture.Gateway.CreateClient();

        var response = await client.SendAsync(Request(new HttpMethod(method), path, GatewayFactory.AdminApiKey));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private static HttpRequestMessage Request(HttpMethod method, string path, string? key)
    {
        var request = new HttpRequestMessage(method, path);
        if (key is not null)
            request.Headers.Add(AdminApiKeyExtensions.HeaderName, key);
        return request;
    }

    private static DeadLetter NewDeadLetter(string originalTopic, DateTimeOffset failedAt, DeadLetterStatus status = DeadLetterStatus.Pending) => new()
    {
        Id = Guid.CreateVersion7(),
        OriginalTopic = originalTopic,
        Key = Guid.CreateVersion7().ToString(),
        EventId = Guid.CreateVersion7(),
        EventType = "TesteEvent",
        Payload = """{"text":"morta"}""",
        Error = "InvalidOperationException: falha simulada",
        Attempts = 4,
        FailedAt = DateTimeOffset.FromUnixTimeMilliseconds(failedAt.ToUnixTimeMilliseconds()),
        Status = status,
        ReprocessedAt = status == DeadLetterStatus.Reprocessed
            ? DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())
            : null,
    };

    private async Task<DeadLetter> SeedProcessingAsync(DeadLetterStatus status)
    {
        var deadLetter = NewDeadLetter(PaymentsTopics.PaymentRequested, DateTimeOffset.UtcNow.AddDays(-1), status);
        await using var scope = fixture.Gateway.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ProcessingDbContext>();
        db.Set<DeadLetter>().Add(deadLetter);
        await db.SaveChangesAsync();
        return deadLetter;
    }

    private async Task<DeadLetter> FindProcessingAsync(Guid id)
    {
        await using var scope = fixture.Gateway.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ProcessingDbContext>();
        return await db.Set<DeadLetter>().AsNoTracking().SingleAsync(d => d.Id == id);
    }

    private async Task<Payment> FindPaymentAsync(Guid id)
    {
        await using var scope = fixture.Gateway.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
        return await db.Payments.AsNoTracking().SingleAsync(p => p.Id == id);
    }
}
