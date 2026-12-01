using BuildingBlocks.Messaging.Consumer;
using IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Payments.Application;
using Payments.Domain;
using Payments.Module;
using Processing.Contracts;

namespace IntegrationTests.Payments;

[Collection(IntegrationCollection.Name)]
public sealed class PaymentResultTests(IntegrationFixture fixture)
{
    [Fact]
    public async Task PaymentAuthorized_consumido_deixa_o_pagamento_Authorized_com_a_transacao()
    {
        var payment = await SeedPendingAsync();

        await fixture.PublishEventAsync(
            new PaymentAuthorized(Guid.CreateVersion7(), DateTimeOffset.UtcNow, payment.Id, "acq_res01"),
            ProcessingTopics.PaymentAuthorized, payment.Id.ToString());

        var stored = await Poll.UntilAsync(() => FindAsync(payment.Id), p => p.Status != PaymentStatus.Pending, "pagamento sair de Pending");
        Assert.Equal(PaymentStatus.Authorized, stored.Status);
        Assert.Equal("acq_res01", stored.AcquirerTransactionId);
    }

    [Fact]
    public async Task PaymentDeclined_consumido_deixa_o_pagamento_Declined_com_o_motivo()
    {
        var payment = await SeedPendingAsync();

        await fixture.PublishEventAsync(
            new PaymentDeclined(Guid.CreateVersion7(), DateTimeOffset.UtcNow, payment.Id, "insufficient_funds"),
            ProcessingTopics.PaymentDeclined, payment.Id.ToString());

        var stored = await Poll.UntilAsync(() => FindAsync(payment.Id), p => p.Status != PaymentStatus.Pending, "pagamento sair de Pending");
        Assert.Equal(PaymentStatus.Declined, stored.Status);
        Assert.Equal("insufficient_funds", stored.DeclineReason);
    }

    [Fact]
    public async Task Mesmo_evento_de_resultado_consumido_duas_vezes_mantem_o_status_e_nao_falha()
    {
        var payment = await SeedPendingAsync();
        var evt = new PaymentAuthorized(Guid.CreateVersion7(), DateTimeOffset.UtcNow, payment.Id, "acq_res03");

        await fixture.PublishEventAsync(evt, ProcessingTopics.PaymentAuthorized, payment.Id.ToString());
        var second = await fixture.PublishEventAsync(evt, ProcessingTopics.PaymentAuthorized, payment.Id.ToString());

        // O grupo só confirma o offset depois que o handler termina sem exceção (MSG-04/05).
        await Poll.UntilAsync(
            () => fixture.CommittedOffsetAsync(PaymentsModule.ConsumerGroup, ProcessingTopics.PaymentAuthorized, second.Partition.Value),
            o => o > second.Offset.Value,
            "segunda entrega confirmada pelo grupo payments");
        var stored = await FindAsync(payment.Id);
        Assert.Equal(PaymentStatus.Authorized, stored.Status);
        Assert.Equal("acq_res03", stored.AcquirerTransactionId);
    }

    [Fact]
    public async Task Resultado_de_pagamento_inexistente_lanca_excecao()
    {
        await using var scope = fixture.Gateway.Services.CreateAsyncScope();
        var handler = scope.ServiceProvider.GetRequiredService<IIntegrationEventHandler<PaymentAuthorized>>();

        await Assert.ThrowsAsync<InvalidOperationException>(() => handler.Handle(
            new PaymentAuthorized(Guid.CreateVersion7(), DateTimeOffset.UtcNow, Guid.CreateVersion7(), "acq_x"),
            CancellationToken.None));
    }

    private async Task<Payment> SeedPendingAsync()
    {
        // Sem linha na outbox: o pagamento não entra no fluxo de processamento, só recebe o evento do teste.
        var payment = Payment.Create($"loja-{Guid.NewGuid():N}", 15990, "BRL", DateTimeOffset.UtcNow);
        await using var scope = fixture.Gateway.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
        db.Payments.Add(payment);
        await db.SaveChangesAsync();
        return payment;
    }

    private async Task<Payment> FindAsync(Guid id)
    {
        await using var scope = fixture.Gateway.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
        return await db.Payments.AsNoTracking().SingleAsync(p => p.Id == id);
    }
}
