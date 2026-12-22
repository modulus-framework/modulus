namespace Modulus.Messaging.Outbox.EntityFrameworkCore;

public sealed class EfOutboxOptions
{
    /// <summary>How long the dispatcher waits when the outbox is empty.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>Messages claimed per dispatch round.</summary>
    public int BatchSize { get; set; } = 100;

    /// <summary>How long a claim lasts. A dispatcher that dies mid-batch loses its claim after this.</summary>
    public TimeSpan LeaseDuration { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>False when the host runs <see cref="OutboxDispatch"/> itself, for example in a dedicated job.</summary>
    public bool RunDispatcher { get; set; } = true;

    /// <summary>
    /// Failed sends after which a row is parked. The default, with the default delays, rides out a broker outage of
    /// about eight hours.
    /// </summary>
    public int MaxSendAttempts { get; set; } = 100;

    /// <summary>The wait after the first failed send. It doubles with each further failure.</summary>
    public TimeSpan RetryDelay { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>The longest wait between two attempts.</summary>
    public TimeSpan MaxRetryDelay { get; set; } = TimeSpan.FromMinutes(5);
}
