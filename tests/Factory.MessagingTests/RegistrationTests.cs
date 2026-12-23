using Factory.Infrastructure.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Factory.MessagingTests;

public class RegistrationTests
{
    [Fact]
    public void Two_subscribers_cannot_share_a_receipt()
    {
        var services = new ServiceCollection();
        services.AddEventHandler<AttemptCompleted, TestDbContext, RecordDelivery>("observer");
        Assert.Throws<InvalidOperationException>(() =>
            services.AddEventHandler<AttemptCompleted, TestDbContext, RequestVerification>("observer"));
    }

    [Fact]
    public void Attempt_events_require_a_task()
    {
        using var db = new TestDbContext(new DbContextOptionsBuilder<TestDbContext>().UseNpgsql().Options);
        var context = new EventContext(Guid.NewGuid(), Guid.NewGuid(), AttemptId: Guid.NewGuid());
        Assert.Throws<ArgumentException>(() => EventWriter.StageForPublication(db, new AttemptCompleted("abc"), context));
        Assert.Empty(db.ChangeTracker.Entries());
    }
}
