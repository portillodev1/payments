namespace BuildingBlocks.Messaging.Consumer;

/// <summary>Tópicos de falha de um módulo (= consumer group): <c>&lt;módulo&gt;.retry.1..3</c> e <c>&lt;módulo&gt;.dlq</c>.</summary>
public static class FailureTopics
{
    /// <summary>Último nível de retry; uma falha nele vai para a DLQ.</summary>
    public const int MaxRetryLevel = 3;

    public static string Retry(string module, int level) => $"{module}.retry.{level}";

    public static string DeadLetter(string module) => $"{module}.dlq";

    /// <summary>Os quatro tópicos de falha do módulo, na ordem retry.1, retry.2, retry.3, dlq.</summary>
    public static IReadOnlyList<string> All(string module) =>
        [.. Enumerable.Range(1, MaxRetryLevel).Select(level => Retry(module, level)), DeadLetter(module)];
}
