namespace Payments.Domain;

/// <summary>Agregado de pagamento. A única forma de mudar o status é pelos métodos que validam a transição.</summary>
public sealed class Payment
{
    public const string SupportedCurrency = "BRL";

    private Payment()
    {
    }

    public Guid Id { get; private set; }

    public string MerchantId { get; private set; } = default!;

    public long AmountInCents { get; private set; }

    public string Currency { get; private set; } = default!;

    public PaymentStatus Status { get; private set; }

    public string? AcquirerTransactionId { get; private set; }

    public string? DeclineReason { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>Última reconsulta pedida ao adquirente para este pagamento preso (STK-02), ou nulo se nunca houve.</summary>
    public DateTimeOffset? LastStatusCheckAt { get; private set; }

    public static Payment Create(string merchantId, long amountInCents, string currency, DateTimeOffset now)
    {
        if (amountInCents <= 0) throw new DomainException("Valor deve ser positivo.");
        if (currency != SupportedCurrency) throw new DomainException($"Moeda não suportada: {currency}.");

        return new Payment
        {
            Id = Guid.CreateVersion7(),
            MerchantId = merchantId,
            AmountInCents = amountInCents,
            Currency = currency,
            Status = PaymentStatus.Pending,
            CreatedAt = now,
            UpdatedAt = now,
        };
    }

    public void Authorize(string acquirerTransactionId, DateTimeOffset now)
    {
        // Repetição do mesmo resultado (at-least-once do Kafka) é no-op.
        if (Status == PaymentStatus.Authorized && AcquirerTransactionId == acquirerTransactionId) return;
        if (Status != PaymentStatus.Pending) throw new InvalidPaymentTransitionException(Status, PaymentStatus.Authorized);

        Status = PaymentStatus.Authorized;
        AcquirerTransactionId = acquirerTransactionId;
        UpdatedAt = now;
    }

    public void Decline(string reason, DateTimeOffset now)
    {
        if (Status == PaymentStatus.Declined && DeclineReason == reason) return;
        if (Status != PaymentStatus.Pending) throw new InvalidPaymentTransitionException(Status, PaymentStatus.Declined);

        Status = PaymentStatus.Declined;
        DeclineReason = reason;
        UpdatedAt = now;
    }

    /// <summary>Marca a reconsulta do pagamento preso. Só faz sentido em <see cref="PaymentStatus.Pending"/> (STK-05).</summary>
    public void RequestStatusCheck(DateTimeOffset now)
    {
        if (Status != PaymentStatus.Pending) throw new InvalidPaymentTransitionException(Status, PaymentStatus.Pending);

        LastStatusCheckAt = now;
    }
}
