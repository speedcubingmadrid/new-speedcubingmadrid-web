using System.Globalization;
using Ams.Audit.Contracts;
using Ams.SharedKernel.Security;
using Hangfire;
using Hangfire.Storage;

namespace Ams.Api.Hosting;

/// <summary>
/// <c>GET /api/admin/system</c> (board): data for the panel's "Sistema" screen. It lives in the host because only the host owns
/// Hangfire (<see cref="JobStorage"/>); the audit rows come through <see cref="IAuditApi"/>.
/// </summary>
internal static class AdminSystemEndpoints
{
    public const int AuditRows = 100;
    public const string BackupHeartbeatSetting = "Backup:HeartbeatFile";

    public sealed record RecurringJobInfo(string Id, string Cron, string? TimeZone, DateTimeOffset? LastExecution, string? LastState, DateTimeOffset? NextExecution, string? Error);

    public sealed record SystemResponse(
        bool HangfireEnabled,
        IReadOnlyList<RecurringJobInfo> Jobs,
        DateTimeOffset? BackupLastSuccess,
        bool BackupConfigured,
        IReadOnlyList<AuditEntryDto> Audit);

    public static IEndpointRouteBuilder MapAdminSystemEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/admin/system", Get).RequireAuthorization(AdminAuth.PolicyBoard)
            .Produces<SystemResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        return endpoints;
    }

    private static async Task<IResult> Get(IServiceProvider services, IConfiguration configuration, IAuditApi audit, CancellationToken ct)
    {
        var storage = services.GetService<JobStorage>();
        var jobs = new List<RecurringJobInfo>();
        if (storage is not null)
        {
            using var connection = storage.GetConnection();
            jobs.AddRange(connection.GetRecurringJobs()
                .OrderBy(j => j.Id, StringComparer.Ordinal)
                .Select(j => new RecurringJobInfo(
                    j.Id,
                    j.Cron,
                    j.TimeZoneId,
                    ToOffset(j.LastExecution),
                    j.LastJobState,
                    ToOffset(j.NextExecution),
                    j.Error)));
        }

        var heartbeatFile = configuration[BackupHeartbeatSetting];
        return TypedResults.Ok(new SystemResponse(
            storage is not null,
            jobs,
            ReadHeartbeat(heartbeatFile),
            !string.IsNullOrWhiteSpace(heartbeatFile),
            await audit.GetLatestAsync(AuditRows, ct)));
    }

    private static DateTimeOffset? ToOffset(DateTime? utc) =>
        utc is { } value ? new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc)) : null;

    /// <summary>
    /// The nightly backup script writes an ISO-8601 UTC instant to <c>last-success</c> (see <c>deploy/scripts/backup-db.sh</c>).
    /// Null when the setting is empty, the file is missing or unreadable.
    /// </summary>
    internal static DateTimeOffset? ReadHeartbeat(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            var text = File.ReadAllText(path).Trim();
            return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
