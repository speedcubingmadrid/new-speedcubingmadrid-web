using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;

namespace Ams.Google;

/// <summary>
/// Write access to the members of a Workspace group (Admin SDK Directory, scope <see cref="GoogleGroupMembers.Scope"/>),
/// made by the service account as <see cref="GoogleOptions.AdminSubject"/>, who needs an admin role that can manage group
/// members. Used by the members' Google Group sync (phase 1).
/// </summary>
public interface IGoogleGroupMembers
{
    /// <summary>The direct members' e-mail addresses, lower case. Throws <see cref="GoogleApiException"/> on any failure.</summary>
    Task<IReadOnlyCollection<string>> ListAsync(string groupEmail, CancellationToken cancellationToken = default);

    /// <summary>Adds an address as a plain member. False when it was already a member (409).</summary>
    Task<bool> AddAsync(string groupEmail, string memberEmail, CancellationToken cancellationToken = default);

    /// <summary>Removes an address. False when it was not a member (404).</summary>
    Task<bool> RemoveAsync(string groupEmail, string memberEmail, CancellationToken cancellationToken = default);
}

internal sealed class GoogleGroupMembers(IHttpClientFactory httpClients, IGoogleAccessTokenSource tokens, IOptions<GoogleOptions> options) : IGoogleGroupMembers
{
    /// <summary>Scope to add to the domain-wide delegation of the service account (Admin console, Security, API controls).</summary>
    public const string Scope = "https://www.googleapis.com/auth/admin.directory.group.member";

    private const int PageSize = 200;
    private const int MaxPages = 100;

    public async Task<IReadOnlyCollection<string>> ListAsync(string groupEmail, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(groupEmail);
        var result = new List<string>();
        string? pageToken = null;
        for (var page = 0; page < MaxPages; page++)
        {
            var url = $"{MembersUrl(groupEmail)}?maxResults={PageSize}" + (pageToken is null ? string.Empty : "&pageToken=" + Uri.EscapeDataString(pageToken));
            using var response = await SendAsync(HttpMethod.Get, url, null, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new GoogleApiException($"Google Directory API answered {(int)response.StatusCode} listing the members of {groupEmail}.");
            }

            var body = await response.Content.ReadFromJsonAsync<MembersPage>(cancellationToken).ConfigureAwait(false);
            result.AddRange((body?.Members ?? []).Select(m => m.Email).OfType<string>().Select(e => e.Trim().ToLowerInvariant()));
            pageToken = body?.NextPageToken;
            if (string.IsNullOrEmpty(pageToken))
            {
                return result;
            }
        }

        throw new GoogleApiException($"Group {groupEmail} has more members than the sync reads.");
    }

    public async Task<bool> AddAsync(string groupEmail, string memberEmail, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(groupEmail);
        ArgumentException.ThrowIfNullOrWhiteSpace(memberEmail);
        using var response = await SendAsync(HttpMethod.Post, MembersUrl(groupEmail), JsonContent.Create(new { email = memberEmail, role = "MEMBER" }), cancellationToken).ConfigureAwait(false);
        if (response.IsSuccessStatusCode)
        {
            return true;
        }

        if (response.StatusCode == HttpStatusCode.Conflict)
        {
            return false;
        }

        throw new GoogleApiException($"Google Directory API answered {(int)response.StatusCode} adding a member to {groupEmail}.");
    }

    public async Task<bool> RemoveAsync(string groupEmail, string memberEmail, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(groupEmail);
        ArgumentException.ThrowIfNullOrWhiteSpace(memberEmail);
        using var response = await SendAsync(HttpMethod.Delete, $"{MembersUrl(groupEmail)}/{Uri.EscapeDataString(memberEmail)}", null, cancellationToken).ConfigureAwait(false);
        if (response.IsSuccessStatusCode)
        {
            return true;
        }

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }

        throw new GoogleApiException($"Google Directory API answered {(int)response.StatusCode} removing a member from {groupEmail}.");
    }

    private string MembersUrl(string groupEmail) =>
        $"{options.Value.DirectoryBaseUrl.TrimEnd('/')}/admin/directory/v1/groups/{Uri.EscapeDataString(groupEmail)}/members";

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, HttpContent? content, CancellationToken ct)
    {
        var token = await tokens.GetTokenAsync(options.Value.AdminSubject, Scope, ct).ConfigureAwait(false);
        using var request = new HttpRequestMessage(method, new Uri(url)) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        try
        {
            return await httpClients.CreateClient(ServiceAccountTokenSource.HttpClientName).SendAsync(request, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException e)
        {
            throw new GoogleApiException("Google Directory API unreachable.", e);
        }
    }

    private sealed class MembersPage
    {
        [JsonPropertyName("members")]
        public List<GroupMember>? Members { get; set; }

        [JsonPropertyName("nextPageToken")]
        public string? NextPageToken { get; set; }
    }

    private sealed class GroupMember
    {
        [JsonPropertyName("email")]
        public string? Email { get; set; }
    }
}
