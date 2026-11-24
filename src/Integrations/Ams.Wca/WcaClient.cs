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
}
