namespace Payments.Application.Idempotency;

/// <summary>Lock distribuído por (lojista, chave) que serializa requisições concorrentes (LCK-01).</summary>
public interface IIdempotencyLock
{
    /// <summary>Nunca lança: com o Redis fora devolve <see cref="LockStatus.Unavailable"/> (LCK-05).</summary>
    Task<LockLease> TryAcquireAsync(string merchantId, string key, CancellationToken ct);
}

public enum LockStatus
{
    Acquired,
    Busy,
    Unavailable,
}

/// <summary>Resultado do <see cref="IIdempotencyLock"/>; descartar libera o lock se ele foi adquirido (LCK-03).</summary>
public sealed class LockLease(LockStatus status, Func<ValueTask>? release = null) : IAsyncDisposable
{
    public LockStatus Status => status;

    public ValueTask DisposeAsync() => release?.Invoke() ?? ValueTask.CompletedTask;
}
