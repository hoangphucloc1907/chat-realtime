using System.Collections.Concurrent;
using System.Diagnostics.Metrics;

namespace ChatCore.Notification.Infrastructure;

internal sealed class PushServiceMetrics
{
    private readonly ConcurrentDictionary<string, bool> _circuits = new();

    public PushServiceMetrics(IMeterFactory meters) =>
        meters.Create("ChatCore.Notification").CreateObservableGauge(
            "chat_push_circuit_open",
            () => _circuits.Select(circuit => new Measurement<int>(
                circuit.Value ? 1 : 0, new KeyValuePair<string, object?>("service", circuit.Key))));

    /// <param name="service">The entry of Push__AllowedHosts, so there are only a few.</param>
    /// <param name="isOpen">Nothing is sent there.</param>
    public void SetCircuit(string service, bool isOpen) => _circuits[service] = isOpen;
}
