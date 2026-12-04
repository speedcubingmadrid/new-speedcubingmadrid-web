using Ams.SharedKernel.Domain;
using Ams.SharedKernel.Outbox;

namespace Ams.SharedKernel.Tests;

public class OutboxMessageTests
{
    private sealed class CapturingPublisher : IDomainEventPublisher
    {
        public List<IDomainEvent> Published { get; } = [];

        public Task PublishAsync(IDomainEvent domainEvent, CancellationToken cancellationToken = default)
        {
            Published.Add(domainEvent);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Event_survives_the_outbox_round_trip()
    {
        var original = new SampleHappened(new DateTimeOffset(2026, 11, 15, 10, 0, 0, TimeSpan.Zero), "hello");
        var message = OutboxMessage.From(original);
        var publisher = new CapturingPublisher();

        await OutboxMessageHandler.HandleAsync(message, publisher, CancellationToken.None);

        Assert.Equal(original, Assert.Single(publisher.Published));
        Assert.Equal(original.OccurredAt, message.OccurredAt);
        Assert.Null(message.ProcessedAt);
    }

    [Fact]
    public async Task Unknown_event_type_fails_so_the_attempt_is_counted()
    {
        var message = new OutboxMessage { Id = Guid.NewGuid(), Type = "Nope.Missing, Nope", Payload = "{}" };
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => OutboxMessageHandler.HandleAsync(message, new CapturingPublisher(), CancellationToken.None));
    }
}
