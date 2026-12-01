namespace Processing.Domain;

/// <summary>Uma chamada ao adquirente para um pagamento: quando começou, quando terminou e o que ele respondeu.</summary>
public sealed class PaymentAttempt
{
    private PaymentAttempt()
    {
    }

    public Guid Id { get; private set; }

    public Guid PaymentId { get; private set; }

    // SPEC_DEVIATION: a design lista só Approved/Declined e CompletedAt não nulo.
    // Reason: Start cria a tentativa antes da resposta do adquirente; ela fica Started com CompletedAt nulo
    // até Approve/Decline. Só tentativas concluídas são gravadas (PRC-02/PRC-03).
    public AttemptStatus Status { get; private set; }

    public string? AcquirerTransactionId { get; private set; }

    public string? DeclineReason { get; private set; }

    public DateTimeOffset StartedAt { get; private set; }

    public DateTimeOffset? CompletedAt { get; private set; }

    public static PaymentAttempt Start(Guid paymentId, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(),
        PaymentId = paymentId,
        Status = AttemptStatus.Started,
        StartedAt = now,
    };

    public void Approve(string acquirerTransactionId, DateTimeOffset now)
    {
        Status = AttemptStatus.Approved;
        AcquirerTransactionId = acquirerTransactionId;
        CompletedAt = now;
    }

    public void Decline(string reason, DateTimeOffset now)
    {
        Status = AttemptStatus.Declined;
        DeclineReason = reason;
        CompletedAt = now;
    }
}
