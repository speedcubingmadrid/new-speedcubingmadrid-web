using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Ams.Google;

/// <summary>Read-only Workspace Directory queries (Admin SDK) made by the service account as <see cref="GoogleOptions.AdminSubject"/>.</summary>
public interface IGoogleDirectory
{
    /// <summary>
    /// True when <paramref name="memberEmail"/> belongs to <paramref name="groupEmail"/>, directly or through a nested group.
    /// Throws <see cref="GoogleApiException"/> when Google cannot answer (callers decide whether to fail closed).
    /// </summary>
    Task<bool> IsMemberAsync(string groupEmail, string memberEmail, CancellationToken cancellationToken = default);
}

internal sealed partial class GoogleDirectory(
    IHttpClientFactory httpClients,
    IGoogleAccessTokenSource tokens,
    IOptions<GoogleOptions> options,
    ILogger<GoogleDirectory> logger) : IGoogleDirectory
{
    /// <summary>Scope granted in the domain-wide delegation (Admin console, Security, API controls).</summary>
    public const string GroupMemberReadScope = "https://www.googleapis.com/auth/admin.directory.group.member.readonly";

    public async Task<bool> IsMemberAsync(string groupEmail, string memberEmail, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(groupEmail);
        ArgumentException.ThrowIfNullOrWhiteSpace(memberEmail);

        var settings = options.Value;
        var token = await tokens.GetTokenAsync(settings.AdminSubject, GroupMemberReadScope, cancellationToken).ConfigureAwait(false);
        var url = $"{settings.DirectoryBaseUrl.TrimEnd('/')}/admin/directory/v1/groups/{Uri.EscapeDataString(groupEmail)}/hasMember/{Uri.EscapeDataString(memberEmail)}";
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(url));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        HttpResponseMessage response;
        try
        {
            response = await httpClients.CreateClient(ServiceAccountTokenSource.HttpClientName).SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException e)
        {
            throw new GoogleApiException("Google Directory API unreachable.", e);
        }

        using (response)
        {
            if (response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadFromJsonAsync<HasMemberResponse>(cancellationToken).ConfigureAwait(false);
                return body?.IsMember == true;
            }

            // 400/404: the member (an address outside the domain, a deleted user) or the group does not exist. Not a member;
            // logged because a mistyped group address would reject everyone.
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest)
            {
                LogNotFound((int)response.StatusCode, groupEmail);
                return false;
            }

            throw new GoogleApiException($"Google Directory API answered {(int)response.StatusCode} for group {groupEmail}.");
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Google Directory hasMember answered {Status} for group {Group}")]
    private partial void LogNotFound(int status, string group);

    private sealed class HasMemberResponse
    {
        [JsonPropertyName("isMember")]
        public bool IsMember { get; set; }
    }
}
