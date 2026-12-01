using BuildingBlocks.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Payments.Application.Create;
using Payments.Application.Results;
using Processing.Contracts;

namespace Payments.Application;

public static class PaymentsApplicationExtensions
{
    public static IServiceCollection AddPaymentsApplication(this IServiceCollection services)
    {
        services.AddScoped<CreatePaymentHandler>();
        services.AddIntegrationEventHandler<PaymentAuthorized, PaymentAuthorizedHandler>();
        services.AddIntegrationEventHandler<PaymentDeclined, PaymentDeclinedHandler>();
        return services;
    }
}
