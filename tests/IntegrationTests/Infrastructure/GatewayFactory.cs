using BuildingBlocks.Messaging;
using Confluent.Kafka;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Processing.Application.Acquirer;

namespace IntegrationTests.Infrastructure;

/// <summary>
/// Gateway.Host real apontando para os containers do <see cref="IntegrationFixture"/>, com migrations no startup.
/// Com <c>backgroundWorkers=false</c> os outbox publishers e consumers Kafka não sobem: a API fica isolada do fluxo
/// assíncrono (use um banco próprio para isso, senão o publisher de outra instância publica as linhas).
/// O adquirente é sempre o <see cref="FakeAcquirerClient"/>, e o producer passa pelo <see cref="ProducerFaults"/>.
/// <paramref name="redisConnectionString"/> troca o Redis do
/// fixture (por exemplo, por uma porta fechada para simular o Redis fora).
/// </summary>
public sealed class GatewayFactory(
    IntegrationFixture fixture, string database, bool backgroundWorkers, string? redisConnectionString = null)
    : WebApplicationFactory<Program>
{
    /// <summary>Valor de <c>Admin:ApiKey</c> nos testes.</summary>
    public const string AdminApiKey = "test-admin-key";

    /// <summary>Atraso de cada nível de retry nos testes (o padrão de 5/30/120 s deixaria a DLQ lenta demais).</summary>
    public static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(200);

    /// <summary>
    /// Intervalo da varredura de presos nos testes: longo o bastante para ela nunca rodar sozinha e reconsultar
    /// pagamentos de outros testes. Quem testa a varredura chama <c>RunOnceAsync</c> ou sobrescreve o intervalo.
    /// </summary>
    public static readonly TimeSpan StuckCheckInterval = TimeSpan.FromDays(1);

    public FakeAcquirerClient Acquirer { get; } = new();

    /// <summary>Gancho de falha do producer do Host (desarmado por padrão; CRS-01).</summary>
    public ProducerFaults ProducerFaults { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("ConnectionStrings:Gateway", fixture.ConnectionString(database));
        builder.UseSetting("Kafka:BootstrapServers", fixture.KafkaBootstrapServers);
        builder.UseSetting("Redis:ConnectionString", redisConnectionString ?? fixture.RedisConnectionString);
        builder.UseSetting("Database:MigrateOnStartup", "true");
        builder.UseSetting("Admin:ApiKey", AdminApiKey);
        for (var level = 0; level < 3; level++)
            builder.UseSetting($"Messaging:Retry:Delays:{level}", RetryDelay.ToString());
        builder.UseSetting("Payments:StuckCheck:Interval", StuckCheckInterval.ToString());
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IAcquirerClient>();
            services.AddSingleton<IAcquirerClient>(Acquirer);

            var producer = services.Single(d => d.ServiceType == typeof(IProducer<string, string>));
            services.Remove(producer);
            services.AddSingleton(sp => FaultyProducer.Wrap(
                (IProducer<string, string>)producer.ImplementationFactory!(sp), ProducerFaults));
        });

        if (!backgroundWorkers)
        {
            builder.ConfigureTestServices(services =>
            {
                var messagingAssembly = typeof(KafkaOptions).Assembly;
                var workers = services
                    .Where(d => d.ServiceType == typeof(IHostedService)
                        && (d.ImplementationType ?? d.ImplementationFactory?.Method.DeclaringType)?.Assembly == messagingAssembly)
                    .ToList();
                foreach (var descriptor in workers)
                    services.Remove(descriptor);
            });
        }
    }
}
