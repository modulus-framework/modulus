using System.Diagnostics.Metrics;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Modulus.Messaging;
using Modulus.Messaging.Outbox.EntityFrameworkCore;
using Xunit;

namespace Modulus.Messaging.Outbox.EntityFrameworkCore.Tests;

[Trait("Category", "Unit")]
public sealed class OutboxFailureTests : IDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly DbContextOptions<OutboxTestDb> _options;
    private readonly FlakyTransport _transport = new();
    private DateTime _enqueued = DateTime.UtcNow.AddMinutes(-1);

    public OutboxFailureTests()
    {
        _connection.Open();
        _options = new DbContextOptionsBuilder<OutboxTestDb>().UseSqlite(_connection).Options;
        using var db = new OutboxTestDb(_options);
        db.Database.EnsureCreated();
    }

    public void Dispose() => _connection.Dispose();

    [Fact]
    public async Task A_message_the_broker_refuses_does_not_hold_back_the_others()
    {
        var poison = Add("poison");
        var healthy = Enumerable.Range(0, 9).Select(_ => Add("ok")).ToList();

        var sent = await Dispatch(new EfOutboxOptions());

        sent.Should().Be(9);
        _transport.Sent.Should().BeEquivalentTo(healthy);
        var left = Rows().Should().ContainSingle().Subject;
        left.MessageId.Should().Be(poison);
        left.Attempts.Should().Be(1);
        left.NextAttemptAt.Should().BeAfter(DateTime.UtcNow);
        left.LockToken.Should().BeNull();
        left.LastError.Should().Contain("refused");
    }

    [Fact]
    public async Task A_message_is_parked_after_the_last_attempt()
    {
        Add("poison");
        var options = new EfOutboxOptions { MaxSendAttempts = 3, RetryDelay = TimeSpan.FromMilliseconds(1), MaxRetryDelay = TimeSpan.FromMilliseconds(2) };

        for (var round = 0; round < 5; round++)
        {
            await Dispatch(options);
            await Task.Delay(20);
        }

        var row = Rows().Should().ContainSingle().Subject;
        row.Parked.Should().BeTrue();
        row.Attempts.Should().Be(3);
    }

    [Fact]
    public async Task A_round_stops_when_every_send_fails_and_leaves_the_rest_untried()
    {
        for (var i = 0; i < 12; i++)
        {
            Add("poison");
        }

        await Dispatch(new EfOutboxOptions());

        _transport.Calls.Should().Be(5);
        Rows().Count(r => r.Attempts == 0 && r.LockToken == null).Should().Be(7);
    }

    [Fact]
    public async Task A_row_that_cannot_be_read_is_parked()
    {
        Add("ok", body: "not json");
        var healthy = Add("ok");

        await Dispatch(new EfOutboxOptions());

        _transport.Sent.Should().Equal(healthy);
        Rows().Should().ContainSingle().Which.Parked.Should().BeTrue();
    }

    [Fact]
    public async Task A_failed_row_holds_back_later_rows_of_its_endpoint_and_key()
    {
        var first = Add("orders", partition: "a");
        var second = Add("orders", partition: "a");
        _transport.Refuse = first;
        var options = new EfOutboxOptions { RetryDelay = TimeSpan.FromMilliseconds(100), MaxRetryDelay = TimeSpan.FromMilliseconds(100) };

        await Dispatch(options);
        await Dispatch(options);
        _transport.Sent.Should().BeEmpty();

        _transport.Refuse = null;
        await Task.Delay(150);
        await Dispatch(options);
        await Dispatch(options);

        _transport.Sent.Should().Equal(first, second);
    }

    [Fact]
    public async Task Replaying_makes_the_oldest_parked_rows_of_an_endpoint_due_again()
    {
        var first = Add("orders");
        var second = Add("orders");
        var other = Add("invoices");
        await using (var db = new OutboxTestDb(_options))
        {
            await db.Set<OutboxRecord>().ExecuteUpdateAsync(s => s
                .SetProperty(r => r.Parked, true)
                .SetProperty(r => r.Attempts, 100));
        }

        await using (var db = new OutboxTestDb(_options))
        {
            (await new EfParkedOutbox<OutboxTestDb>(db).ReplayParkedAsync("orders", 1)).Should().Be(1);
        }

        var rows = Rows();
        rows.Single(r => r.MessageId == first).Should().Match<OutboxRecord>(r => !r.Parked && r.Attempts == 0);
        rows.Where(r => r.MessageId == second || r.MessageId == other).Should().OnlyContain(r => r.Parked);
    }

    [Fact]
    public async Task A_message_is_not_stamped_before_a_waiting_one_of_its_key()
    {
        // As left by a replica whose clock runs an hour ahead.
        _enqueued = DateTime.UtcNow.AddHours(1);
        var first = Add("orders", partition: "a");

        var second = Guid.CreateVersion7();
        await using (var db = new OutboxTestDb(_options))
        {
            await new EfMessageOutbox<OutboxTestDb>(db).Add(
                new MessageEnvelope(second, "orders", new PriceQuoteRequested(Guid.NewGuid()),
                    new Dictionary<string, string> { [MessagingHeaders.PartitionKey] = "a" }),
                CancellationToken.None);
            await db.SaveChangesAsync();
        }

        var rows = Rows();
        rows.Single(r => r.MessageId == second).EnqueuedAt.Should().BeAfter(rows.Single(r => r.MessageId == first).EnqueuedAt);
    }

    [Fact]
    public async Task Messages_published_at_once_on_one_scope_are_all_stored()
    {
        await using (var db = new OutboxTestDb(_options))
        {
            var outbox = new EfMessageOutbox<OutboxTestDb>(db);
            await Task.WhenAll(Enumerable.Range(0, 20).Select(i => Task.Run(() => outbox.Add(
                new MessageEnvelope(Guid.CreateVersion7(), "orders", new PriceQuoteRequested(Guid.NewGuid()),
                    new Dictionary<string, string> { [MessagingHeaders.PartitionKey] = $"key-{i % 3}" }),
                CancellationToken.None))));
            await db.SaveChangesAsync();
        }

        Rows().Should().HaveCount(20).And.OnlyHaveUniqueItems(r => r.EnqueuedAt);
    }

    [Fact]
    public async Task A_parked_message_is_counted()
    {
        var endpoint = "poison-" + Guid.NewGuid().ToString("N");
        _transport.Refuse = Add(endpoint);
        var counted = 0L;
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter.Name == "Modulus.Messaging" && instrument.Name == "messaging.outbox.parked.messages")
            {
                l.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, value, tags, _) =>
        {
            foreach (var tag in tags)
            {
                if (tag.Value as string == endpoint)
                {
                    counted += value;
                }
            }
        });
        listener.Start();

        await Dispatch(new EfOutboxOptions { MaxSendAttempts = 1 });

        counted.Should().Be(1);
    }

    private Guid Add(string endpoint, string body = "{}", string? partition = null)
    {
        using var db = new OutboxTestDb(_options);
        var id = Guid.CreateVersion7();
        _enqueued = _enqueued.AddMilliseconds(1);
        db.Add(new OutboxRecord
        {
            MessageId = id,
            Endpoint = endpoint,
            MessageType = typeof(PriceQuoteRequested).AssemblyQualifiedName!,
            Body = body,
            EnqueuedAt = _enqueued,
            PartitionKey = partition,
        });
        db.SaveChanges();
        return id;
    }

    private async Task<int> Dispatch(EfOutboxOptions options)
    {
        await using var db = new OutboxTestDb(_options);
        return await OutboxDispatch.DispatchOnceAsync(db, _transport, options, NullLogger.Instance, CancellationToken.None);
    }

    private List<OutboxRecord> Rows()
    {
        using var db = new OutboxTestDb(_options);
        return [.. db.Set<OutboxRecord>().AsNoTracking()];
    }

    private sealed class FlakyTransport : IMessageTransport
    {
        public List<Guid> Sent { get; } = [];
        public int Calls { get; private set; }
        public bool Healthy { get; set; }
        public Guid? Refuse { get; set; }

        public Task Send(MessageEnvelope envelope, CancellationToken cancellationToken)
        {
            Calls++;
            if (envelope.MessageId == Refuse || (!Healthy && envelope.Endpoint == "poison"))
            {
                throw new InvalidOperationException("The broker refused the message.");
            }

            Sent.Add(envelope.MessageId);
            return Task.CompletedTask;
        }

        public Task Start(IReadOnlyCollection<string> endpoints, Func<MessageEnvelope, CancellationToken, Task> receive, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task Stop(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task Redeliver(MessageEnvelope envelope, TimeSpan delay, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task MoveToError(MessageEnvelope envelope, Exception exception, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task MoveToSkipped(MessageEnvelope envelope, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
