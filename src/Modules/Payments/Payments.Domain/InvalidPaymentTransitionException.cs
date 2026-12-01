namespace Payments.Domain;

public sealed class InvalidPaymentTransitionException(PaymentStatus from, PaymentStatus to)
    : DomainException($"Transição inválida de {from} para {to}.")
{
    public PaymentStatus From { get; } = from;

    public PaymentStatus To { get; } = to;
}
