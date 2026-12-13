using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;

namespace Ams.Google;

/// <summary>Gmail API calls made by the service account as a Workspace user (domain-wide delegation).</summary>
public interface IGmailClient
{
    /// <summary><c>users.messages.send</c> of an RFC 5322 message as <paramref name="sender"/> (scope <c>gmail.send</c>).</summary>
    Task SendAsync(string sender, byte[] rawMessage, CancellationToken cancellationToken = default);

    /// <summary>Ids of the messages in <paramref name="user"/>'s mailbox matching a Gmail search (scope <c>gmail.readonly</c>), newest first, at most <paramref name="max"/>.</summary>
    Task<IReadOnlyList<string>> ListMessageIdsAsync(string user, string query, int max, CancellationToken cancellationToken = default);

    /// <summary>The raw RFC 5322 bytes of one message (<c>format=raw</c>, scope <c>gmail.readonly</c>).</summary>
    Task<byte[]> GetRawMessageAsync(string user, string messageId, CancellationToken cancellationToken = default);
}

internal sealed class GmailClient(IHttpClientFactory httpClients, IGoogleAccessTokenSource tokens, IOptions<GoogleOptions> options) : IGmailClient
{
    public const string SendScope = "https://www.googleapis.com/auth/gmail.send";
    public const string ReadScope = "https://www.googleapis.com/auth/gmail.readonly";

    public async Task SendAsync(string sender, byte[] rawMessage, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sender);
        ArgumentNullException.ThrowIfNull(rawMessage);
        using var request = await RequestAsync(HttpMethod.Post, sender, SendScope, "messages/send", cancellationToken).ConfigureAwait(false);
        request.Content = JsonContent.Create(new Dictionary<string, string> { ["raw"] = Base64Url.Encode(rawMessage) });
        using var response = await SendRequestAsync(request, "send", cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<string>> ListMessageIdsAsync(string user, string query, int max, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(user);
        var path = $"messages?q={Uri.EscapeDataString(query)}&maxResults={Math.Clamp(max, 1, 500)}";
        using var request = await RequestAsync(HttpMethod.Get, user, ReadScope, path, cancellationToken).ConfigureAwait(false);
        using var response = await SendRequestAsync(request, "list", cancellationToken).ConfigureAwait(false);
        var body = await response.Content.ReadFromJsonAsync<ListResponse>(cancellationToken).ConfigureAwait(false);
        return body?.Messages?.Select(m => m.Id).Where(id => !string.IsNullOrEmpty(id)).ToArray() ?? [];
    }

    public async Task<byte[]> GetRawMessageAsync(string user, string messageId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(user);
        ArgumentException.ThrowIfNullOrWhiteSpace(messageId);
        using var request = await RequestAsync(HttpMethod.Get, user, ReadScope, $"messages/{Uri.EscapeDataString(messageId)}?format=raw", cancellationToken).ConfigureAwait(false);
        using var response = await SendRequestAsync(request, "get", cancellationToken).ConfigureAwait(false);
        var body = await response.Content.ReadFromJsonAsync<RawResponse>(cancellationToken).ConfigureAwait(false);
        return string.IsNullOrEmpty(body?.Raw)
            ? throw new GoogleApiException("Gmail answered a message without raw content.")
            : Base64Url.Decode(body.Raw);
    }

    private async Task<HttpRequestMessage> RequestAsync(HttpMethod method, string user, string scope, string path, CancellationToken cancellationToken)
    {
        var token = await tokens.GetTokenAsync(user, scope, cancellationToken).ConfigureAwait(false);
        var url = $"{options.Value.GmailBaseUrl.TrimEnd('/')}/gmail/v1/users/me/{path}";
        var request = new HttpRequestMessage(method, new Uri(url));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return request;
    }

    private async Task<HttpResponseMessage> SendRequestAsync(HttpRequestMessage request, string operation, CancellationToken cancellationToken)
    {
        HttpResponseMessage response;
        try
        {
            response = await httpClients.CreateClient(ServiceAccountTokenSource.HttpClientName).SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException e)
        {
            throw new GoogleApiException($"Gmail API unreachable ({operation}).", e);
        }

        if (!response.IsSuccessStatusCode)
        {
            var status = (int)response.StatusCode;
            response.Dispose();
            // No body in the message: a send error can echo parts of the message.
            throw new GoogleApiException($"Gmail API answered {status} ({operation}).");
        }

        return response;
    }

    private sealed class ListResponse
    {
        [JsonPropertyName("messages")]
        public List<MessageRef>? Messages { get; set; }
    }

    private sealed class MessageRef
    {
        [JsonPropertyName("id")]
        public string Id { get; set; } = string.Empty;
    }

    private sealed class RawResponse
    {
        [JsonPropertyName("raw")]
        public string? Raw { get; set; }
    }
}

internal static class Base64Url
{
    public static string Encode(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static byte[] Decode(string value)
    {
        var s = value.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(s.PadRight(s.Length + ((4 - (s.Length % 4)) % 4), '='));
    }
}
