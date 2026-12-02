using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;
using Polly;
using Processing.Application.Acquirer;

namespace Processing.Infrastructure.Acquirer;

public static class AcquirerClientExtensions
{
    /// <summary>
    /// HttpClient tipado para o adquirente (<c>Acquirer:BaseUrl</c>) com o pipeline de resiliência
    /// total timeout → retry (exponencial + jitter) → circuit breaker → timeout por tentativa.
    /// Retenta 5xx, 408, 429, timeout e <see cref="HttpRequestException"/>; outros 4xx não (RSL-04).
    /// O <see cref="HttpClient.Timeout"/> fica infinito: quem corta é o pipeline.
    /// </summary>
    public static IServiceCollection AddAcquirerClient(this IServiceCollection services)
    {
        services.AddOptions<AcquirerResilienceOptions>().BindConfiguration(AcquirerResilienceOptions.Section);

        // BaseAddress lida na criação do client: testes sobrescrevem a configuração depois do Register.
        services.AddHttpClient<IAcquirerClient, AcquirerClient>((sp, client) =>
            {
                client.BaseAddress = new Uri(sp.GetRequiredService<IConfiguration>()["Acquirer:BaseUrl"]
                    ?? throw new InvalidOperationException("Configuração 'Acquirer:BaseUrl' ausente."));
                client.Timeout = System.Threading.Timeout.InfiniteTimeSpan;
            })
            .AddResilienceHandler("acquirer", (pipeline, context) =>
            {
                var options = context.ServiceProvider.GetRequiredService<IOptions<AcquirerResilienceOptions>>().Value;
                pipeline
                    .AddTimeout(options.TotalTimeout)
                    .AddRetry(new HttpRetryStrategyOptions
                    {
                        MaxRetryAttempts = options.MaxRetryAttempts,
                        BackoffType = DelayBackoffType.Exponential,
                        UseJitter = true,
                        Delay = options.BaseDelay,
                    })
                    .AddCircuitBreaker(new HttpCircuitBreakerStrategyOptions
                    {
                        FailureRatio = options.FailureRatio,
                        MinimumThroughput = options.MinimumThroughput,
                        SamplingDuration = options.SamplingDuration,
                        BreakDuration = options.BreakDuration,
                    })
                    .AddTimeout(options.AttemptTimeout);
            });
        return services;
    }
}
