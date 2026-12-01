namespace IntegrationTests.Infrastructure;

/// <summary>Espera resultado assíncrono por polling com timeout (rules/testing.md: nunca Task.Delay fixo).</summary>
public static class Poll
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);

    public static async Task<T> UntilAsync<T>(Func<Task<T>> probe, Func<T, bool> done, string what, TimeSpan? timeout = null)
    {
        var limit = timeout ?? DefaultTimeout;
        var deadline = DateTime.UtcNow + limit;
        T last;
        do
        {
            last = await probe();
            if (done(last))
                return last;
            await Task.Delay(100);
        }
        while (DateTime.UtcNow < deadline);

        throw new TimeoutException($"Timeout de {limit.TotalSeconds}s esperando: {what}. Último valor: {last}");
    }
}
