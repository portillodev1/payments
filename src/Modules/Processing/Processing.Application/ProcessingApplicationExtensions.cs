using BuildingBlocks.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Payments.Contracts;

namespace Processing.Application;

public static class ProcessingApplicationExtensions
{
    public static IServiceCollection AddProcessingApplication(this IServiceCollection services)
    {
        services.AddIntegrationEventHandler<PaymentRequested, PaymentRequestedHandler>();
        services.AddIntegrationEventHandler<PaymentStatusCheckRequested, PaymentStatusCheckRequestedHandler>();
        return services;
    }
}
