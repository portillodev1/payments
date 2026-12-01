using BuildingBlocks.Abstractions;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Processing.Infrastructure;

namespace Processing.Module;

public sealed class ProcessingModule : IModule
{
    public string Name => "Processing";

    public void Register(IServiceCollection services, IConfiguration configuration)
    {
        services.AddProcessingInfrastructure();
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
    }
}
