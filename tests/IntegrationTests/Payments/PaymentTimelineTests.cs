using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using IntegrationTests.Infrastructure;
using Payments.Module;
using Processing.Contracts;

namespace IntegrationTests.Payments;

/// <summary>Linha do tempo do pagamento: <c>GET /payments/{id}/events</c> (EVT-01..04).</summary>
[Collection(IntegrationCollection.Name)]
public sealed class PaymentTimelineTests(IntegrationFixture fixture)
{
    // EVT-01 + EVT-03 (criação e autorização)
    [Fact]
    public async Task Pagamento_aprovado_tem_linha_do_tempo_PaymentRequested_e_PaymentAuthorized_com_a_transacao()
    {
        using var client = fixture.Gateway.CreateClient();
        var id = await CreateAsync(client, "tok_approved");

        var events = await WaitEventsAsync(client, id, count: 2);

        Assert.Equal(["PaymentRequested", "PaymentAuthorized"], events.Select(Type));
        Assert.True(OccurredAt(events[0]) <= OccurredAt(events[1]), "linha do tempo fora de ordem crescente");
        Assert.Equal(
            FakeAcquirerClient.TransactionIdFor(id),
            events[1].GetProperty("data").GetProperty("acquirerTransactionId").GetString());
    }

    // EVT-03 (recusa)
    [Fact]
    public async Task Pagamento_recusado_tem_entrada_PaymentDeclined_com_o_motivo()
    {
        using var client = fixture.Gateway.CreateClient();
        var id = await CreateAsync(client, "tok_declined");

        var events = await WaitEventsAsync(client, id, count: 2);

        Assert.Equal(["PaymentRequested", "PaymentDeclined"], events.Select(Type));
        Assert.Equal("insufficient_funds", events[1].GetProperty("data").GetProperty("reason").GetString());
    }

    // EVT-03: a criação grava uma entrada; o replay da mesma chave não grava outra
    [Fact]
    public async Task Criacao_grava_uma_entrada_PaymentRequested_e_replay_nao_grava_outra()
    {
        using var client = fixture.Api.CreateClient();
        var body = new { merchantId = $"loja-{Guid.NewGuid():N}", amountInCents = 15990, currency = "BRL", cardToken = "tok_approved" };
        var key = PaymentsApi.NewKey();

        using var first = await client.PostPaymentAsync(body, key);
        using var replay = await client.PostPaymentAsync(body, key);
        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        Assert.Equal("true", replay.Headers.GetValues("Idempotent-Replayed").Single());
        var id = (await first.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var events = await client.GetFromJsonAsync<JsonElement[]>($"/payments/{id}/events");

        var only = Assert.Single(events!);
        Assert.Equal("PaymentRequested", Type(only));
    }

    // EVT-02
    [Fact]
    public async Task Linha_do_tempo_de_pagamento_inexistente_responde_404()
    {
        using var client = fixture.Api.CreateClient();

        using var response = await client.GetAsync($"/payments/{Guid.CreateVersion7()}/events");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // EVT-04: resultado repetido (outro event-id, mesmo conteúdo) é no-op do agregado e não grava entrada
    [Fact]
    public async Task PaymentAuthorized_repetido_com_outro_event_id_nao_grava_nova_entrada()
    {
        using var client = fixture.Gateway.CreateClient();
        var id = await CreateAsync(client, "tok_approved");
        await WaitEventsAsync(client, id, count: 2);

        var repeated = await fixture.PublishEventAsync(
            new PaymentAuthorized(Guid.CreateVersion7(), DateTimeOffset.UtcNow, id, FakeAcquirerClient.TransactionIdFor(id)),
            ProcessingTopics.PaymentAuthorized, id.ToString());
        await Poll.UntilAsync(
            () => fixture.CommittedOffsetAsync(PaymentsModule.ConsumerGroup, ProcessingTopics.PaymentAuthorized, repeated.Partition.Value),
            o => o > repeated.Offset.Value,
            "resultado repetido confirmado pelo grupo payments");

        var events = await client.GetFromJsonAsync<JsonElement[]>($"/payments/{id}/events");
        Assert.Equal(["PaymentRequested", "PaymentAuthorized"], events!.Select(Type));
    }

    private static string? Type(JsonElement e) => e.GetProperty("type").GetString();

    private static DateTimeOffset OccurredAt(JsonElement e) => e.GetProperty("occurredAt").GetDateTimeOffset();

    private static async Task<Guid> CreateAsync(HttpClient client, string cardToken)
    {
        using var response = await client.PostPaymentAsync(
            new { merchantId = "loja-timeline", amountInCents = 15990, currency = "BRL", cardToken });
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static async Task<JsonElement[]> WaitEventsAsync(HttpClient client, Guid id, int count) =>
        await Poll.UntilAsync(
            async () => (await client.GetFromJsonAsync<JsonElement[]>($"/payments/{id}/events"))!,
            e => e.Length >= count,
            $"linha do tempo de {id} com {count} entradas");
}
