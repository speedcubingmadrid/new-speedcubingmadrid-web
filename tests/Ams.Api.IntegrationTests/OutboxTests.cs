using Ams.Api.IntegrationTests.Infrastructure;
using Ams.Membership.Infrastructure;
using Ams.SharedKernel.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Ams.Api.IntegrationTests;

[Collection(ApiTestGroup.Name)]
public class OutboxTests(ApiFixture fixture)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    private async Task<Guid> EnqueueAsync(Ams.SharedKernel.Domain.IDomainEvent domainEvent)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MembershipDbContext>();
        var message = OutboxMessage.From(domainEvent);
        db.Set<OutboxMessage>().Add(message);
        await db.SaveChangesAsync();
        return message.Id;
    }

    private async Task<OutboxMessage> WaitForAsync(Guid id, Func<OutboxMessage, bool> condition)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (DateTime.UtcNow < deadline)
        {
            await using var scope = fixture.Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<MembershipDbContext>();
            var message = await db.Set<OutboxMessage>().AsNoTracking().SingleAsync(m => m.Id == id);
            if (condition(message))
            {
                return message;
            }

            await Task.Delay(100);
        }

        throw new TimeoutException("Outbox message did not reach the expected state.");
    }

    [Fact]
    public async Task Pending_event_is_published_exactly_once_and_marked_processed()
    {
        var handler = fixture.Factory.Services.GetRequiredService<ProbeHandler>();
        var name = Guid.NewGuid().ToString("N");

        var id = await EnqueueAsync(new ProbeEvent(DateTimeOffset.UtcNow, name));
        var message = await WaitForAsync(id, m => m.ProcessedAt is not null);
        await Task.Delay(800); // several more polling cycles: must not be published again

        Assert.Null(message.Error);
        Assert.Equal(1, handler.Handled.Count(n => n == name));
    }

    [Fact]
    public async Task Failing_event_is_retried_then_dead_lettered()
    {
        var id = await EnqueueAsync(new FailingProbeEvent(DateTimeOffset.UtcNow));

        var message = await WaitForAsync(id, m => m.DeadLettered);

        Assert.Equal(3, message.Attempts); // Outbox__MaxAttempts=3 in the fixture
        Assert.Null(message.ProcessedAt);
        Assert.Contains("probe failure", message.Error, StringComparison.Ordinal);
    }
}
