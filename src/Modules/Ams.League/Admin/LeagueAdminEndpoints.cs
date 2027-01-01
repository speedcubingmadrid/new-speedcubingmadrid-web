using System.Security.Claims;
using Ams.League.Application;
using Ams.League.Infrastructure;
using Ams.League.Public;
using Ams.SharedKernel.Auditing;
using Ams.SharedKernel.Results;
using Ams.SharedKernel.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Ams.League.Admin;

/// <summary>
/// League panel API (phase 2, PR 3): seasons, competitions and categories, start and close (proposal as a background job,
/// then confirm under <c>recent_auth</c>), processing and rescoring, adjustments and "no participa". Board only, never
/// cached; mutations carry the CSRF header and are audited.
/// </summary>
internal static class LeagueAdminEndpoints
{
    private static readonly Dictionary<string, string> Titles = new(StringComparer.Ordinal)
    {
        ["season_not_found"] = "No existe esa temporada.",
        ["season_code_taken"] = "Ya hay otra temporada con ese código.",
        ["season_code_invalid"] = "El código debe tener de 2 a 32 letras minúsculas, números o guiones.",
        ["season_name_invalid"] = "El nombre debe tener entre 1 y 120 caracteres.",
        ["season_dates_invalid"] = "La temporada termina antes de empezar.",
        ["max_per_division_too_small"] = "El máximo por división (N) debe ser 2 o más.",
        ["max_points_out_of_range"] = "Los puntos máximos (X) deben estar entre la mitad de N y N − 1.",
        ["family_max_points_invalid"] = "Los puntos máximos de Familiares deben ser 1 o más.",
        ["season_events_invalid"] = "Las categorías deben ser eventos de la WCA.",
        ["season_not_draft"] = "La temporada ya ha empezado: no se puede cambiar.",
        ["season_closed"] = "La temporada está cerrada.",
        ["season_no_proposal"] = "Calcula primero la propuesta.",
        ["season_already_running"] = "Hay otra temporada en curso: ciérrala antes.",
        ["season_not_running"] = "La temporada no está en curso.",
        ["season_no_close_proposal"] = "Calcula primero la propuesta de cierre.",
        ["category_invalid"] = "Elige Bronce, Plata u Oro.",
        ["competition_not_found"] = "La WCA no tiene ninguna competición con ese identificador.",
        ["competition_cancelled"] = "Las competiciones canceladas no cuentan.",
        ["competition_outside_season"] = "La competición no empieza dentro de la temporada.",
        ["competition_not_in_season"] = "La competición no está en la temporada.",
        ["results_not_published"] = "La WCA todavía no ha publicado los resultados.",
        ["adjustment_invalid"] = "Indica unos puntos distintos de 0 y un motivo de 3 a 500 caracteres.",
        ["participant_not_found"] = "Esa persona no participa en la temporada.",
        ["league_job_running"] = "Ya hay una acción de esta temporada en marcha. Espera a que termine.",
        ["wca_id_not_linked"] = "Ninguna cuenta tiene vinculado ese WCA ID.",
        ["league_rescore_pending"] = "Se ha marcado, pero hay otra acción en marcha: cuando termine, pulsa «Recalcular todas las competiciones».",
        ["job_not_found"] = "No existe esa acción.",
        ["family_request_not_found"] = "No existe esa solicitud.",
        ["family_request_not_pending"] = "La solicitud ya está resuelta.",
        ["family_season_invalid"] = "Elige la temporada en curso o una que aún no haya empezado.",
        ["family_reason_invalid"] = "Indica un motivo de 3 a 500 caracteres.",
        ["family_rescore_pending"] = "Se ha aprobado, pero hay otra acción en marcha: cuando termine, pulsa «Recalcular todas las competiciones».",
        ["wca_unavailable"] = "La WCA no responde. Inténtalo de nuevo en unos minutos.",
    };

    public static IEndpointRouteBuilder Map(IEndpointRouteBuilder endpoints)
    {
        var league = endpoints.MapGroup("/api/admin/league")
            .RequireAuthorization(AdminAuth.PolicyBoard)
            .AddEndpointFilter(NoStore)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        league.MapGet("/seasons", (LeagueAdminQueries q, CancellationToken ct) => q.SeasonsAsync(ct)).Produces<IReadOnlyList<SeasonListItem>>();
        league.MapPost("/seasons", CreateSeason).Produces<CreatedSeason>().ProducesProblem(400).ProducesProblem(409);

        var season = league.MapGroup("/seasons/{id:guid}");
        season.MapGet("/", GetSeason).Produces<SeasonDetail>().ProducesProblem(404);
        season.MapPut("/", UpdateSeason).Produces(204).ProducesProblem(400).ProducesProblem(404).ProducesProblem(409);
        season.MapGet("/participants", (Guid id, LeagueAdminQueries q, CancellationToken ct) => q.ParticipantsAsync(id, ct))
            .Produces<IReadOnlyList<ParticipantItem>>();
        season.MapGet("/candidates", GetCandidates).Produces<IReadOnlyList<CandidateCompetition>>().ProducesProblem(404);
        season.MapPut("/competitions/{competitionId}", SetCompetition).Produces(204).ProducesProblem(400).ProducesProblem(404).ProducesProblem(409);
        season.MapDelete("/competitions/{competitionId}", RemoveCompetition).Produces(204).ProducesProblem(404).ProducesProblem(409);
        season.MapGet("/competitions/{competitionId}/results", (Guid id, string competitionId, LeagueAdminQueries q, CancellationToken ct) => q.ResultsAsync(id, competitionId, ct))
            .Produces<IReadOnlyList<CompetitionResultItem>>();
        season.MapPost("/competitions/{competitionId}/process", Process).Produces<LeagueJobView>(202).ProducesProblem(404).ProducesProblem(409);
        season.MapPost("/start-proposal", StartProposal).Produces<LeagueJobView>(202).ProducesProblem(404).ProducesProblem(409);
        season.MapPost("/start", Start).RequireAuthorization(AdminAuth.PolicyRecentAuth).Produces(204).ProducesProblem(404).ProducesProblem(409);
        season.MapPost("/rescore", Rescore).Produces<LeagueJobView>(202).ProducesProblem(404).ProducesProblem(409);
        season.MapPost("/close-proposal", CloseProposal).Produces<LeagueJobView>(202).ProducesProblem(404).ProducesProblem(409);
        season.MapPost("/close", Close).RequireAuthorization(AdminAuth.PolicyRecentAuth).Produces(204).ProducesProblem(404).ProducesProblem(409);
        season.MapPost("/export", Export).Produces(StatusCodes.Status200OK, null, "text/csv").ProducesProblem(404);
        season.MapGet("/adjustments", (Guid id, LeagueAdminQueries q, CancellationToken ct) => q.AdjustmentsAsync(id, ct)).Produces<IReadOnlyList<AdjustmentItem>>();
        season.MapPost("/adjustments", Adjust).Produces(204).ProducesProblem(400).ProducesProblem(404).ProducesProblem(409);

        league.MapGet("/jobs/{jobId:guid}", GetJob).Produces<LeagueJobView>().ProducesProblem(404);
        league.MapGet("/opt-outs", (OptOutService s, CancellationToken ct) => s.ListAsync(ct)).Produces<IReadOnlyList<OptOutItem>>();
        league.MapPost("/opt-outs", AddOptOut).Produces(204).ProducesProblem(404).ProducesProblem(409);
        league.MapDelete("/opt-outs/{accountId:guid}", RemoveOptOut).Produces(204).ProducesProblem(404);

        var family = league.MapGroup("/family-requests");
        family.MapGet("/", (FamilyRequestService s, CancellationToken ct) => s.ListAsync(ct)).Produces<FamilyRequestsView>();
        family.MapGet("/{requestId:guid}", GetFamilyRequest).Produces<FamilyRequestDetail>().ProducesProblem(404);
        family.MapPost("/{requestId:guid}/approve", ApproveFamilyRequest).Produces<FamilyApproval>().ProducesProblem(404).ProducesProblem(409).ProducesProblem(503);
        family.MapPost("/{requestId:guid}/reject", RejectFamilyRequest).Produces(204).ProducesProblem(400).ProducesProblem(404).ProducesProblem(409);

        var wca = league.MapGroup("/wca-pending");
        wca.MapGet("/", (WcaReminderService s, CancellationToken ct) => s.ListAsync(ct)).Produces<UnlinkedMembersView>();
        wca.MapPost("/remind", SendWcaReminders).Produces<RemindersSent>();
        wca.MapDelete("/matches/{matchId:guid}", DismissWcaMatch).Produces(204).ProducesProblem(404);
        return endpoints;
    }

    private static async Task<IResult> SendWcaReminders(WcaRemindBody body, ClaimsPrincipal user, WcaReminderService s, IAuditLog audit, CancellationToken ct)
    {
        var result = await s.SendAsync(body.AccountIds, ActorId(user), ct);
        await audit.RecordAsync("league.wca_reminders_sent", "league", "wca-pending", new { result.Sent, result.Skipped, all = body.AccountIds is null }, ct);
        return TypedResults.Ok(result);
    }

    private static async Task<IResult> DismissWcaMatch(Guid matchId, ClaimsPrincipal user, WcaReminderService s, IAuditLog audit, CancellationToken ct)
    {
        if (!await s.DismissAsync(matchId, ActorId(user), ct))
        {
            return Problem(Error.NotFound("wca_match_not_found", "No such pending match."));
        }

        await audit.RecordAsync("league.wca_match_dismissed", "league_wca_match", matchId.ToString(), null, ct);
        return TypedResults.NoContent();
    }

    private static ValueTask<object?> NoStore(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        context.HttpContext.Response.Headers.CacheControl = "private, no-store";
        return next(context);
    }

    private static Guid? ActorId(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(AdminAuth.ClaimAccountId), out var id) ? id : null;

    internal static IResult Problem(Error error)
    {
        var status = error.Type switch
        {
            ErrorType.NotFound => 404,
            ErrorType.Conflict => 409,
            _ => 400,
        };
        return TypedResults.Problem(
            title: Titles.GetValueOrDefault(error.Code, error.Message),
            statusCode: status,
            extensions: new Dictionary<string, object?> { ["code"] = error.Code });
    }

    private static SeasonInput Input(SeasonBody b) =>
        new(b.Code ?? string.Empty, b.Name ?? string.Empty, b.StartsOn, b.EndsOn, b.MaxPerDivision, b.MaxPoints, b.FamilyMaxPoints, b.Events, b.FamilyEvents);

    private static async Task<IResult> CreateSeason(SeasonBody body, SeasonSetupService setup, IAuditLog audit, CancellationToken ct)
    {
        var result = await setup.CreateAsync(Input(body), ct);
        if (result.IsFailure)
        {
            return Problem(result.Error);
        }

        await audit.RecordAsync("league.season_created", "league_season", result.Value.ToString(), new { body.Code, body.MaxPerDivision, body.MaxPoints, body.FamilyMaxPoints }, ct);
        return TypedResults.Ok(new CreatedSeason(result.Value));
    }

    private static async Task<IResult> GetSeason(Guid id, LeagueAdminQueries q, CancellationToken ct) =>
        await q.SeasonAsync(id, ct) is { } season ? TypedResults.Ok(season) : Problem(SeasonSetupService.NotFound);

    private static async Task<IResult> UpdateSeason(Guid id, SeasonBody body, SeasonSetupService setup, IAuditLog audit, CancellationToken ct)
    {
        var result = await setup.UpdateAsync(id, Input(body), ct);
        if (result.IsFailure)
        {
            return Problem(result.Error);
        }

        await audit.RecordAsync("league.season_updated", "league_season", id.ToString(), new { body.Code, body.MaxPerDivision, body.MaxPoints, body.FamilyMaxPoints }, ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> GetCandidates(Guid id, LeagueAdminQueries q, CancellationToken ct) =>
        await q.CandidatesAsync(id, ct) is { } list ? TypedResults.Ok(list) : Problem(SeasonSetupService.NotFound);

    private static async Task<IResult> SetCompetition(
        Guid id, string competitionId, CategoryBody body, ClaimsPrincipal user, SeasonSetupService setup, LeagueJobService jobs, IAuditLog audit, CancellationToken ct)
    {
        if (LeagueAdminQueries.ParseCategory(body.Category) is not { } category)
        {
            return Problem(Error.Validation("category_invalid", "Category must be bronze, silver or gold."));
        }

        var result = await setup.SetCompetitionAsync(id, competitionId, category, ct);
        if (result.IsFailure)
        {
            return Problem(result.Error);
        }

        if (result.Value)
        {
            // The category of a processed competition changed: recompute its points now; if another action of the season is
            // running, the nightly job does it (rescore_pending stays set).
            await jobs.EnqueueAsync(id, LeagueJobKind.ProcessCompetition, competitionId.Trim(), false, ActorId(user), ct);
        }

        await audit.RecordAsync("league.competition_set", "league_season", id.ToString(), new { competitionId, body.Category }, ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> RemoveCompetition(
        Guid id, string competitionId, SeasonSetupService setup, SeasonScoringService scoring, IAuditLog audit, CancellationToken ct)
    {
        var result = await setup.RemoveCompetitionAsync(id, competitionId, ct);
        if (result.IsFailure)
        {
            return Problem(result.Error);
        }

        if (result.Value)
        {
            await scoring.RecalculateStandingsAsync(id, ct);
        }

        await audit.RecordAsync("league.competition_removed", "league_season", id.ToString(), new { competitionId }, ct);
        return TypedResults.NoContent();
    }

    private static Task<IResult> Process(Guid id, string competitionId, ProcessBody body, ClaimsPrincipal user, LeagueJobService jobs, IAuditLog audit, CancellationToken ct) =>
        Enqueue(id, LeagueJobKind.ProcessCompetition, competitionId, body.Refresh, user, jobs, audit, ct);

    private static Task<IResult> StartProposal(Guid id, StartProposalBody body, ClaimsPrincipal user, LeagueJobService jobs, IAuditLog audit, CancellationToken ct) =>
        Enqueue(id, LeagueJobKind.StartProposal, null, body.Rebalance, user, jobs, audit, ct);

    private static Task<IResult> Rescore(Guid id, ClaimsPrincipal user, LeagueJobService jobs, IAuditLog audit, CancellationToken ct) =>
        Enqueue(id, LeagueJobKind.Rescore, null, false, user, jobs, audit, ct);

    private static Task<IResult> CloseProposal(Guid id, ClaimsPrincipal user, LeagueJobService jobs, IAuditLog audit, CancellationToken ct) =>
        Enqueue(id, LeagueJobKind.CloseProposal, null, false, user, jobs, audit, ct);

    private static async Task<IResult> Enqueue(
        Guid id, string kind, string? competitionId, bool flag, ClaimsPrincipal user, LeagueJobService jobs, IAuditLog audit, CancellationToken ct)
    {
        var result = await jobs.EnqueueAsync(id, kind, competitionId, flag, ActorId(user), ct);
        if (result.IsFailure)
        {
            return Problem(result.Error);
        }

        await audit.RecordAsync("league.job_requested", "league_season", id.ToString(), new { kind, competitionId, flag, jobId = result.Value.Id }, ct);
        return TypedResults.Accepted($"/api/admin/league/jobs/{result.Value.Id}", result.Value);
    }

    private static async Task<IResult> Start(Guid id, SeasonSetupService setup, IAuditLog audit, CancellationToken ct)
    {
        var result = await setup.ConfirmStartAsync(id, ct);
        if (result.IsFailure)
        {
            return Problem(result.Error);
        }

        await audit.RecordAsync("league.season_started", "league_season", id.ToString(), null, ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> Close(Guid id, SeasonScoringService scoring, IAuditLog audit, CancellationToken ct)
    {
        var result = await scoring.ConfirmCloseAsync(id, ct);
        if (result.IsFailure)
        {
            return Problem(result.Error);
        }

        await audit.RecordAsync("league.season_closed", "league_season", id.ToString(), null, ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> Adjust(Guid id, AdjustmentBody body, ClaimsPrincipal user, SeasonScoringService scoring, IAuditLog audit, CancellationToken ct)
    {
        var result = await scoring.AdjustAsync(id, body.AccountId, body.Points, body.Reason, ActorId(user), ct);
        if (result.IsFailure)
        {
            return Problem(result.Error);
        }

        await audit.RecordAsync("league.adjustment_added", "league_season", id.ToString(), new { body.AccountId, body.Points, body.Reason }, ct);
        return TypedResults.NoContent();
    }

    private static readonly string[] ExportHeaders = ["División", "Puesto", "Nombre", "WCA ID", "Puntos", "Empate", "Movimiento"];

    /// <summary>Standings CSV (both tracks). Only public data (WCA names and IDs, points), so no recent sign-in; audited.</summary>
    private static async Task<IResult> Export(Guid id, LeaguePublicQueries q, IAuditLog audit, CancellationToken ct)
    {
        if (await q.ExportAsync(id, ct) is not { } export)
        {
            return Problem(SeasonSetupService.NotFound);
        }

        var csv = new System.Text.StringBuilder();
        csv.Append(string.Join(';', ExportHeaders.Select(Csv))).Append("\r\n");
        foreach (var row in export.Rows)
        {
            csv.Append(string.Join(';', row.Select(Csv))).Append("\r\n");
        }

        await audit.RecordAsync("league.standings_exported", "league_season", id.ToString(), new { rows = export.Rows.Count }, ct);
        var bytes = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true).GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(csv.ToString())).ToArray();
        return TypedResults.File(bytes, "text/csv; charset=utf-8", $"liga-{export.Season.Code}.csv");
    }

    /// <summary>CSV cell: formula injection guarded (leading = + - @ get an apostrophe), quoted when needed.</summary>
    internal static string Csv(string value)
    {
        var safe = value.Length > 0 && value[0] is '=' or '+' or '-' or '@' or '\t' or '\r' ? "'" + value : value;
        return safe.AsSpan().IndexOfAny(";\"\r\n") >= 0 ? "\"" + safe.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : safe;
    }

    private static async Task<IResult> GetJob(Guid jobId, LeagueJobService jobs, CancellationToken ct) =>
        await jobs.GetAsync(jobId, ct) is { } job ? TypedResults.Ok(job) : Problem(Error.NotFound("job_not_found", "No such job."));

    private static async Task<IResult> AddOptOut(OptOutBody body, ClaimsPrincipal user, OptOutService optOuts, LeagueJobService jobs, IAuditLog audit, CancellationToken ct)
    {
        if (await jobs.RunningSeasonBusyAsync(ct))
        {
            // Checked first so the rescore below can always be queued: the others' points must follow at once.
            return Problem(Error.Conflict("league_job_running", "An action of the running season is in progress."));
        }

        var result = await optOuts.AddAsync(body.WcaId, ActorId(user), ct);
        if (result.IsFailure)
        {
            return Problem(result.Error);
        }

        await audit.RecordAsync("league.opt_out_added", "account", result.Value.AccountId.ToString(), null, ct);
        if (result.Value.RescoreSeasonId is { } seasonId)
        {
            // Everyone's positions and points change: rescore every processed competition from the stored snapshots.
            var rescore = await jobs.EnqueueAsync(seasonId, LeagueJobKind.Rescore, null, false, ActorId(user), ct);
            if (rescore.IsFailure)
            {
                // Only if another action started in between: the board runs "Recalcular" once it ends.
                return Problem(Error.Conflict("league_rescore_pending", "Marked, but the season could not be rescored yet."));
            }
        }

        return TypedResults.NoContent();
    }

    private static async Task<IResult> GetFamilyRequest(Guid requestId, FamilyRequestService family, CancellationToken ct) =>
        await family.DetailAsync(requestId, ct) is { } detail
            ? TypedResults.Ok(detail)
            : Problem(Error.NotFound("family_request_not_found", "No such request."));

    /// <summary>
    /// Approves from a season. For the running season the track changes at once and everyone is rescored, so (like "no
    /// participa") it waits for any running action of the season. The new SOR AMS may need the WCA (6-hour cache).
    /// </summary>
    private static async Task<IResult> ApproveFamilyRequest(
        Guid requestId, FamilyApproveBody body, ClaimsPrincipal user, FamilyRequestService family, LeagueJobService jobs, IAuditLog audit, CancellationToken ct)
    {
        if (await jobs.RunningSeasonBusyAsync(ct))
        {
            return Problem(Error.Conflict("league_job_running", "An action of the running season is in progress."));
        }

        Result<FamilyApproval> result;
        try
        {
            result = await family.ApproveAsync(requestId, body.SeasonId, ActorId(user), ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TimeoutException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return TypedResults.Problem(
                title: Titles["wca_unavailable"], statusCode: 503, extensions: new Dictionary<string, object?> { ["code"] = "wca_unavailable" });
        }

        if (result.IsFailure)
        {
            return Problem(result.Error);
        }

        var approval = result.Value;
        await audit.RecordAsync(
            "league.family_request_approved", "account", approval.AccountId.ToString(), new { requestId, approval.Kind, body.SeasonId }, ct);
        if (approval.RescoreSeasonId is { } seasonId
            && (await jobs.EnqueueAsync(seasonId, LeagueJobKind.Rescore, null, false, ActorId(user), ct)).IsFailure)
        {
            return Problem(Error.Conflict("family_rescore_pending", "Approved, but the season could not be rescored yet."));
        }

        return TypedResults.Ok(approval);
    }

    private static async Task<IResult> RejectFamilyRequest(
        Guid requestId, FamilyRejectBody body, ClaimsPrincipal user, FamilyRequestService family, IAuditLog audit, CancellationToken ct)
    {
        var result = await family.RejectAsync(requestId, body.Reason, ActorId(user), ct);
        if (result.IsFailure)
        {
            return Problem(result.Error);
        }

        await audit.RecordAsync("league.family_request_rejected", "account", result.Value.AccountId.ToString(), new { requestId }, ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> RemoveOptOut(Guid accountId, OptOutService optOuts, IAuditLog audit, CancellationToken ct)
    {
        if (!await optOuts.RemoveAsync(accountId, ct))
        {
            return Problem(Error.NotFound("not_found", "Not marked."));
        }

        await audit.RecordAsync("league.opt_out_removed", "account", accountId.ToString(), null, ct);
        return TypedResults.NoContent();
    }
}
