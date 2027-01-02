using System.Security.Cryptography;
using System.Text;
using Ams.Identity.Contracts;
using Ams.Membership.Contracts;
using Ams.Membership.Domain;
using Ams.Membership.Infrastructure;
using Ams.SharedKernel.Auditing;
using Microsoft.EntityFrameworkCore;

namespace Ams.Membership.Application;

/// <summary>Profile data, guardian data and consents of an account (<see cref="IMembershipApi"/>). Audit rows never carry sensitive values.</summary>
internal sealed class MembershipService(
    MembershipDbContext db,
    IIdentityApi identity,
    IAuditLog audit,
    ICurrentUser currentUser,
    PublicList.PublicMembersCache publicList,
    Status.MembershipStateReader state,
    TimeProvider time) : IMembershipApi
{
    private static readonly string[] NifField = ["nif"];

    public async Task<bool> IsMemberAsync(Guid accountId, CancellationToken cancellationToken = default) =>
        (await state.ReadAsync(accountId, cancellationToken)).IsMember;

    public async Task<IReadOnlyDictionary<Guid, IReadOnlyList<MembershipSpan>>> GetMembershipSpansAsync(
        IReadOnlyCollection<Guid> accountIds, DateTimeOffset endsAfter, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(accountIds);
        var ids = accountIds.Distinct().ToArray();
        var rows = await db.Periods.AsNoTracking()
            .Where(p => ids.Contains(p.AccountId) && p.EndsAt > endsAfter)
            .OrderBy(p => p.StartsAt)
            .Select(p => new { p.AccountId, p.StartsAt, p.EndsAt })
            .ToListAsync(cancellationToken);
        return rows
            .GroupBy(r => r.AccountId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<MembershipSpan>)g.Select(r => new MembershipSpan(r.StartsAt, r.EndsAt)).ToList());
    }

    public async Task<MemberProfile?> GetProfileAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        var member = await db.Members.AsNoTracking().FirstOrDefaultAsync(m => m.AccountId == accountId, cancellationToken);
        var age = await identity.GetAgeAsync(accountId, cancellationToken);
        var hasGuardian = member?.HasGuardianData == true;
        var latest = await LatestConsentsAsync(accountId, cancellationToken);
        var dataProcessing = latest.GetValueOrDefault(ConsentTypes.DataProcessing)?.Granted == true;

        GuardianData? guardian = hasGuardian
            ? new GuardianData(member!.GuardianName!, member.GuardianNif, member.GuardianEmail!, member.GuardianPhone)
            : null;
        return new MemberProfile(
            member?.Nif,
            member?.Phone,
            age?.BirthDate,
            age?.IsMinor ?? false,
            age?.IsUnder14 ?? false,
            ConsentPolicy.ProfileComplete(age, hasGuardian, dataProcessing, member?.Nif is not null),
            guardian,
            ConsentPolicy.GuardianDecisionPending(age, hasGuardian, member?.GuardianKeptAt is not null));
    }

    public async Task<MembershipResult> UpdateProfileAsync(Guid accountId, string? nif, string? phone, DateOnly? birthDate, CancellationToken cancellationToken = default)
    {
        var errors = new Dictionary<string, string[]>();
        var cleanNif = ProfileValidation.Nif(nif, "nif", "nif_required", "nif_invalid", errors, required: false);
        var cleanPhone = ProfileValidation.Phone(phone, errors);
        if (errors.Count > 0)
        {
            return new MembershipResult(MembershipOutcome.Invalid, errors);
        }

        // Adults must keep a NIF: checked with the age the account will have after this call (a new birth date counts).
        var currentAge = await identity.GetAgeAsync(accountId, cancellationToken);
        // An out-of-range new date is left to SetBirthDateAsync, which reports it.
        var effectiveAge = currentAge ?? (birthDate is { } newDate && newDate >= new DateOnly(1900, 1, 1) && newDate <= Registration.RegistrationValidation.MadridToday(time)
            ? AgeRules.Describe(newDate, time)
            : null);
        if (cleanNif is null && effectiveAge is not null && ConsentPolicy.NifRequired(effectiveAge))
        {
            return MembershipResult.Invalid("nif", "nif_required");
        }

        var changed = new List<string>();
        if (birthDate is { } date)
        {
            var outcome = await identity.SetBirthDateAsync(accountId, date, cancellationToken);
            switch (outcome)
            {
                case SetBirthDateOutcome.NotFound:
                    return MembershipResult.NotFound;
                case SetBirthDateOutcome.Locked:
                    return MembershipResult.Invalid("birthDate", "birth_date_locked");
                case SetBirthDateOutcome.OutOfRange:
                    return MembershipResult.Invalid("birthDate", date < new DateOnly(1900, 1, 1) ? "birth_date_too_old" : "birth_date_future");
                case SetBirthDateOutcome.Set:
                    changed.Add("birthDate");
                    break;
                case SetBirthDateOutcome.Unchanged:
                    break;
            }
        }

        var member = await GetOrCreateMemberAsync(accountId, cancellationToken);
        if (member.Nif != cleanNif)
        {
            member.Nif = cleanNif;
            changed.Add("nif");
        }

        if (member.Phone != cleanPhone)
        {
            member.Phone = cleanPhone;
            changed.Add("phone");
        }

        member.UpdatedAt = time.GetUtcNow();
        await db.SaveChangesAsync(cancellationToken);
        if (changed.Count > 0)
        {
            await audit.RecordAsync("member.profile_updated", "member", accountId.ToString(), new { fields = changed }, cancellationToken);
        }

        return MembershipResult.Ok;
    }

    public async Task<MembershipResult> SetNifAsync(Guid accountId, string nif, CancellationToken cancellationToken = default)
    {
        var errors = new Dictionary<string, string[]>();
        var clean = ProfileValidation.Nif(nif, "nif", "nif_required", "nif_invalid", errors, required: true);
        if (clean is null)
        {
            return new MembershipResult(MembershipOutcome.Invalid, errors);
        }

        var member = await GetOrCreateMemberAsync(accountId, cancellationToken);
        if (member.Nif == clean)
        {
            return MembershipResult.Ok;
        }

        member.Nif = clean;
        member.UpdatedAt = time.GetUtcNow();
        await db.SaveChangesAsync(cancellationToken);
        await audit.RecordAsync("member.profile_updated", "member", accountId.ToString(), new { fields = NifField }, cancellationToken);
        return MembershipResult.Ok;
    }

    public async Task<IReadOnlyList<ConsentView>> GetConsentsAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        var age = await identity.GetAgeAsync(accountId, cancellationToken);
        var hasGuardian = await HasGuardianAsync(accountId, cancellationToken);
        var editable = ConsentPolicy.CannotAnswer(age, hasGuardian) is null;
        var latest = await LatestConsentsAsync(accountId, cancellationToken);
        return ConsentTypes.All
            .Select(type =>
            {
                var current = latest.GetValueOrDefault(type);
                return new ConsentView(
                    type,
                    current?.Granted,
                    ConsentTypes.CurrentVersion,
                    ConsentTexts.Current(type),
                    current?.GivenAt,
                    current?.GivenByGuardian ?? false,
                    ConsentTypes.IsRequired(type),
                    editable);
            })
            .ToArray();
    }

    public Task<MembershipResult> SetConsentAsync(Guid accountId, Guid givenByAccountId, ConsentAnswer answer, CancellationToken cancellationToken = default) =>
        SetConsentsAsync(accountId, givenByAccountId, [answer], cancellationToken);

    public async Task<MembershipResult> SetConsentsAsync(Guid accountId, Guid givenByAccountId, IReadOnlyList<ConsentAnswer> answers, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(answers);
        if (answers.Count == 0)
        {
            return MembershipResult.Invalid("consents", "consents_required");
        }

        var codes = new List<string>();
        foreach (var answer in answers)
        {
            if (answer is null || !ConsentTypes.IsKnown(answer.Type))
            {
                codes.Add("consent_type_unknown");
            }
            else if (answer.TextVersion != ConsentTypes.CurrentVersion)
            {
                codes.Add("text_version_stale");
            }
        }

        if (codes.Count == 0 && answers.GroupBy(a => a.Type).Any(g => g.Count() > 1))
        {
            codes.Add("consent_duplicate");
        }

        if (codes.Count > 0)
        {
            return new MembershipResult(MembershipOutcome.Invalid, new Dictionary<string, string[]> { ["consents"] = [.. codes.Distinct()] });
        }

        var age = await identity.GetAgeAsync(accountId, cancellationToken);
        var hasGuardian = await HasGuardianAsync(accountId, cancellationToken);
        if (ConsentPolicy.CannotAnswer(age, hasGuardian) is var (field, code))
        {
            return MembershipResult.Invalid(field, code);
        }

        var latest = await LatestConsentsAsync(accountId, cancellationToken);
        var now = time.GetUtcNow();
        var ipHash = currentUser.IpAddress is { } ip ? Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(ip))) : null;
        var byGuardian = ConsentPolicy.ConsentGivenByGuardian(age!);
        var added = new List<Consent>();
        foreach (var answer in answers)
        {
            var current = latest.GetValueOrDefault(answer.Type);
            if (current is not null && current.Granted == answer.Granted && current.TextVersion == answer.TextVersion)
            {
                continue; // nothing changed: do not grow the history
            }

            added.Add(new Consent
            {
                Id = Guid.CreateVersion7(),
                AccountId = accountId,
                Type = answer.Type,
                Granted = answer.Granted,
                TextVersion = answer.TextVersion,
                GivenByAccountId = givenByAccountId,
                GivenByGuardian = byGuardian,
                GivenAt = now,
                IpHash = ipHash,
            });
        }

        if (added.Count == 0)
        {
            return MembershipResult.Ok;
        }

        db.Consents.AddRange(added);
        await db.SaveChangesAsync(cancellationToken);
        publicList.Invalidate(); // a publish_data answer changes the public list
        foreach (var consent in added)
        {
            await audit.RecordAsync(
                "consent.changed",
                "consent",
                accountId.ToString(),
                new { type = consent.Type, granted = consent.Granted, textVersion = consent.TextVersion, byGuardian = consent.GivenByGuardian },
                cancellationToken);
        }

        return MembershipResult.Ok;
    }

    public async Task<MembershipResult> SaveGuardianDataAsync(Guid accountId, GuardianData guardian, CancellationToken cancellationToken = default)
    {
        var age = await identity.GetAgeAsync(accountId, cancellationToken);
        if (age is null)
        {
            return MembershipResult.Invalid("birthDate", "birth_date_required");
        }

        if (!ConsentPolicy.GuardianDataRequired(age))
        {
            return MembershipResult.Invalid("guardian", "not_a_minor");
        }

        var clean = ProfileValidation.Guardian(guardian, out var errors);
        if (clean is null)
        {
            return new MembershipResult(MembershipOutcome.Invalid, errors);
        }

        var member = await GetOrCreateMemberAsync(accountId, cancellationToken);
        member.GuardianName = clean.FullName;
        member.GuardianNif = clean.Nif;
        member.GuardianEmail = clean.Email;
        member.GuardianPhone = clean.Phone;
        member.GuardianKeptAt = null;
        member.UpdatedAt = time.GetUtcNow();
        await db.SaveChangesAsync(cancellationToken);
        await audit.RecordAsync("member.guardian_saved", "member", accountId.ToString(), cancellationToken: cancellationToken);
        return MembershipResult.Ok;
    }

    public async Task<MembershipResult> KeepGuardianDataAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        var age = await identity.GetAgeAsync(accountId, cancellationToken);
        if (age is null)
        {
            return MembershipResult.Invalid("birthDate", "birth_date_required");
        }

        if (age.IsMinor)
        {
            return MembershipResult.Invalid("guardian", "still_minor");
        }

        var member = await db.Members.FirstOrDefaultAsync(m => m.AccountId == accountId, cancellationToken);
        if (member?.HasGuardianData != true)
        {
            return MembershipResult.Invalid("guardian", "no_guardian_data");
        }

        member.GuardianKeptAt = time.GetUtcNow();
        member.UpdatedAt = member.GuardianKeptAt.Value;
        await db.SaveChangesAsync(cancellationToken);
        await audit.RecordAsync("member.guardian_kept", "member", accountId.ToString(), cancellationToken: cancellationToken);
        return MembershipResult.Ok;
    }

    public async Task<MembershipResult> DeleteGuardianDataAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        var age = await identity.GetAgeAsync(accountId, cancellationToken);
        if (age is null)
        {
            return MembershipResult.Invalid("birthDate", "birth_date_required");
        }

        if (age.IsMinor)
        {
            return MembershipResult.Invalid("guardian", "still_minor");
        }

        var member = await db.Members.FirstOrDefaultAsync(m => m.AccountId == accountId, cancellationToken);
        if (member?.HasGuardianData != true)
        {
            return MembershipResult.Ok; // idempotent
        }

        member.GuardianName = null;
        member.GuardianNif = null;
        member.GuardianEmail = null;
        member.GuardianPhone = null;
        member.GuardianKeptAt = null;
        member.UpdatedAt = time.GetUtcNow();
        await db.SaveChangesAsync(cancellationToken);
        await audit.RecordAsync("member.guardian_deleted", "member", accountId.ToString(), cancellationToken: cancellationToken);
        return MembershipResult.Ok;
    }

    private Task<bool> HasGuardianAsync(Guid accountId, CancellationToken cancellationToken) =>
        db.Members.AsNoTracking().AnyAsync(m => m.AccountId == accountId && m.GuardianName != null, cancellationToken);

    /// <summary>Latest answer per type (history is append-only; the newest row wins).</summary>
    private async Task<Dictionary<string, Consent>> LatestConsentsAsync(Guid accountId, CancellationToken cancellationToken)
    {
        var rows = await db.Consents.AsNoTracking().Where(c => c.AccountId == accountId).ToListAsync(cancellationToken);
        return rows
            .GroupBy(c => c.Type)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(c => c.GivenAt).ThenByDescending(c => c.Id).First());
    }

    private async Task<Member> GetOrCreateMemberAsync(Guid accountId, CancellationToken cancellationToken)
    {
        var member = await db.Members.FirstOrDefaultAsync(m => m.AccountId == accountId, cancellationToken);
        if (member is not null)
        {
            return member;
        }

        var now = time.GetUtcNow();
        member = new Member { AccountId = accountId, CreatedAt = now, UpdatedAt = now };
        db.Members.Add(member);
        return member;
    }
}
