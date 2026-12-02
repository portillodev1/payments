namespace BuildingBlocks.Messaging;

/// <summary>Seção <c>Kafka</c> da configuração.</summary>
public sealed class KafkaOptions
{
    public const string SectionName = "Kafka";

    public string BootstrapServers { get; set; } = string.Empty;

    /// <summary>Tempo máximo de entrega de uma mensagem pelo producer. Nulo usa o padrão do librdkafka.</summary>
    public int? MessageTimeoutMs { get; set; }

    /// <summary>Limite das operações do admin client (metadata e criação de tópicos) no modo <c>migrate</c>.</summary>
    public TimeSpan AdminTimeout { get; set; } = TimeSpan.FromSeconds(30);
}
