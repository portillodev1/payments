using BuildingBlocks.Abstractions;
using BuildingBlocks.Messaging;
using BuildingBlocks.Messaging.DeadLetters;
using Gateway.Host;
using Payments.Module;
using Processing.Module;

// Modos: sem argumento (ou só opções --chave=valor) sobe a API; "migrate" aplica migrations, cria tópicos e sai.
var mode = args.FirstOrDefault();
if (mode is not null && mode != MigrateCommand.Mode && !mode.StartsWith("--", StringComparison.Ordinal))
{
    using var loggerFactory = LoggerFactory.Create(b => b.AddConsole());
    loggerFactory.CreateLogger("Gateway.Host").LogError(
        "Modo desconhecido '{Mode}'. Modos aceitos: (nenhum) | {Migrate}; opções de configuração no formato --chave=valor.",
        mode, MigrateCommand.Mode);
    return 2;
}

var isMigrate = mode == MigrateCommand.Mode;
var builder = WebApplication.CreateBuilder(isMigrate ? args[1..] : args);

IModule[] all = [new PaymentsModule(), new ProcessingModule()];
var enabled = builder.Configuration.GetSection("Modules:Enabled").Get<string[]>() ?? [];
var modules = all.Where(m => enabled.Contains(m.Name, StringComparer.OrdinalIgnoreCase)).ToArray();

builder.Services.AddKafkaMessaging(builder.Configuration);
foreach (var m in modules) m.Register(builder.Services, builder.Configuration);

builder.Services.AddOpenApi();
builder.Services.AddProblemDetails();
builder.Services.AddHealthChecks();

var app = builder.Build();

if (isMigrate)
{
    // O host é construído mas nunca iniciado: nenhum hosted service (consumers, outbox) roda e nenhuma porta abre.
    var exitCode = await MigrateCommand.RunAsync(app.Services, CancellationToken.None);
    await app.DisposeAsync();
    return exitCode;
}

app.MapOpenApi();
app.MapHealthChecks("/health");
app.UseAdminApiKey();
foreach (var m in modules) m.MapEndpoints(app);
app.Run();
return 0;

public partial class Program;
