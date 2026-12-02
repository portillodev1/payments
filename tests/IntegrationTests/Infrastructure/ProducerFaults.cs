using System.Collections.Concurrent;
using System.Reflection;
using Confluent.Kafka;

namespace IntegrationTests.Infrastructure;

/// <summary>
/// Gancho de falha do producer (só no projeto de testes, CRS-01): depois do primeiro <c>ProduceAsync</c> bem-sucedido
/// de uma mensagem que satisfaz o filtro armado, lança uma vez, como um processo que cai entre o ack do Kafka e o
/// commit de quem publicou. Também guarda as entregas que satisfazem o filtro.
/// </summary>
public sealed class ProducerFaults
{
    private Func<string, Message<string, string>, bool>? _match;
    private int _crashPending;

    public ConcurrentQueue<DeliveryResult<string, string>> Deliveries { get; } = new();

    public bool Crashed { get; private set; }

    /// <summary>Arma a falha para a próxima mensagem entregue que satisfaça <paramref name="match"/>.</summary>
    public void CrashOnceAfterProduce(Func<string, Message<string, string>, bool> match)
    {
        Deliveries.Clear();
        Crashed = false;
        _match = match;
        Volatile.Write(ref _crashPending, 1);
    }

    internal void AfterProduce(string topic, Message<string, string> message, DeliveryResult<string, string> result)
    {
        if (_match is not { } match || !match(topic, message))
            return;
        Deliveries.Enqueue(result);
        if (Interlocked.Exchange(ref _crashPending, 0) == 1)
        {
            Crashed = true;
            throw new InvalidOperationException("crash simulado depois do produce, antes de gravar processed_at");
        }
    }
}

/// <summary>Decorator do <see cref="IProducer{TKey,TValue}"/> real que consulta o <see cref="ProducerFaults"/>.</summary>
public class FaultyProducer : DispatchProxy
{
    private IProducer<string, string> _inner = default!;
    private ProducerFaults _faults = default!;

    public static IProducer<string, string> Wrap(IProducer<string, string> inner, ProducerFaults faults)
    {
        var proxy = DispatchProxy.Create<IProducer<string, string>, FaultyProducer>();
        var self = (FaultyProducer)(object)proxy;
        self._inner = inner;
        self._faults = faults;
        return proxy;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        object? result;
        try
        {
            result = targetMethod!.Invoke(_inner, args);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            throw ex.InnerException;
        }

        if (targetMethod.Name == nameof(IProducer<string, string>.ProduceAsync)
            && result is Task<DeliveryResult<string, string>> produced)
        {
            var topic = args![0] is TopicPartition tp ? tp.Topic : (string)args[0]!;
            return AfterAsync(produced, topic, (Message<string, string>)args[1]!);
        }

        return result;
    }

    private async Task<DeliveryResult<string, string>> AfterAsync(
        Task<DeliveryResult<string, string>> produced, string topic, Message<string, string> message)
    {
        var result = await produced;
        _faults.AfterProduce(topic, message, result);
        return result;
    }
}
