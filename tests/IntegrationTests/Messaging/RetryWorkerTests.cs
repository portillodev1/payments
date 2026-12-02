using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using BuildingBlocks.Messaging;
using BuildingBlocks.Messaging.Consumer;
using IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace IntegrationTests.Messaging;

[Collection(IntegrationCollection.Name)]
public sealed class RetryWorkerTests(IntegrationFixture fixture)
{
    private static readonly TimeSpan ShortDelay = TimeSpan.FromSeconds(1);

    // RTY-02, RTY-03
    [Fact]
    public async Task Handler_que_sempre_falha_passa_por_retry_1_2_e_3_e_chega_a_DLQ_com_attempt_4()
    {
        var (module, topic) = await CreateTopicsAsync();
        var evt = new MessagingTestEvent(Guid.CreateVersion7(), DateTimeOffset.UtcNow, "falha sempre");
        var original = TestMessages.From(evt, topic);
        await fixture.ProduceAsync(topic, original);
        var probe = new RetryProbe();
        using var host = BuildHost(module, topic, probe);

        await host.StartAsync();
        try
        {
            var dead = fixture.ConsumeFirst(FailureTopics.DeadLetter(module), TimeSpan.FromSeconds(30));
            var retry2 = fixture.ConsumeFirst(FailureTopics.Retry(module, 2), Poll.DefaultTimeout);
            var retry3 = fixture.ConsumeFirst(FailureTopics.Retry(module, 3), Poll.DefaultTimeout);

            Assert.Equal(4, probe.CallsFor(evt.EventId));   // execução original + 3 retentativas
            Assert.Equal("2", TestMessages.Header(retry2.Message, "attempt"));
            Assert.Equal(topic, TestMessages.Header(retry2.Message, "original-topic"));
            Assert.NotNull(TestMessages.Header(retry2.Message, "not-before"));
            Assert.Equal("3", TestMessages.Header(retry3.Message, "attempt"));
            Assert.Equal(topic, TestMessages.Header(retry3.Message, "original-topic"));
            Assert.NotNull(TestMessages.Header(retry3.Message, "not-before"));

            Assert.Equal("4", TestMessages.Header(dead.Message, "attempt"));
            Assert.Equal(topic, TestMessages.Header(dead.Message, "original-topic"));
            Assert.Contains("falha simulada do handler", TestMessages.Header(dead.Message, "error"));
            Assert.NotNull(TestMessages.Header(dead.Message, "failed-at"));
            Assert.True(Guid.TryParse(TestMessages.Header(dead.Message, "dead-letter-id"), out _));
            Assert.Equal(original.Key, dead.Message.Key);
            Assert.Equal(original.Value, dead.Message.Value);
            Assert.Equal(evt.EventId.ToString(), TestMessages.Header(dead.Message, "event-id"));
            Assert.Equal(nameof(MessagingTestEvent), TestMessages.Header(dead.Message, "event-type"));
        }
        finally
        {
            await host.StopAsync();
        }
    }

    // RTY-02: o not-before de retry.N+1 usa o atraso do nível N+1 (atrasos distintos por nível)
    [Fact]
    public async Task Not_before_de_cada_retry_usa_o_atraso_do_proprio_nivel()
    {
        TimeSpan[] delays = [TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(1200), TimeSpan.FromMilliseconds(2400)];
        var tolerance = TimeSpan.FromMilliseconds(800);   // menor que a diferença entre atrasos vizinhos
        var (module, topic) = await CreateTopicsAsync();
        var evt = new MessagingTestEvent(Guid.CreateVersion7(), DateTimeOffset.UtcNow, "falha sempre");
        await fixture.ProduceAsync(topic, TestMessages.From(evt, topic));
        var probe = new RetryProbe();
        using var host = BuildHost(module, topic, probe, delays);

        await host.StartAsync();
        try
        {
            fixture.ConsumeFirst(FailureTopics.DeadLetter(module), TimeSpan.FromSeconds(30));
            var retry1 = fixture.ConsumeFirst(FailureTopics.Retry(module, 1), Poll.DefaultTimeout);
            var retry2 = fixture.ConsumeFirst(FailureTopics.Retry(module, 2), Poll.DefaultTimeout);
            var retry3 = fixture.ConsumeFirst(FailureTopics.Retry(module, 3), Poll.DefaultTimeout);
            var failedAt = probe.CallTimes.ToArray();   // chamada k falha e publica em retry.k

            Assert.Equal(4, failedAt.Length);
            AssertNotBefore(retry1.Message, failedAt[0] + delays[0], tolerance);
            AssertNotBefore(retry2.Message, failedAt[1] + delays[1], tolerance);
            AssertNotBefore(retry3.Message, failedAt[2] + delays[2], tolerance);
        }
        finally
        {
            await host.StopAsync();
        }
    }

    // RTY-02 (caminho feliz): o retry.1 recupera a mensagem
    [Fact]
    public async Task Handler_que_falha_uma_vez_processa_a_mensagem_a_partir_do_retry_1()
    {
        var (module, topic) = await CreateTopicsAsync();
        var evt = new MessagingTestEvent(Guid.CreateVersion7(), DateTimeOffset.UtcNow, "falha 1");
        await fixture.ProduceAsync(topic, TestMessages.From(evt, topic));
        var probe = new RetryProbe();
        using var host = BuildHost(module, topic, probe);

        await host.StartAsync();
        try
        {
            await Poll.UntilAsync(() => Task.FromResult(probe.Succeeded.Contains(evt.EventId)), ok => ok, "processada pelo retry.1");
            var committed = await Poll.UntilAsync(
                () => fixture.CommittedOffsetAsync($"{module}.retry", FailureTopics.Retry(module, 1)), o => o is not null, "offset do retry.1 confirmado");

            Assert.Equal(1, committed);
            Assert.Equal(2, probe.CallsFor(evt.EventId));
        }
        finally
        {
            await host.StopAsync();
        }
    }

    // RTY-04
    [Fact]
    public async Task Mensagem_de_retry_nao_e_processada_antes_do_not_before()
    {
        var (module, topic) = await CreateTopicsAsync();
        var evt = new MessagingTestEvent(Guid.CreateVersion7(), DateTimeOffset.UtcNow, "ok");
        var message = TestMessages.From(evt, topic);
        var notBefore = DateTimeOffset.UtcNow.AddSeconds(4);
        message.Headers.Add("original-topic", Encoding.UTF8.GetBytes(topic));
        message.Headers.Add("attempt", Encoding.UTF8.GetBytes("1"));
        message.Headers.Add("not-before", Encoding.UTF8.GetBytes(notBefore.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture)));
        await fixture.ProduceAsync(FailureTopics.Retry(module, 1), message);
        var probe = new RetryProbe();
        using var host = BuildHost(module, topic, probe);

        await host.StartAsync();
        try
        {
            await Poll.UntilAsync(() => Task.FromResult(probe.Succeeded.Contains(evt.EventId)), ok => ok, "processada pelo retry.1");

            var calledAt = Assert.Single(probe.CallTimes);
            Assert.True(calledAt >= notBefore, $"handler chamado em {calledAt:O}, antes do not-before {notBefore:O}");
        }
        finally
        {
            await host.StopAsync();
        }
    }

    // Risco do design: a espera do not-before tem de caber no max.poll.interval.ms (300 s)
    [Theory]
    [InlineData("00:05:00", false)]
    [InlineData("00:10:00", false)]
    [InlineData("00:04:59", true)]
    public async Task Opcoes_de_retry_rejeitam_atraso_de_300_segundos_ou_mais(string lastDelay, bool valid)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Messaging:Retry:Delays:0"] = "00:00:05",
            ["Messaging:Retry:Delays:1"] = "00:00:30",
            ["Messaging:Retry:Delays:2"] = lastDelay,
        });
        builder.Services.AddKafkaMessaging(builder.Configuration);
        using var host = builder.Build();

        if (valid)
        {
            Assert.Equal(TimeSpan.Parse(lastDelay, CultureInfo.InvariantCulture), host.Services.GetRequiredService<IOptions<RetryOptions>>().Value.Delays[2]);
            await host.StartAsync();
            await host.StopAsync();
        }
        else
        {
            await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());
        }
    }

    private async Task<(string Module, string Topic)> CreateTopicsAsync()
    {
        var module = $"test-retry-{Guid.NewGuid():N}";
        var topic = $"{module}.events";
        await fixture.CreateTopicAsync(topic);
        await fixture.CreateFailureTopicsAsync(module);
        return (module, topic);
    }

    private static void AssertNotBefore(Confluent.Kafka.Message<string, string> message, DateTimeOffset expected, TimeSpan tolerance)
    {
        var notBefore = DateTimeOffset.FromUnixTimeMilliseconds(
            long.Parse(TestMessages.Header(message, "not-before")!, CultureInfo.InvariantCulture));
        Assert.InRange(notBefore, expected - TimeSpan.FromMilliseconds(1), expected + tolerance);   // header em ms
    }

    private IHost BuildHost(string module, string topic, RetryProbe probe, TimeSpan[]? delays = null)
    {
        delays ??= [ShortDelay, ShortDelay, ShortDelay];
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Kafka:BootstrapServers"] = fixture.KafkaBootstrapServers,
            ["Messaging:Retry:Delays:0"] = delays[0].ToString(),
            ["Messaging:Retry:Delays:1"] = delays[1].ToString(),
            ["Messaging:Retry:Delays:2"] = delays[2].ToString(),
        });
        builder.Services.AddSingleton(probe);
        builder.Services.AddDbContext<TestConsumerDbContext>(o => o
            .UseNpgsql(fixture.ConnectionString(TestConsumerDbContext.DatabaseName))
            .UseSnakeCaseNamingConvention());
        builder.Services.AddKafkaMessaging(builder.Configuration);
        builder.Services.AddKafkaConsumer<TestConsumerDbContext>(module, topic);
        builder.Services.AddIntegrationEventHandler<MessagingTestEvent, RetryHandler>();
        var host = builder.Build();

        using var scope = host.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<TestConsumerDbContext>().Database.EnsureCreated();
        return host;
    }

    public sealed class RetryProbe
    {
        private readonly ConcurrentDictionary<Guid, int> _calls = new();

        public ConcurrentQueue<DateTimeOffset> CallTimes { get; } = new();

        public ConcurrentBag<Guid> Succeeded { get; } = [];

        public int CallsFor(Guid eventId) => _calls.GetValueOrDefault(eventId);

        public int Hit(Guid eventId)
        {
            CallTimes.Enqueue(DateTimeOffset.UtcNow);
            return _calls.AddOrUpdate(eventId, 1, (_, n) => n + 1);
        }
    }

    /// <summary>"falha sempre" falha em toda chamada; "falha N" falha nas N primeiras; o resto passa.</summary>
    private sealed class RetryHandler(RetryProbe probe) : IIntegrationEventHandler<MessagingTestEvent>
    {
        public Task Handle(MessagingTestEvent evt, CancellationToken ct)
        {
            var call = probe.Hit(evt.EventId);
            var fail = evt.Text == "falha sempre"
                || (evt.Text.StartsWith("falha ", StringComparison.Ordinal)
                    && int.TryParse(evt.Text["falha ".Length..], CultureInfo.InvariantCulture, out var failures)
                    && call <= failures);
            if (fail)
                throw new InvalidOperationException("falha simulada do handler");
            probe.Succeeded.Add(evt.EventId);
            return Task.CompletedTask;
        }
    }
}
