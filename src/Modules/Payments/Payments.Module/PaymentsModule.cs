using BuildingBlocks.Abstractions;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Payments.Application;
using Payments.Infrastructure;

namespace Payments.Module;

public sealed class PaymentsModule : IModule
{
    public string Name => "Payments";

    public void Register(IServiceCollection services, IConfiguration configuration)
    {
        services.AddValidation();
        services.AddPaymentsApplication();
        services.AddPaymentsInfrastructure();
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints) => PaymentsEndpoints.Map(endpoints);
}
