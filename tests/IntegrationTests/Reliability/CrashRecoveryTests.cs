extern alias Simulator;

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Messaging.Consumer;
using IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Payments.Contracts;
using Processing.Application;
using Processing.Application.Acquirer;
using Processing.Domain;
using Processing.Infrastructure;
using Processing.Infrastructure.Acquirer;
using Processing.Module;
using SimulatorProgram = Simulator::Program;

namespace IntegrationTests.Reliability;

/// <summary>
/// Provas de não-duplicidade depois de um crash (CRS-01, CRS-02). Os ganchos de falha (producer que cai depois do
/// ack, interceptor do EF que derruba o SaveChanges) existem só no projeto de testes.
/// </summary>
[Collection(IntegrationCollection.Name)]
public sealed class CrashRecoveryTests(IntegrationFixture fixture)
{
    // CRS-01: o outbox publica o PaymentRequested e "cai" antes de gravar processed_at; a linha é republicada.
    [Fact]
    public async Task Republicacao_do_outbox_depois_de_crash_gera_uma_tentativa_e_uma_transicao()
    {
        var gateway = fixture.Gateway;
        var merchant = $"loja-crs01-{Guid.NewGuid():N}";
        gateway.ProducerFaults.CrashOnceAfterProduce((topic, message) =>
            topic == PaymentsTopics.PaymentRequested && message.Value.Contains(merchant, StringComparison.Ordinal));
        using var client = gateway.CreateClient();

        using var created = await client.PostPaymentAsync(
            new { merchantId = merchant, amountInCents = 15990, currency = "BRL", cardToken = "tok_approved" });
        Assert.Equal(HttpStatusCode.Accepted, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        // A mesma linha da outbox chega duas vezes ao Kafka: antes e depois do crash.
        await Poll.UntilAsync(() => Task.FromResult(gateway.ProducerFaults.Deliveries.Count), n => n >= 2, "republicação do PaymentRequested");
        Assert.True(gateway.ProducerFaults.Crashed);
        var deliveries = gateway.ProducerFaults.Deliveries.ToArray();
        var partition = deliveries[0].Partition.Value;
        var lastOffset = deliveries.Max(d => d.Offset.Value);
        Assert.All(deliveries, d => Assert.Equal(EventIdOf(deliveries[0]), EventIdOf(d)));

        await Poll.UntilAsync(
            () => fixture.CommittedOffsetAsync(ProcessingModule.ConsumerGroup, PaymentsTopics.PaymentRequested, partition),
            o => o > lastOffset,
            "as duas entregas consumidas pelo grupo processing");
        var payment = await Poll.UntilAsync(
            () => client.GetFromJsonAsync<JsonElement>($"/payments/{id}"),
            p => p.GetProperty("status").GetString() != "Pending",
            $"pagamento {id} sair de Pending");

        Assert.Equal("Authorized", payment.GetProperty("status").GetString());
        await using var scope = gateway.Services.CreateAsyncScope();
        var processing = scope.ServiceProvider.GetRequiredService<IProcessingDbContext>();
        Assert.Equal(1, await processing.Attempts.CountAsync(a => a.PaymentId == id));
        var timeline = await client.GetFromJsonAsync<JsonElement[]>($"/payments/{id}/events");
        Assert.Equal(
            ["PaymentRequested", "PaymentAuthorized"],
            timeline!.Select(e => e.GetProperty("type").GetString()));
    }

    // CRS-02: o adquirente aprova, o processo cai antes do SaveChanges; o reprocessamento não gera segunda cobrança.
    [Fact]
    public async Task Reprocessamento_depois_de_crash_pos_aprovacao_grava_uma_tentativa_com_a_mesma_transacao()
    {
        await using var simulator = new WebApplicationFactory<SimulatorProgram>();
        var acquirerCalls = new CountingHandler { InnerHandler = simulator.Server.CreateHandler() };
        await using var acquirerProvider = RealAcquirerProvider(acquirerCalls);
        var crash = new CrashOnFirstAttemptSave();
        await using var host = fixture.Api.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
        {
            services.RemoveAll<IAcquirerClient>();
            services.AddSingleton(acquirerProvider.GetRequiredService<IAcquirerClient>());
            AddInterceptorToProcessingDbContext(services, crash);
        }));
        var evt = new PaymentRequested(
            Guid.CreateVersion7(), DateTimeOffset.UtcNow, Guid.CreateVersion7(), "loja-crs02", 15990, "BRL", "tok_approved");

        // Primeira execução: aprovada no adquirente, cai no SaveChanges (nada é gravado).
        await Assert.ThrowsAsync<InvalidOperationException>(() => HandleAsync(host.Services, evt));
        Assert.NotNull(crash.FirstTransactionId);
        Assert.Empty(await AttemptsOfAsync(host.Services, evt.PaymentId));

        // Reprocessamento da mesma mensagem.
        await HandleAsync(host.Services, evt);

        var attempt = Assert.Single(await AttemptsOfAsync(host.Services, evt.PaymentId));
        Assert.Equal(AttemptStatus.Approved, attempt.Status);
        Assert.Equal(crash.FirstTransactionId, attempt.AcquirerTransactionId);
        Assert.Equal(2, acquirerCalls.Count);   // o adquirente foi chamado de novo e devolveu a mesma aprovação
    }

    private static string EventIdOf(Confluent.Kafka.DeliveryResult<string, string> delivery) =>
        delivery.Message.Headers.TryGetLastBytes("event-id", out var bytes) ? System.Text.Encoding.UTF8.GetString(bytes) : "";

    private static async Task HandleAsync(IServiceProvider services, PaymentRequested evt)
    {
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IIntegrationEventHandler<PaymentRequested>>().Handle(evt, CancellationToken.None);
    }

    private static async Task<List<PaymentAttempt>> AttemptsOfAsync(IServiceProvider services, Guid paymentId)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IProcessingDbContext>();
        return await db.Attempts.AsNoTracking().Where(a => a.PaymentId == paymentId).ToListAsync();
    }

    /// <summary><see cref="AcquirerClient"/> real (pipeline de resiliência incluso) falando com o simulador em memória.</summary>
    private static ServiceProvider RealAcquirerProvider(HttpMessageHandler primary)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Acquirer:BaseUrl"] = "http://simulator.test" })
            .Build());
        services.AddAcquirerClient();
        services.AddHttpClient(nameof(IAcquirerClient)).ConfigurePrimaryHttpMessageHandler(() => primary);
        return services.BuildServiceProvider();
    }

    /// <summary>O DbContext do Processing é interno ao módulo: o tipo vem do registro feito por ele.</summary>
    private static void AddInterceptorToProcessingDbContext(IServiceCollection services, IInterceptor interceptor)
    {
        var contextType = services
            .Select(d => d.ServiceType)
            .Distinct()
            .Single(t => t.IsSubclassOf(typeof(DbContext)) && t.Assembly == typeof(ProcessingInfrastructureExtensions).Assembly);
        typeof(CrashRecoveryTests)
            .GetMethod(nameof(AddInterceptor), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .MakeGenericMethod(contextType)
            .Invoke(null, [services, interceptor]);
    }

    private static void AddInterceptor<TContext>(IServiceCollection services, IInterceptor interceptor)
        where TContext : DbContext =>
        services.ConfigureDbContext<TContext>(options => options.AddInterceptors(interceptor));

    /// <summary>Derruba o primeiro SaveChanges que grava uma <see cref="PaymentAttempt"/>, guardando a transação dela.</summary>
    private sealed class CrashOnFirstAttemptSave : SaveChangesInterceptor
    {
        private int _armed = 1;

        public string? FirstTransactionId { get; private set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            var added = eventData.Context!.ChangeTracker.Entries<PaymentAttempt>()
                .FirstOrDefault(e => e.State == EntityState.Added);
            if (added is not null && Interlocked.Exchange(ref _armed, 0) == 1)
            {
                FirstTransactionId = added.Entity.AcquirerTransactionId;
                throw new InvalidOperationException("crash simulado depois da aprovação, antes do SaveChanges");
            }

            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    private sealed class CountingHandler : DelegatingHandler
    {
        private int _count;

        public int Count => Volatile.Read(ref _count);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _count);
            return base.SendAsync(request, cancellationToken);
        }
    }
}
