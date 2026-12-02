extern alias Simulator;

using System.Diagnostics;
using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Polly.CircuitBreaker;
using Polly.Timeout;
using Processing.Application.Acquirer;
using Processing.Infrastructure.Acquirer;
using SimulatorProgram = Simulator::Program;

namespace IntegrationTests.Processing;

/// <summary>
/// Pipeline de resiliência do <see cref="AcquirerClient"/> registrado por <c>AddAcquirerClient</c>, falando com o
/// Acquirer.Simulator real em memória (ou com um handler fixo quando o simulador não tem o status). Tempos curtos
/// pela configuração <c>Acquirer:Resilience</c>.
/// </summary>
public sealed class AcquirerResilienceTests(AcquirerResilienceTests.SimulatorFactory simulator)
    : IClassFixture<AcquirerResilienceTests.SimulatorFactory>
{
    private const int MaxRetryAttempts = 3;
    private static readonly TimeSpan SlowDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan AttemptTimeout = TimeSpan.FromMilliseconds(300);

    // RSL-01 (AQI-04 do lado do simulador: 2 falhas por chave)
    [Fact]
    public async Task Token_flaky_e_retentado_e_aprovado_na_mesma_chamada_com_tres_requisicoes()
    {
        var counter = new CountingHandler { InnerHandler = simulator.Server.CreateHandler() };
        await using var provider = Provider(counter);

        var result = await provider.GetRequiredService<IAcquirerClient>()
            .AuthorizeAsync(Guid.CreateVersion7(), 15990, "tok_flaky", CancellationToken.None);

        Assert.True(result.Approved);
        Assert.StartsWith("acq_", result.TransactionId);
        Assert.Equal(3, counter.Count);
    }

    // RSL-02 + RSL-03 (fecha PRC-04 da fase 1 com timeout real)
    [Fact]
    public async Task Token_lento_estoura_o_timeout_por_tentativa_retenta_e_lanca_no_fim()
    {
        var counter = new CountingHandler { InnerHandler = simulator.Server.CreateHandler() };
        await using var provider = Provider(counter);
        var watch = Stopwatch.StartNew();

        await Assert.ThrowsAsync<TimeoutRejectedException>(() => provider.GetRequiredService<IAcquirerClient>()
            .AuthorizeAsync(Guid.CreateVersion7(), 15990, "tok_slow", CancellationToken.None));

        watch.Stop();
        Assert.Equal(MaxRetryAttempts + 1, counter.Count);
        Assert.True(watch.Elapsed < SlowDelay, $"Levou {watch.Elapsed}: as tentativas não foram canceladas no timeout.");
    }

    // RSL-03
    [Fact]
    public async Task Falha_tecnica_em_todas_as_tentativas_lanca_sem_devolver_resultado()
    {
        var counter = new CountingHandler { InnerHandler = simulator.Server.CreateHandler() };
        await using var provider = Provider(counter);

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => provider.GetRequiredService<IAcquirerClient>()
            .AuthorizeAsync(Guid.CreateVersion7(), 15990, "tok_error", CancellationToken.None));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, ex.StatusCode);
        Assert.Equal(MaxRetryAttempts + 1, counter.Count);
    }

    // RSL-04
    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.UnprocessableEntity)]
    public async Task Erro_4xx_do_pedido_nao_e_retentado(HttpStatusCode status)
    {
        var counter = new CountingHandler { InnerHandler = new FixedStatusHandler(status) };
        await using var provider = Provider(counter);

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => provider.GetRequiredService<IAcquirerClient>()
            .AuthorizeAsync(Guid.CreateVersion7(), 15990, "tok_approved", CancellationToken.None));

        Assert.Equal(status, ex.StatusCode);
        Assert.Equal(1, counter.Count);
    }

    // RSL-04 (contraparte): 408, 429 e 5xx são retentados
    [Theory]
    [InlineData(HttpStatusCode.RequestTimeout)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task Status_transitorio_e_retentado(HttpStatusCode status)
    {
        var counter = new CountingHandler { InnerHandler = new FixedStatusHandler(status) };
        await using var provider = Provider(counter);

        await Assert.ThrowsAsync<HttpRequestException>(() => provider.GetRequiredService<IAcquirerClient>()
            .AuthorizeAsync(Guid.CreateVersion7(), 15990, "tok_approved", CancellationToken.None));

        Assert.Equal(MaxRetryAttempts + 1, counter.Count);
    }

    // RSL-05
    [Fact]
    public async Task Circuito_aberto_falha_na_hora_sem_requisicao_http()
    {
        var counter = new CountingHandler { InnerHandler = new FixedStatusHandler(HttpStatusCode.ServiceUnavailable) };
        await using var provider = Provider(counter, new()
        {
            ["Acquirer:Resilience:MaxRetryAttempts"] = "1",
            ["Acquirer:Resilience:MinimumThroughput"] = "2",
            ["Acquirer:Resilience:BreakDuration"] = "00:00:30",
        });
        var client = provider.GetRequiredService<IAcquirerClient>();

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.AuthorizeAsync(Guid.CreateVersion7(), 15990, "tok_error", CancellationToken.None));
        Assert.Equal(2, counter.Count);   // 2 falhas em 2 chamadas: 100% ≥ 50% com o mínimo de 2 → abre

        await Assert.ThrowsAsync<BrokenCircuitException>(() =>
            client.AuthorizeAsync(Guid.CreateVersion7(), 15990, "tok_approved", CancellationToken.None));
        Assert.Equal(2, counter.Count);
    }

    // RSL-06: padrões das assumptions da spec
    [Fact]
    public async Task Opcoes_sem_configuracao_usam_os_padroes_da_spec()
    {
        await using var provider = Provider(new FixedStatusHandler(HttpStatusCode.OK), withTestTimings: false);

        var options = provider.GetRequiredService<IOptions<AcquirerResilienceOptions>>().Value;

        Assert.Equal(3, options.MaxRetryAttempts);
        Assert.Equal(TimeSpan.FromMilliseconds(200), options.BaseDelay);
        Assert.Equal(TimeSpan.FromSeconds(2), options.AttemptTimeout);
        Assert.Equal(TimeSpan.FromSeconds(15), options.TotalTimeout);
        Assert.Equal(0.5, options.FailureRatio);
        Assert.Equal(10, options.MinimumThroughput);
        Assert.Equal(TimeSpan.FromSeconds(30), options.SamplingDuration);
        Assert.Equal(TimeSpan.FromSeconds(15), options.BreakDuration);
    }

    // RSL-06: lidas de Acquirer:Resilience
    [Fact]
    public async Task Opcoes_sao_lidas_de_Acquirer_Resilience()
    {
        await using var provider = Provider(new FixedStatusHandler(HttpStatusCode.OK), new()
        {
            ["Acquirer:Resilience:FailureRatio"] = "0.8",
            ["Acquirer:Resilience:MinimumThroughput"] = "4",
            ["Acquirer:Resilience:SamplingDuration"] = "00:00:05",
            ["Acquirer:Resilience:BreakDuration"] = "00:00:07",
        });

        var options = provider.GetRequiredService<IOptions<AcquirerResilienceOptions>>().Value;

        Assert.Equal(MaxRetryAttempts, options.MaxRetryAttempts);
        Assert.Equal(TimeSpan.FromMilliseconds(10), options.BaseDelay);
        Assert.Equal(AttemptTimeout, options.AttemptTimeout);
        Assert.Equal(TimeSpan.FromSeconds(10), options.TotalTimeout);
        Assert.Equal(0.8, options.FailureRatio);
        Assert.Equal(4, options.MinimumThroughput);
        Assert.Equal(TimeSpan.FromSeconds(5), options.SamplingDuration);
        Assert.Equal(TimeSpan.FromSeconds(7), options.BreakDuration);
    }

    /// <summary>Provider novo por teste: o estado do circuit breaker não vaza entre testes.</summary>
    private static ServiceProvider Provider(
        HttpMessageHandler primary, Dictionary<string, string?>? overrides = null, bool withTestTimings = true)
    {
        var settings = new Dictionary<string, string?> { ["Acquirer:BaseUrl"] = "http://simulator.test" };
        if (withTestTimings)
        {
            settings["Acquirer:Resilience:MaxRetryAttempts"] = MaxRetryAttempts.ToString();
            settings["Acquirer:Resilience:BaseDelay"] = "00:00:00.010";
            settings["Acquirer:Resilience:AttemptTimeout"] = AttemptTimeout.ToString();
            settings["Acquirer:Resilience:TotalTimeout"] = "00:00:10";
        }
        foreach (var (key, value) in overrides ?? [])
            settings[key] = value;

        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(settings).Build());
        services.AddAcquirerClient();
        services.AddHttpClient(nameof(IAcquirerClient)).ConfigurePrimaryHttpMessageHandler(() => primary);
        return services.BuildServiceProvider();
    }

    public sealed class SimulatorFactory : WebApplicationFactory<SimulatorProgram>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder) =>
            builder.UseSetting("Simulator:SlowDelay", SlowDelay.ToString());
    }

    /// <summary>
    /// Conta as requisições HTTP. Também corrige uma peculiaridade do TestServer: quando o cliente cancela, ele pode
    /// devolver uma resposta com o corpo abortado em vez de lançar, como um handler de socket real faria.
    /// </summary>
    private sealed class CountingHandler : DelegatingHandler
    {
        private int _count;

        public int Count => Volatile.Read(ref _count);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _count);
            var response = await base.SendAsync(request, cancellationToken);
            if (cancellationToken.IsCancellationRequested)
            {
                response.Dispose();
                cancellationToken.ThrowIfCancellationRequested();
            }
            return response;
        }
    }

    private sealed class FixedStatusHandler(HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent("") });
    }
}
