using BuildingBlocks.Abstractions;
using BuildingBlocks.Messaging;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Payments.Application;
using Payments.Infrastructure;
using Processing.Contracts;

namespace Payments.Module;

public sealed class PaymentsModule : IModule
{
    public const string ConsumerGroup = "payments";

    public string Name => "Payments";

    public void Register(IServiceCollection services, IConfiguration configuration)
    {
        services.AddValidation();
        services.AddPaymentsApplication();
        services.AddPaymentsInfrastructure();
        services.AddPaymentsConsumer(ConsumerGroup, ProcessingTopics.PaymentAuthorized, ProcessingTopics.PaymentDeclined);
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        PaymentsEndpoints.Map(endpoints);
        endpoints.MapPaymentsDeadLetterAdmin(ConsumerGroup);
    }
}
