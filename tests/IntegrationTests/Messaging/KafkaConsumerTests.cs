using System.Collections.Concurrent;
using System.Text;
using BuildingBlocks.Messaging;
using BuildingBlocks.Messaging.Consumer;
using BuildingBlocks.Messaging.Outbox;
using Confluent.Kafka;
using IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace IntegrationTests.Messaging;

[Collection(IntegrationCollection.Name)]
public sealed class KafkaConsumerTests(IntegrationFixture fixture)
{
    [Fact]
    public async Task Mensagem_chega_desserializada_ao_handler_e_o_offset_so_e_confirmado_depois_que_ele_termina()
    {
        var (topic, group, evt) = await PublishAsync();
        var probe = new HandlerProbe();
        using var host = BuildHost(topic, group, probe);

        await host.StartAsync();
        try
        {
            await Poll.UntilAsync(() => Task.FromResult(probe.Received.Count), c => c == 1, "handler recebe o evento");
            Assert.Equal(evt, Assert.Single(probe.Received));
            Assert.Null(await fixture.CommittedOffsetAsync(group, topic));   // handler ainda não terminou

            probe.Release.SetResult();

            var committed = await Poll.UntilAsync(() => fixture.CommittedOffsetAsync(group, topic), o => o is not null, "offset confirmado");
            Assert.Equal(1, committed);
        }
        finally
        {
            probe.Release.TrySetResult();
            await host.StopAsync();
        }
    }

    [Fact]
    public async Task Handler_que_falha_recebe_a_mesma_mensagem_de_novo_e_o_offset_so_avanca_depois_do_sucesso()
    {
        var (topic, group, evt) = await PublishAsync();
        var probe = new HandlerProbe { FailuresRemaining = 1 };
        using var host = BuildHost(topic, group, probe);

        await host.StartAsync();
        try
        {
            await Poll.UntilAsync(() => Task.FromResult(probe.Received.Count), c => c == 2, "segunda entrega da mesma mensagem");
            Assert.All(probe.Received, received => Assert.Equal(evt, received));
            Assert.Null(await fixture.CommittedOffsetAsync(group, topic));   // a falha não confirmou nada

            probe.Release.SetResult();

            var committed = await Poll.UntilAsync(() => fixture.CommittedOffsetAsync(group, topic), o => o is not null, "offset confirmado");
            Assert.Equal(1, committed);
            Assert.Equal(2, probe.Received.Count);
        }
        finally
        {
            probe.Release.TrySetResult();
            await host.StopAsync();
        }
    }

    private async Task<(string Topic, string Group, MessagingTestEvent Event)> PublishAsync()
    {
        var topic = $"test.consumer.{Guid.NewGuid():N}";
        await fixture.CreateTopicAsync(topic);
        var evt = new MessagingTestEvent(Guid.CreateVersion7(), DateTimeOffset.UtcNow, "consumir");
        var outbox = OutboxMessage.From(evt, topic, evt.EventId.ToString());
        await fixture.ProduceAsync(topic, new Message<string, string>
        {
            Key = outbox.Key,
            Value = outbox.Payload,
            Headers = new Headers
            {
                { "event-id", Encoding.UTF8.GetBytes(outbox.Id.ToString()) },
                { "event-type", Encoding.UTF8.GetBytes(outbox.Type) },
            },
        });
        return (topic, $"test-group-{Guid.NewGuid():N}", evt);
    }

    private IHost BuildHost(string topic, string group, HandlerProbe probe)
    {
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
        builder.Services.AddKafkaConsumer<TestConsumerDbContext>(group, topic);
        builder.Services.AddIntegrationEventHandler<MessagingTestEvent, RecordingHandler>();
        var host = builder.Build();

        using var scope = host.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<TestConsumerDbContext>().Database.EnsureCreated();
        return host;
    }

    public sealed class HandlerProbe
    {
        public ConcurrentQueue<MessagingTestEvent> Received { get; } = new();

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int FailuresRemaining { get; set; }
    }

    private sealed class RecordingHandler(HandlerProbe probe) : IIntegrationEventHandler<MessagingTestEvent>
    {
        public async Task Handle(MessagingTestEvent evt, CancellationToken ct)
        {
            probe.Received.Enqueue(evt);
            if (probe.FailuresRemaining > 0)
            {
                probe.FailuresRemaining--;
                throw new InvalidOperationException("falha simulada do handler");
            }

            await probe.Release.Task.WaitAsync(ct);
        }
    }
}
