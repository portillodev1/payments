namespace Payments.Contracts;

/// <summary>Tópicos publicados pelo módulo Payments (mesmos nomes do docker-compose.yml).</summary>
public static class PaymentsTopics
{
    public const string PaymentRequested = "payments.payment-requested.v1";

    public const string PaymentStatusCheckRequested = "payments.payment-status-check-requested.v1";
}
