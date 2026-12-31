using Ams.Api.Hosting;
using Ams.Audit;
using Ams.Competitions;
using Ams.Content;
using Ams.Identity;
using Ams.League;
using Ams.Membership;
using Ams.Messaging;
using Ams.SharedKernel.Configuration;
using Ams.SharedKernel.Persistence;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;

builder.AddApiLogging();
builder.AddApiRequestLimits();

// Order matters: the MigrationRunner (SharedKernel) must be registered before any other hosted service.
builder.Services
    .AddSharedKernel(config)
    .AddApiHost(config)
    .AddIdentityModule(config)
    .AddMembershipModule(config)
    .AddContentModule(config)
    .AddMessagingModule(config)
    .AddCompetitionsModule(config)
    .AddLeagueModule(config)
    .AddAuditModule(config)
    .AddHangfireJobs(config);

var app = builder.Build();

ModeGuard.Verify(
    app.Services.GetRequiredService<IOptions<AppOptions>>().Value.Mode,
    config["Stripe:SecretKey"],
    config["Stripe:PublishableKey"]);
ModeGuard.VerifyDataProtection(app.Environment.IsDevelopment(), config["DataProtection:KeysPath"]);

app.UseApiPipeline();
app.MapApiEndpoints();
app.MapIdentityEndpoints()
    .MapMembershipEndpoints()
    .MapContentEndpoints()
    .MapMessagingEndpoints()
    .MapCompetitionsEndpoints()
    .MapLeagueEndpoints()
    .MapAuditEndpoints();

await app.RunAsync();

/// <summary>Makes the entry point visible to <c>WebApplicationFactory&lt;Program&gt;</c>.</summary>
public partial class Program;
