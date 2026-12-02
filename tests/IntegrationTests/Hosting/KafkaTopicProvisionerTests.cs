using System.Diagnostics;
using System.Text.RegularExpressions;
using BuildingBlocks.Messaging;
using BuildingBlocks.Messaging.Topics;
using Confluent.Kafka;
using Confluent.Kafka.Admin;
using IntegrationTests.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Payments.Module;
using Processing.Module;
using Testcontainers.Kafka;

namespace IntegrationTests.Hosting;

/// <summary>Kafka próprio, sem tópicos (o do IntegrationFixture já nasce com todos), com auto-criação desligada.</summary>
public sealed class EmptyKafkaFixture : IAsyncLifetime
{
    private readonly KafkaContainer _kafka = new KafkaBuilder("apache/kafka:4.4.0")
        .WithEnvironment("KAFKA_AUTO_CREATE_TOPICS_ENABLE", "false")
        .Build();

    public string BootstrapServers => _kafka.GetBootstrapAddress();

    public Task InitializeAsync() => _kafka.StartAsync();

    public Task DisposeAsync() => _kafka.DisposeAsync().AsTask();
}

// MIG-02/MIG-03: o provisionador cria os tópicos registrados pelos módulos que faltam, sem alterar os existentes.
public sealed class KafkaTopicProvisionerTests(EmptyKafkaFixture kafka) : IClassFixture<EmptyKafkaFixture>
{
    private readonly CapturingLoggerProvider _logs = new();

    [Fact]
    public async Task Cria_os_12_topicos_dos_modulos_com_3_particoes_e_fator_de_replicacao_1()
    {
        var provisioner = BuildWithModules(kafka.BootstrapServers, out var registered);
        Assert.Empty(Describe(registered));   // Kafka vazio: nenhum tópico registrado existe ainda

        await provisioner.EnsureTopicsAsync(CancellationToken.None);

        var created = Describe(registered);
        Assert.Equal(registered.Order(), created.Keys.Order());
        Assert.Equal(12, created.Count);
        Assert.All(created.Values, t =>
        {
            Assert.Equal(3, t.Partitions.Count);
            Assert.All(t.Partitions, p => Assert.Single(p.Replicas));
        });
    }

    [Fact]
    public async Task Segunda_chamada_nao_altera_os_topicos_e_nao_lanca()
    {
        string[] topics = ["idempotencia.a.v1", "idempotencia.b.v1"];
        var provisioner = Build(kafka.BootstrapServers, topics);
        await provisioner.EnsureTopicsAsync(CancellationToken.None);
        var before = Describe(topics).ToDictionary(t => t.Key, t => t.Value.Partitions.Count);

        await provisioner.EnsureTopicsAsync(CancellationToken.None);

        var after = Describe(topics).ToDictionary(t => t.Key, t => t.Value.Partitions.Count);
        Assert.Equal(before, after);
        Assert.Equal([3, 3], after.Values);
    }

    [Fact]
    public async Task Topico_existente_com_outro_numero_de_particoes_fica_como_esta_e_loga_warning()
    {
        const string topic = "pre-existente.v1";
        using (var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = kafka.BootstrapServers }).Build())
            await admin.CreateTopicsAsync([new TopicSpecification { Name = topic, NumPartitions = 1, ReplicationFactor = 1 }]);

        await Build(kafka.BootstrapServers, [topic]).EnsureTopicsAsync(CancellationToken.None);

        Assert.Single(Describe([topic])[topic].Partitions);
        Assert.Contains(_logs.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains(topic) && e.Message.Contains("1 partições"));
    }

    [Fact]
    public async Task Bootstrap_inacessivel_lanca_dentro_do_AdminTimeout()
    {
        var provisioner = Build("127.0.0.1:1", ["qualquer.v1"], adminTimeout: TimeSpan.FromSeconds(3));
        var clock = Stopwatch.StartNew();

        await Assert.ThrowsAnyAsync<KafkaException>(() => provisioner.EnsureTopicsAsync(CancellationToken.None));

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(15), $"levou {clock.Elapsed}");
    }

    [Fact]
    public void Lista_registrada_por_Payments_e_Processing_e_a_mesma_do_kafka_init()
    {
        BuildWithModules("localhost:9092", out var registered);

        Assert.Equal(KafkaInitTopics().Order(), registered.Order());
    }

    private IKafkaTopicProvisioner BuildWithModules(string bootstrap, out string[] registered)
    {
        var configuration = Configuration(bootstrap, adminTimeout: null);
        var services = Services(configuration);
        new PaymentsModule().Register(services, configuration);
        new ProcessingModule().Register(services, configuration);
        var provider = services.BuildServiceProvider();
        registered = [.. provider.GetRequiredService<IOptions<KafkaTopicOptions>>().Value.Names];
        return provider.GetRequiredService<IKafkaTopicProvisioner>();
    }

    private IKafkaTopicProvisioner Build(string bootstrap, string[] topics, TimeSpan? adminTimeout = null)
    {
        var services = Services(Configuration(bootstrap, adminTimeout));
        services.AddKafkaTopics(topics);
        return services.BuildServiceProvider().GetRequiredService<IKafkaTopicProvisioner>();
    }

    private ServiceCollection Services(IConfiguration configuration)
    {
        var services = new ServiceCollection();
        services.AddSingleton(configuration);
        services.AddLogging(b => b.AddProvider(_logs));
        services.AddKafkaMessaging(configuration);
        return services;
    }

    private static IConfiguration Configuration(string bootstrap, TimeSpan? adminTimeout)
    {
        var settings = new Dictionary<string, string?> { ["Kafka:BootstrapServers"] = bootstrap };
        if (adminTimeout is not null)
            settings["Kafka:AdminTimeout"] = adminTimeout.ToString();
        return new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
    }

    private Dictionary<string, TopicMetadata> Describe(IEnumerable<string> topics)
    {
        using var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = kafka.BootstrapServers }).Build();
        var wanted = topics.ToHashSet();
        return admin.GetMetadata(TimeSpan.FromSeconds(10)).Topics
            .Where(t => wanted.Contains(t.Topic) && t.Error.Code == ErrorCode.NoError)
            .ToDictionary(t => t.Topic);
    }

    /// <summary>Tópicos do laço <c>for t in ...; do</c> do serviço <c>kafka-init</c> do docker-compose.yml.</summary>
    private static string[] KafkaInitTopics()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "docker-compose.yml")))
            dir = dir.Parent;
        var compose = File.ReadAllText(Path.Combine(dir!.FullName, "docker-compose.yml"));
        var loop = Regex.Match(compose, @"for t in (?<topics>.*?); do", RegexOptions.Singleline);
        Assert.True(loop.Success, "laço de tópicos do kafka-init não encontrado no docker-compose.yml");
        return [.. Regex.Matches(loop.Groups["topics"].Value, @"[a-z0-9][a-z0-9.\-]*").Select(m => m.Value)];
    }
}
