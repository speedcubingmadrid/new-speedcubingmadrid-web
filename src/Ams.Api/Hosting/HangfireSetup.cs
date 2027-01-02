using Ams.Content.Contracts;
using Ams.Audit.Contracts;
using Ams.Competitions.Contracts;
using Ams.Identity.Contracts;
using Ams.League.Contracts;
using Ams.Membership.Contracts;
using Ams.Messaging.Contracts;
using Ams.SharedKernel.Security;
using Hangfire;
using Hangfire.Dashboard;
using Hangfire.PostgreSql;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Ams.Api.Hosting;

/// <summary>Dashboard access: a signed-in admin (<c>admin</c> cookie) with the board role; everybody else is refused.</summary>
internal sealed class BoardDashboardAuthorizationFilter : IDashboardAsyncAuthorizationFilter
{
    public async Task<bool> AuthorizeAsync(DashboardContext context)
    {
        var http = context.GetHttpContext();
        var result = await http.AuthenticateAsync(AdminAuth.Scheme);
        return result.Succeeded && result.Principal.IsInRole(AdminAuth.RoleBoard);
    }
}

internal static class HangfireSetup
{
    public const string DashboardPath = "/admin/hangfire";
    public const string DefaultQueue = "default";
    public const string HeavyQueue = "heavy";

    /// <summary>Time zone for recurring jobs' cron expressions (pass as <c>RecurringJobOptions.TimeZone</c>).</summary>
    public static TimeZoneInfo MadridTimeZone => TimeZoneInfo.FindSystemTimeZoneById("Europe/Madrid");

    public static bool IsEnabled(IConfiguration configuration) => configuration.GetValue("Hangfire:Enabled", true);

    public static IServiceCollection AddHangfireJobs(this IServiceCollection services, IConfiguration configuration)
    {
        if (!IsEnabled(configuration))
        {
            return services;
        }

        var connectionString = configuration.GetConnectionString("Default")
            ?? throw new InvalidOperationException("ConnectionStrings:Default is not configured.");
        services.AddHangfire(config => config
            .SetDataCompatibilityLevel(CompatibilityLevel.Version_180)
            .UseSimpleAssemblyNameTypeSerializer()
            .UseRecommendedSerializerSettings()
            .UsePostgreSqlStorage(
                options => options.UseNpgsqlConnection(connectionString),
                new PostgreSqlStorageOptions { SchemaName = "hangfire" }));

        // Two servers so that heavy jobs (PDFs, imports) never occupy more than one worker.
        services.AddHangfireServer(o =>
        {
            o.ServerName = $"{Environment.MachineName}:{DefaultQueue}";
            o.Queues = [DefaultQueue];
            o.WorkerCount = 5;
        });
        services.AddHangfireServer(o =>
        {
            o.ServerName = $"{Environment.MachineName}:{HeavyQueue}";
            o.Queues = [HeavyQueue];
            o.WorkerCount = 1;
        });

        services.RemoveAll<ILeagueJobScheduler>();
        services.AddSingleton<ILeagueJobScheduler, HangfireLeagueJobScheduler>();
        return services;
    }

    /// <summary>Recurring jobs of the modules. Add one registration per job; ids are stable so re-registering updates in place.</summary>
    private static void RegisterRecurringJobs(IRecurringJobManager jobs)
    {
        var options = new RecurringJobOptions { TimeZone = MadridTimeZone };
        jobs.AddOrUpdate<ICompetitionsApi>(
            CompetitionsJobs.SyncJobId, HeavyQueue, api => api.SyncAsync(CancellationToken.None), CompetitionsJobs.SyncCron, options);
        jobs.AddOrUpdate<IIdentityJobs>(
            IdentityJobs.WcaIdCheckJobId, DefaultQueue, api => api.CheckWcaIdsAsync(CancellationToken.None), IdentityJobs.WcaIdCheckCron, options);
        jobs.AddOrUpdate<IIdentityJobs>(
            IdentityJobs.WardAdultJobId, DefaultQueue, api => api.NotifyAdultWardsAsync(CancellationToken.None), IdentityJobs.WardAdultCron, options);
        jobs.AddOrUpdate<IContentJobs>(
            ContentJobs.GallerySyncJobId, HeavyQueue, api => api.SyncGalleriesAsync(CancellationToken.None), ContentJobs.GallerySyncCron, options);
        jobs.AddOrUpdate<ILeagueApi>(
            LeagueJobs.NightlyJobId, DefaultQueue, api => api.RunNightlyAsync(CancellationToken.None), LeagueJobs.NightlyCron, options);
        jobs.AddOrUpdate<IMembershipJobs>(
            MembershipJobs.ExpireJobId, DefaultQueue, api => api.ExpirePeriodsAsync(CancellationToken.None), MembershipJobs.ExpireCron, options);
        jobs.AddOrUpdate<IMembershipJobs>(
            MembershipJobs.RemindersJobId, DefaultQueue, api => api.SendRemindersAsync(CancellationToken.None), MembershipJobs.RemindersCron, options);
        jobs.AddOrUpdate<IMembershipJobs>(
            MembershipJobs.MembersGroupJobId, DefaultQueue, api => api.SyncMembersGroupAsync(CancellationToken.None), MembershipJobs.MembersGroupCron, options);
        jobs.AddOrUpdate<IMessagingJobs>(
            MessagingJobs.SweeperJobId, DefaultQueue, api => api.SweepQueuedAsync(CancellationToken.None), MessagingJobs.SweeperCron, options);
        jobs.AddOrUpdate<IEmailBounceJob>(
            MessagingJobs.BounceReaderJobId, DefaultQueue, api => api.ReadBouncesAsync(CancellationToken.None), MessagingJobs.BounceReaderCron, options);
        jobs.AddOrUpdate<IPrivacyJobs>(
            PrivacyJobs.RetentionJobId, DefaultQueue, api => api.RunRetentionAsync(CancellationToken.None), PrivacyJobs.RetentionCron, options);
        jobs.AddOrUpdate<IEmailRetentionJob>(
            MailRetentionJobs.JobId, DefaultQueue, api => api.ScrubOldAsync(CancellationToken.None), MailRetentionJobs.Cron, options);
        jobs.AddOrUpdate<ISecurityAlertJobs>(
            SecurityAlertJobs.AlertsJobId, DefaultQueue, api => api.RunAsync(CancellationToken.None), SecurityAlertJobs.AlertsCron, options);
        jobs.AddOrUpdate<ISecurityAlertJobs>(
            SecurityAlertJobs.MonthlyReviewJobId, DefaultQueue, api => api.SendMonthlyReviewAsync(CancellationToken.None), SecurityAlertJobs.MonthlyReviewCron, options);
        jobs.AddOrUpdate<IAuditRetentionJob>(
            AuditRetentionJobs.JobId, DefaultQueue, api => api.PurgeAsync(CancellationToken.None), AuditRetentionJobs.Cron, options);
        // Host job: weekly analytics summary mail. Registered always; it does nothing unless Analytics:Enabled=true.
        jobs.AddOrUpdate<AnalyticsReportJob>(
            AnalyticsReportJob.JobId, DefaultQueue, job => job.RunAsync(CancellationToken.None), AnalyticsReportJob.Cron, options);
    }

    public static WebApplication UseHangfireJobs(this WebApplication app)
    {
        if (IsEnabled(app.Configuration))
        {
            app.UseHangfireDashboard(DashboardPath, new DashboardOptions
            {
                // Replace the default local-requests-only filter: access is decided by the admin cookie (board role).
                Authorization = [],
                AsyncAuthorization = [new BoardDashboardAuthorizationFilter()],
                IsReadOnlyFunc = _ => true,
            });
            RegisterRecurringJobs(app.Services.GetRequiredService<IRecurringJobManager>());
        }

        return app;
    }
}
