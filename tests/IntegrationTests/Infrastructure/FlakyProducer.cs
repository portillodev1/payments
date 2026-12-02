using System.Reflection;
using Confluent.Kafka;

namespace IntegrationTests.Infrastructure;

/// <summary>
/// Producer real com falha injetável (só no projeto de testes): enquanto <see cref="Failing"/> for verdadeiro, todo
/// <c>ProduceAsync</c> lança <see cref="ProduceException{TKey,TValue}"/> sem chegar ao Kafka.
/// </summary>
public class FlakyProducer : DispatchProxy
{
    private IProducer<string, string> _inner = default!;

    public volatile bool Failing;

    public int FailedCalls;

    public static (IProducer<string, string> Producer, FlakyProducer Control) Create(string bootstrapServers)
    {
        var proxy = DispatchProxy.Create<IProducer<string, string>, FlakyProducer>();
        var control = (FlakyProducer)(object)proxy;
        control._inner = new ProducerBuilder<string, string>(new ProducerConfig { BootstrapServers = bootstrapServers }).Build();
        return (proxy, control);
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod!.Name == nameof(IProducer<string, string>.ProduceAsync) && Failing)
        {
            Interlocked.Increment(ref FailedCalls);
            return Task.FromException<DeliveryResult<string, string>>(new ProduceException<string, string>(
                new Error(ErrorCode.Local_MsgTimedOut, "falha simulada do producer"),
                new DeliveryResult<string, string>()));
        }

        try
        {
            return targetMethod.Invoke(_inner, args);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            throw ex.InnerException;
        }
    }
}
