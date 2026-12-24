namespace Modulus.Messaging;

/// <summary>
/// The transaction one consume attempt runs in. Begin before the consumer, Commit after it succeeds, Rollback
/// when it fails. The consumer's writes, the inbox record and any outgoing messages in the outbox commit together
/// (RULE-06), and a failure rolls all of them back.
/// </summary>
public interface IConsumeUnitOfWork
{
    /// <summary>
    /// Runs one whole attempt, Begin to Commit or Rollback. A store that needs the transaction to live inside something of its
    /// own (EF Core's execution strategy) overrides this. It must run <paramref name="attempt"/> once: a retry is the bus's
    /// decision, and gets a new scope.
    /// </summary>
    Task Execute(Func<Task> attempt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(attempt);
        return attempt();
    }

    Task Begin(CancellationToken cancellationToken);

    Task Commit(CancellationToken cancellationToken);

    Task Rollback(CancellationToken cancellationToken);
}
