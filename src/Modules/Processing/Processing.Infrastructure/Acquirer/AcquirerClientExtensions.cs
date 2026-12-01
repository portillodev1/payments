using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Processing.Application.Acquirer;

namespace Processing.Infrastructure.Acquirer;

public static class AcquirerClientExtensions
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    /// <summary>HttpClient tipado para o adquirente: <c>Acquirer:BaseUrl</c> e timeout de 5 s, sem retry (fase 1).</summary>
    public static IServiceCollection AddAcquirerClient(this IServiceCollection services)
    {
        // BaseAddress lida na criação do client: testes sobrescrevem a configuração depois do Register.
        services.AddHttpClient<IAcquirerClient, AcquirerClient>((sp, client) =>
        {
            client.BaseAddress = new Uri(sp.GetRequiredService<IConfiguration>()["Acquirer:BaseUrl"]
                ?? throw new InvalidOperationException("Configuração 'Acquirer:BaseUrl' ausente."));
            client.Timeout = Timeout;
        });
        return services;
    }
}
