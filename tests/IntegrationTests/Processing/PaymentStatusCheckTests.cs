using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Messaging.Consumer;
using IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Payments.Application;
using Payments.Application.StuckCheck;
using Payments.Contracts;
using Payments.Domain;
using Processing.Application;
using Processing.Application.Acquirer;
using Processing.Contracts;

namespace IntegrationTests.Processing;

/// <summary>Reconsulta de pagamentos presos no Processing (STK-03, STK-04).</summary>
[Collection(IntegrationCollection.Name)]
public sealed class PaymentStatusCheckTests(IntegrationFixture fixture)
{
    private static readonly TimeSpan ShortThreshold = TimeSpan.FromSeconds(1);

    // STK-03 ponta a ponta: o PaymentAuthorized se perdeu, o adquirente guardou a aprovação
    [Fact]
    public async Task Pagamento_preso_com_aprovacao_no_adquirente_vira_Authorized_pela_reconsulta()
    {
        var gateway = fixture.Gateway;
        var id = await SeedPendingAsync(gateway, DateTimeOffset.UtcNow - 2 * ShortThreshold);
        gateway.Acquirer.Authorizations[id] = AcquirerResult.Approval("acq_stk03");

        // Threshold curto (e lote grande: o banco compartilhado tem pagamentos Pending de outros testes).
        var scanner = ActivatorUtilities.CreateInstance<StuckPaymentScanner>(
            gateway.Services, Options.Create(new StuckCheckOptions { Threshold = ShortThreshold, BatchSize = 10_000 }));
        await scanner.RunOnceAsync(CancellationToken.None);

        using var client = gateway.CreateClient();
        var payment = await Poll.UntilAsync(
            () => client.GetFromJsonAsync<JsonElement>($"/payments/{id}"),
            p => p.GetProperty("status").GetString() != "Pending",
            $"pagamento {id} sair de Pending pela reconsulta");
        Assert.Equal("Authorized", payment.GetProperty("status").GetString());
        Assert.Equal("acq_stk03", payment.GetProperty("acquirerTransactionId").GetString());

        var timeline = await client.GetFromJsonAsync<JsonElement[]>($"/payments/{id}/events");
        Assert.Equal(
            ["PaymentStatusCheckRequested", "PaymentAuthorized"],
            timeline!.Select(e => e.GetProperty("type").GetString()));
    }

    // STK-03: recusa guardada pelo adquirente é republicada com o motivo
    [Fact]
    public async Task Reconsulta_com_recusa_no_adquirente_publica_PaymentDeclined_com_o_motivo()
    {
        var paymentId = Guid.CreateVersion7();
        fixture.Api.Acquirer.Authorizations[paymentId] = AcquirerResult.Decline("insufficient_funds");

        await HandleAsync(fixture.Api.Services, paymentId);

        var outbox = Assert.Single(await ProcessingOutboxOfAsync(fixture.Api.Services, paymentId));
        Assert.Equal(ProcessingTopics.PaymentDeclined, outbox.Topic);
        Assert.Equal(nameof(PaymentDeclined), outbox.Type);
        var payload = JsonDocument.Parse(outbox.Payload).RootElement;
        Assert.Equal(paymentId, payload.GetProperty("paymentId").GetGuid());
        Assert.Equal("insufficient_funds", payload.GetProperty("reason").GetString());
    }

    // STK-04
    [Fact]
    public async Task Adquirente_sem_o_pagamento_nao_publica_resultado_e_loga_warning_com_o_PaymentId()
    {
        var logs = new CapturingLoggerProvider();
        await using var host = fixture.Api.WithWebHostBuilder(b => b.ConfigureLogging(l => l.AddProvider(logs)));
        var paymentId = Guid.CreateVersion7();

        await HandleAsync(host.Services, paymentId);

        Assert.Empty(await ProcessingOutboxOfAsync(host.Services, paymentId));
        Assert.Contains(logs.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains(paymentId.ToString()));
    }

    private static async Task HandleAsync(IServiceProvider services, Guid paymentId)
    {
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IIntegrationEventHandler<PaymentStatusCheckRequested>>()
            .Handle(new PaymentStatusCheckRequested(Guid.CreateVersion7(), DateTimeOffset.UtcNow, paymentId), CancellationToken.None);
    }

    private static async Task<List<BuildingBlocks.Messaging.Outbox.OutboxMessage>> ProcessingOutboxOfAsync(
        IServiceProvider services, Guid paymentId)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IProcessingDbContext>();
        return await db.OutboxMessages.AsNoTracking().Where(m => m.Key == paymentId.ToString()).ToListAsync();
    }

    private static async Task<Guid> SeedPendingAsync(GatewayFactory factory, DateTimeOffset createdAt)
    {
        // Sem linha na outbox: simula um pagamento cujo resultado se perdeu e ficou preso em Pending.
        var payment = Payment.Create($"loja-{Guid.NewGuid():N}", 15990, "BRL", createdAt);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
        db.Payments.Add(payment);
        await db.SaveChangesAsync();
        return payment.Id;
    }
}
