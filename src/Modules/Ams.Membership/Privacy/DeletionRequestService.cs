using Ams.Identity.Contracts;
using Ams.Membership.Domain;
using Ams.Membership.Infrastructure;
using Ams.Membership.Notifications;
using Ams.Messaging.Contracts;
using Ams.SharedKernel.Auditing;
using Ams.SharedKernel.Configuration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Ams.Membership.Privacy;

internal enum DeletionRequestOutcome
{
    Created,
    AlreadyOpen,
    NotFound,
}

/// <summary>
/// "Solicitar el borrado de mis datos": records the request, mails the board and confirms to the member. The board answers from
/// the panel (list, resolve, erase). Mails carry no personal data besides the member's own first name.
/// </summary>
internal sealed partial class DeletionRequestService(
    MembershipDbContext db,
    IIdentityApi identity,
    IIdentityPrivacyApi identityPrivacy,
    IEmailService email,
    IAuditLog audit,
    IOptions<AppOptions> app,
    IOptions<MembershipMailOptions> mailOptions,
    TimeProvider time,
    ILogger<DeletionRequestService> logger)
{
    public const int ReasonMax = 300;
    public const int NoteMax = 500;
    private const string UniqueViolation = "23505";

    private string BaseUrl => app.Value.PublicBaseUrl.TrimEnd('/');

    public async Task<(DeletionRequestOutcome Outcome, DeletionRequest? Request)> CreateAsync(Guid accountId, string? reason, CancellationToken ct)
    {
        var info = await identity.GetMailInfoAsync(accountId, ct);
        if (info is null)
        {
            return (DeletionRequestOutcome.NotFound, null);
        }

        if (await db.DeletionRequests.AnyAsync(r => r.AccountId == accountId && r.Status == DeletionRequestValues.StatusOpen, ct))
        {
            return (DeletionRequestOutcome.AlreadyOpen, null);
        }

        var now = time.GetUtcNow();
        var request = new DeletionRequest
        {
            Id = Guid.CreateVersion7(),
            AccountId = accountId,
            RequestedAt = now,
            Reason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim(),
            Status = DeletionRequestValues.StatusOpen,
        };
        db.DeletionRequests.Add(request);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: UniqueViolation })
        {
            db.Entry(request).State = EntityState.Detached;
            return (DeletionRequestOutcome.AlreadyOpen, null);
        }

        await audit.RecordAsync("deletion_request.created", "deletion_request", request.Id.ToString(), new { accountId, hasReason = request.Reason is not null }, ct);

        var board = mailOptions.Value.BoardEmail?.Trim();
        if (string.IsNullOrEmpty(board))
        {
            LogBoardEmailMissing();
        }
        else
        {
            await email.EnqueueAsync(
                new TemplatedEmail(
                    "membership/deletion-request-board",
                    [board],
                    "Solicitud de borrado de datos",
                    new Dictionary<string, object?> { ["requested_on"] = MailFormat.Date(MadridTime.DateOf(now)), ["panel_url"] = BaseUrl + "/admin/privacidad" },
                    Category: MembershipMailer.Category,
                    DeduplicationKey: $"deletion-request-board:{request.Id}"),
                ct);
        }

        if (info is { HasOwnAccess: true, Email: { Length: > 0 } address })
        {
            await email.EnqueueAsync(
                new TemplatedEmail(
                    "membership/deletion-request-received",
                    [address],
                    "Hemos recibido tu solicitud de borrado de datos",
                    new Dictionary<string, object?> { ["first_name"] = info.FirstName, ["account_url"] = BaseUrl + "/cuenta" },
                    accountId,
                    MembershipMailer.Category,
                    DeduplicationKey: $"deletion-request-received:{request.Id}"),
                ct);
        }

        return (DeletionRequestOutcome.Created, request);
    }

    public Task<DeletionRequest?> OpenOfAsync(Guid accountId, CancellationToken ct) =>
        db.DeletionRequests.AsNoTracking().FirstOrDefaultAsync(r => r.AccountId == accountId && r.Status == DeletionRequestValues.StatusOpen, ct);

    public async Task<IReadOnlyList<DeletionRequestItem>> ListAsync(string status, CancellationToken ct)
    {
        var query = db.DeletionRequests.AsNoTracking().AsQueryable();
        if (status != "all")
        {
            query = query.Where(r => r.Status == status);
        }

        var rows = await query.OrderByDescending(r => r.RequestedAt).Take(200).ToListAsync(ct);
        return await ToItemsAsync(rows, ct);
    }

    public async Task<DeletionRequestDetail?> GetAsync(Guid id, CancellationToken ct)
    {
        var row = await db.DeletionRequests.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (row is null)
        {
            return null;
        }

        var item = (await ToItemsAsync([row], ct))[0];
        return new DeletionRequestDetail(item, row.Reason, row.HandledNote);
    }

    /// <summary>Closes an open request without erasing (<c>rejected</c> or <c>handled</c>). Null when it does not exist; false when it was not open.</summary>
    public async Task<bool?> ResolveAsync(Guid id, string outcome, string? note, string? adminEmail, CancellationToken ct)
    {
        var request = await db.DeletionRequests.FirstOrDefaultAsync(r => r.Id == id, ct);
        if (request is null)
        {
            return null;
        }

        if (request.Status != DeletionRequestValues.StatusOpen)
        {
            return false;
        }

        Close(request, outcome, note, adminEmail);
        await db.SaveChangesAsync(ct);
        await audit.RecordAsync("deletion_request.resolved", "deletion_request", id.ToString(), new { outcome, accountId = request.AccountId }, ct);
        return true;
    }

    /// <summary>Closes the open request of an account as <c>erased</c> (called after a successful erasure).</summary>
    public async Task CloseForErasedAccountAsync(Guid accountId, string? adminEmail, CancellationToken ct)
    {
        var request = await db.DeletionRequests.FirstOrDefaultAsync(r => r.AccountId == accountId && r.Status == DeletionRequestValues.StatusOpen, ct);
        if (request is null)
        {
            return;
        }

        Close(request, DeletionRequestValues.OutcomeErased, null, adminEmail);
        await db.SaveChangesAsync(ct);
        await audit.RecordAsync("deletion_request.resolved", "deletion_request", request.Id.ToString(), new { outcome = DeletionRequestValues.OutcomeErased, accountId }, ct);
    }

    private void Close(DeletionRequest request, string outcome, string? note, string? adminEmail)
    {
        request.Status = DeletionRequestValues.StatusHandled;
        request.Outcome = outcome;
        request.HandledAt = time.GetUtcNow();
        request.HandledByEmail = adminEmail;
        request.HandledNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
    }

    private async Task<IReadOnlyList<DeletionRequestItem>> ToItemsAsync(IReadOnlyList<DeletionRequest> rows, CancellationToken ct)
    {
        var ids = rows.Select(r => r.AccountId).Distinct().ToArray();
        var people = await identity.GetPeopleAsync(ids, ct);
        var states = await identityPrivacy.GetPrivacyStatesAsync(ids, ct);
        return
        [
            .. rows.Select(r =>
            {
                people.TryGetValue(r.AccountId, out var person);
                var erased = states.TryGetValue(r.AccountId, out var state) && state.IsErased;
                return new DeletionRequestItem(
                    r.Id, r.AccountId, person?.FirstName, person?.LastName, person?.Username, r.RequestedAt,
                    r.Reason is not null, r.Status, r.HandledAt, r.Outcome, erased);
            }),
        ];
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Membership:BoardEmail is not configured: the board is not notified of the data-deletion request")]
    private partial void LogBoardEmailMissing();
}
