namespace Modulus.Messaging;

/// <summary>
/// The parked rows of an outbox: messages it gave up sending. They stay in the table until an operator fixes the cause
/// and replays them. Registered by the outbox packages.
/// </summary>
public interface IParkedOutbox
{
    /// <summary>Makes up to <paramref name="limit"/> of the oldest parked rows of an endpoint due again and returns how many.</summary>
    Task<int> ReplayParkedAsync(string endpoint, int limit, CancellationToken cancellationToken = default);
}
