using System.Text.Json;
using IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Payments.Application;
using Payments.Application.StuckCheck;
using Payments.Domain;

namespace IntegrationTests.Payments;

/// <summary>
/// Varredura de pagamentos presos (STK-01, STK-02, STK-05, STK-06). Cada factory usa um banco próprio e sem
/// publishers/consumers: a outbox fica parada para ser inspecionada e nenhum outro teste semeia pagamentos ali.
/// </summary>
[Collection(IntegrationCollection.Name)]
public sealed class StuckPaymentScanTests(IntegrationFixture fixture) : IAsyncLifetime
{
    private const string StatusCheckTopic = "payments.payment-status-check-requested.v1";

    private GatewayFactory _factory = default!;

    public Task InitializeAsync()
    {
        _factory = new GatewayFactory(fixture, "gateway_stuck", backgroundWorkers: false);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    // STK-01 + STK-02 + STK-05 (+ EVT-03 da reconsulta)
    [Fact]
    public async Task Varredura_pede_reconsulta_so_dos_pendentes_presos_e_grava_outbox_e_linha_do_tempo()
    {
        var now = DateTimeOffset.UtcNow;
        var stuck = await SeedAsync(_factory, now.AddMinutes(-2));
        var checkedLongAgo = await SeedAsync(_factory, now.AddMinutes(-5), p => p.RequestStatusCheck(now.AddMinutes(-2)));
        var fresh = await SeedAsync(_factory, now.AddSeconds(-10));
        var checkedRecently = await SeedAsync(_factory, now.AddMinutes(-5), p => p.RequestStatusCheck(now.AddSeconds(-10)));
        var authorized = await SeedAsync(_factory, now.AddMinutes(-2), p => p.Authorize("acq_stk", now.AddMinutes(-2)));
        var declined = await SeedAsync(_factory, now.AddMinutes(-2), p => p.Decline("insufficient_funds", now.AddMinutes(-2)));

        var before = DateTimeOffset.UtcNow;
        await Scanner(_factory).RunOnceAsync(CancellationToken.None);

        foreach (var id in new[] { stuck, checkedLongAgo })
        {
            var payment = await FindAsync(_factory, id);
            Assert.Equal(PaymentStatus.Pending, payment.Status);
            Assert.True(payment.LastStatusCheckAt >= before, $"last_status_check_at de {id} não foi marcado com agora");

            var outbox = Assert.Single(await OutboxOfAsync(_factory, id));
            Assert.Equal(StatusCheckTopic, outbox.Topic);
            Assert.Equal(id.ToString(), outbox.Key);
            Assert.Equal("PaymentStatusCheckRequested", outbox.Type);
            Assert.Equal(id, JsonDocument.Parse(outbox.Payload).RootElement.GetProperty("paymentId").GetGuid());

            Assert.Equal(["PaymentStatusCheckRequested"], await TimelineTypesAsync(_factory, id));
        }

        foreach (var id in new[] { fresh, checkedRecently, authorized, declined })
        {
            Assert.Empty(await OutboxOfAsync(_factory, id));
            Assert.Empty(await TimelineTypesAsync(_factory, id));
        }
        Assert.Null((await FindAsync(_factory, fresh)).LastStatusCheckAt);
        Assert.Equal(now.AddSeconds(-10), (await FindAsync(_factory, checkedRecently)).LastStatusCheckAt!.Value, TimeSpan.FromMilliseconds(1));
        Assert.Null((await FindAsync(_factory, authorized)).LastStatusCheckAt);
        Assert.Null((await FindAsync(_factory, declined)).LastStatusCheckAt);
    }

    // STK-01: cada pagamento é reconsultado no máximo uma vez por Threshold
    [Fact]
    public async Task Varredura_repetida_antes_do_Threshold_nao_pede_a_reconsulta_de_novo()
    {
        var stuck = await SeedAsync(_factory, DateTimeOffset.UtcNow.AddMinutes(-2));
        var scanner = Scanner(_factory);

        await scanner.RunOnceAsync(CancellationToken.None);
        var firstCheck = (await FindAsync(_factory, stuck)).LastStatusCheckAt;
        await scanner.RunOnceAsync(CancellationToken.None);

        Assert.Single(await OutboxOfAsync(_factory, stuck));
        Assert.Equal(firstCheck, (await FindAsync(_factory, stuck)).LastStatusCheckAt);
    }

    // STK-01 (lote) + STK-06 (Threshold e BatchSize lidos de Payments:StuckCheck)
    [Fact]
    public async Task Threshold_e_lote_vem_de_Payments_StuckCheck()
    {
        await using var factory = new GatewayFactory(fixture, "gateway_stuck_batch", backgroundWorkers: false)
            .WithWebHostBuilder(b => b
                .UseSetting("Payments:StuckCheck:Threshold", "00:00:30")
                .UseSetting("Payments:StuckCheck:BatchSize", "2"));
        var options = factory.Services.GetRequiredService<IOptions<StuckCheckOptions>>().Value;
        Assert.Equal(TimeSpan.FromSeconds(30), options.Threshold);
        Assert.Equal(2, options.BatchSize);

        // 45 s em Pending: preso com o Threshold de 30 s da configuração, não com o padrão de 60 s.
        var createdAt = DateTimeOffset.UtcNow.AddSeconds(-45);
        for (var i = 0; i < 3; i++)
            await SeedAsync(factory, createdAt);

        var requested = await Scanner(factory).RunOnceAsync(CancellationToken.None);

        Assert.Equal(2, requested);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
        Assert.Equal(2, await db.Payments.CountAsync(p => p.LastStatusCheckAt != null));
        Assert.Equal(2, await db.OutboxMessages.CountAsync(m => m.Topic == StatusCheckTopic));
    }

    // STK-06: intervalo lido de Payments:StuckCheck; a varredura roda sozinha
    [Fact]
    public async Task Varredura_roda_sozinha_a_cada_Interval_configurado()
    {
        await using var factory = new GatewayFactory(fixture, "gateway_stuck_timer", backgroundWorkers: false)
            .WithWebHostBuilder(b => b.UseSetting("Payments:StuckCheck:Interval", "00:00:00.200"));
        var stuck = await SeedAsync(factory, DateTimeOffset.UtcNow.AddMinutes(-2));

        var payment = await Poll.UntilAsync(
            () => FindAsync(factory, stuck), p => p.LastStatusCheckAt is not null, "varredura periódica marcar o pagamento preso");

        Assert.Single(await OutboxOfAsync(factory, stuck));
        Assert.Equal(PaymentStatus.Pending, payment.Status);
    }

    // STK-06: padrões das assumptions (30 s, 60 s, 100)
    [Fact]
    public void Opcoes_sem_configuracao_usam_os_padroes_da_spec()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddPaymentsApplication();
        using var provider = services.BuildServiceProvider();

        var options = provider.GetRequiredService<IOptions<StuckCheckOptions>>().Value;

        Assert.Equal(TimeSpan.FromSeconds(30), options.Interval);
        Assert.Equal(TimeSpan.FromSeconds(60), options.Threshold);
        Assert.Equal(100, options.BatchSize);
    }

    private static StuckPaymentScanner Scanner(WebApplicationFactory<Program> factory) =>
        factory.Services.GetRequiredService<StuckPaymentScanner>();

    private static async Task<Guid> SeedAsync(
        WebApplicationFactory<Program> factory, DateTimeOffset createdAt, Action<Payment>? arrange = null)
    {
        var payment = Payment.Create($"loja-{Guid.NewGuid():N}", 15990, "BRL", createdAt);
        arrange?.Invoke(payment);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
        db.Payments.Add(payment);
        await db.SaveChangesAsync();
        return payment.Id;
    }

    private static async Task<Payment> FindAsync(WebApplicationFactory<Program> factory, Guid id)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
        return await db.Payments.AsNoTracking().SingleAsync(p => p.Id == id);
    }

    private static async Task<List<BuildingBlocks.Messaging.Outbox.OutboxMessage>> OutboxOfAsync(
        WebApplicationFactory<Program> factory, Guid id)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
        return await db.OutboxMessages.AsNoTracking().Where(m => m.Key == id.ToString()).ToListAsync();
    }

    private static async Task<List<string>> TimelineTypesAsync(WebApplicationFactory<Program> factory, Guid id)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
        return await db.PaymentEvents.AsNoTracking()
            .Where(e => e.PaymentId == id).OrderBy(e => e.OccurredAt).Select(e => e.Type).ToListAsync();
    }
}
