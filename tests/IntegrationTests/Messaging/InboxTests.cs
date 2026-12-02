using BuildingBlocks.Messaging;
using BuildingBlocks.Messaging.Consumer;
using BuildingBlocks.Messaging.Inbox;
using Confluent.Kafka;
using IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Payments.Application;
using Payments.Contracts;
using Payments.Domain;
using Payments.Infrastructure.Persistence;
using Payments.Module;
using Processing.Application;
using Processing.Application.Acquirer;
using Processing.Contracts;
using Processing.Infrastructure.Persistence;
using Processing.Module;

namespace IntegrationTests.Messaging;

[Collection(IntegrationCollection.Name)]
public sealed class InboxTests(IntegrationFixture fixture)
{
    // INB-01, INB-02
    [Fact]
    public async Task Mesmo_event_id_entregue_duas_vezes_executa_o_handler_uma_vez_e_o_offset_avanca()
    {
        var module = $"test-inbox-{Guid.NewGuid():N}";
        var topic = $"{module}.events";
        await fixture.CreateTopicAsync(topic);
        var evt = new MessagingTestEvent(Guid.CreateVersion7(), DateTimeOffset.UtcNow, "inbox");
        await fixture.ProduceAsync(topic, TestMessages.From(evt, topic));
        await fixture.ProduceAsync(topic, TestMessages.From(evt, topic));
        var probe = new EffectProbe();
        using var host = await BuildHostAsync(module, topic, probe);

        await host.StartAsync();
        try
        {
            var committed = await Poll.UntilAsync(() => fixture.CommittedOffsetAsync(module, topic), o => o == 2, "as duas entregas confirmadas");

            Assert.Equal(2, committed);
            Assert.Equal(1, probe.Calls);
            Assert.Single(await EffectsAsync(host, evt.EventId));
            var inbox = Assert.Single(await InboxAsync(host, evt.EventId));
            Assert.Equal(nameof(MessagingTestEvent), inbox.EventType);
        }
        finally
        {
            await host.StopAsync();
        }
    }

    // INB-03
    [Fact]
    public async Task Handler_que_falha_nao_grava_o_event_id_na_inbox_nem_os_efeitos_do_handler()
    {
        var module = $"test-inbox-{Guid.NewGuid():N}";
        var probe = new EffectProbe { FailAfterSave = true };
        using var host = await BuildHostAsync(module, $"{module}.events", probe);
        var evt = new MessagingTestEvent(Guid.CreateVersion7(), DateTimeOffset.UtcNow, "falha");
        var processor = ActivatorUtilities.CreateInstance<MessageProcessor<TestConsumerDbContext>>(host.Services);

        await using (var scope = host.Services.CreateAsyncScope())
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => processor.ProcessAsync(
                new ConsumeResult<string, string> { Topic = "t", Message = TestMessages.From(evt, "t") },
                scope.ServiceProvider,
                CancellationToken.None));
        }

        Assert.Equal(1, probe.Calls);   // o handler rodou e gravou antes de lançar
        Assert.Empty(await EffectsAsync(host, evt.EventId));
        Assert.Empty(await InboxAsync(host, evt.EventId));
    }

    // INB-05 (Processing: PaymentRequested)
    [Fact]
    public async Task Processing_aplica_a_inbox_e_PaymentRequested_repetido_gera_uma_unica_tentativa()
    {
        var payment = Payment.Create("loja-inbox", 15990, "BRL", DateTimeOffset.UtcNow);
        await using (var scope = fixture.Gateway.Services.CreateAsyncScope())
        {
            var payments = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
            payments.Payments.Add(payment);
            await payments.SaveChangesAsync();
        }

        var evt = new PaymentRequested(Guid.CreateVersion7(), DateTimeOffset.UtcNow, payment.Id, "loja-inbox", 15990, "BRL", "tok_approved");
        await fixture.PublishEventAsync(evt, PaymentsTopics.PaymentRequested, payment.Id.ToString());
        var second = await fixture.PublishEventAsync(evt, PaymentsTopics.PaymentRequested, payment.Id.ToString());

        await Poll.UntilAsync(
            () => fixture.CommittedOffsetAsync(ProcessingModule.ConsumerGroup, PaymentsTopics.PaymentRequested, second.Partition.Value),
            o => o > second.Offset.Value,
            "segunda entrega confirmada pelo grupo processing");

        await using var check = fixture.Gateway.Services.CreateAsyncScope();
        var db = check.ServiceProvider.GetRequiredService<ProcessingDbContext>();
        Assert.Single(await db.Attempts.AsNoTracking().Where(a => a.PaymentId == payment.Id).ToListAsync());
        Assert.Single(fixture.Gateway.Acquirer.Calls, c => c.PaymentId == payment.Id);
        var inbox = Assert.Single(await db.Set<InboxMessage>().AsNoTracking().Where(m => m.Id == evt.EventId).ToListAsync());
        Assert.Equal(nameof(PaymentRequested), inbox.EventType);
    }

    // INB-05 (Processing: PaymentStatusCheckRequested)
    [Fact]
    public async Task Processing_aplica_a_inbox_e_PaymentStatusCheckRequested_repetido_publica_um_unico_resultado()
    {
        var payment = Payment.Create("loja-inbox", 15990, "BRL", DateTimeOffset.UtcNow);
        await using (var scope = fixture.Gateway.Services.CreateAsyncScope())
        {
            var payments = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
            payments.Payments.Add(payment);
            await payments.SaveChangesAsync();
        }
        fixture.Gateway.Acquirer.Authorizations[payment.Id] = AcquirerResult.Approval("acq_inbox_stk");

        var evt = new PaymentStatusCheckRequested(Guid.CreateVersion7(), DateTimeOffset.UtcNow, payment.Id);
        var second = await PublishTwiceAsync(evt, PaymentsTopics.PaymentStatusCheckRequested, payment.Id);

        await Poll.UntilAsync(
            () => fixture.CommittedOffsetAsync(ProcessingModule.ConsumerGroup, PaymentsTopics.PaymentStatusCheckRequested, second.Partition.Value),
            o => o > second.Offset.Value,
            "segunda entrega confirmada pelo grupo processing");

        await using var check = fixture.Gateway.Services.CreateAsyncScope();
        var db = check.ServiceProvider.GetRequiredService<ProcessingDbContext>();
        var result = Assert.Single(await db.OutboxMessages.AsNoTracking().Where(m => m.Key == payment.Id.ToString()).ToListAsync());
        Assert.Equal(ProcessingTopics.PaymentAuthorized, result.Topic);
        var inbox = Assert.Single(await db.Set<InboxMessage>().AsNoTracking().Where(m => m.Id == evt.EventId).ToListAsync());
        Assert.Equal(nameof(PaymentStatusCheckRequested), inbox.EventType);
    }

    // INB-05 (Payments: PaymentAuthorized, PaymentDeclined)
    [Theory]
    [InlineData(nameof(PaymentAuthorized))]
    [InlineData(nameof(PaymentDeclined))]
    public async Task Payments_aplica_a_inbox_aos_resultados_consumidos(string eventType)
    {
        var payment = Payment.Create("loja-inbox", 15990, "BRL", DateTimeOffset.UtcNow);
        await using (var scope = fixture.Gateway.Services.CreateAsyncScope())
        {
            var payments = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
            payments.Payments.Add(payment);
            await payments.SaveChangesAsync();
        }

        var eventId = Guid.CreateVersion7();
        var (topic, second) = eventType == nameof(PaymentAuthorized)
            ? (ProcessingTopics.PaymentAuthorized, await PublishTwiceAsync(
                new PaymentAuthorized(eventId, DateTimeOffset.UtcNow, payment.Id, "acq_inbox"), ProcessingTopics.PaymentAuthorized, payment.Id))
            : (ProcessingTopics.PaymentDeclined, await PublishTwiceAsync(
                new PaymentDeclined(eventId, DateTimeOffset.UtcNow, payment.Id, "insufficient_funds"), ProcessingTopics.PaymentDeclined, payment.Id));

        await Poll.UntilAsync(
            () => fixture.CommittedOffsetAsync(PaymentsModule.ConsumerGroup, topic, second.Partition.Value),
            o => o > second.Offset.Value,
            "segunda entrega confirmada pelo grupo payments");

        await using var check = fixture.Gateway.Services.CreateAsyncScope();
        var db = check.ServiceProvider.GetRequiredService<PaymentsDbContext>();
        var inbox = Assert.Single(await db.Set<InboxMessage>().AsNoTracking().Where(m => m.Id == eventId).ToListAsync());
        Assert.Equal(eventType, inbox.EventType);
    }

    private async Task<DeliveryResult<string, string>> PublishTwiceAsync<T>(T evt, string topic, Guid paymentId)
        where T : BuildingBlocks.Abstractions.IIntegrationEvent
    {
        await fixture.PublishEventAsync(evt, topic, paymentId.ToString());
        return await fixture.PublishEventAsync(evt, topic, paymentId.ToString());
    }

    private async Task<IHost> BuildHostAsync(string module, string topic, EffectProbe probe)
    {
        await fixture.CreateFailureTopicsAsync(module);
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Kafka:BootstrapServers"] = fixture.KafkaBootstrapServers,
        });
        builder.Services.AddSingleton(probe);
        builder.Services.AddDbContext<TestConsumerDbContext>(o => o
            .UseNpgsql(fixture.ConnectionString(TestConsumerDbContext.DatabaseName))
            .UseSnakeCaseNamingConvention());
        builder.Services.AddKafkaMessaging(builder.Configuration);
        builder.Services.AddKafkaConsumer<TestConsumerDbContext>(module, topic);
        builder.Services.AddIntegrationEventHandler<MessagingTestEvent, EffectHandler>();
        var host = builder.Build();

        await using var scope = host.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<TestConsumerDbContext>().Database.EnsureCreatedAsync();
        return host;
    }

    private static async Task<List<TestEffect>> EffectsAsync(IHost host, Guid eventId)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TestConsumerDbContext>();
        return await db.Set<TestEffect>().AsNoTracking().Where(e => e.EventId == eventId).ToListAsync();
    }

    private static async Task<List<InboxMessage>> InboxAsync(IHost host, Guid eventId)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TestConsumerDbContext>();
        return await db.Set<InboxMessage>().AsNoTracking().Where(m => m.Id == eventId).ToListAsync();
    }

    public sealed class EffectProbe
    {
        private int _calls;

        public int Calls => _calls;

        public bool FailAfterSave { get; init; }

        public void Hit() => Interlocked.Increment(ref _calls);
    }

    /// <summary>Grava um <see cref="TestEffect"/> e, se pedido, lança depois do SaveChanges (efeito já enviado ao banco).</summary>
    private sealed class EffectHandler(TestConsumerDbContext db, EffectProbe probe) : IIntegrationEventHandler<MessagingTestEvent>
    {
        public async Task Handle(MessagingTestEvent evt, CancellationToken ct)
        {
            probe.Hit();
            db.Set<TestEffect>().Add(new TestEffect { Id = Guid.NewGuid(), EventId = evt.EventId });
            await db.SaveChangesAsync(ct);
            if (probe.FailAfterSave)
                throw new InvalidOperationException("falha simulada depois do SaveChanges");
        }
    }
}
