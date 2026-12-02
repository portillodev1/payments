using System.Collections.Concurrent;

/// <summary>Resultado de autorização guardado por <c>Idempotency-Key</c> (em memória; reiniciar perde o histórico).</summary>
internal sealed record StoredAuthorization(string Status, string? TransactionId, string? Reason)
{
    public object ToBody() => Status == "approved"
        ? new { status = Status, transactionId = TransactionId }
        : new { status = Status, reason = Reason };
}

/// <summary>
/// Guarda o resultado de cada chave e serializa chamadas concorrentes da mesma chave (AQI-02).
/// Falha técnica (503) nunca é guardada (AQI-03). O contador do <c>tok_flaky</c> é por chave (AQI-04).
/// </summary>
internal sealed class AuthorizationStore
{
    private readonly ConcurrentDictionary<string, StoredAuthorization> _results = new();
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new();
    private readonly ConcurrentDictionary<string, int> _flakyCalls = new();

    public StoredAuthorization? Find(string key) => _results.GetValueOrDefault(key);

    public void Save(string key, StoredAuthorization result) => _results[key] = result;

    /// <summary>Incrementa e devolve quantas chamadas <c>tok_flaky</c> a chave já recebeu.</summary>
    public int CountFlakyCall(string key) => _flakyCalls.AddOrUpdate(key, 1, (_, n) => n + 1);

    public async Task<IDisposable> LockAsync(string key, CancellationToken ct)
    {
        var gate = _locks.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        return new Release(gate);
    }

    private sealed class Release(SemaphoreSlim gate) : IDisposable
    {
        public void Dispose() => gate.Release();
    }
}
