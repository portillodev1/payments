using BuildingBlocks.Abstractions;
using BuildingBlocks.Messaging;
using BuildingBlocks.Messaging.Topics;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Payments.Contracts;
using Processing.Application;
using Processing.Contracts;
using Processing.Infrastructure;

namespace Processing.Module;

public sealed class ProcessingModule : IModule
{
    public const string ConsumerGroup = "processing";

    public string Name => "Processing";

    public void Register(IServiceCollection services, IConfiguration configuration)
    {
        services.AddProcessingApplication();
        services.AddProcessingInfrastructure();
        services.AddProcessingConsumer(
            ConsumerGroup, PaymentsTopics.PaymentRequested, PaymentsTopics.PaymentStatusCheckRequested);
        services.AddKafkaTopics(ProcessingTopics.PaymentAuthorized, ProcessingTopics.PaymentDeclined);
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints) => endpoints.MapProcessingDeadLetterAdmin(ConsumerGroup);
}
