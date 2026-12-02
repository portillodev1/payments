namespace Processing.Infrastructure.Acquirer;

/// <summary>Política de resiliência do HttpClient do adquirente, seção <c>Acquirer:Resilience</c> (RSL-06).</summary>
internal sealed class AcquirerResilienceOptions
{
    public const string Section = "Acquirer:Resilience";

    /// <summary>Retentativas depois da primeira tentativa (3 = 4 tentativas).</summary>
    public int MaxRetryAttempts { get; set; } = 3;

    /// <summary>Base do backoff exponencial com jitter.</summary>
    public TimeSpan BaseDelay { get; set; } = TimeSpan.FromMilliseconds(200);

    public TimeSpan AttemptTimeout { get; set; } = TimeSpan.FromSeconds(2);

    public TimeSpan TotalTimeout { get; set; } = TimeSpan.FromSeconds(15);

    public double FailureRatio { get; set; } = 0.5;

    public int MinimumThroughput { get; set; } = 10;

    public TimeSpan SamplingDuration { get; set; } = TimeSpan.FromSeconds(30);

    public TimeSpan BreakDuration { get; set; } = TimeSpan.FromSeconds(15);
}
