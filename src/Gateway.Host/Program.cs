using BuildingBlocks.Abstractions;
using BuildingBlocks.Messaging;
using BuildingBlocks.Messaging.DeadLetters;
using Payments.Module;
using Processing.Module;

var builder = WebApplication.CreateBuilder(args);

IModule[] all = [new PaymentsModule(), new ProcessingModule()];
var enabled = builder.Configuration.GetSection("Modules:Enabled").Get<string[]>() ?? [];
var modules = all.Where(m => enabled.Contains(m.Name, StringComparer.OrdinalIgnoreCase)).ToArray();

builder.Services.AddKafkaMessaging(builder.Configuration);
foreach (var m in modules) m.Register(builder.Services, builder.Configuration);

builder.Services.AddOpenApi();
builder.Services.AddProblemDetails();
builder.Services.AddHealthChecks();

var app = builder.Build();
app.MapOpenApi();
app.MapHealthChecks("/health");
app.UseAdminApiKey();
foreach (var m in modules) m.MapEndpoints(app);
app.Run();

public partial class Program;