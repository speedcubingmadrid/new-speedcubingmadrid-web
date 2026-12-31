using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Ams.Wca;

internal sealed class WcaClient(HttpClient http, IOptions<WcaOptions> options) : IWcaClient
{
    private readonly WcaOptions _options = options.Value;

    public async Task<IReadOnlyList<WcaCompetition>> GetUpcomingCompetitionsAsync(
        string countryIso2, DateOnly start, bool includeCancelled, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(countryIso2);
        var result = new List<WcaCompetition>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        // Never assume ordering or page size: walk pages until an empty one.
        for (var page = 1; page <= _options.MaxPages; page++)
        {
            var url = string.Create(CultureInfo.InvariantCulture,
                $"competitions?country_iso2={Uri.EscapeDataString(countryIso2)}&start={start:yyyy-MM-dd}&page={page}");
            using var response = await http.GetAsync(url, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                throw new JsonException("WCA competitions response is not a JSON array.");
            }

            if (doc.RootElement.GetArrayLength() == 0)
            {
                return result;
            }

            foreach (var element in doc.RootElement.EnumerateArray())
            {
                var competition = WcaJson.ParseCompetition(element);
                if ((competition.IsCancelled && !includeCancelled) || !seen.Add(competition.Id))
                {
                    continue;
                }

                result.Add(competition);
            }
        }

        throw new InvalidOperationException($"WCA pagination exceeded {_options.MaxPages} pages.");
    }

    public async Task<WcaCompetition?> GetCompetitionAsync(string id, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        using var response = await http.GetAsync($"competitions/{Uri.EscapeDataString(id)}", cancellationToken)
            .ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        return WcaJson.ParseCompetition(doc.RootElement);
    }

    public async Task<string?> GetUserWcaIdAsync(int userId, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(userId);
        using var response = await http.GetAsync(string.Create(CultureInfo.InvariantCulture, $"users/{userId}"), cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        // Only the WCA ID is read: the payload also carries the e-mail, which is never kept or logged.
        return doc.RootElement.TryGetProperty("user", out var user) && user.ValueKind == JsonValueKind.Object
            ? WcaJson.ParsePerson(user).WcaId
            : throw new JsonException("WCA user response has no 'user' object.");
    }

    public async Task<IReadOnlyList<WcaResult>> GetCompetitionResultsAsync(string competitionId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(competitionId);
        using var response = await http.GetAsync($"competitions/{Uri.EscapeDataString(competitionId)}/results", cancellationToken)
            .ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return [];
        }

        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        return WcaJson.ParseResults(doc.RootElement);
    }

    public async Task<WcaPersonRanks?> GetPersonRanksAsync(string wcaId, CancellationToken cancellationToken)
    {
        var id = WcaJson.NormalizeWcaId(wcaId) ?? throw new ArgumentException("Not a WCA ID.", nameof(wcaId));
        using var response = await http.GetAsync($"persons/{id}", cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        return WcaJson.ParsePersonRanks(doc.RootElement);
    }
}
