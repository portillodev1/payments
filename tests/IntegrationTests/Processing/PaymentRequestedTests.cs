using System.Text.Json;
using BuildingBlocks.Messaging;
using BuildingBlocks.Messaging.Consumer;
using BuildingBlocks.Messaging.Outbox;
using IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Payments.Application;
using Payments.Contracts;
using Payments.Domain;
using Processing.Application;
using Processing.Contracts;
using Processing.Domain;

namespace IntegrationTests.Processing;

[Collection(IntegrationCollection.Name)]
public sealed class PaymentRequestedTests(IntegrationFixture fixture)
{
    // PRC-01, PRC-02
    [Fact]
    public async Task Pedido_aprovado_grava_tentativa_Approved_e_PaymentAuthorized_na_outbox()
    {
        var evt = await PublishRequestedAsync("tok_approved");

        var outbox = await WaitOutboxAsync(evt.PaymentId);

        Assert.Contains((evt.PaymentId, 15990L, "tok_approved"), fixture.Gateway.Acquirer.Calls);
        Assert.Equal("processing.payment-authorized.v1", outbox.Topic);
        Assert.Equal(evt.PaymentId.ToString(), outbox.Key);
        Assert.Equal(nameof(PaymentAuthorized), outbox.Type);
        var result = JsonSerializer.Deserialize<PaymentAuthorized>(outbox.Payload, IntegrationEventJson.Options)!;
        Assert.Equal(evt.PaymentId, result.PaymentId);
        Assert.Equal(FakeAcquirerClient.TransactionIdFor(evt.PaymentId), result.AcquirerTransactionId);

        var attempt = Assert.Single(await AttemptsAsync(evt.PaymentId));
        Assert.Equal(AttemptStatus.Approved, attempt.Status);
        Assert.Equal(FakeAcquirerClient.TransactionIdFor(evt.PaymentId), attempt.AcquirerTransactionId);
        Assert.NotNull(attempt.CompletedAt);
    }

    // PRC-01, PRC-03
    [Fact]
    public async Task Pedido_recusado_grava_tentativa_Declined_e_PaymentDeclined_com_o_motivo()
    {
        var evt = await PublishRequestedAsync("tok_declined");

        var outbox = await WaitOutboxAsync(evt.PaymentId);

        Assert.Contains((evt.PaymentId, 15990L, "tok_declined"), fixture.Gateway.Acquirer.Calls);
        Assert.Equal("processing.payment-declined.v1", outbox.Topic);
        Assert.Equal(evt.PaymentId.ToString(), outbox.Key);
        Assert.Equal(nameof(PaymentDeclined), outbox.Type);
        var result = JsonSerializer.Deserialize<PaymentDeclined>(outbox.Payload, IntegrationEventJson.Options)!;
        Assert.Equal(evt.PaymentId, result.PaymentId);
        Assert.Equal("insufficient_funds", result.Reason);

        var attempt = Assert.Single(await AttemptsAsync(evt.PaymentId));
        Assert.Equal(AttemptStatus.Declined, attempt.Status);
        Assert.Equal("insufficient_funds", attempt.DeclineReason);
        Assert.NotNull(attempt.CompletedAt);
    }

    // PRC-04: chamado direto, pois pelo Kafka a mensagem seria reprocessada para sempre e travaria a partição.
    [Fact]
    public async Task Falha_tecnica_do_adquirente_lanca_excecao_sem_gravar_tentativa_nem_evento()
    {
        var evt = Requested(Guid.CreateVersion7(), "tok_error");
        await using var scope = fixture.Gateway.Services.CreateAsyncScope();
        var handler = scope.ServiceProvider.GetRequiredService<IIntegrationEventHandler<PaymentRequested>>();

        await Assert.ThrowsAsync<HttpRequestException>(() => handler.Handle(evt, CancellationToken.None));

        Assert.Contains((evt.PaymentId, 15990L, "tok_error"), fixture.Gateway.Acquirer.Calls);
        Assert.Empty(await AttemptsAsync(evt.PaymentId));
        Assert.Null(await FindOutboxAsync(evt.PaymentId));
    }

    private static PaymentRequested Requested(Guid paymentId, string cardToken) =>
        new(Guid.CreateVersion7(), DateTimeOffset.UtcNow, paymentId, "loja-123", 15990, "BRL", cardToken);

    /// <summary>
    /// Semeia o pagamento Pending no Payments (sem outbox) antes de publicar o pedido: o resultado que o Processing
    /// publica precisa achar o pagamento, senão o consumer payments reprocessa para sempre.
    /// </summary>
    private async Task<PaymentRequested> PublishRequestedAsync(string cardToken)
    {
        var payment = Payment.Create("loja-123", 15990, "BRL", DateTimeOffset.UtcNow);
        await using (var scope = fixture.Gateway.Services.CreateAsyncScope())
        {
            var payments = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
            payments.Payments.Add(payment);
            await payments.SaveChangesAsync();
        }

        var evt = Requested(payment.Id, cardToken);
        await fixture.PublishEventAsync(evt, PaymentsTopics.PaymentRequested, payment.Id.ToString());
        return evt;
    }

    private async Task<OutboxMessage> WaitOutboxAsync(Guid paymentId) =>
        (await Poll.UntilAsync(() => FindOutboxAsync(paymentId), m => m is not null, "evento de resultado na outbox do processing"))!;

    private async Task<OutboxMessage?> FindOutboxAsync(Guid paymentId)
    {
        await using var scope = fixture.Gateway.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IProcessingDbContext>();
        return await db.OutboxMessages.AsNoTracking().SingleOrDefaultAsync(m => m.Key == paymentId.ToString());
    }

    private async Task<List<PaymentAttempt>> AttemptsAsync(Guid paymentId)
    {
        await using var scope = fixture.Gateway.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IProcessingDbContext>();
        return await db.Attempts.AsNoTracking().Where(a => a.PaymentId == paymentId).ToListAsync();
    }
}
