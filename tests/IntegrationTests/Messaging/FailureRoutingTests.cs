using System.Collections.Concurrent;
using System.Text;
using BuildingBlocks.Messaging;
using BuildingBlocks.Messaging.Consumer;
using Confluent.Kafka;
using IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace IntegrationTests.Messaging;

[Collection(IntegrationCollection.Name)]
public sealed class FailureRoutingTests(IntegrationFixture fixture)
{
    private static readonly TimeSpan FirstDelay = TimeSpan.FromSeconds(40);

    // RTY-01, RTY-08
    [Fact]
    public async Task Falha_do_handler_publica_a_mensagem_original_em_retry_1_com_os_headers_e_confirma_o_offset()
    {
        var (module, topic) = await CreateTopicsAsync();
        var evt = new MessagingTestEvent(Guid.CreateVersion7(), DateTimeOffset.UtcNow, "falha sempre");
        var original = TestMessages.From(evt, topic);
        await fixture.ProduceAsync(topic, original);
        var probe = new RoutingProbe();
        using var host = BuildHost(module, topic, probe);

        var before = DateTimeOffset.UtcNow;
        await host.StartAsync();
        try
        {
            var retried = fixture.ConsumeFirst(FailureTopics.Retry(module, 1), Poll.DefaultTimeout);
            var after = DateTimeOffset.UtcNow;
            var committed = await Poll.UntilAsync(() => fixture.CommittedOffsetAsync(module, topic), o => o is not null, "offset original confirmado");

            Assert.Equal(1, committed);
            Assert.Equal(original.Key, retried.Message.Key);
            Assert.Equal(original.Value, retried.Message.Value);
            Assert.Equal(evt.EventId.ToString(), TestMessages.Header(retried.Message, "event-id"));
            Assert.Equal(nameof(MessagingTestEvent), TestMessages.Header(retried.Message, "event-type"));
            Assert.Equal(topic, TestMessages.Header(retried.Message, "original-topic"));
            Assert.Equal("1", TestMessages.Header(retried.Message, "attempt"));
            Assert.Contains("falha simulada do handler", TestMessages.Header(retried.Message, "error"));
            var notBefore = DateTimeOffset.FromUnixTimeMilliseconds(long.Parse(TestMessages.Header(retried.Message, "not-before")!));
            Assert.InRange(notBefore, before + FirstDelay - TimeSpan.FromSeconds(1), after + FirstDelay);
        }
        finally
        {
            await host.StopAsync();
        }
    }

    // RTY-06
    [Fact]
    public async Task Mensagem_seguinte_da_particao_e_processada_sem_esperar_o_retry_da_que_falhou()
    {
        var (module, topic) = await CreateTopicsAsync();
        var failing = new MessagingTestEvent(Guid.CreateVersion7(), DateTimeOffset.UtcNow, "falha sempre");
        var next = new MessagingTestEvent(Guid.CreateVersion7(), DateTimeOffset.UtcNow, "ok");
        await fixture.ProduceAsync(topic, TestMessages.From(failing, topic));
        await fixture.ProduceAsync(topic, TestMessages.From(next, topic));
        var probe = new RoutingProbe();
        using var host = BuildHost(module, topic, probe);

        await host.StartAsync();
        try
        {
            await Poll.UntilAsync(() => Task.FromResult(probe.Succeeded.Contains(next.EventId)), ok => ok, "mensagem seguinte processada");
            var committed = await Poll.UntilAsync(() => fixture.CommittedOffsetAsync(module, topic), o => o == 2, "as duas mensagens confirmadas");

            Assert.Equal(2, committed);
            Assert.Equal(1, probe.Calls.Count(id => id == failing.EventId));   // a que falhou ainda espera o retry (40 s)
        }
        finally
        {
            await host.StopAsync();
        }
    }

    // INB-04
    [Theory]
    [InlineData(null)]
    [InlineData("nao-e-um-guid")]
    public async Task Mensagem_sem_event_id_valido_vai_direto_para_a_DLQ_sem_chamar_o_handler(string? eventId)
    {
        var (module, topic) = await CreateTopicsAsync();
        var evt = new MessagingTestEvent(Guid.CreateVersion7(), DateTimeOffset.UtcNow, "ok");
        var message = TestMessages.From(evt, topic);
        message.Headers.Remove("event-id");
        if (eventId is not null)
            message.Headers.Add("event-id", Encoding.UTF8.GetBytes(eventId));
        await fixture.ProduceAsync(topic, message);
        var probe = new RoutingProbe();
        using var host = BuildHost(module, topic, probe);

        await host.StartAsync();
        try
        {
            var dead = fixture.ConsumeFirst(FailureTopics.DeadLetter(module), Poll.DefaultTimeout);
            var committed = await Poll.UntilAsync(() => fixture.CommittedOffsetAsync(module, topic), o => o is not null, "offset original confirmado");

            Assert.Equal(1, committed);
            Assert.Empty(probe.Calls);
            Assert.Equal(message.Key, dead.Message.Key);
            Assert.Equal(message.Value, dead.Message.Value);
            Assert.Equal(topic, TestMessages.Header(dead.Message, "original-topic"));
            Assert.Contains("event-id", TestMessages.Header(dead.Message, "error"));
            Assert.NotNull(TestMessages.Header(dead.Message, "failed-at"));
            Assert.True(Guid.TryParse(TestMessages.Header(dead.Message, "dead-letter-id"), out _));
        }
        finally
        {
            await host.StopAsync();
        }
    }

    // RTY-07
    [Fact]
    public async Task Roteamento_para_retry_loga_topico_de_origem_event_id_tentativa_e_erro()
    {
        var (module, topic) = await CreateTopicsAsync();
        var evt = new MessagingTestEvent(Guid.CreateVersion7(), DateTimeOffset.UtcNow, "falha sempre");
        await fixture.ProduceAsync(topic, TestMessages.From(evt, topic));
        var logs = new CapturingLoggerProvider();
        using var host = BuildHost(module, topic, new RoutingProbe(), logs);

        await host.StartAsync();
        try
        {
            var entry = await Poll.UntilAsync(
                () => Task.FromResult(logs.Entries.FirstOrDefault(e => e.Message.Contains(evt.EventId.ToString()))),
                e => e.Message is not null,
                "log do roteamento");

            Assert.Equal(LogLevel.Warning, entry.Level);
            Assert.Contains(topic, entry.Message);
            Assert.Contains(FailureTopics.Retry(module, 1), entry.Message);
            Assert.Contains("tentativa 1", entry.Message);
            Assert.Contains("falha simulada do handler", entry.Message);
        }
        finally
        {
            await host.StopAsync();
        }
    }

    private async Task<(string Module, string Topic)> CreateTopicsAsync()
    {
        var module = $"test-routing-{Guid.NewGuid():N}";
        var topic = $"{module}.events";
        await fixture.CreateTopicAsync(topic);
        await fixture.CreateFailureTopicsAsync(module);
        return (module, topic);
    }

    private IHost BuildHost(string module, string topic, RoutingProbe probe, CapturingLoggerProvider? logs = null)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Kafka:BootstrapServers"] = fixture.KafkaBootstrapServers,
            ["Messaging:Retry:Delays:0"] = FirstDelay.ToString(),
            ["Messaging:Retry:Delays:1"] = "00:01:00",
            ["Messaging:Retry:Delays:2"] = "00:01:00",
        });
        if (logs is not null)
            builder.Logging.AddProvider(logs);
        builder.Services.AddSingleton(probe);
        builder.Services.AddDbContext<TestConsumerDbContext>(o => o
            .UseNpgsql(fixture.ConnectionString(TestConsumerDbContext.DatabaseName))
            .UseSnakeCaseNamingConvention());
        builder.Services.AddKafkaMessaging(builder.Configuration);
        builder.Services.AddKafkaConsumer<TestConsumerDbContext>(module, topic);
        builder.Services.AddIntegrationEventHandler<MessagingTestEvent, RoutingHandler>();
        var host = builder.Build();

        using var scope = host.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<TestConsumerDbContext>().Database.EnsureCreated();
        return host;
    }

    public sealed class RoutingProbe
    {
        public ConcurrentQueue<Guid> Calls { get; } = new();

        public ConcurrentBag<Guid> Succeeded { get; } = [];
    }

    /// <summary>Falha sempre para eventos cujo texto começa com "falha"; os demais passam.</summary>
    private sealed class RoutingHandler(RoutingProbe probe) : IIntegrationEventHandler<MessagingTestEvent>
    {
        public Task Handle(MessagingTestEvent evt, CancellationToken ct)
        {
            probe.Calls.Enqueue(evt.EventId);
            if (evt.Text.StartsWith("falha", StringComparison.Ordinal))
                throw new InvalidOperationException("falha simulada do handler");
            probe.Succeeded.Add(evt.EventId);
            return Task.CompletedTask;
        }
    }
}
