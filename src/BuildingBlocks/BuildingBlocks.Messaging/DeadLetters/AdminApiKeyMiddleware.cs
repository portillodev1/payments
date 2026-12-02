using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;

namespace BuildingBlocks.Messaging.DeadLetters;

public static class AdminApiKeyExtensions
{
    public const string HeaderName = "X-Admin-Key";
    public const string ConfigKey = "Admin:ApiKey";

    /// <summary>
    /// Protege <c>/admin/*</c>: exige o header <c>X-Admin-Key</c> igual a <c>Admin:ApiKey</c> (comparação em tempo
    /// constante). Sem chave configurada, responde 401 a tudo (falha fechada). Registre antes de mapear os endpoints.
    /// </summary>
    public static IApplicationBuilder UseAdminApiKey(this IApplicationBuilder app) => app.UseMiddleware<AdminApiKeyMiddleware>();
}

internal sealed class AdminApiKeyMiddleware(RequestDelegate next, IConfiguration configuration)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (!context.Request.Path.StartsWithSegments("/admin") || IsAuthorized(context))
        {
            await next(context);
            return;
        }

        await Results.Problem(
            title: "Chave de administração ausente ou inválida",
            statusCode: StatusCodes.Status401Unauthorized).ExecuteAsync(context);
    }

    private bool IsAuthorized(HttpContext context)
    {
        var expected = configuration[AdminApiKeyExtensions.ConfigKey];
        if (string.IsNullOrWhiteSpace(expected))
            return false;

        var provided = context.Request.Headers[AdminApiKeyExtensions.HeaderName].ToString();
        // Hash antes de comparar: tamanhos iguais, então nem o comprimento da chave vaza pelo tempo.
        return CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(provided)),
            SHA256.HashData(Encoding.UTF8.GetBytes(expected)));
    }
}
