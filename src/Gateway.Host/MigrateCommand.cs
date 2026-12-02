using BuildingBlocks.Messaging.Topics;
using BuildingBlocks.Persistence;

namespace Gateway.Host;

/// <summary>
/// Modo <c>migrate</c> (MIG-01..04): aplica as migrations de cada módulo habilitado e cria os tópicos Kafka que
/// faltam. Sai com 0 quando tudo já está no estado desejado e com 1 em qualquer falha (banco ou Kafka fora).
/// </summary>
internal static class MigrateCommand
{
    public const string Mode = "migrate";

    public static async Task<int> RunAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("Gateway.Host.Migrate");
        try
        {
            foreach (var migrator in services.GetServices<IDatabaseMigrator>())
            {
                logger.LogInformation("Aplicando migrations de {DbContext}.", migrator.Name);
                await migrator.MigrateAsync(cancellationToken);
            }

            await services.GetRequiredService<IKafkaTopicProvisioner>().EnsureTopicsAsync(cancellationToken);
            logger.LogInformation("migrate concluído.");
            return 0;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "migrate falhou: {Message}", ex.Message);
            return 1;
        }
    }
}
