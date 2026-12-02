using System.Text.Json;
using Microsoft.Extensions.Logging;
using Payments.Application.Idempotency;
using StackExchange.Redis;

namespace Payments.Infrastructure.Redis;

/// <summary>
/// Lock (<c>idem:lock:&lt;merchantId&gt;:&lt;chave&gt;</c>, <c>SET NX PX 10000</c> com token próprio) e cache de resposta
/// (<c>idem:resp:&lt;merchantId&gt;:&lt;chave&gt;</c>, TTL 24 h) no Redis. Toda falha do Redis vira warning: o lock fica
/// <see cref="LockStatus.Unavailable"/> e o cache vazio, e o Postgres segura a idempotência sozinho (LCK-05).
/// </summary>
internal sealed class RedisIdempotencyStore(IConnectionMultiplexer redis, ILogger<RedisIdempotencyStore> logger)
    : IIdempotencyLock, IIdempotencyCache
{
    public static readonly TimeSpan LockTtl = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan ResponseTtl = TimeSpan.FromHours(24);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // Só o dono apaga o lock: um lock expirado e readquirido por outra requisição não é liberado (LCK-03).
    private const string ReleaseScript = """
        if redis.call('get', KEYS[1]) == ARGV[1] then
            return redis.call('del', KEYS[1])
        end
        return 0
        """;

    public static string LockKey(string merchantId, string key) => $"idem:lock:{merchantId}:{key}";

    public static string ResponseKey(string merchantId, string key) => $"idem:resp:{merchantId}:{key}";

    public async Task<LockLease> TryAcquireAsync(string merchantId, string key, CancellationToken ct)
    {
        var lockKey = LockKey(merchantId, key);
        var token = Guid.NewGuid().ToString("N");
        try
        {
            var acquired = await redis.GetDatabase().StringSetAsync(lockKey, token, LockTtl, When.NotExists);
            return acquired
                ? new LockLease(LockStatus.Acquired, () => ReleaseAsync(lockKey, token))
                : new LockLease(LockStatus.Busy);
        }
        catch (RedisException ex)
        {
            logger.LogWarning(ex, "Redis indisponível para o lock {LockKey}; seguindo só com o Postgres", lockKey);
            return new LockLease(LockStatus.Unavailable);
        }
    }

    public async Task<CachedIdempotentResponse?> GetAsync(string merchantId, string key, CancellationToken ct)
    {
        try
        {
            var value = await redis.GetDatabase().StringGetAsync(ResponseKey(merchantId, key));
            return value.IsNullOrEmpty ? null : JsonSerializer.Deserialize<CachedIdempotentResponse>(value.ToString(), Json);
        }
        catch (RedisException ex)
        {
            logger.LogWarning(ex, "Redis indisponível para ler o cache de idempotência; usando o Postgres");
            return null;
        }
    }

    public async Task SetAsync(string merchantId, string key, CachedIdempotentResponse response, CancellationToken ct)
    {
        try
        {
            await redis.GetDatabase().StringSetAsync(
                ResponseKey(merchantId, key), JsonSerializer.Serialize(response, Json), ResponseTtl, When.Always);
        }
        catch (RedisException ex)
        {
            logger.LogWarning(ex, "Redis indisponível para gravar o cache de idempotência");
        }
    }

    private async ValueTask ReleaseAsync(string lockKey, string token)
    {
        try
        {
            await redis.GetDatabase().ScriptEvaluateAsync(ReleaseScript, [lockKey], [token]);
        }
        catch (RedisException ex)
        {
            // O lock expira sozinho pelo TTL.
            logger.LogWarning(ex, "Falha ao liberar o lock {LockKey}; ele expira pelo TTL", lockKey);
        }
    }
}
