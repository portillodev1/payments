namespace Processing.Contracts;

/// <summary>Tópicos publicados pelo módulo Processing (mesmos nomes do docker-compose.yml).</summary>
public static class ProcessingTopics
{
    public const string PaymentAuthorized = "processing.payment-authorized.v1";

    public const string PaymentDeclined = "processing.payment-declined.v1";
}
