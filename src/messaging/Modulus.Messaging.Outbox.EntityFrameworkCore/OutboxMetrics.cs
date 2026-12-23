using System.Diagnostics.Metrics;

namespace Modulus.Messaging.Outbox.EntityFrameworkCore;

/// <summary>Alert on this: a parked message is not sent again until an operator replays it.</summary>
internal static class OutboxMetrics
{
    private static readonly Meter Meter = new("Modulus.Messaging");
    private static readonly Counter<long> ParkedMessages = Meter.CreateCounter<long>("messaging.outbox.parked.messages", "{message}");

    public static void Parked(string endpoint) =>
        ParkedMessages.Add(1, new KeyValuePair<string, object?>("messaging.destination.name", endpoint));
}
