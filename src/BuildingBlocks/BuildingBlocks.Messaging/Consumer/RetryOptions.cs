namespace BuildingBlocks.Messaging.Consumer;

/// <summary>Seção <c>Messaging:Retry</c>: atraso de cada nível de retry (<c>retry.1</c>, <c>retry.2</c>, <c>retry.3</c>).</summary>
public sealed class RetryOptions
{
    public const string SectionName = "Messaging:Retry";

    public static readonly TimeSpan[] DefaultDelays = [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(120)];

    /// <summary>Vazio usa <see cref="DefaultDelays"/> (o binder de configuração anexaria a um array já preenchido).</summary>
    public TimeSpan[] Delays { get; set; } = [];
}
