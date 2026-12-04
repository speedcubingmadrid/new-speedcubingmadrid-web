using System.Security.Claims;
using Ams.SharedKernel.Auditing;
using Ams.SharedKernel.Security;

namespace Ams.Api.Hosting;

/// <summary>
/// <see cref="ICurrentUser"/> backed by the HTTP context. Outside a request (hosted services, jobs) every value is empty.
/// The account id comes from the <c>sub</c> claim of the Identity <c>ams</c> cookie.
/// </summary>
internal sealed class HttpCurrentUser(IHttpContextAccessor accessor) : ICurrentUser
{
    /// <summary>Account id claim of the <c>ams</c> cookie scheme (Identity module, M2.4).</summary>
    public const string SubjectClaim = "sub";

    public const string ActingAsClaim = "acting_as";

    private HttpContext? Http => accessor.HttpContext;

    public bool IsAuthenticated => Http?.User.Identity?.IsAuthenticated == true;

    /// <summary>Member account (<c>sub</c>) or, for the admin cookie, the member account linked by e-mail (<c>account_id</c>).</summary>
    public Guid? AccountId => ParseGuid(Http?.User.FindFirstValue(SubjectClaim) ?? Http?.User.FindFirstValue(AdminAuth.ClaimAccountId));

    public string? ActorEmail => Http?.User.FindFirstValue(AdminAuth.ClaimEmail);

    public Guid? ActingAsId => ParseGuid(Http?.User.FindFirstValue(ActingAsClaim));

    public IReadOnlyCollection<string> Roles =>
        Http?.User.FindAll(ClaimTypes.Role).Select(c => c.Value).ToArray() ?? [];

    public string? IpAddress => Http?.Connection.RemoteIpAddress?.ToString();

    public string? UserAgent => Http?.Request.Headers.UserAgent.ToString() is { Length: > 0 } ua ? ua : null;

    private static Guid? ParseGuid(string? value) => Guid.TryParse(value, out var id) ? id : null;
}
