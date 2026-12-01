using System.Text;
using System.Text.Json;
using BuildingBlocks.Messaging;
using BuildingBlocks.Messaging.Outbox;
using Confluent.Kafka;
using IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace IntegrationTests.Messaging;

[Collection(IntegrationCollection.Name)]
public sealed class OutboxPublisherTests(IntegrationFixture fixture)
{
    [Fact]
    public async Task Linha_pendente_da_outbox_e_publicada_com_chave_valor_e_headers_e_marcada_como_processada()
    {
        var topic = $"test.outbox.{Guid.NewGuid():N}";
        await fixture.CreateTopicAsync(topic);
        using var host = BuildHost(fixture.KafkaBootstrapServers);
        var evt = new MessagingTestEvent(Guid.CreateVersion7(), DateTimeOffset.UtcNow, "olá");
        var key = Guid.CreateVersion7().ToString();
        await InsertAsync(host, OutboxMessage.From(evt, topic, key));

        await host.StartAsync();
        try
        {
            var consumed = fixture.ConsumeFirst(topic, Poll.DefaultTimeout);
            var row = await Poll.UntilAsync(() => FindAsync(host, evt.EventId), r => r!.ProcessedAt is not null, "processed_at preenchido");

            Assert.Equal(key, consumed.Message.Key);
            Assert.Equal(row!.Payload, consumed.Message.Value);
            Assert.Equal(evt, JsonSerializer.Deserialize<MessagingTestEvent>(consumed.Message.Value, IntegrationEventJson.Options));
            Assert.Equal(evt.EventId.ToString(), Header(consumed.Message, "event-id"));
            Assert.Equal(nameof(MessagingTestEvent), Header(consumed.Message, "event-type"));
            Assert.NotNull(row.ProcessedAt);
        }
        finally
        {
            await host.StopAsync();
        }
    }

    [Fact]
    public async Task Com_Kafka_inacessivel_a_linha_continua_sem_processed_at()
    {
        // Porta sem broker + timeout curto de entrega: o ProduceAsync falha de verdade.
        using var host = BuildHost("127.0.0.1:1", messageTimeoutMs: 2000);
        var evt = new MessagingTestEvent(Guid.CreateVersion7(), DateTimeOffset.UtcNow, "sem kafka");
        await InsertAsync(host, OutboxMessage.From(evt, "test.outbox.unreachable", evt.EventId.ToString()));
        var publisher = ActivatorUtilities.CreateInstance<OutboxPublisher<TestOutboxDbContext>>(host.Services, TestOutboxDbContext.Schema);

        try
        {
            await Assert.ThrowsAnyAsync<KafkaException>(() => publisher.PublishPendingAsync(CancellationToken.None));

            var row = await FindAsync(host, evt.EventId);
            Assert.NotNull(row);
            Assert.Null(row.ProcessedAt);
        }
        finally
        {
            // A linha aponta para um tópico inexistente; não pode ficar pendente para os outros testes.
            await DeleteAsync(host, evt.EventId);
        }
    }

    private IHost BuildHost(string bootstrapServers, int? messageTimeoutMs = null)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Kafka:BootstrapServers"] = bootstrapServers,
            ["Kafka:MessageTimeoutMs"] = messageTimeoutMs?.ToString(),
        });
        builder.Services.AddKafkaMessaging(builder.Configuration);
        builder.Services.AddDbContext<TestOutboxDbContext>(o => o
            .UseNpgsql(fixture.ConnectionString("messaging_tests"))
            .UseSnakeCaseNamingConvention());
        builder.Services.AddOutboxPublisher<TestOutboxDbContext>(TestOutboxDbContext.Schema);
        return builder.Build();
    }

    private static async Task InsertAsync(IHost host, OutboxMessage message)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TestOutboxDbContext>();
        await db.Database.EnsureCreatedAsync();
        db.Set<OutboxMessage>().Add(message);
        await db.SaveChangesAsync();
    }

    private static async Task<OutboxMessage?> FindAsync(IHost host, Guid id)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TestOutboxDbContext>();
        return await db.Set<OutboxMessage>().AsNoTracking().SingleOrDefaultAsync(m => m.Id == id);
    }

    private static async Task DeleteAsync(IHost host, Guid id)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TestOutboxDbContext>();
        await db.Set<OutboxMessage>().Where(m => m.Id == id).ExecuteDeleteAsync();
    }

    private static string Header(Message<string, string> message, string name) =>
        Encoding.UTF8.GetString(message.Headers.GetLastBytes(name));
}
