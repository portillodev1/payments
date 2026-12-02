using BuildingBlocks.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Payments.Application.Create;
using Payments.Application.Results;
using Payments.Application.StuckCheck;
using Processing.Contracts;

namespace Payments.Application;

public static class PaymentsApplicationExtensions
{
    public static IServiceCollection AddPaymentsApplication(this IServiceCollection services)
    {
        services.AddScoped<CreatePaymentHandler>();
        services.AddIntegrationEventHandler<PaymentAuthorized, PaymentAuthorizedHandler>();
        services.AddIntegrationEventHandler<PaymentDeclined, PaymentDeclinedHandler>();

        services.AddOptions<StuckCheckOptions>()
            .BindConfiguration(StuckCheckOptions.SectionName)
            .Validate(o => o.Interval > TimeSpan.Zero && o.Threshold > TimeSpan.Zero && o.BatchSize > 0,
                $"{StuckCheckOptions.SectionName}: Interval, Threshold e BatchSize precisam ser positivos.")
            .ValidateOnStart();
        services.AddSingleton<StuckPaymentScanner>();
        services.AddHostedService(sp => sp.GetRequiredService<StuckPaymentScanner>());
        return services;
    }
}
