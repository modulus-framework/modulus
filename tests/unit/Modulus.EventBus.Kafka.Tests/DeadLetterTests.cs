namespace Modulus.EventBus.Kafka.Tests;

using System.Reflection;
using global::Confluent.Kafka;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Modulus.EventBus.Kafka;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Modulus.Events;
using Modulus.Events.Abstractions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Xunit;

[Trait("Category", "Unit")]
public sealed class DeadLetterTests
{
    [Fact]
    public async Task A_message_whose_dead_letter_write_fails_is_not_committed_past()
    {
        using var stop = new CancellationTokenSource();
        var consumer = Substitute.For<IConsumer<string, string>>();
        var message = new ConsumeResult<string, string>
        {
            Topic = "modulus.orders",
            Partition = new Partition(0),
            Offset = new Offset(7),
            Message = new Message<string, string> { Key = "k", Value = "not an envelope" },
        };
        var reads = 0;
        consumer.Consume(Arg.Any<CancellationToken>()).Returns(_ =>
        {
            if (reads++ == 0)
            {
                return message;
            }

            stop.Cancel();
            throw new OperationCanceledException(stop.Token);
        });
        var dlq = Substitute.For<IProducer<string, string>>();
        dlq.ProduceAsync(Arg.Any<string>(), Arg.Any<Message<string, string>>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new KafkaException(ErrorCode.TopicAuthorizationFailed));

        using var sut = new KafkaEventConsumer(
            Options.Create(new KafkaOptions { EnableDlq = true, RedeliveryMaxBackoffMs = 1 }),
            NullLogger<KafkaEventConsumer>.Instance,
            Substitute.For<IServiceScopeFactory>(),
            Substitute.For<IIntegrationEventRegistry>(),
            Substitute.For<IMessageSerializer>());
        const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(KafkaEventConsumer).GetField("_dlqProducer", Hidden)!.SetValue(sut, dlq);

        await (Task)typeof(KafkaEventConsumer).GetMethod("ConsumeAsync", Hidden)!
            .Invoke(sut, [consumer, new List<string> { message.Topic }, stop.Token])!;

        consumer.DidNotReceive().Commit(Arg.Any<ConsumeResult<string, string>>());
        consumer.Received().Seek(new TopicPartitionOffset(message.TopicPartition, message.Offset));
    }
}
