namespace BuildingBlocks.Messaging.Consumer;

/// <summary>Seção <c>Messaging:Retry</c>: atraso de cada nível de retry (<c>retry.1</c>, <c>retry.2</c>, <c>retry.3</c>).</summary>
public sealed class RetryOptions
{
    public const string SectionName = "Messaging:Retry";

    public static readonly TimeSpan[] DefaultDelays = [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(120)];

    /// <summary>Teto de cada atraso: a espera acontece entre dois Consume() e não pode estourar o <c>max.poll.interval.ms</c>.</summary>
    public static readonly TimeSpan MaxDelay = TimeSpan.FromMilliseconds(300_000);

    /// <summary>Vazio usa <see cref="DefaultDelays"/> (o binder de configuração anexaria a um array já preenchido).</summary>
    public TimeSpan[] Delays { get; set; } = [];

    /// <summary>Vazio, ou exatamente um atraso por nível, cada um em [0, 300 s).</summary>
    internal bool IsValid() =>
        Delays.Length == 0
        || (Delays.Length == FailureTopics.MaxRetryLevel && Delays.All(d => d >= TimeSpan.Zero && d < MaxDelay));
}
