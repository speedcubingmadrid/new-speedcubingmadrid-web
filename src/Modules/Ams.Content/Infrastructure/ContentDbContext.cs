using Microsoft.EntityFrameworkCore;
using Ams.SharedKernel.Outbox;

namespace Ams.Content.Infrastructure;

internal sealed class ContentDbContext(DbContextOptions<ContentDbContext> options) : DbContext(options)
{
    public const string Schema = "content";

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.AddOutbox();
    }
}
