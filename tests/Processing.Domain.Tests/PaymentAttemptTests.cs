namespace Processing.Domain.Tests;

public class PaymentAttemptTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset T1 = T0.AddMilliseconds(250);
    private static readonly Guid PaymentId = Guid.CreateVersion7();

    [Fact]
    public void Tentativa_iniciada_guarda_o_pagamento_e_o_inicio_sem_conclusao()
    {
        var attempt = PaymentAttempt.Start(PaymentId, T0);

        Assert.Equal(PaymentId, attempt.PaymentId);
        Assert.Equal(T0, attempt.StartedAt);
        Assert.Equal(AttemptStatus.Started, attempt.Status);
        Assert.Null(attempt.CompletedAt);
        Assert.NotEqual(Guid.Empty, attempt.Id);
    }

    // PRC-02
    [Fact]
    public void Tentativa_aprovada_guarda_a_transacao_e_a_conclusao()
    {
        var attempt = PaymentAttempt.Start(PaymentId, T0);

        attempt.Approve("acq_123", T1);

        Assert.Equal(AttemptStatus.Approved, attempt.Status);
        Assert.Equal("acq_123", attempt.AcquirerTransactionId);
        Assert.Null(attempt.DeclineReason);
        Assert.Equal(T1, attempt.CompletedAt);
        Assert.Equal(T0, attempt.StartedAt);
    }

    // PRC-03
    [Fact]
    public void Tentativa_recusada_guarda_o_motivo_e_a_conclusao()
    {
        var attempt = PaymentAttempt.Start(PaymentId, T0);

        attempt.Decline("insufficient_funds", T1);

        Assert.Equal(AttemptStatus.Declined, attempt.Status);
        Assert.Equal("insufficient_funds", attempt.DeclineReason);
        Assert.Null(attempt.AcquirerTransactionId);
        Assert.Equal(T1, attempt.CompletedAt);
        Assert.Equal(T0, attempt.StartedAt);
    }
}
