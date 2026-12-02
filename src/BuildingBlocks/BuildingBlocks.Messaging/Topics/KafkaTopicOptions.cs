namespace BuildingBlocks.Messaging.Topics;

/// <summary>
/// Seção <c>Kafka:Topics</c>: formato dos tópicos criados pelo modo <c>migrate</c>. <see cref="Names"/> é preenchido
/// pelos módulos via <see cref="KafkaTopicServiceCollectionExtensions.AddKafkaTopics"/>, não pela configuração.
/// </summary>
public sealed class KafkaTopicOptions
{
    public const string SectionName = "Kafka:Topics";

    public int Partitions { get; set; } = 3;

    public short ReplicationFactor { get; set; } = 1;

    public HashSet<string> Names { get; } = new(StringComparer.Ordinal);
}
