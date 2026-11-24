using Ams.SharedKernel.Domain;
using Microsoft.Extensions.DependencyInjection;

namespace Ams.SharedKernel.Tests;

public class DomainEventPublisherTests
{
    private sealed class Recorder
    {
        public List<string> Calls { get; } = [];
    }

    private sealed class First(Recorder recorder) : IDomainEventHandler<SampleHappened>
    {
        public Task HandleAsync(SampleHappened domainEvent, CancellationToken cancellationToken = default)
        {
            recorder.Calls.Add("first:" + domainEvent.Name);
            return Task.CompletedTask;
        }
    }

    private sealed class Second(Recorder recorder) : IDomainEventHandler<SampleHappened>
    {
        public Task HandleAsync(SampleHappened domainEvent, CancellationToken cancellationToken = default)
        {
            recorder.Calls.Add("second:" + domainEvent.Name);
            return Task.CompletedTask;
        }
    }

    private sealed class Failing : IDomainEventHandler<SampleHappened>
    {
        public Task HandleAsync(SampleHappened domainEvent, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("boom");
    }

    private static readonly SampleHappened Event = new(DateTimeOffset.UnixEpoch, "x");

    [Fact]
    public async Task Handlers_run_in_registration_order()
    {
        var recorder = new Recorder();
        await using var sp = new ServiceCollection()
            .AddSingleton(recorder)
            .AddScoped<IDomainEventHandler<SampleHappened>, First>()
            .AddScoped<IDomainEventHandler<SampleHappened>, Second>()
            .BuildServiceProvider();

        await new InMemoryDomainEventPublisher(sp).PublishAsync(Event);

        Assert.Equal(["first:x", "second:x"], recorder.Calls);
    }

    [Fact]
    public async Task Publishing_without_handlers_is_a_no_op()
    {
        await using var sp = new ServiceCollection().BuildServiceProvider();
        await new InMemoryDomainEventPublisher(sp).PublishAsync(Event);
    }

    [Fact]
    public async Task A_failing_handler_stops_dispatch_and_propagates()
    {
        var recorder = new Recorder();
        await using var sp = new ServiceCollection()
            .AddSingleton(recorder)
            .AddScoped<IDomainEventHandler<SampleHappened>, Failing>()
            .AddScoped<IDomainEventHandler<SampleHappened>, Second>()
            .BuildServiceProvider();

        await Assert.ThrowsAsync<InvalidOperationException>(() => new InMemoryDomainEventPublisher(sp).PublishAsync(Event));
        Assert.Empty(recorder.Calls);
    }
}
