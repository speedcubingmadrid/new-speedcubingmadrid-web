using Ams.Identity.Auth;
using Ams.Identity.Contracts;
using Ams.Identity.Domain;
using Ams.Identity.Infrastructure;
using Ams.SharedKernel.Auditing;
using Microsoft.EntityFrameworkCore;

namespace Ams.Identity.Guardians;

/// <summary>Error codes of the guardianship flows (also the <c>code</c> of the problem answers).</summary>
internal static class GuardianErrors
{
    public const string NotGuardian = "not_guardian";
    public const string WardAdult = "ward_adult";
    public const string TooManyWards = "too_many_wards";
    public const string GuardianMinor = "guardian_minor";
    public const string InvitationOpen = "invitation_open";
    public const string InvalidToken = "invalid_token";
    public const string Cycle = "guardianship_cycle";
    public const string AlreadyGuardian = "already_guardian";
    public const string LastGuardian = "last_guardian";
    public const string HasOwnAccess = "has_own_access";
    public const string EmailTaken = "email_taken";
    public const string NotFound = "not_found";
    public const string NotAdult = "not_adult";
    public const string HasWards = "has_wards";
}

/// <summary>Audit action names of the guardianship flows (entity <c>account</c> = the ward).</summary>
internal static class GuardianAuditActions
{
    public const string WardCreated = "identity.ward_created";
    public const string GuardianInvited = "identity.guardian_invited";
    public const string InvitationCancelled = "identity.guardian_invitation_cancelled";
    public const string GuardianAdded = "identity.guardian_added";
    public const string GuardianEnded = "identity.guardian_ended";
    public const string WardAccessInvited = "identity.ward_access_invited";
    public const string WardAccessCreated = "identity.ward_access_created";
    public const string ActingSwitched = "identity.acting_switched";
    public const string AdultNotified = "identity.ward_adult_notified";
}

/// <summary>Why a guardianship ended (<c>guardianships.ended_reason</c>).</summary>
internal static class GuardianEndReasons
{
    public const string Left = "left";
    public const string Removed = "removed";
    public const string Board = "board";
    public const string Adult = "adult";
}

internal sealed record WardItem(Guid AccountId, string FirstName, string LastName, string Username, int? Age, bool HasOwnAccess);

internal sealed record PersonName(Guid AccountId, string FirstName, string LastName);

/// <summary>
/// <c>GET /api/me/wards</c>: the children the signed-in person tutors and who tutors the signed-in person.
/// <paramref name="CanEndGuardianships"/>: the person is 18 or older and still has guardians ("Terminar las tutelas").
/// </summary>
internal sealed record WardsResponse(IReadOnlyList<WardItem> Wards, IReadOnlyList<PersonName> Guardians, bool CanEndGuardianships = false);

internal sealed record InvitationItem(Guid Id, string Email, DateTimeOffset ExpiresAt);

internal sealed record GuardiansResponse(IReadOnlyList<PersonName> Guardians, IReadOnlyList<InvitationItem> Invitations, bool HasOwnAccess, string? OwnAccessEmail);

/// <summary>One guardianship in the panel. <paramref name="AccountId"/> / name / username are the other side's.</summary>
internal sealed record BoardGuardianshipItem(
    Guid GuardianshipId,
    Guid AccountId,
    string Name,
    string Username,
    bool Active,
    DateTimeOffset Since,
    DateTimeOffset? Until,
    string? EndedReason,
    bool AddedByBoard);

/// <summary>Panel, person file > Tutelas: who tutors this account and whom it tutors.</summary>
internal sealed record BoardGuardianshipsResponse(IReadOnlyList<BoardGuardianshipItem> Guardians, IReadOnlyList<BoardGuardianshipItem> Wards);

/// <summary>Outcome of a guardianship command: null error = success.</summary>
internal sealed record GuardianResult(string? Error = null, Guid? Id = null)
{
    public static readonly GuardianResult Ok = new();

    public bool Succeeded => Error is null;

    public static GuardianResult Fail(string code) => new(code);
}

/// <summary>
/// Guardianships (phase 1b): a guardian creates child accounts, invites other guardians, removes guardians and gives a child
/// its own access. Invariants: nobody tutors themselves or whoever tutors them; a minor without own access always keeps at
/// least one active guardian (except when the board ends it); every change is audited and the people concerned are mailed.
/// </summary>
internal sealed class GuardianshipService(
    IdentityDbContext db,
    UsernameAllocator usernames,
    EmailTokenService tokens,
    ISessionService sessions,
    CredentialService credentials,
    IdentityMailer mailer,
    AuthLinks links,
    IAuditLog audit,
    TimeProvider time)
{
    public const int MaxWards = 10;

    public async Task<WardsResponse> ListAsync(Guid accountId, CancellationToken ct)
    {
        var wards = await (
            from g in db.Guardianships.AsNoTracking()
            where g.GuardianAccountId == accountId && g.Status == GuardianshipStatus.Active
            join a in db.Accounts.AsNoTracking() on g.WardAccountId equals a.Id
            where a.DeletedAt == null
            orderby a.FirstName, a.LastName
            select new { a.Id, a.FirstName, a.LastName, a.Username, a.BirthDate, Own = db.Credentials.Any(c => c.AccountId == a.Id) })
            .ToListAsync(ct);
        var guardians = await GuardianNamesAsync(accountId, ct);
        return new WardsResponse(
            [.. wards.Select(w => new WardItem(w.Id, w.FirstName, w.LastName, w.Username, w.BirthDate is { } b ? AgeRules.Describe(b, time).Age : null, w.Own))],
            guardians,
            guardians.Count > 0 && await IsAdultAsync(accountId, ct));
    }

    /// <summary>
    /// "Tengo hijos" in Mi cuenta > Datos (own account): shows the "Hijos y tutores" section. A minor cannot tick it
    /// (<c>guardian_minor</c>); it cannot be cleared while the account tutors someone (<c>has_wards</c>).
    /// </summary>
    public async Task<GuardianResult> SetHasChildrenAsync(Guid accountId, bool hasChildren, CancellationToken ct)
    {
        if (hasChildren && await IsMinorAsync(accountId, ct))
        {
            return GuardianResult.Fail(GuardianErrors.GuardianMinor);
        }

        if (!hasChildren && await db.Guardianships.AnyAsync(g => g.GuardianAccountId == accountId && g.Status == GuardianshipStatus.Active, ct))
        {
            return GuardianResult.Fail(GuardianErrors.HasWards);
        }

        await db.Accounts.Where(a => a.Id == accountId).ExecuteUpdateAsync(set => set.SetProperty(a => a.HasChildren, hasChildren), ct);
        return GuardianResult.Ok;
    }

    /// <summary>
    /// "Terminar las tutelas": a person of 18 or more, signed in with its own access, ends every guardianship over its account
    /// (reason <c>adult</c>). The guardians are mailed and lose any acting state on it at once.
    /// </summary>
    public async Task<GuardianResult> EndAsAdultAsync(Guid accountId, CancellationToken ct)
    {
        if (!await IsAdultAsync(accountId, ct))
        {
            return GuardianResult.Fail(GuardianErrors.NotAdult);
        }

        var rows = await db.Guardianships.Where(g => g.WardAccountId == accountId && g.Status == GuardianshipStatus.Active).ToListAsync(ct);
        if (rows.Count == 0)
        {
            return GuardianResult.Fail(GuardianErrors.NotFound);
        }

        foreach (var row in rows)
        {
            await EndAsync(row, GuardianEndReasons.Adult, ct);
            await audit.RecordAsync(GuardianAuditActions.GuardianEnded, "account", accountId.ToString(), new { guardian = row.GuardianAccountId, reason = GuardianEndReasons.Adult }, ct);
            await MailRemovedAsync(row.GuardianAccountId, accountId, byBoard: false, ct, byAdult: true);
        }

        return GuardianResult.Ok;
    }

    /// <summary>
    /// Daily: wards with an active guardianship that turned 18 in the last <see cref="AdultNoticeWindowDays"/> days. The person
    /// (when it has its own access) and every guardian are told; without own access the guardians are asked to give it. The
    /// mails carry a deduplication key per account and recipient, so the days of the window never repeat them. Returns how many
    /// accounts were looked at.
    /// </summary>
    public async Task<int> NotifyAdultWardsAsync(CancellationToken ct)
    {
        // Birth dates are encrypted (Q-002): the wards (a small set) are loaded and filtered here.
        var today = MadridClock.Today(time);
        var candidates = await (
            from a in db.Accounts.AsNoTracking()
            where a.DeletedAt == null && a.BirthDate != null
                && db.Guardianships.Any(g => g.WardAccountId == a.Id && g.Status == GuardianshipStatus.Active)
            select new { a.Id, a.FirstName, a.BirthDate, Own = db.Credentials.Where(c => c.AccountId == a.Id).Select(c => c.UserName).FirstOrDefault() })
            .ToListAsync(ct);
        var wards = candidates.Where(a => TurnedAdultWithin(a.BirthDate!.Value, today)).ToList();
        foreach (var ward in wards)
        {
            var hasOwnAccess = ward.Own is not null;
            if (ward.Own is { } own)
            {
                mailer.Enqueue(IdentityEmails.WardAdult(own, ward.FirstName, null, hasOwnAccess, links.Account, ward.Id, $"ward-adult:{ward.Id}:{ward.Id}"));
            }

            foreach (var guardian in await GuardianAudience.GuardiansAsync(db, ward.Id, ct))
            {
                mailer.Enqueue(IdentityEmails.WardAdult(guardian.Email, guardian.FirstName, ward.FirstName, hasOwnAccess, links.Account, guardian.AccountId, $"ward-adult:{ward.Id}:{guardian.AccountId}"));
            }
        }

        return wards.Count;
    }

    /// <summary>Days after the 18th birthday during which the daily job still sends the notice (covers missed runs).</summary>
    public const int AdultNoticeWindowDays = 7;

    /// <summary>True when the 18th birthday (29 February ages on 1 March) fell on one of the last <see cref="AdultNoticeWindowDays"/> days, today included.</summary>
    internal static bool TurnedAdultWithin(DateOnly birthDate, DateOnly today) =>
        today.AddDays(-AdultNoticeWindowDays) is var before && before >= birthDate
        && AgeCalculator.AgeOn(birthDate, today) >= AgeCalculator.AdultAge
        && AgeCalculator.AgeOn(birthDate, before) < AgeCalculator.AdultAge;

    public async Task<bool> IsActiveGuardianAsync(Guid guardianAccountId, Guid wardAccountId, CancellationToken ct) =>
        await db.Guardianships.AnyAsync(
            g => g.GuardianAccountId == guardianAccountId && g.WardAccountId == wardAccountId && g.Status == GuardianshipStatus.Active, ct);

    public async Task<GuardianResult> CreateWardAsync(Guid guardianAccountId, string firstName, string lastName, DateOnly birthDate, CancellationToken ct)
    {
        if (AgeRules.Describe(birthDate, time).IsMinor is false)
        {
            return GuardianResult.Fail(GuardianErrors.WardAdult);
        }

        if (await IsMinorAsync(guardianAccountId, ct))
        {
            return GuardianResult.Fail(GuardianErrors.GuardianMinor);
        }

        if (await db.Guardianships.CountAsync(g => g.GuardianAccountId == guardianAccountId && g.Status == GuardianshipStatus.Active, ct) >= MaxWards)
        {
            return GuardianResult.Fail(GuardianErrors.TooManyWards);
        }

        var ward = await usernames.CreateAccountAsync(firstName.Trim(), lastName.Trim(), birthDate, cancellationToken: ct);
        db.Guardianships.Add(NewGuardianship(guardianAccountId, ward.Id, addedBy: guardianAccountId));
        await MarkHasChildrenAsync(guardianAccountId, ct);
        await db.SaveChangesAsync(ct);
        await audit.RecordAsync(GuardianAuditActions.WardCreated, "account", ward.Id.ToString(), new { guardian = guardianAccountId }, ct);
        return new GuardianResult(Id: ward.Id);
    }

    public async Task<GuardiansResponse?> GuardiansOfAsync(Guid guardianAccountId, Guid wardAccountId, CancellationToken ct)
    {
        if (!await IsActiveGuardianAsync(guardianAccountId, wardAccountId, ct))
        {
            return null;
        }

        var now = time.GetUtcNow();
        var invitations = await db.EmailTokens.AsNoTracking()
            .Where(t => t.AccountId == wardAccountId && t.Purpose == EmailTokenPurpose.GuardianInvite && t.UsedAt == null && t.ExpiresAt > now)
            .OrderBy(t => t.CreatedAt)
            .Select(t => new InvitationItem(t.Id, t.NewEmail!, t.ExpiresAt))
            .ToListAsync(ct);
        var login = await db.Credentials.AsNoTracking().Where(c => c.AccountId == wardAccountId).Select(c => c.UserName).FirstOrDefaultAsync(ct);
        var pendingAccess = login is null
            ? await db.EmailTokens.AsNoTracking()
                .Where(t => t.AccountId == wardAccountId && t.Purpose == EmailTokenPurpose.WardAccess && t.UsedAt == null && t.ExpiresAt > now)
                .OrderByDescending(t => t.CreatedAt).Select(t => t.NewEmail).FirstOrDefaultAsync(ct)
            : null;
        return new GuardiansResponse(await GuardianNamesAsync(wardAccountId, ct), invitations, login is not null, login ?? pendingAccess);
    }

    public async Task<GuardianResult> InviteAsync(Guid guardianAccountId, Guid wardAccountId, string email, CancellationToken ct)
    {
        if (!await IsActiveGuardianAsync(guardianAccountId, wardAccountId, ct))
        {
            return GuardianResult.Fail(GuardianErrors.NotGuardian);
        }

        var normalized = IdentityRules.NormalizeEmail(email);
        var now = time.GetUtcNow();
        if (await db.EmailTokens.AnyAsync(
                t => t.AccountId == wardAccountId && t.Purpose == EmailTokenPurpose.GuardianInvite && t.NewEmail == normalized && t.UsedAt == null && t.ExpiresAt > now, ct))
        {
            return GuardianResult.Fail(GuardianErrors.InvitationOpen);
        }

        var inviter = await NameAsync(guardianAccountId, ct);
        var ward = await NameAsync(wardAccountId, ct);
        var token = await tokens.IssueInvitationAsync(wardAccountId, EmailTokenPurpose.GuardianInvite, normalized, ct);
        mailer.Enqueue(IdentityEmails.GuardianInvitation(normalized, inviter, ward, links.GuardianInvitation(token)));
        await audit.RecordAsync(GuardianAuditActions.GuardianInvited, "account", wardAccountId.ToString(), new { by = guardianAccountId }, ct);
        return GuardianResult.Ok;
    }

    public async Task<GuardianResult> CancelInvitationAsync(Guid guardianAccountId, Guid wardAccountId, Guid invitationId, CancellationToken ct)
    {
        if (!await IsActiveGuardianAsync(guardianAccountId, wardAccountId, ct))
        {
            return GuardianResult.Fail(GuardianErrors.NotGuardian);
        }

        var now = time.GetUtcNow();
        var rows = await db.EmailTokens
            .Where(t => t.Id == invitationId && t.AccountId == wardAccountId && t.Purpose == EmailTokenPurpose.GuardianInvite && t.UsedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(t => t.UsedAt, now), ct);
        if (rows == 0)
        {
            return GuardianResult.Fail(GuardianErrors.NotFound);
        }

        await audit.RecordAsync(GuardianAuditActions.InvitationCancelled, "account", wardAccountId.ToString(), new { by = guardianAccountId }, ct);
        return GuardianResult.Ok;
    }

    /// <summary>The ward's name of a valid invitation (the accept page shows it before the person confirms).</summary>
    public async Task<string?> InvitationWardNameAsync(string? token, CancellationToken ct) =>
        await tokens.PeekAsync(token, EmailTokenPurpose.GuardianInvite, ct) is { } row ? await NameAsync(row.AccountId, ct) : null;

    /// <summary>Accepts an invitation with the signed-in account. The token is the proof: the account e-mail need not match it.</summary>
    public async Task<GuardianResult> AcceptAsync(Guid accountId, string? token, CancellationToken ct)
    {
        var invitation = await tokens.PeekAsync(token, EmailTokenPurpose.GuardianInvite, ct);
        if (invitation is null || !await db.Accounts.AnyAsync(a => a.Id == invitation.AccountId && a.DeletedAt == null, ct))
        {
            return GuardianResult.Fail(GuardianErrors.InvalidToken);
        }

        var wardId = invitation.AccountId;
        var check = await CanAddAsync(accountId, wardId, ct);
        if (check is not null)
        {
            return GuardianResult.Fail(check);
        }

        if (await tokens.ConsumeAsync(token, EmailTokenPurpose.GuardianInvite, ct) is null)
        {
            return GuardianResult.Fail(GuardianErrors.InvalidToken);
        }

        db.Guardianships.Add(NewGuardianship(accountId, wardId, addedBy: accountId));
        await MarkHasChildrenAsync(accountId, ct);
        await db.SaveChangesAsync(ct);
        await audit.RecordAsync(GuardianAuditActions.GuardianAdded, "account", wardId.ToString(), new { guardian = accountId, via = "invitation" }, ct);
        await MailOtherGuardiansAsync(wardId, accountId, ct);
        return new GuardianResult(Id: wardId);
    }

    /// <summary>
    /// Ends the guardianship of <paramref name="guardianToRemove"/> over the ward. <paramref name="actorAccountId"/> must be an
    /// active guardian (removing themselves = leaving). Never leaves a minor without own access with no guardian.
    /// </summary>
    public async Task<GuardianResult> RemoveAsync(Guid actorAccountId, Guid wardAccountId, Guid guardianToRemove, CancellationToken ct)
    {
        if (!await IsActiveGuardianAsync(actorAccountId, wardAccountId, ct))
        {
            return GuardianResult.Fail(GuardianErrors.NotGuardian);
        }

        var row = await db.Guardianships.FirstOrDefaultAsync(
            g => g.GuardianAccountId == guardianToRemove && g.WardAccountId == wardAccountId && g.Status == GuardianshipStatus.Active, ct);
        if (row is null)
        {
            return GuardianResult.Fail(GuardianErrors.NotFound);
        }

        if (await WouldOrphanAsync(wardAccountId, ct))
        {
            return GuardianResult.Fail(GuardianErrors.LastGuardian);
        }

        var self = actorAccountId == guardianToRemove;
        await EndAsync(row, self ? GuardianEndReasons.Left : GuardianEndReasons.Removed, ct);
        await audit.RecordAsync(GuardianAuditActions.GuardianEnded, "account", wardAccountId.ToString(), new { guardian = guardianToRemove, reason = row.EndedReason }, ct);
        if (!self)
        {
            await MailRemovedAsync(guardianToRemove, wardAccountId, byBoard: false, ct);
        }

        return GuardianResult.Ok;
    }

    public async Task<GuardianResult> InviteOwnAccessAsync(Guid guardianAccountId, Guid wardAccountId, string email, CancellationToken ct)
    {
        if (!await IsActiveGuardianAsync(guardianAccountId, wardAccountId, ct))
        {
            return GuardianResult.Fail(GuardianErrors.NotGuardian);
        }

        if (await db.Credentials.AnyAsync(c => c.AccountId == wardAccountId, ct))
        {
            return GuardianResult.Fail(GuardianErrors.HasOwnAccess);
        }

        var normalized = IdentityRules.NormalizeEmail(email);
        if (await credentials.FindByEmailAsync(normalized) is not null)
        {
            return GuardianResult.Fail(GuardianErrors.EmailTaken);
        }

        // One pending own-access invitation per child: a new one replaces any other.
        var now = time.GetUtcNow();
        await db.EmailTokens.Where(t => t.AccountId == wardAccountId && t.Purpose == EmailTokenPurpose.WardAccess && t.UsedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(t => t.UsedAt, now), ct);
        var token = await tokens.IssueInvitationAsync(wardAccountId, EmailTokenPurpose.WardAccess, normalized, ct);
        var ward = await db.Accounts.AsNoTracking().Where(a => a.Id == wardAccountId).Select(a => a.FirstName).FirstAsync(ct);
        mailer.Enqueue(IdentityEmails.WardAccessInvitation(normalized, ward, await NameAsync(guardianAccountId, ct), links.WardAccess(token), wardAccountId));
        await audit.RecordAsync(GuardianAuditActions.WardAccessInvited, "account", wardAccountId.ToString(), new { by = guardianAccountId }, ct);
        return GuardianResult.Ok;
    }

    /// <summary>
    /// The child opens the own-access link and chooses a password: creates its credential (login e-mail = the invited one,
    /// confirmed because the link reached it). Returns the new credential, or the error code.
    /// </summary>
    public async Task<(ApplicationCredential? Credential, string? Error)> CreateOwnAccessAsync(string? token, string password, CancellationToken ct)
    {
        var invitation = await tokens.PeekAsync(token, EmailTokenPurpose.WardAccess, ct);
        if (invitation is null || invitation.NewEmail is null
            || !await db.Accounts.AnyAsync(a => a.Id == invitation.AccountId && a.DeletedAt == null, ct))
        {
            return (null, GuardianErrors.InvalidToken);
        }

        if (await db.Credentials.AnyAsync(c => c.AccountId == invitation.AccountId, ct))
        {
            return (null, GuardianErrors.HasOwnAccess);
        }

        if (await credentials.FindByEmailAsync(invitation.NewEmail) is not null)
        {
            return (null, GuardianErrors.EmailTaken);
        }

        if (await tokens.ConsumeAsync(token, EmailTokenPurpose.WardAccess, ct) is null)
        {
            return (null, GuardianErrors.InvalidToken);
        }

        var credential = new ApplicationCredential
        {
            AccountId = invitation.AccountId,
            UserName = invitation.NewEmail,
            EmailConfirmed = true,
            CreatedAt = time.GetUtcNow(),
        };
        credential.PasswordHash = credentials.Hash(credential, password);
        if (!(await credentials.CreateAsync(credential)).Succeeded)
        {
            return (null, GuardianErrors.EmailTaken);
        }

        // A WCA account linked by a guardian now signs the child in too; with a password of its own, the child may unlink it.
        await db.ExternalLogins.Where(e => e.AccountId == invitation.AccountId)
            .ExecuteUpdateAsync(set => set.SetProperty(e => e.HadPassword, true), ct);

        await audit.RecordAsync(GuardianAuditActions.WardAccessCreated, "account", invitation.AccountId.ToString(), null, ct);
        return (credential, null);
    }

    // ---- board -----------------------------------------------------------------------------------------------------

    /// <summary>Guardians and wards of an account for the panel, active and ended, newest first. Null when the account does not exist.</summary>
    public async Task<BoardGuardianshipsResponse?> BoardListAsync(Guid accountId, CancellationToken ct)
    {
        if (!await db.Accounts.AnyAsync(a => a.Id == accountId && a.DeletedAt == null, ct))
        {
            return null;
        }

        var guardians = await (
            from g in db.Guardianships.AsNoTracking()
            where g.WardAccountId == accountId
            join a in db.Accounts.AsNoTracking() on g.GuardianAccountId equals a.Id
            orderby g.Since descending
            select new BoardGuardianshipItem(g.Id, a.Id, a.FirstName + " " + a.LastName, a.Username, g.Status == GuardianshipStatus.Active, g.Since, g.Until, g.EndedReason, g.AddedBy == null))
            .ToListAsync(ct);
        var wards = await (
            from g in db.Guardianships.AsNoTracking()
            where g.GuardianAccountId == accountId
            join a in db.Accounts.AsNoTracking() on g.WardAccountId equals a.Id
            orderby g.Since descending
            select new BoardGuardianshipItem(g.Id, a.Id, a.FirstName + " " + a.LastName, a.Username, g.Status == GuardianshipStatus.Active, g.Since, g.Until, g.EndedReason, g.AddedBy == null))
            .ToListAsync(ct);
        return new BoardGuardianshipsResponse(guardians, wards);
    }

    public async Task<GuardianResult> BoardAddAsync(Guid wardAccountId, string guardianUsername, string reason, CancellationToken ct)
    {
        // Usernames are stored lower-case (check constraint), so the typed one is normalised before the lookup.
        var username = guardianUsername.Trim().ToLowerInvariant();
        var guardianId = await db.Accounts.AsNoTracking()
            .Where(a => a.Username == username && a.DeletedAt == null)
            .Select(a => (Guid?)a.Id).FirstOrDefaultAsync(ct);
        if (guardianId is not { } guardian || !await db.Accounts.AnyAsync(a => a.Id == wardAccountId && a.DeletedAt == null, ct))
        {
            return GuardianResult.Fail(GuardianErrors.NotFound);
        }

        var check = await CanAddAsync(guardian, wardAccountId, ct);
        if (check is not null)
        {
            return GuardianResult.Fail(check);
        }

        db.Guardianships.Add(NewGuardianship(guardian, wardAccountId, addedBy: null));
        await MarkHasChildrenAsync(guardian, ct);
        await db.SaveChangesAsync(ct);
        await audit.RecordAsync(GuardianAuditActions.GuardianAdded, "account", wardAccountId.ToString(), new { guardian, via = "board", reason }, ct);
        await MailOtherGuardiansAsync(wardAccountId, guardian, ct);
        return GuardianResult.Ok;
    }

    /// <summary>The board can end any guardianship, even the last one of a minor (the panel warns before).</summary>
    public async Task<GuardianResult> BoardEndAsync(Guid accountId, Guid guardianshipId, string reason, CancellationToken ct)
    {
        var row = await db.Guardianships.FirstOrDefaultAsync(
            g => g.Id == guardianshipId && (g.WardAccountId == accountId || g.GuardianAccountId == accountId) && g.Status == GuardianshipStatus.Active, ct);
        if (row is null)
        {
            return GuardianResult.Fail(GuardianErrors.NotFound);
        }

        await EndAsync(row, GuardianEndReasons.Board, ct);
        await audit.RecordAsync(GuardianAuditActions.GuardianEnded, "account", row.WardAccountId.ToString(), new { guardian = row.GuardianAccountId, reason = GuardianEndReasons.Board, note = reason }, ct);
        await MailRemovedAsync(row.GuardianAccountId, row.WardAccountId, byBoard: true, ct);
        return GuardianResult.Ok;
    }

    // ---- helpers ---------------------------------------------------------------------------------------------------

    /// <summary>Null when <paramref name="guardian"/> may become a guardian of <paramref name="ward"/>; otherwise the error code.</summary>
    private async Task<string?> CanAddAsync(Guid guardian, Guid ward, CancellationToken ct)
    {
        if (guardian == ward || await IsActiveGuardianAsync(ward, guardian, ct))
        {
            return GuardianErrors.Cycle;
        }

        if (await IsActiveGuardianAsync(guardian, ward, ct))
        {
            return GuardianErrors.AlreadyGuardian;
        }

        return await IsMinorAsync(guardian, ct) ? GuardianErrors.GuardianMinor : null;
    }

    /// <summary>
    /// True when the ward has no own access and a single active guardian: nobody could reach the account any more. Applies at
    /// any age (an adult ward without own access still depends on its guardians until it gets one).
    /// </summary>
    private async Task<bool> WouldOrphanAsync(Guid wardAccountId, CancellationToken ct)
    {
        var active = await db.Guardianships.CountAsync(g => g.WardAccountId == wardAccountId && g.Status == GuardianshipStatus.Active, ct);
        if (active > 1)
        {
            return false;
        }

        return !await db.Credentials.AnyAsync(c => c.AccountId == wardAccountId, ct);
    }

    private async Task EndAsync(Guardianship row, string reason, CancellationToken ct)
    {
        row.Status = GuardianshipStatus.Ended;
        row.Until = time.GetUtcNow();
        row.EndedReason = reason;
        await db.SaveChangesAsync(ct);
        await sessions.ClearActingAsync(row.GuardianAccountId, row.WardAccountId, ct);
        await db.Accounts.Where(a => a.Id == row.GuardianAccountId && a.LastActingAccountId == row.WardAccountId)
            .ExecuteUpdateAsync(set => set.SetProperty(a => a.LastActingAccountId, (Guid?)null), ct);
    }

    /// <summary>A guardian always sees "Hijos y tutores": its "Tengo hijos" flag is ticked when it gets a ward.</summary>
    private async Task MarkHasChildrenAsync(Guid guardianAccountId, CancellationToken ct) =>
        await db.Accounts.Where(a => a.Id == guardianAccountId && !a.HasChildren)
            .ExecuteUpdateAsync(set => set.SetProperty(a => a.HasChildren, true), ct);

    private Guardianship NewGuardianship(Guid guardian, Guid ward, Guid? addedBy) => new()
    {
        Id = Guid.CreateVersion7(),
        GuardianAccountId = guardian,
        WardAccountId = ward,
        Status = GuardianshipStatus.Active,
        Since = time.GetUtcNow(),
        AddedBy = addedBy,
    };

    private async Task<bool> IsMinorAsync(Guid accountId, CancellationToken ct)
    {
        var birth = await db.Accounts.AsNoTracking().Where(a => a.Id == accountId).Select(a => a.BirthDate).FirstOrDefaultAsync(ct);
        return birth is { } b && AgeRules.Describe(b, time).IsMinor;
    }

    /// <summary>18 or older by the stored birth date (unknown birth date: not adult).</summary>
    private async Task<bool> IsAdultAsync(Guid accountId, CancellationToken ct)
    {
        var birth = await db.Accounts.AsNoTracking().Where(a => a.Id == accountId).Select(a => a.BirthDate).FirstOrDefaultAsync(ct);
        return birth is { } b && !AgeRules.Describe(b, time).IsMinor;
    }

    private async Task<IReadOnlyList<PersonName>> GuardianNamesAsync(Guid wardAccountId, CancellationToken ct) =>
        await (
            from g in db.Guardianships.AsNoTracking()
            where g.WardAccountId == wardAccountId && g.Status == GuardianshipStatus.Active
            join a in db.Accounts.AsNoTracking() on g.GuardianAccountId equals a.Id
            orderby g.Since
            select new PersonName(a.Id, a.FirstName, a.LastName))
            .ToListAsync(ct);

    private async Task<string> NameAsync(Guid accountId, CancellationToken ct) =>
        await db.Accounts.AsNoTracking().Where(a => a.Id == accountId).Select(a => a.FirstName + " " + a.LastName).FirstAsync(ct);

    private async Task MailOtherGuardiansAsync(Guid wardAccountId, Guid newGuardian, CancellationToken ct)
    {
        var ward = await NameAsync(wardAccountId, ct);
        var added = await NameAsync(newGuardian, ct);
        var others = await (
            from g in db.Guardianships.AsNoTracking()
            where g.WardAccountId == wardAccountId && g.Status == GuardianshipStatus.Active && g.GuardianAccountId != newGuardian
            join a in db.Accounts.AsNoTracking() on g.GuardianAccountId equals a.Id
            join c in db.Credentials.AsNoTracking() on a.Id equals c.AccountId
            select new { a.Id, a.FirstName, c.UserName })
            .ToListAsync(ct);
        foreach (var other in others.Where(o => o.UserName is not null))
        {
            mailer.Enqueue(IdentityEmails.GuardianAdded(other.UserName!, other.FirstName, added, ward, links.Account, other.Id));
        }
    }

    private async Task MailRemovedAsync(Guid guardianAccountId, Guid wardAccountId, bool byBoard, CancellationToken ct, bool byAdult = false)
    {
        var target = await (
            from a in db.Accounts.AsNoTracking()
            where a.Id == guardianAccountId
            join c in db.Credentials.AsNoTracking() on a.Id equals c.AccountId
            select new { a.FirstName, c.UserName })
            .FirstOrDefaultAsync(ct);
        if (target?.UserName is { } to)
        {
            mailer.Enqueue(IdentityEmails.GuardianRemoved(to, target.FirstName, await NameAsync(wardAccountId, ct), byBoard, guardianAccountId, byAdult));
        }
    }
}
