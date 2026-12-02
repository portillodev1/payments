using System.Diagnostics;
using System.Text;
using Confluent.Kafka;
using Npgsql;
using Testcontainers.Kafka;
using Testcontainers.PostgreSql;

namespace IntegrationTests.Hosting;

/// <summary>Postgres e Kafka próprios e vazios para o modo <c>migrate</c> (o IntegrationFixture já migra e cria tópicos).</summary>
public sealed class MigrateFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17.12").Build();

    private readonly KafkaContainer _kafka = new KafkaBuilder("apache/kafka:4.4.0")
        .WithEnvironment("KAFKA_AUTO_CREATE_TOPICS_ENABLE", "false")
        .Build();

    public string KafkaBootstrapServers => _kafka.GetBootstrapAddress();

    public string ConnectionString(string database) =>
        new NpgsqlConnectionStringBuilder(_postgres.GetConnectionString()) { Database = database }.ConnectionString;

    public Task InitializeAsync() => Task.WhenAll(_postgres.StartAsync(), _kafka.StartAsync());

    public async Task DisposeAsync()
    {
        await _postgres.DisposeAsync();
        await _kafka.DisposeAsync();
    }
}

// MIG-01..05: roda o processo real (dotnet Gateway.Host.dll) e afirma código de saída, banco, tópicos e log.
public sealed class MigrateModeTests(MigrateFixture fixture) : IClassFixture<MigrateFixture>
{
    private static readonly string[] ModuleTopics =
    [
        "payments.payment-requested.v1", "payments.payment-status-check-requested.v1",
        "processing.payment-authorized.v1", "processing.payment-declined.v1",
        "payments.retry.1", "payments.retry.2", "payments.retry.3", "payments.dlq",
        "processing.retry.1", "processing.retry.2", "processing.retry.3", "processing.dlq",
    ];

    [Fact]
    public async Task Migrate_aplica_migrations_dos_modulos_cria_topicos_e_sai_com_0_sem_abrir_http()
    {
        var result = await RunHostAsync(["migrate"], Environment("migrate_feliz"));

        Assert.True(result.ExitCode == 0, result.Output);
        Assert.DoesNotContain("Now listening on", result.Output);
        var tables = await TablesAsync("migrate_feliz");
        Assert.Contains("payments.payments", tables);
        Assert.Contains("payments.__EFMigrationsHistory", tables);
        Assert.Contains("processing.payment_attempts", tables);
        Assert.Contains("processing.__EFMigrationsHistory", tables);
        var topics = TopicPartitions();
        Assert.All(ModuleTopics, t => Assert.Equal(3, topics.GetValueOrDefault(t)));
    }

    [Fact]
    public async Task Segunda_execucao_sai_com_0_sem_aplicar_migration_nem_alterar_topicos()
    {
        var first = await RunHostAsync(["migrate"], Environment("migrate_repetido"));
        Assert.True(first.ExitCode == 0, first.Output);
        Assert.Contains("Applying migration", first.Output);
        var historyBefore = await MigrationHistoryAsync("migrate_repetido");
        var topicsBefore = TopicPartitions();

        var second = await RunHostAsync(["migrate"], Environment("migrate_repetido"));

        Assert.True(second.ExitCode == 0, second.Output);
        Assert.Equal(historyBefore, await MigrationHistoryAsync("migrate_repetido"));
        Assert.NotEmpty(historyBefore);
        Assert.Equal(topicsBefore, TopicPartitions());
        Assert.DoesNotContain("Applying migration", second.Output);
    }

    [Fact]
    public async Task Postgres_inacessivel_sai_com_codigo_diferente_de_0_e_loga_o_erro()
    {
        var env = Environment("nao_usado");
        env["ConnectionStrings__Gateway"] = "Host=127.0.0.1;Port=1;Database=gateway;Username=gateway;Password=x;Timeout=3";

        var result = await RunHostAsync(["migrate"], env);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("migrate falhou", result.Output);
    }

    [Fact]
    public async Task Kafka_inacessivel_sai_com_codigo_diferente_de_0_e_loga_o_erro()
    {
        var env = Environment("migrate_sem_kafka");
        env["Kafka__BootstrapServers"] = "127.0.0.1:1";
        env["Kafka__AdminTimeout"] = "00:00:03";

        var result = await RunHostAsync(["migrate"], env);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("migrate falhou", result.Output);
    }

    [Fact]
    public async Task Argumento_desconhecido_sai_com_2_e_loga_os_modos_aceitos()
    {
        var result = await RunHostAsync(["foo"], Environment("nao_usado"));

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("Modos aceitos: (nenhum) | migrate", result.Output);
    }

    [Fact]
    public async Task Opcao_de_configuracao_sozinha_nao_e_rejeitada_e_sobe_a_api()
    {
        var env = Environment("nao_usado");
        env.Remove("Modules__Enabled__0");
        env.Remove("Modules__Enabled__1");

        var result = await RunHostAsync(["--urls=http://127.0.0.1:0"], env, stopWhen: "Now listening on");

        Assert.NotEqual(2, result.ExitCode);
        Assert.Contains("Now listening on", result.Output);
        Assert.DoesNotContain("Modos aceitos", result.Output);
    }

    private Dictionary<string, string> Environment(string database) => new()
    {
        ["ASPNETCORE_ENVIRONMENT"] = "Production",
        ["ConnectionStrings__Gateway"] = fixture.ConnectionString(database),
        ["Kafka__BootstrapServers"] = fixture.KafkaBootstrapServers,
        ["Modules__Enabled__0"] = "Payments",
        ["Modules__Enabled__1"] = "Processing",
    };

    private sealed record HostRun(int ExitCode, string Output);

    /// <summary>
    /// Roda <c>dotnet Gateway.Host.dll</c> da saída do teste. Com <paramref name="stopWhen"/>, encerra o processo
    /// assim que a saída contém o texto (o modo API não sai sozinho).
    /// </summary>
    private static async Task<HostRun> RunHostAsync(string[] args, Dictionary<string, string> env, string? stopWhen = null)
    {
        var psi = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = AppContext.BaseDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        psi.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "Gateway.Host.dll"));
        foreach (var a in args) psi.ArgumentList.Add(a);
        foreach (var (k, v) in env) psi.Environment[k] = v;

        var output = new StringBuilder();
        var seen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Append(string? line)
        {
            if (line is null) return;
            lock (output)
            {
                output.AppendLine(line);
                if (stopWhen is not null && output.ToString().Contains(stopWhen)) seen.TrySetResult();
            }
        }

        using var process = new Process { StartInfo = psi };
        process.OutputDataReceived += (_, e) => Append(e.Data);
        process.ErrorDataReceived += (_, e) => Append(e.Data);
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        try
        {
            if (stopWhen is not null)
            {
                await Task.WhenAny(seen.Task, process.WaitForExitAsync(timeout.Token));
                if (!process.HasExited) process.Kill(entireProcessTree: true);
            }

            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException($"Gateway.Host não terminou em 120 s. Saída:{System.Environment.NewLine}{output}");
        }

        process.WaitForExit();   // drena stdout/stderr assíncronos
        lock (output) return new HostRun(process.ExitCode, output.ToString());
    }

    private async Task<HashSet<string>> TablesAsync(string database)
    {
        await using var conn = new NpgsqlConnection(fixture.ConnectionString(database));
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            "SELECT table_schema || '.' || table_name FROM information_schema.tables WHERE table_schema IN ('payments', 'processing')", conn);
        await using var reader = await cmd.ExecuteReaderAsync();
        var tables = new HashSet<string>();
        while (await reader.ReadAsync()) tables.Add(reader.GetString(0));
        return tables;
    }

    private async Task<string[]> MigrationHistoryAsync(string database)
    {
        await using var conn = new NpgsqlConnection(fixture.ConnectionString(database));
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            """
            SELECT 'payments/' || migration_id FROM payments."__EFMigrationsHistory"
            UNION ALL SELECT 'processing/' || migration_id FROM processing."__EFMigrationsHistory" ORDER BY 1
            """, conn);
        await using var reader = await cmd.ExecuteReaderAsync();
        var rows = new List<string>();
        while (await reader.ReadAsync()) rows.Add(reader.GetString(0));
        return [.. rows];
    }

    private Dictionary<string, int> TopicPartitions()
    {
        using var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = fixture.KafkaBootstrapServers }).Build();
        return admin.GetMetadata(TimeSpan.FromSeconds(10)).Topics
            .Where(t => t.Error.Code == ErrorCode.NoError && !t.Topic.StartsWith("__", StringComparison.Ordinal))
            .ToDictionary(t => t.Topic, t => t.Partitions.Count);
    }
}
