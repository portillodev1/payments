namespace Payments.Application.StuckCheck;

/// <summary>Seção <c>Payments:StuckCheck</c> da varredura de pagamentos presos (STK-06).</summary>
public sealed class StuckCheckOptions
{
    public const string SectionName = "Payments:StuckCheck";

    /// <summary>Intervalo entre duas varreduras.</summary>
    public TimeSpan Interval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Tempo em <c>Pending</c> (e desde a última reconsulta) para o pagamento contar como preso.</summary>
    public TimeSpan Threshold { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>Máximo de pagamentos reconsultados por varredura.</summary>
    public int BatchSize { get; set; } = 100;
}
