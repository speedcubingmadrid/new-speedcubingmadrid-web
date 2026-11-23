using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Ams.Identity.Infrastructure;

/// <summary>Section <c>Identity:Hibp</c>.</summary>
internal sealed class HibpOptions
{
    public const string SectionName = "Identity:Hibp";

    /// <summary>Set to false to skip the check (tests, offline development).</summary>
    public bool Enabled { get; set; } = true;

    public string BaseUrl { get; set; } = "https://api.pwnedpasswords.com";

    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(2);
}

/// <summary>Rejects passwords longer than <see cref="MaxLength"/> (the minimum comes from <c>PasswordOptions.RequiredLength</c>).</summary>
internal sealed class PasswordMaxLengthValidator : IPasswordValidator<ApplicationCredential>
{
    public const int MaxLength = 128;

    public Task<IdentityResult> ValidateAsync(UserManager<ApplicationCredential> manager, ApplicationCredential user, string? password) =>
        Task.FromResult(password is { Length: > MaxLength }
            ? IdentityResult.Failed(new IdentityError { Code = "PasswordTooLong", Description = $"Password must be at most {MaxLength} characters." })
            : IdentityResult.Success);
}

/// <summary>
/// Rejects passwords found in the Have I Been Pwned corpus using the k-anonymity range API: only the first 5 hex
/// characters of the SHA-1 leave the server, with <c>Add-Padding: true</c> so response size leaks nothing.
/// Fails open (Q-009): if the service is unreachable, slow (<see cref="HibpOptions.Timeout"/>) or answers an error, the
/// password is accepted and a warning without any password data is logged.
/// </summary>
internal sealed partial class HibpPasswordValidator(
    HttpClient http,
    IOptions<HibpOptions> options,
    ILogger<HibpPasswordValidator> logger) : IPasswordValidator<ApplicationCredential>
{
    public const string ErrorCode = "PasswordBreached";

    public async Task<IdentityResult> ValidateAsync(UserManager<ApplicationCredential> manager, ApplicationCredential user, string? password)
    {
        var settings = options.Value;
        if (!settings.Enabled || string.IsNullOrEmpty(password))
        {
            return IdentityResult.Success;
        }

        try
        {
            using var timeout = new CancellationTokenSource(settings.Timeout);
            // SHA-1 is mandated by the HIBP range API; it is not used for any security decision here.
#pragma warning disable CA5350
            var hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(password)));
#pragma warning restore CA5350
            var prefix = hash[..5];
            var suffix = hash[5..];

            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri($"{settings.BaseUrl.TrimEnd('/')}/range/{prefix}"));
            request.Headers.Add("Add-Padding", "true");
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("ams-web", "1.0"));

            using var response = await http.SendAsync(request, timeout.Token);
            response.EnsureSuccessStatusCode();
            var body = await response.Content.ReadAsStringAsync(timeout.Token);

            if (IsBreached(body, suffix))
            {
                return IdentityResult.Failed(new IdentityError
                {
                    Code = ErrorCode,
                    Description = "This password appears in a known data breach.",
                });
            }

            return IdentityResult.Success;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or TimeoutException)
        {
            LogUnavailable(ex.GetType().Name);
            return IdentityResult.Success;
        }
    }

    /// <summary>Lines are <c>SUFFIX:COUNT</c>; padding lines have count 0 and never count as a match.</summary>
    internal static bool IsBreached(string body, string suffix)
    {
        foreach (var line in body.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var separator = line.IndexOf(':', StringComparison.Ordinal);
            if (separator <= 0)
            {
                continue;
            }

            if (line.AsSpan(0, separator).Equals(suffix, StringComparison.OrdinalIgnoreCase)
                && long.TryParse(line.AsSpan(separator + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var count)
                && count > 0)
            {
                return true;
            }
        }

        return false;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "HIBP range API unavailable ({ErrorType}); password check skipped (fail open)")]
    private partial void LogUnavailable(string errorType);
}
