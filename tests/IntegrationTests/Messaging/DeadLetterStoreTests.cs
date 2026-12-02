using System.Globalization;
using System.Text;
using BuildingBlocks.Messaging;
using BuildingBlocks.Messaging.Consumer;
using BuildingBlocks.Messaging.DeadLetters;
using Confluent.Kafka;
using IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace IntegrationTests.Messaging;

[Collection(IntegrationCollection.Name)]
public sealed class DeadLetterStoreTests(IntegrationFixture fixture)
{
    // DLQ-03
    [Fact]
    public async Task Mensagem_na_DLQ_vira_uma_linha_Pending_com_todos_os_campos()
    {
        var module = await CreateModuleAsync();
        var (message, deadLetterId, evt, failedAt) = DeadMessage(module);
        await fixture.ProduceAsync(FailureTopics.DeadLetter(module), message);
        using var host = await BuildHostAsync(module);

        await host.StartAsync();
        try
        {
            var row = await Poll.UntilAsync(() => FindAsync(host, deadLetterId), r => r is not null, "linha em dead_letters");

            Assert.Equal(deadLetterId, row!.Id);
            Assert.Equal($"{module}.events", row.OriginalTopic);
            Assert.Equal(message.Key, row.Key);
            Assert.Equal(evt.EventId, row.EventId);
            Assert.Equal(nameof(MessagingTestEvent), row.EventType);
            Assert.Equal(message.Value, row.Payload);
            Assert.Equal("InvalidOperationException: falha simulada", row.Error);
            Assert.Equal(4, row.Attempts);
            Assert.Equal(failedAt, row.FailedAt);
            Assert.Equal(DeadLetterStatus.Pending, row.Status);
            Assert.Null(row.ReprocessedAt);
        }
        finally
        {
            await host.StopAsync();
        }
    }

    // DLQ-03: "uma vez por mensagem da DLQ"
    [Fact]
    public async Task Mesma_mensagem_da_DLQ_entregue_duas_vezes_continua_uma_linha()
    {
        var module = await CreateModuleAsync();
        var (message, deadLetterId, _, _) = DeadMessage(module);
        await fixture.ProduceAsync(FailureTopics.DeadLetter(module), message);
        await fixture.ProduceAsync(FailureTopics.DeadLetter(module), message);
        using var host = await BuildHostAsync(module);

        await host.StartAsync();
        try
        {
            await Poll.UntilAsync(
                () => fixture.CommittedOffsetAsync($"{module}.dlq-store", FailureTopics.DeadLetter(module)), o => o == 2, "as duas entregas confirmadas");

            await using var scope = host.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<TestConsumerDbContext>();
            Assert.Equal(1, await db.Set<DeadLetter>().CountAsync(d => d.Id == deadLetterId));
        }
        finally
        {
            await host.StopAsync();
        }
    }

    // DLQ-03 nos dois módulos (migration AddDeadLetters)
    [Fact]
    public async Task Host_cria_dead_letters_nos_schemas_payments_e_processing()
    {
        _ = fixture.Gateway.Services;   // sobe o Host: migrations aplicadas no startup

        await using var conn = new NpgsqlConnection(fixture.ConnectionString("gateway"));
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            "SELECT table_schema || '.' || table_name FROM information_schema.tables WHERE table_name = 'dead_letters'", conn);
        var tables = new List<string>();
        await using (var reader = await cmd.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
                tables.Add(reader.GetString(0));
        }

        Assert.Contains("payments.dead_letters", tables);
        Assert.Contains("processing.dead_letters", tables);
    }

    private async Task<string> CreateModuleAsync()
    {
        var module = $"test-dlq-{Guid.NewGuid():N}";
        await fixture.CreateTopicAsync($"{module}.events");
        await fixture.CreateFailureTopicsAsync(module);
        return module;
    }

    /// <summary>Mensagem como o FailureRouter publicaria na DLQ depois da 4ª execução.</summary>
    private static (Message<string, string> Message, Guid DeadLetterId, MessagingTestEvent Event, DateTimeOffset FailedAt) DeadMessage(string module)
    {
        var evt = new MessagingTestEvent(Guid.CreateVersion7(), DateTimeOffset.UtcNow, "morta");
        var message = TestMessages.From(evt, $"{module}.events");
        var deadLetterId = Guid.CreateVersion7();
        var failedAt = DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        message.Headers.Add("original-topic", Encoding.UTF8.GetBytes($"{module}.events"));
        message.Headers.Add("attempt", Encoding.UTF8.GetBytes("4"));
        message.Headers.Add("error", Encoding.UTF8.GetBytes("InvalidOperationException: falha simulada"));
        message.Headers.Add("failed-at", Encoding.UTF8.GetBytes(failedAt.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture)));
        message.Headers.Add("dead-letter-id", Encoding.UTF8.GetBytes(deadLetterId.ToString()));
        return (message, deadLetterId, evt, failedAt);
    }

    private async Task<IHost> BuildHostAsync(string module)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Kafka:BootstrapServers"] = fixture.KafkaBootstrapServers,
        });
        builder.Services.AddDbContext<TestConsumerDbContext>(o => o
            .UseNpgsql(fixture.ConnectionString(TestConsumerDbContext.DatabaseName))
            .UseSnakeCaseNamingConvention());
        builder.Services.AddKafkaMessaging(builder.Configuration);
        builder.Services.AddKafkaConsumer<TestConsumerDbContext>(module, $"{module}.events");
        var host = builder.Build();

        await using var scope = host.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<TestConsumerDbContext>().Database.EnsureCreatedAsync();
        return host;
    }

    private static async Task<DeadLetter?> FindAsync(IHost host, Guid id)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TestConsumerDbContext>();
        return await db.Set<DeadLetter>().AsNoTracking().SingleOrDefaultAsync(d => d.Id == id);
    }
}
