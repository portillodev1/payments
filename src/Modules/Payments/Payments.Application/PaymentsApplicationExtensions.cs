using Microsoft.Extensions.DependencyInjection;
using Payments.Application.Create;

namespace Payments.Application;

public static class PaymentsApplicationExtensions
{
    public static IServiceCollection AddPaymentsApplication(this IServiceCollection services)
    {
        services.AddScoped<CreatePaymentHandler>();
        return services;
    }
}
