using Ams.SharedKernel.Domain;

namespace Ams.SharedKernel.Tests;

public sealed record SampleHappened(DateTimeOffset OccurredAt, string Name) : DomainEvent(OccurredAt);

public sealed class SampleAggregate(Guid id) : AggregateRoot<Guid>(id)
{
    public void Do(TimeProvider time) => Raise(new SampleHappened(time.GetUtcNow(), "done"));
}

public class AggregateRootTests
{
    [Fact]
    public void Raised_events_are_collected_and_can_be_cleared()
    {
        var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(new DateTimeOffset(2026, 11, 15, 10, 0, 0, TimeSpan.Zero));
        var aggregate = new SampleAggregate(Guid.NewGuid());

        aggregate.Do(time);

        var evt = Assert.IsType<SampleHappened>(Assert.Single(aggregate.DomainEvents));
        Assert.Equal(time.GetUtcNow(), evt.OccurredAt);
        aggregate.ClearDomainEvents();
        Assert.Empty(aggregate.DomainEvents);
    }

    [Fact]
    public void Entities_with_same_type_and_id_are_equal()
    {
        var id = Guid.NewGuid();
        Assert.Equal(new SampleAggregate(id), new SampleAggregate(id));
        Assert.NotEqual(new SampleAggregate(id), new SampleAggregate(Guid.NewGuid()));
    }
}
