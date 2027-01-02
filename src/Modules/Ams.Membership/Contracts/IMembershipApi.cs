using Ams.SharedKernel.Security;

namespace Ams.Membership.Contracts;

/// <summary>A consent as shown to the user: the current text and the latest answer, if any.</summary>
/// <param name="Granted">Null when the type was never answered.</param>
/// <param name="GivenByGuardian">The latest answer was given on behalf of a person under 14.</param>
/// <param name="EditableByUser">False while the person cannot answer yet (no birth date, or under 14 without guardian data).</param>
public sealed record ConsentView(
    string Type,
    bool? Granted,
    string TextVersion,
    string Text,
    DateTimeOffset? GivenAt,
    bool GivenByGuardian,
    bool Required,
    bool EditableByUser);

/// <summary>One answer sent by the user. <paramref name="TextVersion"/> must be the current version of the text shown.</summary>
public sealed record ConsentAnswer(string Type, bool Granted, string TextVersion);

/// <summary>Data of the guardian who authorises a minor's membership (with or without an account).</summary>
public sealed record GuardianData(
    [property: Sensitive] string FullName,
    [property: Sensitive] string? Nif,
    [property: Sensitive] string Email,
    [property: Sensitive] string? Phone);

/// <summary>Profile data of the account holder kept by Membership (D-009) plus the facts the UI needs.</summary>
public sealed record MemberProfile(
    [property: Sensitive] string? Nif,
    [property: Sensitive] string? Phone,
    [property: Sensitive] DateOnly? BirthDate,
    bool IsMinor,
    bool IsUnder14,
    bool ProfileComplete,
    GuardianData? Guardian,
    bool GuardianDecisionPending);

public enum MembershipOutcome
{
    Ok,

    /// <summary>Validation failed; see <see cref="MembershipResult.Errors"/> (stable codes per camel-case field).</summary>
    Invalid,

    NotFound,
}

/// <param name="Errors">Stable error codes per camel-case field name.</param>
public sealed record MembershipResult(MembershipOutcome Outcome, IReadOnlyDictionary<string, string[]>? Errors = null)
{
    public static MembershipResult Ok { get; } = new(MembershipOutcome.Ok);

    public static MembershipResult NotFound { get; } = new(MembershipOutcome.NotFound);

    public static MembershipResult Invalid(string field, string code) =>
        new(MembershipOutcome.Invalid, new Dictionary<string, string[]> { [field] = [code] });

    public bool Succeeded => Outcome == MembershipOutcome.Ok;
}

/// <summary>Public surface of the Membership module: profile data, guardian data and consents.</summary>
/// <summary>One membership period as instants (start inclusive, end exclusive).</summary>
public sealed record MembershipSpan(DateTimeOffset StartsAt, DateTimeOffset EndsAt);

public interface IMembershipApi
{
    /// <summary>Whether the account is a member now (same rule as the members-only pages: <c>isMember</c> of <c>/api/me/membership</c>).</summary>
    Task<bool> IsMemberAsync(Guid accountId, CancellationToken cancellationToken = default);

    Task<MemberProfile?> GetProfileAsync(Guid accountId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Membership periods (start inclusive, end exclusive; an early close already truncated the end) of the given accounts that
    /// end after <paramref name="endsAfter"/>. Used by the League to decide who was a member at each competition.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, IReadOnlyList<MembershipSpan>>> GetMembershipSpansAsync(
        IReadOnlyCollection<Guid> accountIds, DateTimeOffset endsAfter, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sets NIF, phone and (once) the birth date. Null clears NIF/phone; a null birth date leaves it untouched. An adult
    /// (with the birth date stored or sent) cannot be left without NIF: <c>nif_required</c>.
    /// </summary>
    Task<MembershipResult> UpdateProfileAsync(Guid accountId, string? nif, string? phone, DateOnly? birthDate, CancellationToken cancellationToken = default);

    /// <summary>Sets only the NIF (registration and join flows; the phone is left as it is).</summary>
    Task<MembershipResult> SetNifAsync(Guid accountId, string nif, CancellationToken cancellationToken = default);

    /// <summary>One entry per consent type with the current text version.</summary>
    Task<IReadOnlyList<ConsentView>> GetConsentsAsync(Guid accountId, CancellationToken cancellationToken = default);

    Task<MembershipResult> SetConsentAsync(Guid accountId, Guid givenByAccountId, ConsentAnswer answer, CancellationToken cancellationToken = default);

    /// <summary>All answers or none: any invalid answer rejects the whole call.</summary>
    Task<MembershipResult> SetConsentsAsync(Guid accountId, Guid givenByAccountId, IReadOnlyList<ConsentAnswer> answers, CancellationToken cancellationToken = default);

    /// <summary>Stores the guardian of a minor (people of 18 or more cannot add one).</summary>
    Task<MembershipResult> SaveGuardianDataAsync(Guid accountId, GuardianData guardian, CancellationToken cancellationToken = default);

    /// <summary>At 18 the member chooses to keep the guardian data (hides the pending decision).</summary>
    Task<MembershipResult> KeepGuardianDataAsync(Guid accountId, CancellationToken cancellationToken = default);

    /// <summary>At 18 the member chooses to erase the guardian data. Idempotent.</summary>
    Task<MembershipResult> DeleteGuardianDataAsync(Guid accountId, CancellationToken cancellationToken = default);
}
